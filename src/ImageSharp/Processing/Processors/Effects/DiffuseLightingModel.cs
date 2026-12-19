// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Effects;

/// <summary>
/// Represents a smooth matte shading model based on Lambertian diffuse reflection.
/// </summary>
/// <remarks>
/// <para>
/// Lambertian reflection models an ideal smooth matte surface, such as paper or flat paint, that scatters light equally in every direction.
/// Slopes that face the light appear bright, slopes at a shallow angle appear dimmer, and slopes that face away are black.
/// </para>
/// <para>
/// Each pixel evaluates <c>diffuseConstant * max(0, N·L) * lightIntensity * lightColor</c> with an opaque alpha of 1,
/// where <c>N</c> is the unit surface normal and <c>L</c> is the unit direction toward the light.
/// </para>
/// <para>
/// See Lambertian reflectance (<see href="https://en.wikipedia.org/wiki/Lambertian_reflectance"/>)
/// and <c>feDiffuseLighting</c> in W3C Filter Effects Module Level 1 (<see href="https://www.w3.org/TR/filter-effects/"/>).
/// </para>
/// </remarks>
public sealed class DiffuseLightingModel : LightingModel, IEquatable<DiffuseLightingModel>
{
    private readonly float colorR;
    private readonly float colorG;
    private readonly float colorB;

    /// <summary>
    /// Initializes a new instance of the <see cref="DiffuseLightingModel"/> class with diffuse constant 1.
    /// </summary>
    /// <param name="lightColor">The RGB color of the light. This model ignores alpha.</param>
    public DiffuseLightingModel(Color lightColor)
        : this(lightColor, 1F)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DiffuseLightingModel"/> class.
    /// </summary>
    /// <param name="lightColor">The RGB color of the light. This model ignores alpha.</param>
    /// <param name="diffuseConstant">The non-negative diffuse reflection multiplier.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="diffuseConstant"/> is negative or not finite.
    /// </exception>
    public DiffuseLightingModel(Color lightColor, float diffuseConstant)
    {
        Guard.MustBeBetweenOrEqualTo(diffuseConstant, 0F, float.MaxValue, nameof(diffuseConstant));

        this.LightColor = lightColor;
        this.DiffuseConstant = diffuseConstant + 0F;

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
    /// Gets the non-negative diffuse reflection multiplier.
    /// </summary>
    public float DiffuseConstant { get; }

    /// <inheritdoc />
    public override Vector4 Shade(Vector3 normal, Vector4 light)
    {
        Vector3 lightDirection = light.AsVector3();
        float dot = Vector3.Dot(normal, lightDirection);
        float factor = dot > 0F ? this.DiffuseConstant * dot * light.W : 0F;
        if (!(factor > 0F))
        {
            return new Vector4(0F, 0F, 0F, 1F);
        }

        return new Vector4(
            Clamp01(factor * this.colorR),
            Clamp01(factor * this.colorG),
            Clamp01(factor * this.colorB),
            1F);
    }

    /// <inheritdoc />
    public override void Shade(ReadOnlySpan<Vector3> normals, ReadOnlySpan<Vector4> lights, Span<Vector4> destination)
    {
        ValidateSpans(normals, lights, destination);

        int length = normals.Length;
        float kd = this.DiffuseConstant;
        float cr = this.colorR;
        float cg = this.colorG;
        float cb = this.colorB;
        ref float destFloats = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Vector4, float>(destination));
        int i = 0;

        // Deinterleaves 16 (Vector512), 8 (Vector256), or 4 (Vector128) normals and lights,
        // computes clamped Lambertian diffuse RGB with alpha 1, and interleaves into destination vectors.
        if (Vector512.IsHardwareAccelerated && length >= Vector512<float>.Count)
        {
            Vector512<float> vKd = Vector512.Create(kd);
            Vector512<float> vCr = Vector512.Create(cr);
            Vector512<float> vCg = Vector512.Create(cg);
            Vector512<float> vCb = Vector512.Create(cb);
            Vector512<float> vOne = Vector512<float>.One;
            nuint count = length.Vector512Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector512<float>.Count)
            {
                SimdUtils.Deinterleave3(normals, i, out Vector512<float> nx, out Vector512<float> ny, out Vector512<float> nz);
                SimdUtils.Deinterleave4(lights, i, out Vector512<float> lx, out Vector512<float> ly, out Vector512<float> lz, out Vector512<float> intensity);

                Vector512<float> dot = Vector512.MultiplyAddEstimate(nx, lx, Vector512.MultiplyAddEstimate(ny, ly, nz * lz));
                Vector512<float> posDot = Vector512.ConditionalSelect(
                    Vector512.GreaterThan(dot, Vector512<float>.Zero),
                    dot,
                    Vector512<float>.Zero);

                Vector512<float> factor = vKd * posDot * intensity;
                SimdUtils.Interleave4(
                    Clamp01(factor * vCr),
                    Clamp01(factor * vCg),
                    Clamp01(factor * vCb),
                    vOne,
                    ref Unsafe.Add(ref destFloats, (nuint)(uint)i * 4));
            }
        }

        if (Vector256.IsHardwareAccelerated && length - i >= Vector256<float>.Count)
        {
            Vector256<float> vKd = Vector256.Create(kd);
            Vector256<float> vCr = Vector256.Create(cr);
            Vector256<float> vCg = Vector256.Create(cg);
            Vector256<float> vCb = Vector256.Create(cb);
            Vector256<float> vOne = Vector256<float>.One;
            nuint count = (length - i).Vector256Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector256<float>.Count)
            {
                SimdUtils.Deinterleave3(normals, i, out Vector256<float> nx, out Vector256<float> ny, out Vector256<float> nz);
                SimdUtils.Deinterleave4(lights, i, out Vector256<float> lx, out Vector256<float> ly, out Vector256<float> lz, out Vector256<float> intensity);

                Vector256<float> dot = Vector256.MultiplyAddEstimate(nx, lx, Vector256.MultiplyAddEstimate(ny, ly, nz * lz));
                Vector256<float> posDot = Vector256.ConditionalSelect(
                    Vector256.GreaterThan(dot, Vector256<float>.Zero),
                    dot,
                    Vector256<float>.Zero);

                Vector256<float> factor = vKd * posDot * intensity;
                SimdUtils.Interleave4(
                    Clamp01(factor * vCr),
                    Clamp01(factor * vCg),
                    Clamp01(factor * vCb),
                    vOne,
                    ref Unsafe.Add(ref destFloats, (nuint)(uint)i * 4));
            }
        }

        if (Vector128.IsHardwareAccelerated && length - i >= Vector128<float>.Count)
        {
            Vector128<float> vKd = Vector128.Create(kd);
            Vector128<float> vCr = Vector128.Create(cr);
            Vector128<float> vCg = Vector128.Create(cg);
            Vector128<float> vCb = Vector128.Create(cb);
            Vector128<float> vOne = Vector128<float>.One;
            nuint count = (length - i).Vector128Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector128<float>.Count)
            {
                SimdUtils.Deinterleave3(normals, i, out Vector128<float> nx, out Vector128<float> ny, out Vector128<float> nz);
                SimdUtils.Deinterleave4(lights, i, out Vector128<float> lx, out Vector128<float> ly, out Vector128<float> lz, out Vector128<float> intensity);

                Vector128<float> dot = Vector128.MultiplyAddEstimate(nx, lx, Vector128.MultiplyAddEstimate(ny, ly, nz * lz));
                Vector128<float> posDot = Vector128.ConditionalSelect(
                    Vector128.GreaterThan(dot, Vector128<float>.Zero),
                    dot,
                    Vector128<float>.Zero);

                Vector128<float> factor = vKd * posDot * intensity;
                SimdUtils.Interleave4(
                    Clamp01(factor * vCr),
                    Clamp01(factor * vCg),
                    Clamp01(factor * vCb),
                    vOne,
                    ref Unsafe.Add(ref destFloats, (nuint)(uint)i * 4));
            }
        }

        for (; i < length; i++)
        {
            destination[i] = this.Shade(normals[i], lights[i]);
        }
    }

    /// <inheritdoc />
    protected internal override LightingModel ToLinearRgb()
        => new DiffuseLightingModel(ExpandLightColor(this.LightColor), this.DiffuseConstant);

    /// <inheritdoc />
    public bool Equals(DiffuseLightingModel? other)
        => other is not null &&
           this.LightColor.Equals(other.LightColor) &&
           this.DiffuseConstant.Equals(other.DiffuseConstant);

    /// <inheritdoc />
    public override bool Equals(object? obj)
        => obj is DiffuseLightingModel other && this.Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
        => HashCode.Combine(this.LightColor, this.DiffuseConstant);
}
