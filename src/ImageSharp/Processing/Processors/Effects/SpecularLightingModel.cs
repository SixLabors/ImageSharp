// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Effects;

/// <summary>
/// Represents a glossy highlight shading model based on Blinn-Phong specular reflection.
/// </summary>
/// <remarks>
/// <para>
/// This model produces only the bright shiny highlights seen on polished plastic, glass, water, or metal.
/// Areas with no highlight become transparent black so you can composite the highlights directly on top of another image.
/// </para>
/// <para>
/// Each pixel evaluates <c>specularConstant * pow(max(0, N·H), specularExponent) * lightIntensity * lightColor</c>,
/// where <c>N</c> is the unit surface normal and <c>H = normalize(L + (0, 0, 1))</c> is the halfway vector between the light and the viewer.
/// Higher <see cref="SpecularExponent"/> values create smaller, sharper glints.
/// The associated (premultiplied) alpha equals <c>max(R, G, B)</c>.
/// </para>
/// <para>
/// See James F. Blinn (1977), "Models of light reflection for computer synthesized pictures", SIGGRAPH '77
/// (<see href="https://doi.org/10.1145/563858.563893"/>) and <c>feSpecularLighting</c> in W3C Filter Effects Module Level 1
/// (<see href="https://www.w3.org/TR/filter-effects/"/>).
/// </para>
/// </remarks>
public sealed class SpecularLightingModel : LightingModel, IEquatable<SpecularLightingModel>
{
    private readonly TensorPrimitives_.PowOperator power;
    private readonly float colorR;
    private readonly float colorG;
    private readonly float colorB;

    /// <summary>
    /// Initializes a new instance of the <see cref="SpecularLightingModel"/> class.
    /// </summary>
    /// <param name="lightColor">The RGB color of the light. This model ignores alpha.</param>
    /// <param name="specularConstant">The specular multiplier for reflection. This value cannot be negative.</param>
    /// <param name="specularExponent">The shininess exponent for specular reflection. This value must be more than zero.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="specularConstant"/> is negative or not finite,
    /// or <paramref name="specularExponent"/> is not finite or not positive.
    /// </exception>
    public SpecularLightingModel(Color lightColor, float specularConstant, float specularExponent)
    {
        Guard.MustBeBetweenOrEqualTo(specularConstant, 0F, float.MaxValue, nameof(specularConstant));
        Guard.MustBeBetweenOrEqualTo(specularExponent, float.MinValue, float.MaxValue, nameof(specularExponent));
        Guard.MustBeGreaterThan(specularExponent, 0F, nameof(specularExponent));

        this.LightColor = lightColor;
        this.SpecularConstant = specularConstant + 0F;
        this.SpecularExponent = specularExponent;
        this.power = new TensorPrimitives_.PowOperator(specularExponent);

        Vector4 rgb = lightColor.ToNormalizedVector4(PixelAlphaRepresentation.Unassociated);
        this.colorR = rgb.X;
        this.colorG = rgb.Y;
        this.colorB = rgb.Z;
    }

    /// <summary>
    /// Gets the RGB color of the light.
    /// </summary>
    public Color LightColor { get; }

    /// <summary>
    /// Gets the specular multiplier for reflection.
    /// </summary>
    public float SpecularConstant { get; }

    /// <summary>
    /// Gets the shininess exponent for specular reflection.
    /// </summary>
    public float SpecularExponent { get; }

    /// <inheritdoc />
    public override Vector4 Shade(Vector3 normal, Vector4 light)
    {
        Vector3 lightDirection = light.AsVector3();
        float lightIntensity = light.W;
        if (this.SpecularConstant == 0F || !(lightIntensity > 0F) || lightDirection == Vector3.Zero)
        {
            return Vector4.Zero;
        }

        // The halfway vector is H = normalize(L + E) with the eye vector E = (0, 0, 1).
        Vector3 half = lightDirection + Vector3.UnitZ;
        float halfLength = half.Length();
        if (!(halfLength > 0F) || !float.IsFinite(halfLength))
        {
            return Vector4.Zero;
        }

        float cosine = Vector3.Dot(normal, half) / halfLength;
        if (!(cosine > 0F))
        {
            return Vector4.Zero;
        }

        float factor = this.SpecularConstant * TensorPrimitives_.PowOperator.Invoke(MathF.Min(cosine, 1F), in this.power) * lightIntensity;
        if (!(factor > 0F))
        {
            return Vector4.Zero;
        }

        float r = Clamp01(factor * this.colorR);
        float g = Clamp01(factor * this.colorG);
        float b = Clamp01(factor * this.colorB);
        float a = MathF.Max(r, MathF.Max(g, b));
        return new Vector4(r, g, b, a);
    }

    /// <inheritdoc />
    public override void Shade(ReadOnlySpan<Vector3> normals, ReadOnlySpan<Vector4> lights, Span<Vector4> destination)
    {
        ValidateSpans(normals, lights, destination);

        int length = normals.Length;
        float ks = this.SpecularConstant;
        if (ks == 0F)
        {
            destination[..length].Clear();
            return;
        }

        float cr = this.colorR;
        float cg = this.colorG;
        float cb = this.colorB;
        ref float destFloats = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Vector4, float>(destination));
        int i = 0;

        // Each SIMD loop deinterleaves 16 (Vector512), 8 (Vector256), or 4 (Vector128) normals and lights.
        // The loop computes Blinn-Phong specular RGB with an associated alpha of max(R, G, B) and interleaves the results into the destination span.
        if (Vector512.IsHardwareAccelerated && length >= Vector512<float>.Count)
        {
            Vector512<float> vKs = Vector512.Create(ks);
            Vector512<float> vCr = Vector512.Create(cr);
            Vector512<float> vCg = Vector512.Create(cg);
            Vector512<float> vCb = Vector512.Create(cb);
            Vector512<float> vOne = Vector512<float>.One;
            Vector512<float> vInf = Vector512.Create(float.PositiveInfinity);
            nuint count = length.Vector512Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector512<float>.Count)
            {
                SimdUtils.Deinterleave3(normals, i, out Vector512<float> nx, out Vector512<float> ny, out Vector512<float> nz);
                SimdUtils.Deinterleave4(lights, i, out Vector512<float> lx, out Vector512<float> ly, out Vector512<float> lz, out Vector512<float> intensity);

                Vector512<float> hasLight = ~(Vector512.Equals(lx, Vector512<float>.Zero) &
                    Vector512.Equals(ly, Vector512<float>.Zero) &
                    Vector512.Equals(lz, Vector512<float>.Zero));

                Vector512<float> hz = lz + vOne;
                Vector512<float> hLen = Vector512.Sqrt(Vector512.MultiplyAddEstimate(lx, lx, Vector512.MultiplyAddEstimate(ly, ly, hz * hz)));
                Vector512<float> validHalf = hasLight & Vector512.GreaterThan(hLen, Vector512<float>.Zero) & Vector512.LessThan(hLen, vInf);
                Vector512<float> dot = Vector512.MultiplyAddEstimate(nx, lx, Vector512.MultiplyAddEstimate(ny, ly, nz * hz));
                Vector512<float> cosine = Vector512.ConditionalSelect(validHalf, dot / hLen, Vector512<float>.Zero);
                Vector512<float> positive = Vector512.GreaterThan(cosine, Vector512<float>.Zero);
                Vector512<float> safeCos = Vector512.ConditionalSelect(positive, Vector512.MinNative(cosine, vOne), Vector512<float>.Zero);
                Vector512<float> powered = TensorPrimitives_.PowOperator.Invoke(safeCos, in this.power);

                Vector512<float> factor = vKs * powered * intensity;
                Vector512<float> r = Clamp01(factor * vCr);
                Vector512<float> g = Clamp01(factor * vCg);
                Vector512<float> b = Clamp01(factor * vCb);
                Vector512<float> a = Vector512.MaxNative(r, Vector512.MaxNative(g, b));

                SimdUtils.Interleave4(r, g, b, a, ref Unsafe.Add(ref destFloats, (nuint)(uint)i * 4));
            }
        }

        if (Vector256.IsHardwareAccelerated && length - i >= Vector256<float>.Count)
        {
            Vector256<float> vKs = Vector256.Create(ks);
            Vector256<float> vCr = Vector256.Create(cr);
            Vector256<float> vCg = Vector256.Create(cg);
            Vector256<float> vCb = Vector256.Create(cb);
            Vector256<float> vOne = Vector256<float>.One;
            Vector256<float> vInf = Vector256.Create(float.PositiveInfinity);
            nuint count = (length - i).Vector256Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector256<float>.Count)
            {
                SimdUtils.Deinterleave3(normals, i, out Vector256<float> nx, out Vector256<float> ny, out Vector256<float> nz);
                SimdUtils.Deinterleave4(lights, i, out Vector256<float> lx, out Vector256<float> ly, out Vector256<float> lz, out Vector256<float> intensity);

                Vector256<float> hasLight = ~(Vector256.Equals(lx, Vector256<float>.Zero) &
                    Vector256.Equals(ly, Vector256<float>.Zero) &
                    Vector256.Equals(lz, Vector256<float>.Zero));

                Vector256<float> hz = lz + vOne;
                Vector256<float> hLen = Vector256.Sqrt(Vector256.MultiplyAddEstimate(lx, lx, Vector256.MultiplyAddEstimate(ly, ly, hz * hz)));
                Vector256<float> validHalf = hasLight & Vector256.GreaterThan(hLen, Vector256<float>.Zero) & Vector256.LessThan(hLen, vInf);
                Vector256<float> dot = Vector256.MultiplyAddEstimate(nx, lx, Vector256.MultiplyAddEstimate(ny, ly, nz * hz));
                Vector256<float> cosine = Vector256.ConditionalSelect(validHalf, dot / hLen, Vector256<float>.Zero);
                Vector256<float> positive = Vector256.GreaterThan(cosine, Vector256<float>.Zero);
                Vector256<float> safeCos = Vector256.ConditionalSelect(positive, Vector256.MinNative(cosine, vOne), Vector256<float>.Zero);
                Vector256<float> powered = TensorPrimitives_.PowOperator.Invoke(safeCos, in this.power);

                Vector256<float> factor = vKs * powered * intensity;
                Vector256<float> r = Clamp01(factor * vCr);
                Vector256<float> g = Clamp01(factor * vCg);
                Vector256<float> b = Clamp01(factor * vCb);
                Vector256<float> a = Vector256.MaxNative(r, Vector256.MaxNative(g, b));

                SimdUtils.Interleave4(r, g, b, a, ref Unsafe.Add(ref destFloats, (nuint)(uint)i * 4));
            }
        }

        if (Vector128.IsHardwareAccelerated && length - i >= Vector128<float>.Count)
        {
            Vector128<float> vKs = Vector128.Create(ks);
            Vector128<float> vCr = Vector128.Create(cr);
            Vector128<float> vCg = Vector128.Create(cg);
            Vector128<float> vCb = Vector128.Create(cb);
            Vector128<float> vOne = Vector128<float>.One;
            Vector128<float> vInf = Vector128.Create(float.PositiveInfinity);
            nuint count = (length - i).Vector128Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector128<float>.Count)
            {
                SimdUtils.Deinterleave3(normals, i, out Vector128<float> nx, out Vector128<float> ny, out Vector128<float> nz);
                SimdUtils.Deinterleave4(lights, i, out Vector128<float> lx, out Vector128<float> ly, out Vector128<float> lz, out Vector128<float> intensity);

                Vector128<float> hasLight = ~(Vector128.Equals(lx, Vector128<float>.Zero) &
                    Vector128.Equals(ly, Vector128<float>.Zero) &
                    Vector128.Equals(lz, Vector128<float>.Zero));

                Vector128<float> hz = lz + vOne;
                Vector128<float> hLen = Vector128.Sqrt(Vector128.MultiplyAddEstimate(lx, lx, Vector128.MultiplyAddEstimate(ly, ly, hz * hz)));
                Vector128<float> validHalf = hasLight & Vector128.GreaterThan(hLen, Vector128<float>.Zero) & Vector128.LessThan(hLen, vInf);
                Vector128<float> dot = Vector128.MultiplyAddEstimate(nx, lx, Vector128.MultiplyAddEstimate(ny, ly, nz * hz));
                Vector128<float> cosine = Vector128.ConditionalSelect(validHalf, dot / hLen, Vector128<float>.Zero);
                Vector128<float> positive = Vector128.GreaterThan(cosine, Vector128<float>.Zero);
                Vector128<float> safeCos = Vector128.ConditionalSelect(positive, Vector128.MinNative(cosine, vOne), Vector128<float>.Zero);
                Vector128<float> powered = TensorPrimitives_.PowOperator.Invoke(safeCos, in this.power);

                Vector128<float> factor = vKs * powered * intensity;
                Vector128<float> r = Clamp01(factor * vCr);
                Vector128<float> g = Clamp01(factor * vCg);
                Vector128<float> b = Clamp01(factor * vCb);
                Vector128<float> a = Vector128.MaxNative(r, Vector128.MaxNative(g, b));

                SimdUtils.Interleave4(r, g, b, a, ref Unsafe.Add(ref destFloats, (nuint)(uint)i * 4));
            }
        }

        for (; i < length; i++)
        {
            destination[i] = this.Shade(normals[i], lights[i]);
        }
    }

    /// <inheritdoc />
    protected internal override LightingModel ToLinearRgb()
        => new SpecularLightingModel(ExpandLightColor(this.LightColor), this.SpecularConstant, this.SpecularExponent);

    /// <inheritdoc />
    public bool Equals(SpecularLightingModel? other)
        => other is not null &&
           this.LightColor.Equals(other.LightColor) &&
           this.SpecularConstant.Equals(other.SpecularConstant) &&
           this.SpecularExponent.Equals(other.SpecularExponent);

    /// <inheritdoc />
    public override bool Equals(object? obj)
        => obj is SpecularLightingModel other && this.Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
        => HashCode.Combine(this.LightColor, this.SpecularConstant, this.SpecularExponent);
}
