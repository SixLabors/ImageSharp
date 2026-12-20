// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Effects;

/// <summary>
/// Represents a rough matte shading model based on the Oren-Nayar reflectance model.
/// </summary>
/// <remarks>
/// <para>
/// Standard Lambertian diffuse shading assumes a perfectly smooth matte surface, which can look too dark near edges on rough materials.
/// The Oren-Nayar model treats a rough surface as many tiny V-shaped microscopic cavities that shadow, mask, and bounce light.
/// Choose this model for realistic matte textures such as clay, plaster, stone, concrete, sand, chalk, or fabric.
/// </para>
/// <para>
/// <see cref="Roughness"/> is the standard deviation of the microscopic surface slopes in radians.
/// A value of 0 matches smooth Lambertian <see cref="DiffuseLightingModel"/> shading.
/// Larger values (typically 0.4 to 1.0) flatten contrast and keep rough slopes brighter near grazing angles.
/// The alpha channel is always 1.
/// </para>
/// <para>
/// Based on Michael Oren and Shree K. Nayar (1994), "Generalization of Lambert's Reflectance Model", SIGGRAPH '94:
/// <see href="https://doi.org/10.1145/192161.192213"/>.
/// </para>
/// </remarks>
public sealed class OrenNayarLightingModel : LightingModel, IEquatable<OrenNayarLightingModel>
{
    private readonly float scaledA;
    private readonly float scaledB;
    private readonly float colorR;
    private readonly float colorG;
    private readonly float colorB;

    /// <summary>
    /// Initializes a new instance of the <see cref="OrenNayarLightingModel"/> class.
    /// </summary>
    /// <param name="lightColor">The RGB color of the light. This model ignores alpha.</param>
    /// <param name="diffuseConstant">The diffuse multiplier for reflection. This value cannot be negative.</param>
    /// <param name="roughness">
    /// The roughness of the microfacet slopes in radians. This value cannot be negative.
    /// Zero produces smooth Lambertian shading. Larger values represent rougher matte materials.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="diffuseConstant"/> or <paramref name="roughness"/> is negative or not finite.
    /// </exception>
    public OrenNayarLightingModel(Color lightColor, float diffuseConstant, float roughness)
    {
        Guard.MustBeBetweenOrEqualTo(diffuseConstant, 0F, float.MaxValue, nameof(diffuseConstant));
        Guard.MustBeBetweenOrEqualTo(roughness, 0F, float.MaxValue, nameof(roughness));

        this.LightColor = lightColor;
        this.DiffuseConstant = diffuseConstant + 0F;
        this.Roughness = roughness + 0F;

        // The constructor calculates sigma^2 in double precision so that any finite roughness produces bounded A and B coefficients.
        double sigma2 = (double)this.Roughness * this.Roughness;
        this.scaledA = (float)(this.DiffuseConstant * (1D - (0.5D * sigma2 / (sigma2 + 0.33D))));
        this.scaledB = (float)(this.DiffuseConstant * (0.45D * sigma2 / (sigma2 + 0.09D)));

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
    /// Gets the diffuse multiplier for reflection.
    /// </summary>
    public float DiffuseConstant { get; }

    /// <summary>
    /// Gets the roughness of the microfacet slopes in radians.
    /// </summary>
    public float Roughness { get; }

    /// <inheritdoc />
    public override Vector4 Shade(Vector3 normal, Vector4 light)
    {
        if (this.DiffuseConstant == 0F)
        {
            return Vector4.UnitW;
        }

        Vector3 lightDirection = light.AsVector3();
        float lightIntensity = light.W;
        float nl = Vector3.Dot(normal, lightDirection);
        if (!(nl > 0F) || !(lightIntensity > 0F))
        {
            return Vector4.UnitW;
        }

        float response = nl * this.scaledA;
        if (this.scaledB > 0F)
        {
            // For an orthographic viewer V = (0, 0, 1), cos(theta_r) equals max(0, N.z).
            // Then sin(alpha) * tan(beta) * max(0, cos(phi_i - phi_r)) simplifies to max(0, L.z - (N.L) * cos(theta_r)) / max(N.L, cos(theta_r)).
            // Distributing N.L into (N.L / max(N.L, cos(theta_r))) * s avoids overflow when both cosines are small.
            float nv = normal.Z > 0F ? normal.Z : 0F;
            float s = lightDirection.Z - (nl * nv);
            if (s > 0F)
            {
                response += this.scaledB * ((nl / MathF.Max(nl, nv)) * s);
            }
        }

        float factor = response * lightIntensity;
        if (!(factor > 0F))
        {
            return Vector4.UnitW;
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
        if (this.DiffuseConstant == 0F)
        {
            destination[..length].Fill(Vector4.UnitW);
            return;
        }

        if (this.scaledB == 0F)
        {
            this.ShadeSmooth(normals, lights, destination);
            return;
        }

        this.ShadeRough(normals, lights, destination);
    }

    /// <inheritdoc />
    protected internal override LightingModel ToLinearRgb()
        => new OrenNayarLightingModel(ExpandLightColor(this.LightColor), this.DiffuseConstant, this.Roughness);

    /// <inheritdoc />
    public bool Equals(OrenNayarLightingModel? other)
        => other is not null &&
           this.LightColor.Equals(other.LightColor) &&
           this.DiffuseConstant.Equals(other.DiffuseConstant) &&
           this.Roughness.Equals(other.Roughness);

    /// <inheritdoc />
    public override bool Equals(object? obj)
        => obj is OrenNayarLightingModel other && this.Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
        => HashCode.Combine(this.LightColor, this.DiffuseConstant, this.Roughness);

    /// <summary>
    /// Evaluates smooth Lambertian shading when <see cref="Roughness"/> produces a zero B coefficient.
    /// </summary>
    /// <param name="normals">The unit surface normal vectors.</param>
    /// <param name="lights">The light direction and intensity vectors.</param>
    /// <param name="destination">The destination span of associated RGBA pixels.</param>
    private void ShadeSmooth(ReadOnlySpan<Vector3> normals, ReadOnlySpan<Vector4> lights, Span<Vector4> destination)
    {
        int length = normals.Length;
        float a = this.scaledA;
        float cr = this.colorR;
        float cg = this.colorG;
        float cb = this.colorB;
        ref float destFloats = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Vector4, float>(destination));
        int i = 0;

        if (Vector512.IsHardwareAccelerated && length >= Vector512<float>.Count)
        {
            Vector512<float> vA = Vector512.Create(a);
            Vector512<float> vCr = Vector512.Create(cr);
            Vector512<float> vCg = Vector512.Create(cg);
            Vector512<float> vCb = Vector512.Create(cb);
            Vector512<float> vOne = Vector512<float>.One;
            nuint count = length.Vector512Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector512<float>.Count)
            {
                SimdUtils.Deinterleave3(normals, i, out Vector512<float> nx, out Vector512<float> ny, out Vector512<float> nz);
                SimdUtils.Deinterleave4(lights, i, out Vector512<float> lx, out Vector512<float> ly, out Vector512<float> lz, out Vector512<float> intensity);

                Vector512<float> nl = Vector512.MultiplyAddEstimate(nx, lx, Vector512.MultiplyAddEstimate(ny, ly, nz * lz));
                Vector512<float> lit = Vector512.GreaterThan(nl, Vector512<float>.Zero) & Vector512.GreaterThan(intensity, Vector512<float>.Zero);
                Vector512<float> factor = Vector512.ConditionalSelect(lit, nl * vA, Vector512<float>.Zero) *
                    Vector512.ConditionalSelect(lit, intensity, Vector512<float>.Zero);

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
            Vector256<float> vA = Vector256.Create(a);
            Vector256<float> vCr = Vector256.Create(cr);
            Vector256<float> vCg = Vector256.Create(cg);
            Vector256<float> vCb = Vector256.Create(cb);
            Vector256<float> vOne = Vector256<float>.One;
            nuint count = (length - i).Vector256Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector256<float>.Count)
            {
                SimdUtils.Deinterleave3(normals, i, out Vector256<float> nx, out Vector256<float> ny, out Vector256<float> nz);
                SimdUtils.Deinterleave4(lights, i, out Vector256<float> lx, out Vector256<float> ly, out Vector256<float> lz, out Vector256<float> intensity);

                Vector256<float> nl = Vector256.MultiplyAddEstimate(nx, lx, Vector256.MultiplyAddEstimate(ny, ly, nz * lz));
                Vector256<float> lit = Vector256.GreaterThan(nl, Vector256<float>.Zero) & Vector256.GreaterThan(intensity, Vector256<float>.Zero);
                Vector256<float> factor = Vector256.ConditionalSelect(lit, nl * vA, Vector256<float>.Zero) *
                    Vector256.ConditionalSelect(lit, intensity, Vector256<float>.Zero);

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
            Vector128<float> vA = Vector128.Create(a);
            Vector128<float> vCr = Vector128.Create(cr);
            Vector128<float> vCg = Vector128.Create(cg);
            Vector128<float> vCb = Vector128.Create(cb);
            Vector128<float> vOne = Vector128<float>.One;
            nuint count = (length - i).Vector128Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector128<float>.Count)
            {
                SimdUtils.Deinterleave3(normals, i, out Vector128<float> nx, out Vector128<float> ny, out Vector128<float> nz);
                SimdUtils.Deinterleave4(lights, i, out Vector128<float> lx, out Vector128<float> ly, out Vector128<float> lz, out Vector128<float> intensity);

                Vector128<float> nl = Vector128.MultiplyAddEstimate(nx, lx, Vector128.MultiplyAddEstimate(ny, ly, nz * lz));
                Vector128<float> lit = Vector128.GreaterThan(nl, Vector128<float>.Zero) & Vector128.GreaterThan(intensity, Vector128<float>.Zero);
                Vector128<float> factor = Vector128.ConditionalSelect(lit, nl * vA, Vector128<float>.Zero) *
                    Vector128.ConditionalSelect(lit, intensity, Vector128<float>.Zero);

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
    /// Evaluates full Oren-Nayar rough diffuse shading across SIMD lanes.
    /// </summary>
    /// <param name="normals">The unit surface normal vectors.</param>
    /// <param name="lights">The light direction and intensity vectors.</param>
    /// <param name="destination">The destination span of associated RGBA pixels.</param>
    private void ShadeRough(ReadOnlySpan<Vector3> normals, ReadOnlySpan<Vector4> lights, Span<Vector4> destination)
    {
        int length = normals.Length;
        float a = this.scaledA;
        float b = this.scaledB;
        float cr = this.colorR;
        float cg = this.colorG;
        float cb = this.colorB;
        ref float destFloats = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Vector4, float>(destination));
        int i = 0;

        // Each SIMD loop deinterleaves 16 (Vector512), 8 (Vector256), or 4 (Vector128) normals and lights.
        // The loop computes Oren-Nayar diffuse RGB with an alpha of 1 and interleaves the results into the destination span.
        if (Vector512.IsHardwareAccelerated && length >= Vector512<float>.Count)
        {
            Vector512<float> vA = Vector512.Create(a);
            Vector512<float> vB = Vector512.Create(b);
            Vector512<float> vCr = Vector512.Create(cr);
            Vector512<float> vCg = Vector512.Create(cg);
            Vector512<float> vCb = Vector512.Create(cb);
            Vector512<float> vOne = Vector512<float>.One;
            nuint count = length.Vector512Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector512<float>.Count)
            {
                SimdUtils.Deinterleave3(normals, i, out Vector512<float> nx, out Vector512<float> ny, out Vector512<float> nz);
                SimdUtils.Deinterleave4(lights, i, out Vector512<float> lx, out Vector512<float> ly, out Vector512<float> lz, out Vector512<float> intensity);

                Vector512<float> nl = Vector512.MultiplyAddEstimate(nx, lx, Vector512.MultiplyAddEstimate(ny, ly, nz * lz));
                Vector512<float> lit = Vector512.GreaterThan(nl, Vector512<float>.Zero) & Vector512.GreaterThan(intensity, Vector512<float>.Zero);
                Vector512<float> safeNl = Vector512.ConditionalSelect(lit, nl, Vector512<float>.Zero);
                Vector512<float> safeInt = Vector512.ConditionalSelect(lit, intensity, Vector512<float>.Zero);
                Vector512<float> nv = Vector512.ConditionalSelect(Vector512.GreaterThan(nz, Vector512<float>.Zero), nz, Vector512<float>.Zero);
                Vector512<float> s = lz - (safeNl * nv);
                Vector512<float> denom = Vector512.MaxNative(safeNl, nv);
                Vector512<float> t = Vector512.ConditionalSelect(
                    lit & Vector512.GreaterThan(s, Vector512<float>.Zero),
                    (safeNl / denom) * s,
                    Vector512<float>.Zero);

                Vector512<float> factor = Vector512.MultiplyAddEstimate(vB, t, safeNl * vA) * safeInt;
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
            Vector256<float> vA = Vector256.Create(a);
            Vector256<float> vB = Vector256.Create(b);
            Vector256<float> vCr = Vector256.Create(cr);
            Vector256<float> vCg = Vector256.Create(cg);
            Vector256<float> vCb = Vector256.Create(cb);
            Vector256<float> vOne = Vector256<float>.One;
            nuint count = (length - i).Vector256Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector256<float>.Count)
            {
                SimdUtils.Deinterleave3(normals, i, out Vector256<float> nx, out Vector256<float> ny, out Vector256<float> nz);
                SimdUtils.Deinterleave4(lights, i, out Vector256<float> lx, out Vector256<float> ly, out Vector256<float> lz, out Vector256<float> intensity);

                Vector256<float> nl = Vector256.MultiplyAddEstimate(nx, lx, Vector256.MultiplyAddEstimate(ny, ly, nz * lz));
                Vector256<float> lit = Vector256.GreaterThan(nl, Vector256<float>.Zero) & Vector256.GreaterThan(intensity, Vector256<float>.Zero);
                Vector256<float> safeNl = Vector256.ConditionalSelect(lit, nl, Vector256<float>.Zero);
                Vector256<float> safeInt = Vector256.ConditionalSelect(lit, intensity, Vector256<float>.Zero);
                Vector256<float> nv = Vector256.ConditionalSelect(Vector256.GreaterThan(nz, Vector256<float>.Zero), nz, Vector256<float>.Zero);
                Vector256<float> s = lz - (safeNl * nv);
                Vector256<float> denom = Vector256.MaxNative(safeNl, nv);
                Vector256<float> t = Vector256.ConditionalSelect(
                    lit & Vector256.GreaterThan(s, Vector256<float>.Zero),
                    (safeNl / denom) * s,
                    Vector256<float>.Zero);

                Vector256<float> factor = Vector256.MultiplyAddEstimate(vB, t, safeNl * vA) * safeInt;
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
            Vector128<float> vA = Vector128.Create(a);
            Vector128<float> vB = Vector128.Create(b);
            Vector128<float> vCr = Vector128.Create(cr);
            Vector128<float> vCg = Vector128.Create(cg);
            Vector128<float> vCb = Vector128.Create(cb);
            Vector128<float> vOne = Vector128<float>.One;
            nuint count = (length - i).Vector128Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector128<float>.Count)
            {
                SimdUtils.Deinterleave3(normals, i, out Vector128<float> nx, out Vector128<float> ny, out Vector128<float> nz);
                SimdUtils.Deinterleave4(lights, i, out Vector128<float> lx, out Vector128<float> ly, out Vector128<float> lz, out Vector128<float> intensity);

                Vector128<float> nl = Vector128.MultiplyAddEstimate(nx, lx, Vector128.MultiplyAddEstimate(ny, ly, nz * lz));
                Vector128<float> lit = Vector128.GreaterThan(nl, Vector128<float>.Zero) & Vector128.GreaterThan(intensity, Vector128<float>.Zero);
                Vector128<float> safeNl = Vector128.ConditionalSelect(lit, nl, Vector128<float>.Zero);
                Vector128<float> safeInt = Vector128.ConditionalSelect(lit, intensity, Vector128<float>.Zero);
                Vector128<float> nv = Vector128.ConditionalSelect(Vector128.GreaterThan(nz, Vector128<float>.Zero), nz, Vector128<float>.Zero);
                Vector128<float> s = lz - (safeNl * nv);
                Vector128<float> denom = Vector128.MaxNative(safeNl, nv);
                Vector128<float> t = Vector128.ConditionalSelect(
                    lit & Vector128.GreaterThan(s, Vector128<float>.Zero),
                    (safeNl / denom) * s,
                    Vector128<float>.Zero);

                Vector128<float> factor = Vector128.MultiplyAddEstimate(vB, t, safeNl * vA) * safeInt;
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
