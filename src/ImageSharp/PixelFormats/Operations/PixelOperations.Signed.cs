// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp.PixelFormats.Operations;

/// <content>
/// Converts signed normalized byte and short components.
/// </content>
internal static partial class PixelOperations
{
    /// <summary>
    /// The largest signed byte code. The two lowest codes both represent minus one.
    /// </summary>
    public const float SignedByteMaximum = sbyte.MaxValue;

    /// <summary>
    /// The distance between the codes for minus one and one.
    /// </summary>
    public const float SignedByteRange = 2F * SignedByteMaximum;

    /// <summary>
    /// Restores native units after a normalized RGB operation on one pixel.
    /// </summary>
    /// <param name="native">The original components in native units.</param>
    /// <param name="normalized">The same components in normalized units.</param>
    /// <param name="result">The result in normalized units.</param>
    /// <param name="range">The native range of each lane.</param>
    /// <param name="minimum">The native minimum of each lane.</param>
    /// <returns>The result in native units.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 RestoreSignedUnits(
        Vector4 native,
        Vector4 normalized,
        Vector4 result,
        Vector4 range,
        Vector4 minimum)
    {
        // Adding an offset can discard low bits near zero. Keep unchanged lanes in their
        // original units so a change to RGB cannot change how alpha rounds.
        // Round the product before adding the signed offset, as in the normalized packer.
        Vector4 mapped = (result * range) + minimum;
        return new Vector4(
            normalized.X == result.X ? native.X : mapped.X,
            normalized.Y == result.Y ? native.Y : mapped.Y,
            normalized.Z == result.Z ? native.Z : mapped.Z,
            normalized.W == result.W ? native.W : mapped.W);
    }

    /// <summary>
    /// Restores native units after a normalized RGB operation on two pixels.
    /// </summary>
    /// <param name="native">The original components in native units.</param>
    /// <param name="normalized">The same components in normalized units.</param>
    /// <param name="result">The result in normalized units.</param>
    /// <param name="range">The native range of each lane.</param>
    /// <param name="minimum">The native minimum of each lane.</param>
    /// <returns>The result in native units.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> RestoreSignedUnits(
        Vector256<float> native,
        Vector256<float> normalized,
        Vector256<float> result,
        Vector256<float> range,
        Vector256<float> minimum)
    {
        // Adding an offset can discard low bits near zero. Keep unchanged lanes in their
        // original units so a change to RGB cannot change how alpha rounds.
        // Round the product before adding the signed offset, as in the normalized packer.
        Vector256<float> mapped = (result * range) + minimum;
        return Vector256.ConditionalSelect(Vector256.Equals(normalized, result), native, mapped);
    }

    /// <summary>
    /// Restores native units after a normalized RGB operation on four pixels.
    /// </summary>
    /// <param name="native">The original components in native units.</param>
    /// <param name="normalized">The same components in normalized units.</param>
    /// <param name="result">The result in normalized units.</param>
    /// <param name="range">The native range of each lane.</param>
    /// <param name="minimum">The native minimum of each lane.</param>
    /// <returns>The result in native units.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> RestoreSignedUnits(
        Vector512<float> native,
        Vector512<float> normalized,
        Vector512<float> result,
        Vector512<float> range,
        Vector512<float> minimum)
    {
        // Adding an offset can discard low bits near zero. Keep unchanged lanes in their
        // original units so a change to RGB cannot change how alpha rounds.
        // Round the product before adding the signed offset, as in the normalized packer.
        Vector512<float> mapped = (result * range) + minimum;
        return Vector512.ConditionalSelect(Vector512.Equals(normalized, result), native, mapped);
    }

    /// <summary>
    /// Converts signed codes to native or normalized components.
    /// </summary>
    /// <param name="source">The signed codes in storage order.</param>
    /// <param name="maximum">The largest positive code, 127 or 32767.</param>
    /// <param name="normalized">Whether the component range is [0, 1] instead of [-1, 1].</param>
    /// <returns>One component per lane in the requested range.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 DecodeSignedNormalized(Vector4 source, float maximum, bool normalized)
    {
        // The two lowest codes both represent -1. Add the offset in integer units
        // before division to retain precision near the lower bound.
        source = Vector4.Max(source, new Vector4(-maximum));
        return normalized ? (source + new Vector4(maximum)) / (2F * maximum) : source / maximum;
    }

    /// <summary>
    /// Converts signed codes to native or normalized components.
    /// </summary>
    /// <param name="source">The signed codes in storage order.</param>
    /// <param name="maximum">The largest positive code, 127 or 32767.</param>
    /// <param name="normalized">Whether the component range is [0, 1] instead of [-1, 1].</param>
    /// <returns>One component per lane in the requested range.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> DecodeSignedNormalized(Vector256<float> source, float maximum, bool normalized)
    {
        // The two lowest codes both represent -1. Add the offset in integer units
        // before division to retain precision near the lower bound.
        source = Vector256.Max(source, Vector256.Create(-maximum));
        return normalized ? (source + Vector256.Create(maximum)) / (2F * maximum) : source / maximum;
    }

    /// <summary>
    /// Converts signed codes to native or normalized components.
    /// </summary>
    /// <param name="source">The signed codes in storage order.</param>
    /// <param name="maximum">The largest positive code, 127 or 32767.</param>
    /// <param name="normalized">Whether the component range is [0, 1] instead of [-1, 1].</param>
    /// <returns>One component per lane in the requested range.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> DecodeSignedNormalized(Vector512<float> source, float maximum, bool normalized)
    {
        // The two lowest codes both represent -1. Add the offset in integer units
        // before division to retain precision near the lower bound.
        source = Vector512.Max(source, Vector512.Create(-maximum));
        return normalized ? (source + Vector512.Create(maximum)) / (2F * maximum) : source / maximum;
    }

    /// <summary>
    /// Converts native or normalized components to signed codes.
    /// </summary>
    /// <param name="source">The components in storage order.</param>
    /// <param name="maximum">The largest positive code, 127 or 32767.</param>
    /// <param name="normalized">Whether the component range is [0, 1] instead of [-1, 1].</param>
    /// <returns>One signed code per lane, rounded to the nearest even integer at a midpoint.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 EncodeSignedNormalized(Vector4 source, float maximum, bool normalized)
    {
        // Clamp in the input range. NaN maps to -maximum. The encoder never emits the extra negative code.
        Vector4 one = Vector4.One;
        source = ColorNumerics.ClampToFinite(source, normalized ? Vector4.Zero : -one, one);
        if (normalized)
        {
            source = (source * 2F) - one;
        }

        return Vector4.Round(source * maximum);
    }

    /// <summary>
    /// Converts native or normalized components to signed codes.
    /// </summary>
    /// <param name="source">The components in storage order.</param>
    /// <param name="maximum">The largest positive code, 127 or 32767.</param>
    /// <param name="normalized">Whether the component range is [0, 1] instead of [-1, 1].</param>
    /// <returns>One signed code per lane, rounded to the nearest even integer at a midpoint.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<int> EncodeSignedNormalized(Vector256<float> source, float maximum, bool normalized)
    {
        // Clamp in the input range. NaN maps to -maximum. The encoder never emits the extra negative code.
        Vector256<float> one = Vector256<float>.One;
        source = ColorNumerics.ClampToFinite(source, normalized ? Vector256<float>.Zero : -one, one);
        if (normalized)
        {
            source = (source * 2F) - one;
        }

        return Vector256_.ConvertToInt32RoundToEven(source * maximum);
    }

    /// <summary>
    /// Converts native or normalized components to signed codes.
    /// </summary>
    /// <param name="source">The components in storage order.</param>
    /// <param name="maximum">The largest positive code, 127 or 32767.</param>
    /// <param name="normalized">Whether the component range is [0, 1] instead of [-1, 1].</param>
    /// <returns>One signed code per lane, rounded to the nearest even integer at a midpoint.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<int> EncodeSignedNormalized(Vector512<float> source, float maximum, bool normalized)
    {
        // Clamp in the input range. NaN maps to -maximum. The encoder never emits the extra negative code.
        Vector512<float> one = Vector512<float>.One;
        source = ColorNumerics.ClampToFinite(source, normalized ? Vector512<float>.Zero : -one, one);
        if (normalized)
        {
            source = (source * 2F) - one;
        }

        return Vector512_.ConvertToInt32RoundToEven(source * maximum);
    }

    /// <summary>
    /// Encodes signed bytes with the stored alpha representation for one pixel.
    /// </summary>
    /// <typeparam name="TPixel">The pixel that defines the stored alpha representation.</typeparam>
    /// <param name="source">The RGBA components.</param>
    /// <param name="normalized">Whether the input uses [0, 1]. Native input uses [-1, 1].</param>
    /// <param name="associated">Whether RGB includes the original alpha.</param>
    /// <returns>One signed byte code per lane.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 EncodeSignedByte<TPixel>(Vector4 source, bool normalized, bool associated)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (!PixelOperations<TPixel>.IsAssociated)
        {
            return EncodeSignedNormalized(source, SignedByteMaximum, normalized);
        }

        // Keep alpha above one until we recover RGB. Round the stored alpha before association.
        float minimum = normalized ? 0F : -1F;
        float alpha = ColorNumerics.ClampToFinite(source.W, minimum, float.MaxValue);
        float bounded = MathF.Min(alpha, 1F);
        float code = MathF.Round((normalized ? (bounded * 2F) - 1F : bounded) * SignedByteMaximum);
        Vector4 rgb;
        if (associated)
        {
            // Native black is -1. Scale the distance from black by the ratio of stored to original opacity.
            // If the ratio is one, RGB * ratio + (ratio - 1) preserves the original RGB values.
            float stored = normalized ? (code + SignedByteMaximum) / SignedByteRange : code / SignedByteMaximum;
            float ratio = (stored - minimum) / (alpha - minimum);
            rgb = normalized ? source * ratio : (source * ratio) + new Vector4(ratio - 1F);
            rgb = ColorNumerics.ClampToFinite(rgb, new Vector4(minimum), new Vector4(stored));
            rgb = (normalized ? (rgb * 2F) - Vector4.One : rgb) * SignedByteMaximum;
        }
        else
        {
            // The stored opacity is (code + 127) / 254. The signed encoding multiplies by 254 and subtracts 127.
            // Cancel the two factors of 254 to avoid an extra rounding step.
            Vector4 straight = ColorNumerics.ClampToFinite(source, new Vector4(minimum), Vector4.One);
            rgb = normalized
                ? (straight * (code + SignedByteMaximum)) - new Vector4(SignedByteMaximum)
                : (straight * ((code + SignedByteMaximum) * 0.5F)) + new Vector4((code - SignedByteMaximum) * 0.5F);
        }

        rgb.W = code;
        return Vector4.Round(rgb);
    }

    /// <summary>
    /// Encodes signed bytes with the stored alpha representation for two pixels.
    /// </summary>
    /// <typeparam name="TPixel">The pixel that defines the stored alpha representation.</typeparam>
    /// <param name="source">The RGBA components.</param>
    /// <param name="normalized">Whether the input uses [0, 1]. Native input uses [-1, 1].</param>
    /// <param name="associated">Whether RGB includes the original alpha.</param>
    /// <returns>One signed byte code per lane.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<int> EncodeSignedByte<TPixel>(Vector256<float> source, bool normalized, bool associated)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (!PixelOperations<TPixel>.IsAssociated)
        {
            return EncodeSignedNormalized(source, SignedByteMaximum, normalized);
        }

        // Repeat the alpha lane in each RGBA group. Keep alpha above one until we recover RGB.
        Vector256<float> one = Vector256<float>.One;
        Vector256<float> minimum = normalized ? Vector256<float>.Zero : -one;
        Vector256<float> alpha = Vector256_.ShuffleNative(source, 0b_11_11_11_11);
        alpha = ColorNumerics.ClampToFinite(alpha, minimum, Vector256.Create(float.MaxValue));

        Vector256<float> bounded = Vector256.Min(alpha, one);
        Vector256<float> code = Vector256.Round((normalized ? (bounded * 2F) - one : bounded) * SignedByteMaximum);
        Vector256<float> maximum = Vector256.Create(SignedByteMaximum);
        Vector256<float> rgb;
        if (associated)
        {
            // Native black is -1. Expand (RGB + 1) * ratio - 1 to keep the original
            // RGB bits when rounding leaves opacity unchanged.
            Vector256<float> stored = normalized ? (code + maximum) / SignedByteRange : code / SignedByteMaximum;
            Vector256<float> ratio = (stored - minimum) / (alpha - minimum);
            rgb = normalized ? source * ratio : (source * ratio) + (ratio - one);
            rgb = ColorNumerics.ClampToFinite(rgb, minimum, stored);
            rgb = (normalized ? (rgb * 2F) - one : rgb) * SignedByteMaximum;
        }
        else
        {
            // The stored opacity spans 0 to 254 codes. Multiply straight RGB by that
            // integer before rounding. Dividing by 254 first can move an exact midpoint.
            Vector256<float> straight = ColorNumerics.ClampToFinite(source, minimum, one);
            rgb = normalized
                ? (straight * (code + maximum)) - maximum
                : (straight * ((code + maximum) * 0.5F)) + ((code - maximum) * 0.5F);
        }

        Vector256<float> result = Numerics.WithW(rgb, code);
        return Vector256_.ConvertToInt32RoundToEven(result);
    }

    /// <summary>
    /// Encodes signed bytes with the stored alpha representation for four pixels.
    /// </summary>
    /// <typeparam name="TPixel">The pixel that defines the stored alpha representation.</typeparam>
    /// <param name="source">The RGBA components.</param>
    /// <param name="normalized">Whether the input uses [0, 1]. Native input uses [-1, 1].</param>
    /// <param name="associated">Whether RGB includes the original alpha.</param>
    /// <returns>One signed byte code per lane.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<int> EncodeSignedByte<TPixel>(Vector512<float> source, bool normalized, bool associated)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (!PixelOperations<TPixel>.IsAssociated)
        {
            return EncodeSignedNormalized(source, SignedByteMaximum, normalized);
        }

        // Repeat the alpha lane in each RGBA group. Keep alpha above one until we recover RGB.
        Vector512<float> one = Vector512<float>.One;
        Vector512<float> minimum = normalized ? Vector512<float>.Zero : -one;
        Vector512<float> alpha = Vector512_.ShuffleNative(source, 0b_11_11_11_11);
        alpha = ColorNumerics.ClampToFinite(alpha, minimum, Vector512.Create(float.MaxValue));

        Vector512<float> bounded = Vector512.Min(alpha, one);
        Vector512<float> code = Vector512.Round((normalized ? (bounded * 2F) - one : bounded) * SignedByteMaximum);
        Vector512<float> maximum = Vector512.Create(SignedByteMaximum);
        Vector512<float> rgb;
        if (associated)
        {
            // Native black is -1. Expand (RGB + 1) * ratio - 1 to keep the original
            // RGB bits when rounding leaves opacity unchanged.
            Vector512<float> stored = normalized ? (code + maximum) / SignedByteRange : code / SignedByteMaximum;
            Vector512<float> ratio = (stored - minimum) / (alpha - minimum);
            rgb = normalized ? source * ratio : (source * ratio) + (ratio - one);
            rgb = ColorNumerics.ClampToFinite(rgb, minimum, stored);
            rgb = (normalized ? (rgb * 2F) - one : rgb) * SignedByteMaximum;
        }
        else
        {
            // The stored opacity spans 0 to 254 codes. Multiply straight RGB by that
            // integer before rounding. Dividing by 254 first can move an exact midpoint.
            Vector512<float> straight = ColorNumerics.ClampToFinite(source, minimum, one);
            rgb = normalized
                ? (straight * (code + maximum)) - maximum
                : (straight * ((code + maximum) * 0.5F)) + ((code - maximum) * 0.5F);
        }

        Vector512<float> result = Numerics.WithW(rgb, code);
        return Vector512_.ConvertToInt32RoundToEven(result);
    }
}
