// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Diagnostics.CodeAnalysis;

namespace SixLabors.ImageSharp.Formats.Jpeg;

/// <summary>
/// Detects Jpeg file headers
/// </summary>
public sealed class JpegImageFormatDetector : IImageFormatDetector
{
    /// <inheritdoc/>
    public int HeaderSize => 2;

    /// <inheritdoc/>
    public bool TryDetectFormat(ReadOnlySpan<byte> header, [NotNullWhen(true)] out IImageFormat? format)
    {
        format = IsJpeg(header) ? JpegFormat.Instance : null;
        return format != null;
    }

    /// <summary>
    /// Returns a value indicating whether the given bytes start with the JPEG start of image (SOI) marker.
    /// </summary>
    /// <param name="header">The bytes representing the file header.</param>
    /// <returns><see langword="true"/> if the header starts with the SOI marker; otherwise, <see langword="false"/>.</returns>
    private static bool IsJpeg(ReadOnlySpan<byte> header)
    {
        // StartsWith also returns false for a header shorter than the marker, so no separate length check is necessary.
        ReadOnlySpan<byte> soi = [0xFF, 0xD8];
        return header.StartsWith(soi);
    }
}
