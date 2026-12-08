// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Diagnostics.CodeAnalysis;

namespace SixLabors.ImageSharp.Formats.Webp;

/// <summary>
/// Throws the exceptions of the WebP decoder and encoder.
/// </summary>
internal static class WebpThrowHelper
{
    /// <summary>
    /// Throws an <see cref="InvalidImageContentException"/> for a WebP stream that the decoder cannot decode.
    /// </summary>
    /// <param name="errorMessage">The error message.</param>
    [DoesNotReturn]
    public static void ThrowInvalidImageContentException(string errorMessage) => throw new InvalidImageContentException(errorMessage);

    /// <summary>
    /// Throws an <see cref="ImageFormatException"/> for an image that is larger than the WebP format allows.
    /// </summary>
    /// <param name="width">The image width in pixels.</param>
    /// <param name="height">The image height in pixels.</param>
    [DoesNotReturn]
    public static void ThrowDimensionsTooLarge(int width, int height)
        => throw new ImageFormatException($"Image is too large to encode at {width}x{height} for WEBP format.");

    /// <summary>
    /// Throws an <see cref="ImageFormatException"/> for a RIFF chunk that does not fit in the 32-bit size field.
    /// </summary>
    /// <param name="size">The size of the chunk data in bytes.</param>
    [DoesNotReturn]
    public static void ThrowChunkTooLarge(long size)
        => throw new ImageFormatException($"The RIFF chunk size {size} is larger than the 32-bit size field allows.");

    /// <summary>
    /// Throws an <see cref="ImageFormatException"/> for a WebP file that is larger than the WebP container allows.
    /// </summary>
    /// <param name="size">The value of the File Size field in bytes.</param>
    [DoesNotReturn]
    public static void ThrowFileTooLarge(long size)
        => throw new ImageFormatException($"The WebP file size {size} is larger than the WebP container allows.");
}
