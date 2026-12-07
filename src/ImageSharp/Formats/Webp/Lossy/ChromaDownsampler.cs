// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Webp.Lossy;

/// <summary>
/// Resamples two BGRA rows to one row of chroma-resolution RGB sums in linear light.
/// </summary>
internal static class ChromaDownsampler
{
    /// <summary>
    /// Resamples each 2x2 group of two BGRA rows in linear light, with two fractional bits.
    /// </summary>
    /// <param name="row0">The first BGRA row.</param>
    /// <param name="row1">The second BGRA row, or the first row again for the final row of an odd height.</param>
    /// <param name="weightByAlpha">Whether each pixel is weighted by its alpha. It is false when both rows are opaque.</param>
    /// <param name="resampled">Four words for each chroma sample: red, green, blue, and the sum of the alpha values.</param>
    public static void Downsample(ReadOnlySpan<Bgra32> row0, ReadOnlySpan<Bgra32> row1, bool weightByAlpha, Span<ushort> resampled)
    {
        // A 2x2 group gives one chroma sample. An odd width ends with a group of one column.
        int width = row0.Length;
        int groups = width >> 1;
        AccumulateGroups(row0, row1, weightByAlpha, 0, groups, resampled);
        if ((width & 1) != 0)
        {
            AccumulateEdge(row0[width - 1], row1[width - 1], weightByAlpha, resampled.Slice(groups * 4, 4));
        }
    }

    /// <summary>
    /// Resamples complete 2x2 groups in linear light and retains two fractional bits for chroma conversion.
    /// </summary>
    /// <param name="row0">The first BGRA row.</param>
    /// <param name="row1">The second BGRA row, or the first row again at the bottom edge.</param>
    /// <param name="weightByAlpha">Whether each pixel is weighted by its alpha.</param>
    /// <param name="firstSample">The first chroma sample. Its group starts at pixel 2 * <paramref name="firstSample"/>.</param>
    /// <param name="count">The number of complete groups.</param>
    /// <param name="resampled">Four words for each sample: red, green, blue, and the sum of the alpha values.</param>
    private static void AccumulateGroups(
        ReadOnlySpan<Bgra32> row0,
        ReadOnlySpan<Bgra32> row1,
        bool weightByAlpha,
        int firstSample,
        int count,
        Span<ushort> resampled)
    {
        ref Bgra32 top = ref MemoryMarshal.GetReference(row0);
        ref Bgra32 bottom = ref MemoryMarshal.GetReference(row1);
        ref ushort destination = ref MemoryMarshal.GetReference(resampled);

        // A 2x2 group gives one chroma sample; gamma conversion happens before averaging the four source values.
        for (int sample = firstSample; sample < firstSample + count; sample++)
        {
            nuint pixel = (uint)sample * 2;
            Bgra32 topLeft = Unsafe.Add(ref top, pixel);
            Bgra32 topRight = Unsafe.Add(ref top, pixel + 1);
            Bgra32 bottomLeft = Unsafe.Add(ref bottom, pixel);
            Bgra32 bottomRight = Unsafe.Add(ref bottom, pixel + 1);
            ref ushort dst = ref Unsafe.Add(ref destination, (uint)sample * 4);
            uint alphaSum = (uint)(topLeft.A + topRight.A + bottomLeft.A + bottomRight.A);

            // Opaque rows need no weighting. A fully opaque group gives the same unweighted sums, and a fully transparent
            // group has no visible color and avoids division by zero.
            if (!weightByAlpha || alphaSum is 4 * 0xff or 0)
            {
                dst = (ushort)LinearToGamma(
                    GammaToLinear(topLeft.R) + GammaToLinear(topRight.R) + GammaToLinear(bottomLeft.R) + GammaToLinear(bottomRight.R), 0);

                Unsafe.Add(ref dst, (nuint)1) = (ushort)LinearToGamma(
                    GammaToLinear(topLeft.G) + GammaToLinear(topRight.G) + GammaToLinear(bottomLeft.G) + GammaToLinear(bottomRight.G), 0);

                Unsafe.Add(ref dst, (nuint)2) = (ushort)LinearToGamma(
                    GammaToLinear(topLeft.B) + GammaToLinear(topRight.B) + GammaToLinear(bottomLeft.B) + GammaToLinear(bottomRight.B), 0);
            }
            else
            {
                dst = (ushort)LinearToGammaWeighted(
                    topLeft.R, topRight.R, bottomLeft.R, bottomRight.R, topLeft.A, topRight.A, bottomLeft.A, bottomRight.A, alphaSum);

                Unsafe.Add(ref dst, (nuint)1) = (ushort)LinearToGammaWeighted(
                    topLeft.G, topRight.G, bottomLeft.G, bottomRight.G, topLeft.A, topRight.A, bottomLeft.A, bottomRight.A, alphaSum);

                Unsafe.Add(ref dst, (nuint)2) = (ushort)LinearToGammaWeighted(
                    topLeft.B, topRight.B, bottomLeft.B, bottomRight.B, topLeft.A, topRight.A, bottomLeft.A, bottomRight.A, alphaSum);
            }

            Unsafe.Add(ref dst, (nuint)3) = (ushort)alphaSum;
        }
    }

    /// <summary>
    /// Resamples the one-column group at the right edge of an odd width.
    /// </summary>
    /// <param name="top">The pixel of the first row.</param>
    /// <param name="bottom">The pixel of the second row.</param>
    /// <param name="weightByAlpha">Whether each pixel is weighted by its alpha.</param>
    /// <param name="destination">Four words: red, green, blue, and the sum of the alpha values.</param>
    private static void AccumulateEdge(Bgra32 top, Bgra32 bottom, bool weightByAlpha, Span<ushort> destination)
    {
        // Each pixel counts twice, so the sums keep the four-sample scale of a complete group.
        uint alphaSum = (uint)(2u * (top.A + bottom.A));
        if (!weightByAlpha || alphaSum is 4 * 0xff or 0)
        {
            destination[0] = (ushort)LinearToGamma(GammaToLinear(top.R) + GammaToLinear(bottom.R), 1);
            destination[1] = (ushort)LinearToGamma(GammaToLinear(top.G) + GammaToLinear(bottom.G), 1);
            destination[2] = (ushort)LinearToGamma(GammaToLinear(top.B) + GammaToLinear(bottom.B), 1);
        }
        else
        {
            destination[0] = (ushort)LinearToGammaWeighted(top.R, bottom.R, top.R, bottom.R, top.A, bottom.A, top.A, bottom.A, alphaSum);
            destination[1] = (ushort)LinearToGammaWeighted(top.G, bottom.G, top.G, bottom.G, top.A, bottom.A, top.A, bottom.A, alphaSum);
            destination[2] = (ushort)LinearToGammaWeighted(top.B, bottom.B, top.B, bottom.B, top.A, bottom.A, top.A, bottom.A, alphaSum);
        }

        destination[3] = (ushort)alphaSum;
    }

    /// <summary>
    /// Averages four linear-light values by alpha and returns a gamma-encoded value with two fractional bits.
    /// </summary>
    /// <param name="rgb0">The first channel value.</param>
    /// <param name="rgb1">The second channel value.</param>
    /// <param name="rgb2">The third channel value.</param>
    /// <param name="rgb3">The fourth channel value.</param>
    /// <param name="a0">The first alpha value.</param>
    /// <param name="a1">The second alpha value.</param>
    /// <param name="a2">The third alpha value.</param>
    /// <param name="a3">The fourth alpha value.</param>
    /// <param name="totalA">The nonzero sum of the four alpha values.</param>
    /// <returns>The weighted channel value scaled by four.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static int LinearToGammaWeighted(byte rgb0, byte rgb1, byte rgb2, byte rgb3, byte a0, byte a1, byte a2, byte a3, uint totalA)
    {
        uint sum = (a0 * GammaToLinear(rgb0)) + (a1 * GammaToLinear(rgb1)) + (a2 * GammaToLinear(rgb2)) + (a3 * GammaToLinear(rgb3));

        // InvAlpha supplies the fixed-point reciprocal of the alpha sum; retain two extra bits for the chroma matrix.
        // The alpha sum is at most 4 * 255 and InvAlpha has 4 * 255 + 1 entries, so the read needs no range check.
        uint inverse = Unsafe.Add(ref MemoryMarshal.GetReference(WebpLookupTables.InvAlpha), (nuint)totalA);
        return LinearToGamma((sum * inverse) >> (WebpConstants.AlphaFix - 2), 0);
    }

    /// <summary>
    /// Converts a linear-light sum to a gamma-encoded channel value with two fractional bits.
    /// </summary>
    /// <param name="baseValue">The sum of the linear-light source values.</param>
    /// <param name="shift">One when two samples replace the four-sample group; otherwise zero.</param>
    /// <returns>The gamma-encoded channel value scaled by four.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static int LinearToGamma(uint baseValue, int shift)
    {
        // At an odd image edge, doubling a two-sample sum keeps the same scale as a complete 2x2 group.
        int interpolated = Interpolate((int)(baseValue << shift));
        return (interpolated + WebpConstants.GammaTabRounder) >> WebpConstants.GammaTabFix;
    }

    /// <summary>
    /// Maps a gamma-encoded byte to the linear-light lookup-table scale.
    /// </summary>
    /// <param name="v">The gamma-encoded channel byte.</param>
    /// <returns>The linear-light value.</returns>
    /// <remarks>
    /// The table has 256 entries, so a byte index is always inside it and the read needs no range check.
    /// </remarks>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static uint GammaToLinear(byte v) => Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(WebpLookupTables.GammaToLinearTab), (nuint)v);

    /// <summary>
    /// Interpolates neighboring entries in the linear-to-gamma table for a four-sample sum.
    /// </summary>
    /// <param name="v">The linear-light sum at the four-sample scale.</param>
    /// <returns>The interpolated gamma value at the table's fixed-point scale.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static int Interpolate(int v)
    {
        // The low bits give the position between table entries. The extra two bits account for the four-sample sum.
        // Every caller passes a sum of at most 4 * GammaScale, the largest four-sample sum or the equivalent weighted average,
        // so tabPos is at most GammaTabSize - 1 and tabPos + 1 is the last of the GammaTabSize + 1 entries.
        // The two reads therefore need no range check.
        ref int table = ref MemoryMarshal.GetArrayDataReference(WebpLookupTables.LinearToGammaTab);
        nuint tabPos = (uint)v >> (WebpConstants.GammaTabFix + 2);
        int x = v & ((WebpConstants.GammaTabScale << 2) - 1);
        int v0 = Unsafe.Add(ref table, tabPos);
        int v1 = Unsafe.Add(ref table, tabPos + 1);
        int y = (v1 * x) + (v0 * ((WebpConstants.GammaTabScale << 2) - x));

        return y;
    }
}
