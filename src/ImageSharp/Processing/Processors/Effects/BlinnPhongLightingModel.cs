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
/// Represents a full Blinn-Phong shading model that combines ambient fill light, matte diffuse shading,
/// and glossy highlights in a single opaque pass.
/// </summary>
/// <remarks>
/// <para>
/// Choose this model when you want a complete 3D embossed, metallic, or plastic look with no separate diffuse and specular passes.
/// Ambient light keeps shadowed areas softly visible instead of pitch black.
/// Diffuse reflection shapes the overall 3D form of the height map, and specular reflection adds shiny highlights on ridges.
/// </para>
/// <para>
/// Each pixel evaluates
/// <c>(ambientConstant + (diffuseConstant * max(0, N·L) + specularConstant * pow(max(0, N·H), specularExponent)) * lightIntensity) * lightColor</c>
/// with an opaque alpha of 1.
/// Here <c>N</c> is the unit surface normal, <c>L</c> is the unit light direction, and <c>H = normalize(L + (0, 0, 1))</c> is the halfway vector.
/// Higher <see cref="SpecularExponent"/> values produce tighter, sharper highlights.
/// </para>
/// <para>
/// Based on James F. Blinn (1977), "Models of light reflection for computer synthesized pictures", SIGGRAPH '77:
/// <see href="https://doi.org/10.1145/563858.563893"/>.
/// </para>
/// </remarks>
public sealed class BlinnPhongLightingModel : LightingModel, IEquatable<BlinnPhongLightingModel>
{
    private readonly TensorPrimitives_.PowOperator power;
    private readonly float colorR;
    private readonly float colorG;
    private readonly float colorB;

    /// <summary>
    /// Initializes a new instance of the <see cref="BlinnPhongLightingModel"/> class.
    /// </summary>
    /// <param name="lightColor">The RGB color of the light. This model ignores alpha.</param>
    /// <param name="ambientConstant">The ambient multiplier for reflection. This value cannot be negative.</param>
    /// <param name="diffuseConstant">The diffuse multiplier for reflection. This value cannot be negative.</param>
    /// <param name="specularConstant">The specular multiplier for reflection. This value cannot be negative.</param>
    /// <param name="specularExponent">The shininess exponent for specular reflection. This value must be more than zero.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="ambientConstant"/>, <paramref name="diffuseConstant"/>, or <paramref name="specularConstant"/> is negative or not finite,
    /// or <paramref name="specularExponent"/> is not finite or not positive.
    /// </exception>
    public BlinnPhongLightingModel(
        Color lightColor,
        float ambientConstant,
        float diffuseConstant,
        float specularConstant,
        float specularExponent)
    {
        Guard.MustBeBetweenOrEqualTo(ambientConstant, 0F, float.MaxValue, nameof(ambientConstant));
        Guard.MustBeBetweenOrEqualTo(diffuseConstant, 0F, float.MaxValue, nameof(diffuseConstant));
        Guard.MustBeBetweenOrEqualTo(specularConstant, 0F, float.MaxValue, nameof(specularConstant));
        Guard.MustBeBetweenOrEqualTo(specularExponent, float.MinValue, float.MaxValue, nameof(specularExponent));
        Guard.MustBeGreaterThan(specularExponent, 0F, nameof(specularExponent));

        this.LightColor = lightColor;
        this.AmbientConstant = ambientConstant + 0F;
        this.DiffuseConstant = diffuseConstant + 0F;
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
    /// Gets the ambient multiplier for reflection.
    /// </summary>
    public float AmbientConstant { get; }

    /// <summary>
    /// Gets the diffuse multiplier for reflection.
    /// </summary>
    public float DiffuseConstant { get; }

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
        float factor = this.AmbientConstant;
        float dot = Vector3.Dot(normal, lightDirection);

        // Only surfaces with N·L > 0 receive diffuse and specular light.
        // Back-facing slopes and zero light directions receive only ambient light.
        if (dot > 0F && lightIntensity > 0F)
        {
            float direct = this.DiffuseConstant > 0F ? this.DiffuseConstant * dot : 0F;
            if (this.SpecularConstant > 0F)
            {
                Vector3 half = lightDirection + Vector3.UnitZ;
                float halfLength = half.Length();
                if (halfLength > 0F && float.IsFinite(halfLength))
                {
                    float specCosine = (dot + normal.Z) / halfLength;
                    if (specCosine > 0F)
                    {
                        direct += this.SpecularConstant * TensorPrimitives_.PowOperator.Invoke(MathF.Min(specCosine, 1F), in this.power);
                    }
                }
            }

            if (direct > 0F)
            {
                factor += direct * lightIntensity;
            }
        }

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
        if (this.DiffuseConstant == 0F && this.SpecularConstant == 0F)
        {
            Vector4 ambientOnly = new(
                Clamp01(this.AmbientConstant * this.colorR),
                Clamp01(this.AmbientConstant * this.colorG),
                Clamp01(this.AmbientConstant * this.colorB),
                1F);

            destination[..length].Fill(ambientOnly);
            return;
        }

        if (this.SpecularConstant == 0F)
        {
            this.ShadeAmbientDiffuse(normals, lights, destination);
            return;
        }

        this.ShadeFull(normals, lights, destination);
    }

    /// <inheritdoc />
    protected internal override LightingModel ToLinearRgb()
        => new BlinnPhongLightingModel(
            ExpandLightColor(this.LightColor),
            this.AmbientConstant,
            this.DiffuseConstant,
            this.SpecularConstant,
            this.SpecularExponent);

    /// <inheritdoc />
    public bool Equals(BlinnPhongLightingModel? other)
        => other is not null &&
           this.LightColor.Equals(other.LightColor) &&
           this.AmbientConstant.Equals(other.AmbientConstant) &&
           this.DiffuseConstant.Equals(other.DiffuseConstant) &&
           this.SpecularConstant.Equals(other.SpecularConstant) &&
           this.SpecularExponent.Equals(other.SpecularExponent);

    /// <inheritdoc />
    public override bool Equals(object? obj)
        => obj is BlinnPhongLightingModel other && this.Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
        => HashCode.Combine(this.LightColor, this.AmbientConstant, this.DiffuseConstant, this.SpecularConstant, this.SpecularExponent);

    /// <summary>
    /// Evaluates ambient plus Lambertian diffuse shading when <see cref="SpecularConstant"/> is zero.
    /// </summary>
    /// <param name="normals">The unit surface normal vectors.</param>
    /// <param name="lights">The light direction and intensity vectors.</param>
    /// <param name="destination">The destination span of associated RGBA pixels.</param>
    private void ShadeAmbientDiffuse(ReadOnlySpan<Vector3> normals, ReadOnlySpan<Vector4> lights, Span<Vector4> destination)
    {
        int length = normals.Length;
        float ka = this.AmbientConstant;
        float kd = this.DiffuseConstant;
        float cr = this.colorR;
        float cg = this.colorG;
        float cb = this.colorB;
        ref float destFloats = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Vector4, float>(destination));
        int i = 0;

        // Each SIMD loop deinterleaves 16 (Vector512), 8 (Vector256), or 4 (Vector128) normals and lights.
        // The loop skips specular math and computes ambient plus diffuse RGB with an alpha of 1.
        if (Vector512.IsHardwareAccelerated && length >= Vector512<float>.Count)
        {
            Vector512<float> vKa = Vector512.Create(ka);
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
                Vector512<float> lit = Vector512.GreaterThan(dot, Vector512<float>.Zero) & Vector512.GreaterThan(intensity, Vector512<float>.Zero);
                Vector512<float> direct = Vector512.ConditionalSelect(lit, vKd * dot, Vector512<float>.Zero);
                Vector512<float> factor = Vector512.MultiplyAddEstimate(direct, Vector512.ConditionalSelect(lit, intensity, Vector512<float>.Zero), vKa);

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
            Vector256<float> vKa = Vector256.Create(ka);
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
                Vector256<float> lit = Vector256.GreaterThan(dot, Vector256<float>.Zero) & Vector256.GreaterThan(intensity, Vector256<float>.Zero);
                Vector256<float> direct = Vector256.ConditionalSelect(lit, vKd * dot, Vector256<float>.Zero);
                Vector256<float> factor = Vector256.MultiplyAddEstimate(direct, Vector256.ConditionalSelect(lit, intensity, Vector256<float>.Zero), vKa);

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
            Vector128<float> vKa = Vector128.Create(ka);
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
                Vector128<float> lit = Vector128.GreaterThan(dot, Vector128<float>.Zero) & Vector128.GreaterThan(intensity, Vector128<float>.Zero);
                Vector128<float> direct = Vector128.ConditionalSelect(lit, vKd * dot, Vector128<float>.Zero);
                Vector128<float> factor = Vector128.MultiplyAddEstimate(direct, Vector128.ConditionalSelect(lit, intensity, Vector128<float>.Zero), vKa);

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

    /// <summary>
    /// Evaluates full ambient, diffuse, and Blinn-Phong specular shading across SIMD lanes.
    /// </summary>
    /// <param name="normals">The unit surface normal vectors.</param>
    /// <param name="lights">The light direction and intensity vectors.</param>
    /// <param name="destination">The destination span of associated RGBA pixels.</param>
    private void ShadeFull(ReadOnlySpan<Vector3> normals, ReadOnlySpan<Vector4> lights, Span<Vector4> destination)
    {
        int length = normals.Length;
        float ka = this.AmbientConstant;
        float kd = this.DiffuseConstant;
        float ks = this.SpecularConstant;
        bool hasDiffuse = kd > 0F;
        float cr = this.colorR;
        float cg = this.colorG;
        float cb = this.colorB;
        ref float destFloats = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Vector4, float>(destination));
        int i = 0;

        // Each SIMD loop deinterleaves 16 (Vector512), 8 (Vector256), or 4 (Vector128) normals and lights.
        // The loop combines ambient, Lambertian diffuse, and Blinn-Phong specular terms with an alpha of 1.
        // It then interleaves the RGBA results into the destination span.
        if (Vector512.IsHardwareAccelerated && length >= Vector512<float>.Count)
        {
            Vector512<float> vKa = Vector512.Create(ka);
            Vector512<float> vKd = Vector512.Create(kd);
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

                Vector512<float> dot = Vector512.MultiplyAddEstimate(nx, lx, Vector512.MultiplyAddEstimate(ny, ly, nz * lz));
                Vector512<float> lit = Vector512.GreaterThan(dot, Vector512<float>.Zero) & Vector512.GreaterThan(intensity, Vector512<float>.Zero);

                Vector512<float> hz = lz + vOne;
                Vector512<float> hLen = Vector512.Sqrt(Vector512.MultiplyAddEstimate(lx, lx, Vector512.MultiplyAddEstimate(ly, ly, hz * hz)));
                Vector512<float> validHalf = lit & Vector512.GreaterThan(hLen, Vector512<float>.Zero) & Vector512.LessThan(hLen, vInf);
                Vector512<float> specCos = Vector512.ConditionalSelect(validHalf, (dot + nz) / hLen, Vector512<float>.Zero);
                Vector512<float> posSpec = Vector512.GreaterThan(specCos, Vector512<float>.Zero);
                Vector512<float> safeCos = Vector512.ConditionalSelect(posSpec, Vector512.MinNative(specCos, vOne), Vector512<float>.Zero);
                Vector512<float> powered = TensorPrimitives_.PowOperator.Invoke(safeCos, in this.power);

                Vector512<float> direct = hasDiffuse
                    ? Vector512.MultiplyAddEstimate(vKd, Vector512.ConditionalSelect(lit, dot, Vector512<float>.Zero), vKs * powered)
                    : vKs * powered;

                Vector512<float> directPos = Vector512.GreaterThan(direct, Vector512<float>.Zero);
                Vector512<float> factor = Vector512.MultiplyAddEstimate(
                    Vector512.ConditionalSelect(directPos, direct, Vector512<float>.Zero),
                    Vector512.ConditionalSelect(directPos, intensity, Vector512<float>.Zero),
                    vKa);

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
            Vector256<float> vKa = Vector256.Create(ka);
            Vector256<float> vKd = Vector256.Create(kd);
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

                Vector256<float> dot = Vector256.MultiplyAddEstimate(nx, lx, Vector256.MultiplyAddEstimate(ny, ly, nz * lz));
                Vector256<float> lit = Vector256.GreaterThan(dot, Vector256<float>.Zero) & Vector256.GreaterThan(intensity, Vector256<float>.Zero);

                Vector256<float> hz = lz + vOne;
                Vector256<float> hLen = Vector256.Sqrt(Vector256.MultiplyAddEstimate(lx, lx, Vector256.MultiplyAddEstimate(ly, ly, hz * hz)));
                Vector256<float> validHalf = lit & Vector256.GreaterThan(hLen, Vector256<float>.Zero) & Vector256.LessThan(hLen, vInf);
                Vector256<float> specCos = Vector256.ConditionalSelect(validHalf, (dot + nz) / hLen, Vector256<float>.Zero);
                Vector256<float> posSpec = Vector256.GreaterThan(specCos, Vector256<float>.Zero);
                Vector256<float> safeCos = Vector256.ConditionalSelect(posSpec, Vector256.MinNative(specCos, vOne), Vector256<float>.Zero);
                Vector256<float> powered = TensorPrimitives_.PowOperator.Invoke(safeCos, in this.power);

                Vector256<float> direct = hasDiffuse
                    ? Vector256.MultiplyAddEstimate(vKd, Vector256.ConditionalSelect(lit, dot, Vector256<float>.Zero), vKs * powered)
                    : vKs * powered;

                Vector256<float> directPos = Vector256.GreaterThan(direct, Vector256<float>.Zero);
                Vector256<float> factor = Vector256.MultiplyAddEstimate(
                    Vector256.ConditionalSelect(directPos, direct, Vector256<float>.Zero),
                    Vector256.ConditionalSelect(directPos, intensity, Vector256<float>.Zero),
                    vKa);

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
            Vector128<float> vKa = Vector128.Create(ka);
            Vector128<float> vKd = Vector128.Create(kd);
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

                Vector128<float> dot = Vector128.MultiplyAddEstimate(nx, lx, Vector128.MultiplyAddEstimate(ny, ly, nz * lz));
                Vector128<float> lit = Vector128.GreaterThan(dot, Vector128<float>.Zero) & Vector128.GreaterThan(intensity, Vector128<float>.Zero);

                Vector128<float> hz = lz + vOne;
                Vector128<float> hLen = Vector128.Sqrt(Vector128.MultiplyAddEstimate(lx, lx, Vector128.MultiplyAddEstimate(ly, ly, hz * hz)));
                Vector128<float> validHalf = lit & Vector128.GreaterThan(hLen, Vector128<float>.Zero) & Vector128.LessThan(hLen, vInf);
                Vector128<float> specCos = Vector128.ConditionalSelect(validHalf, (dot + nz) / hLen, Vector128<float>.Zero);
                Vector128<float> posSpec = Vector128.GreaterThan(specCos, Vector128<float>.Zero);
                Vector128<float> safeCos = Vector128.ConditionalSelect(posSpec, Vector128.MinNative(specCos, vOne), Vector128<float>.Zero);
                Vector128<float> powered = TensorPrimitives_.PowOperator.Invoke(safeCos, in this.power);

                Vector128<float> direct = hasDiffuse
                    ? Vector128.MultiplyAddEstimate(vKd, Vector128.ConditionalSelect(lit, dot, Vector128<float>.Zero), vKs * powered)
                    : vKs * powered;

                Vector128<float> directPos = Vector128.GreaterThan(direct, Vector128<float>.Zero);
                Vector128<float> factor = Vector128.MultiplyAddEstimate(
                    Vector128.ConditionalSelect(directPos, direct, Vector128<float>.Zero),
                    Vector128.ConditionalSelect(directPos, intensity, Vector128<float>.Zero),
                    vKa);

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
}
