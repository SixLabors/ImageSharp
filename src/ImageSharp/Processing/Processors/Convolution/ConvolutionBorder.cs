// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace SixLabors.ImageSharp.Processing.Processors.Convolution;

/// <summary>
/// Maps out-of-bounds tap coordinates and fills padded <see cref="Vector4"/> row borders for all <see cref="BorderWrappingMode"/> values.
/// </summary>
internal static class ConvolutionBorder
{
    /// <summary>
    /// Maps a zero-based coordinate along an axis of length <paramref name="extent"/> according to <paramref name="mode"/>.
    /// </summary>
    /// <param name="index">The raw zero-based coordinate, which may lie outside <c>[0, extent - 1]</c>.</param>
    /// <param name="extent">The positive length of the axis.</param>
    /// <param name="mode">The border wrapping mode.</param>
    /// <returns>
    /// A valid index in <c>[0, extent - 1]</c>, or <c>-1</c> when <paramref name="mode"/> is
    /// <see cref="BorderWrappingMode.None"/> and <paramref name="index"/> is out of bounds.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int MapIndex(int index, int extent, BorderWrappingMode mode)
    {
        // Unsigned comparison checks both index >= 0 and index < extent in one branch.
        if ((uint)index < (uint)extent)
        {
            return index;
        }

        switch (mode)
        {
            case BorderWrappingMode.Repeat:
                // Clamp to the nearest edge pixel: aaaaaa|abcdefgh|hhhhhhh.
                return index < 0 ? 0 : extent - 1;

            case BorderWrappingMode.Wrap:
                // Tile periodically across the opposite edge: cdefgh|abcdefgh|abcdefg.
                return Numerics.Modulo(index, extent);

            case BorderWrappingMode.Mirror:
            {
                // Half-sample reflection repeats the edge pixel: fedcba|abcdefgh|hgfedcb.
                // One full forward-and-reverse cycle has length 2 * extent.
                int period = 2 * extent;
                int offset = Numerics.Modulo(index, period);
                return offset < extent ? offset : period - 1 - offset;
            }

            case BorderWrappingMode.Bounce:
            {
                // Whole-sample reflection does not repeat the edge pixel: gfedcb|abcdefgh|gfedcba.
                // A 1-pixel axis has no interior to bounce into and always maps to index 0.
                if (extent == 1)
                {
                    return 0;
                }

                // One full bounce cycle visits 0..extent-1 then extent-2..1, giving length 2 * extent - 2.
                int period = (2 * extent) - 2;
                int offset = Numerics.Modulo(index, period);
                return offset < extent ? offset : period - offset;
            }

            case BorderWrappingMode.None:
            default:
                // Callers treat -1 as transparent black (Vector4.Zero) and skip the tap during accumulation.
                return -1;
        }
    }

    /// <summary>
    /// Populates the left and right border padding regions of a row buffer whose interior <paramref name="width"/> pixels
    /// start at index <paramref name="leftPad"/>.
    /// </summary>
    /// <param name="paddedRow">The working row buffer of length at least <c>leftPad + width + rightPad</c>.</param>
    /// <param name="width">The number of interior source pixels already written at <c>paddedRow.Slice(leftPad, width)</c>.</param>
    /// <param name="leftPad">The number of padding pixels to fill before the interior pixels.</param>
    /// <param name="rightPad">The number of padding pixels to fill after the interior pixels.</param>
    /// <param name="mode">The horizontal border wrapping mode.</param>
    public static void FillHorizontalPadding(
        Span<Vector4> paddedRow,
        int width,
        int leftPad,
        int rightPad,
        BorderWrappingMode mode)
    {
        if (leftPad == 0 && rightPad == 0)
        {
            return;
        }

        // The caller has already converted the source row into paddedRow[leftPad .. leftPad + width - 1].
        // Filling both aprons once per row removes all border branches from horizontal convolution loops.
        ref Vector4 rowBase = ref MemoryMarshal.GetReference(paddedRow);
        ref Vector4 interiorBase = ref Unsafe.Add(ref rowBase, (uint)leftPad);
        int rightStart = leftPad + width;

        switch (mode)
        {
            case BorderWrappingMode.Repeat:
                // Repeat the first interior pixel across the left apron and the last interior pixel across the right apron.
                if (leftPad > 0)
                {
                    paddedRow[..leftPad].Fill(interiorBase);
                }

                if (rightPad > 0)
                {
                    paddedRow.Slice(rightStart, rightPad).Fill(Unsafe.Add(ref interiorBase, (uint)(width - 1)));
                }

                break;

            case BorderWrappingMode.Wrap:
            case BorderWrappingMode.Mirror:
            case BorderWrappingMode.Bounce:
                // Wrap, Mirror, and Bounce use exact periodic folding so images narrower than leftPad or rightPad wrap accurately.
                for (int i = 0; i < leftPad; i++)
                {
                    int srcIndex = MapIndex(i - leftPad, width, mode);
                    Unsafe.Add(ref rowBase, (uint)i) = Unsafe.Add(ref interiorBase, (uint)srcIndex);
                }

                for (int i = 0; i < rightPad; i++)
                {
                    int srcIndex = MapIndex(width + i, width, mode);
                    Unsafe.Add(ref rowBase, (uint)(rightStart + i)) = Unsafe.Add(ref interiorBase, (uint)srcIndex);
                }

                break;

            case BorderWrappingMode.None:
            default:
                // Out-of-bounds pixels are transparent black (0, 0, 0, 0). Unknown enum values also fall back here to match MapIndex.
                if (leftPad > 0)
                {
                    paddedRow[..leftPad].Clear();
                }

                if (rightPad > 0)
                {
                    paddedRow.Slice(rightStart, rightPad).Clear();
                }

                break;
        }
    }

    /// <summary>
    /// Resolves the zero-based source row indices for every vertical kernel tap of output row <paramref name="rowIndex"/>.
    /// </summary>
    /// <param name="rowIndex">The zero-based output row index within the processing rectangle.</param>
    /// <param name="height">The height of the processing rectangle.</param>
    /// <param name="kernelHeight">The number of vertical kernel taps.</param>
    /// <param name="anchorY">The zero-based vertical anchor index within the kernel.</param>
    /// <param name="mode">The vertical border wrapping mode.</param>
    /// <param name="mappedRows">The destination span of length at least <paramref name="kernelHeight"/>.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ResolveVerticalIndices(
        int rowIndex,
        int height,
        int kernelHeight,
        int anchorY,
        BorderWrappingMode mode,
        Span<int> mappedRows)
    {
        // Tap ky samples source row (rowIndex - anchorY + ky), folded by mode into [0, height - 1] or -1 for None.
        int start = rowIndex - anchorY;
        ref int dstBase = ref MemoryMarshal.GetReference(mappedRows);

        for (int ky = 0; ky < kernelHeight; ky++)
        {
            Unsafe.Add(ref dstBase, (uint)ky) = MapIndex(start + ky, height, mode);
        }
    }
}
