// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Webp;

/// <summary>
/// Utility methods for lossy and lossless webp format.
/// </summary>
internal static class WebpCommonUtils
{
    /// <summary>
    /// Gets a value indicating whether a row has a pixel with an alpha value other than 255.
    /// </summary>
    /// <param name="row">The row to check.</param>
    /// <returns><see langword="true"/> if an alpha value is not 255. Else <see langword="false"/>.</returns>
    public static bool CheckNonOpaque(ReadOnlySpan<Bgra32> row)
    {
        // Each Bgra32 pixel read as one little-endian uint has alpha in bits 24..31. The AND of all pixels keeps
        // all eight alpha bits set only when every alpha value is 255. An empty row gives all bits set, so it is opaque.
        const uint alphaMask = 0xFF00_0000;
        return (SimdUtils.Reduce<BitwiseAndReduction>(MemoryMarshal.Cast<Bgra32, uint>(row)) & alphaMask) != alphaMask;
    }
}
