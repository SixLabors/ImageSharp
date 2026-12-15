// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp.Processing.Processors.Effects;

/// <summary>
/// Represents a focused cone of light aimed from a 3D position toward a target point, like a flashlight or stage lamp.
/// </summary>
/// <remarks>
/// <para>
/// Brightness peaks along the beam axis from <see cref="Position"/> to <see cref="PointsAt"/> and falls off with angle.
/// Higher <see cref="FocusExponent"/> values create a tighter, narrower beam.
/// Set <see cref="LimitingConeAngle"/> to cut off the beam outside an outer cone angle in degrees with a smooth anti-aliased edge.
/// </para>
/// <para>
/// Matches the <c>feSpotLight</c> light source in W3C Filter Effects Module Level 1:
/// <see href="https://www.w3.org/TR/filter-effects/"/>.
/// </para>
/// </remarks>
public sealed class SpotLightSource : LightSource, IEquatable<SpotLightSource>
{
    // Linear anti-aliasing width in cosine units inside the limiting cone boundary.
    private const float ConeSmoothing = 0.016F;
    private const float InvConeSmoothing = 1F / ConeSmoothing;

    private readonly TensorPrimitives_.PowOperator power;
    private readonly float? coneCosine;

    /// <summary>
    /// Initializes a new instance of the <see cref="SpotLightSource"/> class without a limiting cone angle.
    /// </summary>
    /// <param name="position">The 3D light position in pixel space.</param>
    /// <param name="pointsAt">The 3D target point in pixel space that the spot light aims toward.</param>
    /// <param name="focusExponent">The positive exponent that controls the focus of the light beam.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="position"/> or <paramref name="pointsAt"/> contains a non-finite component,
    /// or <paramref name="focusExponent"/> is not finite or not positive.
    /// </exception>
    public SpotLightSource(Vector3 position, Vector3 pointsAt, float focusExponent)
        : this(position, pointsAt, focusExponent, null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SpotLightSource"/> class with a limiting cone angle.
    /// </summary>
    /// <param name="position">The 3D light position in pixel space.</param>
    /// <param name="pointsAt">The 3D target point in pixel space that the spot light aims toward.</param>
    /// <param name="focusExponent">The positive exponent that controls the focus of the light beam.</param>
    /// <param name="limitingConeAngle">The angle in degrees between the spot axis and the outer cone boundary.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="position"/> or <paramref name="pointsAt"/> contains a non-finite component,
    /// <paramref name="focusExponent"/> is not finite or not positive,
    /// or <paramref name="limitingConeAngle"/> is not finite.
    /// </exception>
    public SpotLightSource(Vector3 position, Vector3 pointsAt, float focusExponent, float limitingConeAngle)
        : this(position, pointsAt, focusExponent, (float?)limitingConeAngle)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SpotLightSource"/> class.
    /// </summary>
    /// <param name="position">The 3D light position in pixel space.</param>
    /// <param name="pointsAt">The 3D target point in pixel space that the spot light aims toward.</param>
    /// <param name="focusExponent">The positive focus exponent.</param>
    /// <param name="limitingConeAngle">The optional limiting cone angle in degrees.</param>
    private SpotLightSource(Vector3 position, Vector3 pointsAt, float focusExponent, float? limitingConeAngle)
    {
        Guard.MustBeBetweenOrEqualTo(position.X, float.MinValue, float.MaxValue, nameof(position));
        Guard.MustBeBetweenOrEqualTo(position.Y, float.MinValue, float.MaxValue, nameof(position));
        Guard.MustBeBetweenOrEqualTo(position.Z, float.MinValue, float.MaxValue, nameof(position));
        Guard.MustBeBetweenOrEqualTo(pointsAt.X, float.MinValue, float.MaxValue, nameof(pointsAt));
        Guard.MustBeBetweenOrEqualTo(pointsAt.Y, float.MinValue, float.MaxValue, nameof(pointsAt));
        Guard.MustBeBetweenOrEqualTo(pointsAt.Z, float.MinValue, float.MaxValue, nameof(pointsAt));
        Guard.MustBeBetweenOrEqualTo(focusExponent, float.MinValue, float.MaxValue, nameof(focusExponent));
        Guard.MustBeGreaterThan(focusExponent, 0F, nameof(focusExponent));

        float? normalizedConeAngle = null;
        if (limitingConeAngle is float angle)
        {
            Guard.MustBeBetweenOrEqualTo(angle, float.MinValue, float.MaxValue, nameof(limitingConeAngle));
            normalizedConeAngle = angle + 0F;
            this.coneCosine = (float)double.CosPi(angle / 180D) + 0F;
        }

        // Normalize in double precision so extreme finite coordinates do not overflow or underflow float norm math.
        double dx = (double)pointsAt.X - position.X;
        double dy = (double)pointsAt.Y - position.Y;
        double dz = (double)pointsAt.Z - position.Z;
        double length = Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));

        this.Position = position + Vector3.Zero;
        this.PointsAt = pointsAt + Vector3.Zero;
        this.Axis = length > 0D
            ? new Vector3((float)(dx / length), (float)(dy / length), (float)(dz / length)) + Vector3.Zero
            : Vector3.Zero;

        this.FocusExponent = focusExponent;
        this.LimitingConeAngle = normalizedConeAngle;
        this.power = new TensorPrimitives_.PowOperator(focusExponent);
    }

    /// <summary>
    /// Gets the 3D position of this light source in pixel space.
    /// </summary>
    public Vector3 Position { get; }

    /// <summary>
    /// Gets the 3D target point in pixel space that this spot light aims toward.
    /// </summary>
    public Vector3 PointsAt { get; }

    /// <summary>
    /// Gets the unit direction vector from <see cref="Position"/> to <see cref="PointsAt"/>,
    /// or <see cref="Vector3.Zero"/> when both points coincide.
    /// </summary>
    public Vector3 Axis { get; }

    /// <summary>
    /// Gets the positive exponent that controls the focus of the light beam.
    /// </summary>
    public float FocusExponent { get; }

    /// <summary>
    /// Gets the angle in degrees between <see cref="Axis"/> and the outer cone boundary,
    /// or <see langword="null"/> when no cone limits the beam.
    /// </summary>
    public float? LimitingConeAngle { get; }

    /// <inheritdoc />
    public override Vector4 GetLight(Vector3 surfacePosition)
    {
        if (this.Axis == Vector3.Zero)
        {
            return Vector4.Zero;
        }

        Vector3 diff = this.Position - surfacePosition;
        float length = diff.Length();
        if (!(length > 0F) || !float.IsFinite(length))
        {
            return Vector4.Zero;
        }

        Vector3 light = diff / length;
        float cosine = -Vector3.Dot(light, this.Axis);
        float intensity = this.EvaluateSpotFactor(cosine);
        return new Vector4(light, intensity);
    }

    /// <inheritdoc />
    public override void GetLight(ReadOnlySpan<Vector3> surfacePositions, Span<Vector4> destination)
    {
        Guard.DestinationShouldNotBeTooShort(surfacePositions, destination, nameof(destination));

        int length = surfacePositions.Length;
        if (this.Axis == Vector3.Zero)
        {
            destination[..length].Clear();
            return;
        }

        float px = this.Position.X;
        float py = this.Position.Y;
        float pz = this.Position.Z;
        float ax = this.Axis.X;
        float ay = this.Axis.Y;
        float az = this.Axis.Z;
        bool hasCone = this.coneCosine.HasValue;
        float cone = this.coneCosine.GetValueOrDefault();
        ref float destFloats = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Vector4, float>(destination));
        int i = 0;

        // Deinterleaves 16 (Vector512), 8 (Vector256), or 4 (Vector128) Vector3 positions into XYZ lanes,
        // computes the unit light direction and spot light falloff, and interleaves (lx, ly, lz, factor).
        // Negative cosines and NaN lanes fail GreaterThan(cosine, 0) and receive zero intensity.
        if (Vector512.IsHardwareAccelerated && length >= Vector512<float>.Count)
        {
            Vector512<float> vPx = Vector512.Create(px);
            Vector512<float> vPy = Vector512.Create(py);
            Vector512<float> vPz = Vector512.Create(pz);
            Vector512<float> vAx = Vector512.Create(ax);
            Vector512<float> vAy = Vector512.Create(ay);
            Vector512<float> vAz = Vector512.Create(az);
            Vector512<float> vOne = Vector512<float>.One;
            Vector512<float> vInf = Vector512.Create(float.PositiveInfinity);
            Vector512<float> vCone = Vector512.Create(cone);
            Vector512<float> vInvSmooth = Vector512.Create(InvConeSmoothing);
            nuint count = length.Vector512Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector512<float>.Count)
            {
                SimdUtils.Deinterleave3(surfacePositions, i, out Vector512<float> sx, out Vector512<float> sy, out Vector512<float> sz);
                Vector512<float> dx = vPx - sx;
                Vector512<float> dy = vPy - sy;
                Vector512<float> dz = vPz - sz;
                Vector512<float> len = Vector512.Sqrt(Vector512.MultiplyAddEstimate(dx, dx, Vector512.MultiplyAddEstimate(dy, dy, dz * dz)));
                Vector512<float> valid = Vector512.GreaterThan(len, Vector512<float>.Zero) & Vector512.LessThan(len, vInf);
                Vector512<float> invLen = Vector512.ConditionalSelect(valid, vOne / len, Vector512<float>.Zero);

                Vector512<float> lx = Vector512.ConditionalSelect(valid, dx * invLen, Vector512<float>.Zero);
                Vector512<float> ly = Vector512.ConditionalSelect(valid, dy * invLen, Vector512<float>.Zero);
                Vector512<float> lz = Vector512.ConditionalSelect(valid, dz * invLen, Vector512<float>.Zero);
                Vector512<float> cosine = -Vector512.MultiplyAddEstimate(lx, vAx, Vector512.MultiplyAddEstimate(ly, vAy, lz * vAz));
                Vector512<float> positive = Vector512.GreaterThan(cosine, Vector512<float>.Zero);
                Vector512<float> safeCos = Vector512.ConditionalSelect(positive, Vector512.MinNative(cosine, vOne), Vector512<float>.Zero);
                Vector512<float> factor = Vector512.ConditionalSelect(
                    positive,
                    TensorPrimitives_.PowOperator.Invoke(safeCos, in this.power),
                    Vector512<float>.Zero);

                if (hasCone)
                {
                    Vector512<float> scaled = (cosine - vCone) * vInvSmooth;
                    Vector512<float> smooth = Vector512.ConditionalSelect(
                        Vector512.GreaterThan(scaled, Vector512<float>.Zero),
                        Vector512.MinNative(scaled, vOne),
                        Vector512<float>.Zero);

                    factor *= smooth;
                }

                SimdUtils.Interleave4(lx, ly, lz, factor, ref Unsafe.Add(ref destFloats, (nuint)(uint)i * 4));
            }
        }

        if (Vector256.IsHardwareAccelerated && length - i >= Vector256<float>.Count)
        {
            Vector256<float> vPx = Vector256.Create(px);
            Vector256<float> vPy = Vector256.Create(py);
            Vector256<float> vPz = Vector256.Create(pz);
            Vector256<float> vAx = Vector256.Create(ax);
            Vector256<float> vAy = Vector256.Create(ay);
            Vector256<float> vAz = Vector256.Create(az);
            Vector256<float> vOne = Vector256<float>.One;
            Vector256<float> vInf = Vector256.Create(float.PositiveInfinity);
            Vector256<float> vCone = Vector256.Create(cone);
            Vector256<float> vInvSmooth = Vector256.Create(InvConeSmoothing);
            nuint count = (length - i).Vector256Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector256<float>.Count)
            {
                SimdUtils.Deinterleave3(surfacePositions, i, out Vector256<float> sx, out Vector256<float> sy, out Vector256<float> sz);
                Vector256<float> dx = vPx - sx;
                Vector256<float> dy = vPy - sy;
                Vector256<float> dz = vPz - sz;
                Vector256<float> len = Vector256.Sqrt(Vector256.MultiplyAddEstimate(dx, dx, Vector256.MultiplyAddEstimate(dy, dy, dz * dz)));
                Vector256<float> valid = Vector256.GreaterThan(len, Vector256<float>.Zero) & Vector256.LessThan(len, vInf);
                Vector256<float> invLen = Vector256.ConditionalSelect(valid, vOne / len, Vector256<float>.Zero);

                Vector256<float> lx = Vector256.ConditionalSelect(valid, dx * invLen, Vector256<float>.Zero);
                Vector256<float> ly = Vector256.ConditionalSelect(valid, dy * invLen, Vector256<float>.Zero);
                Vector256<float> lz = Vector256.ConditionalSelect(valid, dz * invLen, Vector256<float>.Zero);
                Vector256<float> cosine = -Vector256.MultiplyAddEstimate(lx, vAx, Vector256.MultiplyAddEstimate(ly, vAy, lz * vAz));
                Vector256<float> positive = Vector256.GreaterThan(cosine, Vector256<float>.Zero);
                Vector256<float> safeCos = Vector256.ConditionalSelect(positive, Vector256.MinNative(cosine, vOne), Vector256<float>.Zero);
                Vector256<float> factor = Vector256.ConditionalSelect(
                    positive,
                    TensorPrimitives_.PowOperator.Invoke(safeCos, in this.power),
                    Vector256<float>.Zero);

                if (hasCone)
                {
                    Vector256<float> scaled = (cosine - vCone) * vInvSmooth;
                    Vector256<float> smooth = Vector256.ConditionalSelect(
                        Vector256.GreaterThan(scaled, Vector256<float>.Zero),
                        Vector256.MinNative(scaled, vOne),
                        Vector256<float>.Zero);

                    factor *= smooth;
                }

                SimdUtils.Interleave4(lx, ly, lz, factor, ref Unsafe.Add(ref destFloats, (nuint)(uint)i * 4));
            }
        }

        if (Vector128.IsHardwareAccelerated && length - i >= Vector128<float>.Count)
        {
            Vector128<float> vPx = Vector128.Create(px);
            Vector128<float> vPy = Vector128.Create(py);
            Vector128<float> vPz = Vector128.Create(pz);
            Vector128<float> vAx = Vector128.Create(ax);
            Vector128<float> vAy = Vector128.Create(ay);
            Vector128<float> vAz = Vector128.Create(az);
            Vector128<float> vOne = Vector128<float>.One;
            Vector128<float> vInf = Vector128.Create(float.PositiveInfinity);
            Vector128<float> vCone = Vector128.Create(cone);
            Vector128<float> vInvSmooth = Vector128.Create(InvConeSmoothing);
            nuint count = (length - i).Vector128Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector128<float>.Count)
            {
                SimdUtils.Deinterleave3(surfacePositions, i, out Vector128<float> sx, out Vector128<float> sy, out Vector128<float> sz);
                Vector128<float> dx = vPx - sx;
                Vector128<float> dy = vPy - sy;
                Vector128<float> dz = vPz - sz;
                Vector128<float> len = Vector128.Sqrt(Vector128.MultiplyAddEstimate(dx, dx, Vector128.MultiplyAddEstimate(dy, dy, dz * dz)));
                Vector128<float> valid = Vector128.GreaterThan(len, Vector128<float>.Zero) & Vector128.LessThan(len, vInf);
                Vector128<float> invLen = Vector128.ConditionalSelect(valid, vOne / len, Vector128<float>.Zero);

                Vector128<float> lx = Vector128.ConditionalSelect(valid, dx * invLen, Vector128<float>.Zero);
                Vector128<float> ly = Vector128.ConditionalSelect(valid, dy * invLen, Vector128<float>.Zero);
                Vector128<float> lz = Vector128.ConditionalSelect(valid, dz * invLen, Vector128<float>.Zero);
                Vector128<float> cosine = -Vector128.MultiplyAddEstimate(lx, vAx, Vector128.MultiplyAddEstimate(ly, vAy, lz * vAz));
                Vector128<float> positive = Vector128.GreaterThan(cosine, Vector128<float>.Zero);
                Vector128<float> safeCos = Vector128.ConditionalSelect(positive, Vector128.MinNative(cosine, vOne), Vector128<float>.Zero);
                Vector128<float> factor = Vector128.ConditionalSelect(
                    positive,
                    TensorPrimitives_.PowOperator.Invoke(safeCos, in this.power),
                    Vector128<float>.Zero);

                if (hasCone)
                {
                    Vector128<float> scaled = (cosine - vCone) * vInvSmooth;
                    Vector128<float> smooth = Vector128.ConditionalSelect(
                        Vector128.GreaterThan(scaled, Vector128<float>.Zero),
                        Vector128.MinNative(scaled, vOne),
                        Vector128<float>.Zero);

                    factor *= smooth;
                }

                SimdUtils.Interleave4(lx, ly, lz, factor, ref Unsafe.Add(ref destFloats, (nuint)(uint)i * 4));
            }
        }

        for (; i < length; i++)
        {
            destination[i] = this.GetLight(surfacePositions[i]);
        }
    }

    /// <inheritdoc />
    public bool Equals(SpotLightSource? other)
        => other is not null &&
           this.Position == other.Position &&
           this.PointsAt == other.PointsAt &&
           this.FocusExponent.Equals(other.FocusExponent) &&
           this.LimitingConeAngle.Equals(other.LimitingConeAngle);

    /// <inheritdoc />
    public override bool Equals(object? obj)
        => obj is SpotLightSource other && this.Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
        => HashCode.Combine(this.Position, this.PointsAt, this.FocusExponent, this.LimitingConeAngle);

    /// <summary>
    /// Evaluates the scalar spot light falloff factor for a single cosine value.
    /// </summary>
    /// <param name="cosine">The dot product <c>-L·Axis</c>.</param>
    /// <returns>The intensity factor in <c>[0, 1]</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private float EvaluateSpotFactor(float cosine)
    {
        if (!(cosine > 0F))
        {
            return 0F;
        }

        float factor = TensorPrimitives_.PowOperator.Invoke(MathF.Min(cosine, 1F), in this.power);
        if (this.coneCosine is float cone)
        {
            float inside = cosine - cone;
            if (!(inside > 0F))
            {
                return 0F;
            }

            if (inside < ConeSmoothing)
            {
                factor *= inside * InvConeSmoothing;
            }
        }

        return factor;
    }
}
