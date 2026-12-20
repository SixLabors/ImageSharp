// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.ColorProfiles.Companding;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Effects;

/// <summary>
/// Represents a surface shading model that maps surface slopes and light vectors to shaded RGBA pixels.
/// </summary>
/// <remarks>
/// <para>
/// A lighting model defines how a material reacts to light from a straight-on orthographic view along <c>(0, 0, 1)</c>.
/// Built-in models cover common materials and SVG filter primitives:
/// </para>
/// <para>
/// <see cref="DiffuseLightingModel"/> creates smooth matte shading (and matches SVG <c>feDiffuseLighting</c>).
/// <see cref="SpecularLightingModel"/> creates transparent glossy highlights to layer over an image (and matches SVG <c>feSpecularLighting</c>).
/// <see cref="BlinnPhongLightingModel"/> combines ambient fill, matte diffuse shading, and glossy highlights in one opaque pass.
/// <see cref="OrenNayarLightingModel"/> models rough matte materials such as clay, plaster, stone, and cloth.
/// A custom model can supply its own shading rules. With companding enabled, the processor calls
/// <see cref="ToLinearRgb"/> and interprets the RGB output of that model as linear RGB.
/// </para>
/// </remarks>
public abstract class LightingModel
{
    /// <summary>
    /// Computes one shaded associated (premultiplied) RGBA pixel in <c>[0, 1]</c>.
    /// The <paramref name="light"/> vector stores <c>(lightX, lightY, lightZ, intensity)</c>.
    /// </summary>
    /// <param name="normal">The unit surface normal vector.</param>
    /// <param name="light">The packed light direction and non-negative intensity vector.</param>
    /// <returns>The associated RGBA pixel with each channel in <c>[0, 1]</c>.</returns>
    public abstract Vector4 Shade(Vector3 normal, Vector4 light);

    /// <summary>
    /// Computes a span of shaded associated (premultiplied) RGBA pixels in <c>[0, 1]</c>.
    /// Each element of <paramref name="lights"/> stores <c>(lightX, lightY, lightZ, intensity)</c>.
    /// </summary>
    /// <param name="normals">The unit surface normal vectors.</param>
    /// <param name="lights">The light direction and intensity vectors.</param>
    /// <param name="destination">The destination span of associated RGBA pixels.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="lights"/> has a different length than <paramref name="normals"/>,
    /// or <paramref name="destination"/> is shorter than <paramref name="normals"/>.
    /// </exception>
    public virtual void Shade(ReadOnlySpan<Vector3> normals, ReadOnlySpan<Vector4> lights, Span<Vector4> destination)
    {
        ValidateSpans(normals, lights, destination);

        for (int i = 0; i < normals.Length; i++)
        {
            destination[i] = this.Shade(normals[i], lights[i]);
        }
    }

    /// <summary>
    /// Gets the model for shading in linear RGB.
    /// </summary>
    /// <remarks>
    /// The processor calls this method once before it shades the image.
    /// If the model uses encoded light colors, override this method to return a model with linear light colors.
    /// Other processors can share the original model. Keep it unchanged.
    /// </remarks>
    /// <returns>A model that shades in linear RGB. The default returns this instance.</returns>
    protected internal virtual LightingModel ToLinearRgb() => this;

    /// <summary>
    /// Validates that <paramref name="lights"/> and <paramref name="destination"/> cover <paramref name="normals"/>.
    /// </summary>
    /// <param name="normals">The unit surface normal vectors.</param>
    /// <param name="lights">The light direction and intensity vectors.</param>
    /// <param name="destination">The destination span of associated RGBA pixels.</param>
    private protected static void ValidateSpans(
        ReadOnlySpan<Vector3> normals,
        ReadOnlySpan<Vector4> lights,
        Span<Vector4> destination)
    {
        Guard.IsTrue(lights.Length == normals.Length, nameof(lights), "Span lengths must match.");
        Guard.DestinationShouldNotBeTooShort(normals, destination, nameof(destination));
    }

    /// <summary>
    /// Expands the light color once before the processor starts shading rows.
    /// </summary>
    /// <param name="color">The encoded light color.</param>
    /// <returns>The light color with linear RGB and unchanged alpha.</returns>
    private protected static Color ExpandLightColor(Color color)
    {
        Vector4 rgb = color.ToNormalizedVector4(PixelAlphaRepresentation.Unassociated);
        return Color.FromNormalizedVector(SRgbCompanding.Expand(rgb));
    }

    /// <summary>
    /// Clamps 16 lanes to <c>[0, 1]</c> and maps negative values and NaN to 0.
    /// </summary>
    /// <param name="value">The input vector.</param>
    /// <returns>The clamped vector.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private protected static Vector512<float> Clamp01(Vector512<float> value)
        => Vector512.ConditionalSelect(
            Vector512.GreaterThan(value, Vector512<float>.Zero),
            Vector512.MinNative(value, Vector512<float>.One),
            Vector512<float>.Zero);

    /// <summary>
    /// Clamps 8 lanes to <c>[0, 1]</c> and maps negative values and NaN to 0.
    /// </summary>
    /// <param name="value">The input vector.</param>
    /// <returns>The clamped vector.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private protected static Vector256<float> Clamp01(Vector256<float> value)
        => Vector256.ConditionalSelect(
            Vector256.GreaterThan(value, Vector256<float>.Zero),
            Vector256.MinNative(value, Vector256<float>.One),
            Vector256<float>.Zero);

    /// <summary>
    /// Clamps 4 lanes to <c>[0, 1]</c> and maps negative values and NaN to 0.
    /// </summary>
    /// <param name="value">The input vector.</param>
    /// <returns>The clamped vector.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private protected static Vector128<float> Clamp01(Vector128<float> value)
        => Vector128.ConditionalSelect(
            Vector128.GreaterThan(value, Vector128<float>.Zero),
            Vector128.MinNative(value, Vector128<float>.One),
            Vector128<float>.Zero);

    /// <summary>
    /// Clamps a scalar value to <c>[0, 1]</c> and maps negative values and NaN to 0.
    /// </summary>
    /// <param name="value">The input value.</param>
    /// <returns>The clamped value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private protected static float Clamp01(float value)
        => value > 0F ? (value < 1F ? value : 1F) : 0F;
}
