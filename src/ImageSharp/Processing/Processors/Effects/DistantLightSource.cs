// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;

namespace SixLabors.ImageSharp.Processing.Processors.Effects;

/// <summary>
/// Represents a distant directional light source whose rays strike the entire image from one parallel angle, like sunlight.
/// </summary>
/// <remarks>
/// <para>
/// Every pixel on the surface receives the same light direction and intensity 1 (or 0 if the supplied vector has zero length).
/// Specify the light with a 3D direction vector or with azimuth and elevation angles in degrees.
/// Azimuth rotates clockwise from the positive X axis in the image plane, and elevation tilts the light above the image toward the viewer.
/// </para>
/// <para>
/// Matches the <c>feDistantLight</c> light source in W3C Filter Effects Module Level 1:
/// <see href="https://www.w3.org/TR/filter-effects/"/>.
/// </para>
/// </remarks>
public sealed class DistantLightSource : LightSource, IEquatable<DistantLightSource>
{
    private readonly float intensity;

    /// <summary>
    /// Initializes a new instance of the <see cref="DistantLightSource"/> class from a direction vector.
    /// </summary>
    /// <param name="direction">The direction vector from the surface toward the light.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="direction"/> contains a non-finite component.</exception>
    public DistantLightSource(Vector3 direction)
    {
        Guard.MustBeBetweenOrEqualTo(direction.X, float.MinValue, float.MaxValue, nameof(direction));
        Guard.MustBeBetweenOrEqualTo(direction.Y, float.MinValue, float.MaxValue, nameof(direction));
        Guard.MustBeBetweenOrEqualTo(direction.Z, float.MinValue, float.MaxValue, nameof(direction));

        // Normalize in double precision so extreme finite coordinates do not overflow or underflow float norm math.
        double dx = direction.X;
        double dy = direction.Y;
        double dz = direction.Z;
        double length = Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
        if (length > 0D)
        {
            this.Direction = new Vector3((float)(dx / length), (float)(dy / length), (float)(dz / length)) + Vector3.Zero;
            this.intensity = 1F;
        }
        else
        {
            this.Direction = Vector3.Zero;
            this.intensity = 0F;
        }
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DistantLightSource"/> class from azimuth and elevation angles in degrees.
    /// </summary>
    /// <param name="azimuth">The clockwise angle from the positive X axis in the XY plane, in degrees.</param>
    /// <param name="elevation">The angle above the XY plane toward the positive Z axis, in degrees.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="azimuth"/> or <paramref name="elevation"/> is not finite.
    /// </exception>
    public DistantLightSource(float azimuth, float elevation)
    {
        Guard.MustBeBetweenOrEqualTo(azimuth, float.MinValue, float.MaxValue, nameof(azimuth));
        Guard.MustBeBetweenOrEqualTo(elevation, float.MinValue, float.MaxValue, nameof(elevation));

        // SinCosPi gives exact results at cardinal angles (0, 90, 180, 270) and preserves accuracy for large degree values.
        (double sinAz, double cosAz) = double.SinCosPi(azimuth / 180D);
        (double sinEl, double cosEl) = double.SinCosPi(elevation / 180D);
        this.Direction = new Vector3(
            (float)(cosAz * cosEl),
            (float)(sinAz * cosEl),
            (float)sinEl) + Vector3.Zero;

        this.intensity = 1F;
    }

    /// <summary>
    /// Gets the unit direction vector from the surface toward this light source,
    /// or <see cref="Vector3.Zero"/> when the supplied direction had zero length.
    /// </summary>
    public Vector3 Direction { get; }

    /// <inheritdoc />
    public override Vector4 GetLight(Vector3 surfacePosition)
        => new(this.Direction, this.intensity);

    /// <inheritdoc />
    public override void GetLight(ReadOnlySpan<Vector3> surfacePositions, Span<Vector4> destination)
    {
        Guard.DestinationShouldNotBeTooShort(surfacePositions, destination, nameof(destination));
        destination[..surfacePositions.Length].Fill(new Vector4(this.Direction, this.intensity));
    }

    /// <inheritdoc />
    public bool Equals(DistantLightSource? other)
        => other is not null && this.Direction == other.Direction;

    /// <inheritdoc />
    public override bool Equals(object? obj)
        => obj is DistantLightSource other && this.Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
        => this.Direction.GetHashCode();
}
