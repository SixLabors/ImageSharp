// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp.Processing.Processors.Effects;

/// <summary>
/// Represents an omnidirectional light source at a 3D position in pixel space, like a bare light bulb.
/// </summary>
/// <remarks>
/// <para>
/// Light rays radiate outward in every direction from <see cref="Position"/>.
/// The X and Y coordinates sit in pixel space, and Z is the height above the image plane in pixels.
/// </para>
/// <para>
/// By default, intensity stays constant at 1 everywhere to match <c>fePointLight</c> in W3C Filter Effects Module Level 1:
/// <see href="https://www.w3.org/TR/filter-effects/"/>.
/// Supply attenuation coefficients to fade brightness with distance <c>d</c> by
/// <c>1 / (constantAttenuation + linearAttenuation * d + quadraticAttenuation * d^2)</c>.
/// </para>
/// </remarks>
public sealed class PointLightSource : LightSource, IEquatable<PointLightSource>
{
    private readonly bool hasAttenuation;

    /// <summary>
    /// Initializes a new instance of the <see cref="PointLightSource"/> class with uniform intensity 1
    /// and no distance attenuation.
    /// </summary>
    /// <param name="position">The 3D light position in pixel space.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="position"/> contains a component that is not finite.</exception>
    public PointLightSource(Vector3 position)
        : this(position, 1F, 0F, 0F)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PointLightSource"/> class with inverse-polynomial distance attenuation.
    /// </summary>
    /// <param name="position">The 3D light position in pixel space.</param>
    /// <param name="constantAttenuation">The constant coefficient for attenuation. This value cannot be negative.</param>
    /// <param name="linearAttenuation">The linear coefficient for attenuation per pixel. This value cannot be negative.</param>
    /// <param name="quadraticAttenuation">The quadratic coefficient for attenuation per squared pixel. This value cannot be negative.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="position"/> contains a component that is not finite,
    /// or an attenuation coefficient is negative or not finite.
    /// </exception>
    /// <exception cref="ArgumentException">All three attenuation coefficients are zero.</exception>
    public PointLightSource(
        Vector3 position,
        float constantAttenuation,
        float linearAttenuation,
        float quadraticAttenuation)
    {
        Guard.MustBeBetweenOrEqualTo(position.X, float.MinValue, float.MaxValue, nameof(position));
        Guard.MustBeBetweenOrEqualTo(position.Y, float.MinValue, float.MaxValue, nameof(position));
        Guard.MustBeBetweenOrEqualTo(position.Z, float.MinValue, float.MaxValue, nameof(position));
        Guard.MustBeBetweenOrEqualTo(constantAttenuation, 0F, float.MaxValue, nameof(constantAttenuation));
        Guard.MustBeBetweenOrEqualTo(linearAttenuation, 0F, float.MaxValue, nameof(linearAttenuation));
        Guard.MustBeBetweenOrEqualTo(quadraticAttenuation, 0F, float.MaxValue, nameof(quadraticAttenuation));
        Guard.IsTrue(
            constantAttenuation > 0F || linearAttenuation > 0F || quadraticAttenuation > 0F,
            nameof(constantAttenuation),
            "At least one attenuation coefficient must be greater than zero.");

        this.Position = position + Vector3.Zero;
        this.ConstantAttenuation = constantAttenuation + 0F;
        this.LinearAttenuation = linearAttenuation + 0F;
        this.QuadraticAttenuation = quadraticAttenuation + 0F;
        this.hasAttenuation = this.ConstantAttenuation != 1F || this.LinearAttenuation != 0F || this.QuadraticAttenuation != 0F;
    }

    /// <summary>
    /// Gets the 3D position of this light source in pixel space.
    /// </summary>
    public Vector3 Position { get; }

    /// <summary>
    /// Gets the constant coefficient for attenuation.
    /// </summary>
    public float ConstantAttenuation { get; }

    /// <summary>
    /// Gets the linear coefficient for attenuation per pixel.
    /// </summary>
    public float LinearAttenuation { get; }

    /// <summary>
    /// Gets the quadratic coefficient for attenuation per squared pixel.
    /// </summary>
    public float QuadraticAttenuation { get; }

    /// <inheritdoc />
    public override Vector4 GetLight(Vector3 surfacePosition)
    {
        Vector3 diff = this.Position - surfacePosition;
        float length = diff.Length();
        if (length > 0F && float.IsFinite(length))
        {
            float intensity = this.hasAttenuation ? this.EvaluateAttenuation(length) : 1F;
            return new Vector4(diff / length, intensity);
        }

        return Vector4.Zero;
    }

    /// <inheritdoc />
    public override void GetLight(ReadOnlySpan<Vector3> surfacePositions, Span<Vector4> destination)
    {
        Guard.DestinationShouldNotBeTooShort(surfacePositions, destination, nameof(destination));

        if (this.hasAttenuation)
        {
            this.GetAttenuatedLights(surfacePositions, destination);
            return;
        }

        this.GetUniformLights(surfacePositions, destination);
    }

    /// <inheritdoc />
    public bool Equals(PointLightSource? other)
        => other is not null &&
           this.Position == other.Position &&
           this.ConstantAttenuation.Equals(other.ConstantAttenuation) &&
           this.LinearAttenuation.Equals(other.LinearAttenuation) &&
           this.QuadraticAttenuation.Equals(other.QuadraticAttenuation);

    /// <inheritdoc />
    public override bool Equals(object? obj)
        => obj is PointLightSource other && this.Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
        => HashCode.Combine(this.Position, this.ConstantAttenuation, this.LinearAttenuation, this.QuadraticAttenuation);

    /// <summary>
    /// Evaluates unit light directions with constant intensity 1 across a span of 3D surface positions.
    /// </summary>
    /// <param name="surfacePositions">The 3D surface positions in pixel space.</param>
    /// <param name="destination">The destination span of <c>(direction, intensity)</c> vectors.</param>
    private void GetUniformLights(ReadOnlySpan<Vector3> surfacePositions, Span<Vector4> destination)
    {
        int length = surfacePositions.Length;
        float px = this.Position.X;
        float py = this.Position.Y;
        float pz = this.Position.Z;
        ref float destFloats = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Vector4, float>(destination));
        int i = 0;

        // Each SIMD loop deinterleaves 16 (Vector512), 8 (Vector256), or 4 (Vector128) Vector3 positions into XYZ lanes.
        // The loop normalizes each (position - surface) vector and interleaves (lx, ly, lz, intensity) into the destination span.
        // A mask selects lanes where 0 < len < +Infinity. Coincident points and length overflow produce Vector3.Zero and an intensity of 0.
        if (Vector512.IsHardwareAccelerated && length >= Vector512<float>.Count)
        {
            Vector512<float> vPx = Vector512.Create(px);
            Vector512<float> vPy = Vector512.Create(py);
            Vector512<float> vPz = Vector512.Create(pz);
            Vector512<float> vOne = Vector512<float>.One;
            Vector512<float> vInf = Vector512.Create(float.PositiveInfinity);
            nuint count = length.Vector512Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector512<float>.Count)
            {
                SimdUtils.Deinterleave3(surfacePositions, i, out Vector512<float> sx, out Vector512<float> sy, out Vector512<float> sz);
                Vector512<float> dx = vPx - sx;
                Vector512<float> dy = vPy - sy;
                Vector512<float> dz = vPz - sz;
                Vector512<float> len = Vector512.Sqrt(Vector512.MultiplyAddEstimate(dx, dx, Vector512.MultiplyAddEstimate(dy, dy, dz * dz)));
                Vector512<float> valid = Vector512.GreaterThan(len, Vector512<float>.Zero) & Vector512.LessThan(len, vInf);
                Vector512<float> invLen = vOne / len;

                SimdUtils.Interleave4(
                    Vector512.ConditionalSelect(valid, dx * invLen, Vector512<float>.Zero),
                    Vector512.ConditionalSelect(valid, dy * invLen, Vector512<float>.Zero),
                    Vector512.ConditionalSelect(valid, dz * invLen, Vector512<float>.Zero),
                    Vector512.ConditionalSelect(valid, vOne, Vector512<float>.Zero),
                    ref Unsafe.Add(ref destFloats, (nuint)(uint)i * 4));
            }
        }

        if (Vector256.IsHardwareAccelerated && length - i >= Vector256<float>.Count)
        {
            Vector256<float> vPx = Vector256.Create(px);
            Vector256<float> vPy = Vector256.Create(py);
            Vector256<float> vPz = Vector256.Create(pz);
            Vector256<float> vOne = Vector256<float>.One;
            Vector256<float> vInf = Vector256.Create(float.PositiveInfinity);
            nuint count = (length - i).Vector256Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector256<float>.Count)
            {
                SimdUtils.Deinterleave3(surfacePositions, i, out Vector256<float> sx, out Vector256<float> sy, out Vector256<float> sz);
                Vector256<float> dx = vPx - sx;
                Vector256<float> dy = vPy - sy;
                Vector256<float> dz = vPz - sz;
                Vector256<float> len = Vector256.Sqrt(Vector256.MultiplyAddEstimate(dx, dx, Vector256.MultiplyAddEstimate(dy, dy, dz * dz)));
                Vector256<float> valid = Vector256.GreaterThan(len, Vector256<float>.Zero) & Vector256.LessThan(len, vInf);
                Vector256<float> invLen = vOne / len;

                SimdUtils.Interleave4(
                    Vector256.ConditionalSelect(valid, dx * invLen, Vector256<float>.Zero),
                    Vector256.ConditionalSelect(valid, dy * invLen, Vector256<float>.Zero),
                    Vector256.ConditionalSelect(valid, dz * invLen, Vector256<float>.Zero),
                    Vector256.ConditionalSelect(valid, vOne, Vector256<float>.Zero),
                    ref Unsafe.Add(ref destFloats, (nuint)(uint)i * 4));
            }
        }

        if (Vector128.IsHardwareAccelerated && length - i >= Vector128<float>.Count)
        {
            Vector128<float> vPx = Vector128.Create(px);
            Vector128<float> vPy = Vector128.Create(py);
            Vector128<float> vPz = Vector128.Create(pz);
            Vector128<float> vOne = Vector128<float>.One;
            Vector128<float> vInf = Vector128.Create(float.PositiveInfinity);
            nuint count = (length - i).Vector128Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector128<float>.Count)
            {
                SimdUtils.Deinterleave3(surfacePositions, i, out Vector128<float> sx, out Vector128<float> sy, out Vector128<float> sz);
                Vector128<float> dx = vPx - sx;
                Vector128<float> dy = vPy - sy;
                Vector128<float> dz = vPz - sz;
                Vector128<float> len = Vector128.Sqrt(Vector128.MultiplyAddEstimate(dx, dx, Vector128.MultiplyAddEstimate(dy, dy, dz * dz)));
                Vector128<float> valid = Vector128.GreaterThan(len, Vector128<float>.Zero) & Vector128.LessThan(len, vInf);
                Vector128<float> invLen = vOne / len;

                SimdUtils.Interleave4(
                    Vector128.ConditionalSelect(valid, dx * invLen, Vector128<float>.Zero),
                    Vector128.ConditionalSelect(valid, dy * invLen, Vector128<float>.Zero),
                    Vector128.ConditionalSelect(valid, dz * invLen, Vector128<float>.Zero),
                    Vector128.ConditionalSelect(valid, vOne, Vector128<float>.Zero),
                    ref Unsafe.Add(ref destFloats, (nuint)(uint)i * 4));
            }
        }

        for (; i < length; i++)
        {
            destination[i] = this.GetLight(surfacePositions[i]);
        }
    }

    /// <summary>
    /// Evaluates unit light directions and inverse-polynomial attenuated intensities across a span of 3D surface positions.
    /// </summary>
    /// <param name="surfacePositions">The 3D surface positions in pixel space.</param>
    /// <param name="destination">The destination span of <c>(direction, intensity)</c> vectors.</param>
    private void GetAttenuatedLights(ReadOnlySpan<Vector3> surfacePositions, Span<Vector4> destination)
    {
        int length = surfacePositions.Length;
        float px = this.Position.X;
        float py = this.Position.Y;
        float pz = this.Position.Z;
        float c0 = this.ConstantAttenuation;
        float c1 = this.LinearAttenuation;
        float c2 = this.QuadraticAttenuation;
        ref float destFloats = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Vector4, float>(destination));
        int i = 0;

        // Each SIMD loop deinterleaves 16 (Vector512), 8 (Vector256), or 4 (Vector128) Vector3 positions into XYZ lanes.
        // The loop computes 1 / (c0 + c1 * len + c2 * len^2) and clamps reciprocal overflow to float.MaxValue so intensity stays monotonic.
        if (Vector512.IsHardwareAccelerated && length >= Vector512<float>.Count)
        {
            Vector512<float> vPx = Vector512.Create(px);
            Vector512<float> vPy = Vector512.Create(py);
            Vector512<float> vPz = Vector512.Create(pz);
            Vector512<float> vOne = Vector512<float>.One;
            Vector512<float> vInf = Vector512.Create(float.PositiveInfinity);
            Vector512<float> vMax = Vector512.Create(float.MaxValue);
            Vector512<float> vC0 = Vector512.Create(c0);
            Vector512<float> vC1 = Vector512.Create(c1);
            Vector512<float> vC2 = Vector512.Create(c2);
            nuint count = length.Vector512Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector512<float>.Count)
            {
                SimdUtils.Deinterleave3(surfacePositions, i, out Vector512<float> sx, out Vector512<float> sy, out Vector512<float> sz);
                Vector512<float> dx = vPx - sx;
                Vector512<float> dy = vPy - sy;
                Vector512<float> dz = vPz - sz;
                Vector512<float> len = Vector512.Sqrt(Vector512.MultiplyAddEstimate(dx, dx, Vector512.MultiplyAddEstimate(dy, dy, dz * dz)));
                Vector512<float> valid = Vector512.GreaterThan(len, Vector512<float>.Zero) & Vector512.LessThan(len, vInf);
                Vector512<float> invLen = vOne / len;
                Vector512<float> denom = Vector512.MultiplyAddEstimate(len, Vector512.MultiplyAddEstimate(len, vC2, vC1), vC0);
                Vector512<float> intensity = Vector512.ConditionalSelect(valid, Vector512.MinNative(vOne / denom, vMax), Vector512<float>.Zero);

                SimdUtils.Interleave4(
                    Vector512.ConditionalSelect(valid, dx * invLen, Vector512<float>.Zero),
                    Vector512.ConditionalSelect(valid, dy * invLen, Vector512<float>.Zero),
                    Vector512.ConditionalSelect(valid, dz * invLen, Vector512<float>.Zero),
                    intensity,
                    ref Unsafe.Add(ref destFloats, (nuint)(uint)i * 4));
            }
        }

        if (Vector256.IsHardwareAccelerated && length - i >= Vector256<float>.Count)
        {
            Vector256<float> vPx = Vector256.Create(px);
            Vector256<float> vPy = Vector256.Create(py);
            Vector256<float> vPz = Vector256.Create(pz);
            Vector256<float> vOne = Vector256<float>.One;
            Vector256<float> vInf = Vector256.Create(float.PositiveInfinity);
            Vector256<float> vMax = Vector256.Create(float.MaxValue);
            Vector256<float> vC0 = Vector256.Create(c0);
            Vector256<float> vC1 = Vector256.Create(c1);
            Vector256<float> vC2 = Vector256.Create(c2);
            nuint count = (length - i).Vector256Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector256<float>.Count)
            {
                SimdUtils.Deinterleave3(surfacePositions, i, out Vector256<float> sx, out Vector256<float> sy, out Vector256<float> sz);
                Vector256<float> dx = vPx - sx;
                Vector256<float> dy = vPy - sy;
                Vector256<float> dz = vPz - sz;
                Vector256<float> len = Vector256.Sqrt(Vector256.MultiplyAddEstimate(dx, dx, Vector256.MultiplyAddEstimate(dy, dy, dz * dz)));
                Vector256<float> valid = Vector256.GreaterThan(len, Vector256<float>.Zero) & Vector256.LessThan(len, vInf);
                Vector256<float> invLen = vOne / len;
                Vector256<float> denom = Vector256.MultiplyAddEstimate(len, Vector256.MultiplyAddEstimate(len, vC2, vC1), vC0);
                Vector256<float> intensity = Vector256.ConditionalSelect(valid, Vector256.MinNative(vOne / denom, vMax), Vector256<float>.Zero);

                SimdUtils.Interleave4(
                    Vector256.ConditionalSelect(valid, dx * invLen, Vector256<float>.Zero),
                    Vector256.ConditionalSelect(valid, dy * invLen, Vector256<float>.Zero),
                    Vector256.ConditionalSelect(valid, dz * invLen, Vector256<float>.Zero),
                    intensity,
                    ref Unsafe.Add(ref destFloats, (nuint)(uint)i * 4));
            }
        }

        if (Vector128.IsHardwareAccelerated && length - i >= Vector128<float>.Count)
        {
            Vector128<float> vPx = Vector128.Create(px);
            Vector128<float> vPy = Vector128.Create(py);
            Vector128<float> vPz = Vector128.Create(pz);
            Vector128<float> vOne = Vector128<float>.One;
            Vector128<float> vInf = Vector128.Create(float.PositiveInfinity);
            Vector128<float> vMax = Vector128.Create(float.MaxValue);
            Vector128<float> vC0 = Vector128.Create(c0);
            Vector128<float> vC1 = Vector128.Create(c1);
            Vector128<float> vC2 = Vector128.Create(c2);
            nuint count = (length - i).Vector128Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector128<float>.Count)
            {
                SimdUtils.Deinterleave3(surfacePositions, i, out Vector128<float> sx, out Vector128<float> sy, out Vector128<float> sz);
                Vector128<float> dx = vPx - sx;
                Vector128<float> dy = vPy - sy;
                Vector128<float> dz = vPz - sz;
                Vector128<float> len = Vector128.Sqrt(Vector128.MultiplyAddEstimate(dx, dx, Vector128.MultiplyAddEstimate(dy, dy, dz * dz)));
                Vector128<float> valid = Vector128.GreaterThan(len, Vector128<float>.Zero) & Vector128.LessThan(len, vInf);
                Vector128<float> invLen = vOne / len;
                Vector128<float> denom = Vector128.MultiplyAddEstimate(len, Vector128.MultiplyAddEstimate(len, vC2, vC1), vC0);
                Vector128<float> intensity = Vector128.ConditionalSelect(valid, Vector128.MinNative(vOne / denom, vMax), Vector128<float>.Zero);

                SimdUtils.Interleave4(
                    Vector128.ConditionalSelect(valid, dx * invLen, Vector128<float>.Zero),
                    Vector128.ConditionalSelect(valid, dy * invLen, Vector128<float>.Zero),
                    Vector128.ConditionalSelect(valid, dz * invLen, Vector128<float>.Zero),
                    intensity,
                    ref Unsafe.Add(ref destFloats, (nuint)(uint)i * 4));
            }
        }

        for (; i < length; i++)
        {
            destination[i] = this.GetLight(surfacePositions[i]);
        }
    }

    /// <summary>
    /// Evaluates the scalar attenuation factor for a finite positive distance.
    /// </summary>
    /// <param name="distance">The finite positive distance in pixels.</param>
    /// <returns>The finite attenuation factor (zero or more), clamped to <see cref="float.MaxValue"/> on overflow.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private float EvaluateAttenuation(float distance)
    {
        float denom = float.MultiplyAddEstimate(
            distance,
            float.MultiplyAddEstimate(distance, this.QuadraticAttenuation, this.LinearAttenuation),
            this.ConstantAttenuation);

        return denom > 0F ? MathF.Min(1F / denom, float.MaxValue) : float.MaxValue;
    }
}
