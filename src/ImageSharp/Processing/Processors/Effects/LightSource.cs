// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;

namespace SixLabors.ImageSharp.Processing.Processors.Effects;

/// <summary>
/// Represents a 3D light source evaluated in pixel space for <see cref="LightingProcessor"/>.
/// </summary>
/// <remarks>
/// <para>
/// For each 3D point on the height map, a light source returns two values packed into a <see cref="Vector4"/>:
/// the unit direction vector toward the light in <c>(X, Y, Z)</c> and the light strength in <c>W</c>.
/// Light color belongs to <see cref="LightingModel"/> so one light source works with any shading model.
/// </para>
/// <para>
/// Built-in light sources include <see cref="DistantLightSource"/> (parallel rays like sunlight),
/// <see cref="PointLightSource"/> (radial bulb with optional distance falloff),
/// and <see cref="SpotLightSource"/> (focused beam with an optional cone cutoff).
/// Subclass this type to define custom light geometry or falloff.
/// </para>
/// </remarks>
public abstract class LightSource
{
    /// <summary>
    /// Computes the unit direction vector from <paramref name="surfacePosition"/> toward this light source
    /// and the light intensity factor packed as <c>(lightX, lightY, lightZ, intensity)</c>.
    /// </summary>
    /// <param name="surfacePosition">The 3D surface point in pixel space.</param>
    /// <returns>
    /// A <see cref="Vector4"/> whose <c>X</c>, <c>Y</c>, and <c>Z</c> components hold the unit vector toward the light
    /// (or <see cref="Vector3.Zero"/> when undefined) and whose <c>W</c> component holds the non-negative intensity factor.
    /// </returns>
    public abstract Vector4 GetLight(Vector3 surfacePosition);

    /// <summary>
    /// Computes the unit direction vectors and intensity factors for a span of 3D surface points.
    /// Each output <see cref="Vector4"/> stores <c>(lightX, lightY, lightZ, intensity)</c>.
    /// </summary>
    /// <param name="surfacePositions">The 3D surface positions in pixel space.</param>
    /// <param name="destination">The destination span of <c>(direction, intensity)</c> vectors.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="destination"/> is shorter than <paramref name="surfacePositions"/>.
    /// </exception>
    public virtual void GetLight(ReadOnlySpan<Vector3> surfacePositions, Span<Vector4> destination)
    {
        Guard.DestinationShouldNotBeTooShort(surfacePositions, destination, nameof(destination));

        for (int i = 0; i < surfacePositions.Length; i++)
        {
            destination[i] = this.GetLight(surfacePositions[i]);
        }
    }
}
