// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.VarDct;

/// <summary>
/// Applies the approximate inverse of the decoder Gaborish filter to XYB planes before the forward DCT.
/// </summary>
/// <remarks>
/// The decoder applies a normalized 3x3 Gaborish blur after reconstruction. The encoder sharpens its input with a
/// symmetric 5x5 kernel first, so the decoded blur gives back an image close to the source. The kernel is the libjxl kernel.
/// It is not the exact mathematical inverse: libjxl tuned it for the rate-distortion result of the whole encoder.
/// </remarks>
internal static class JxlGaborishEncoder
{
    /// <summary>
    /// The lowest effort that enables Gaborish. libjxl enables it at speed tier Hare (effort 5) and slower tiers.
    /// </summary>
    private const int MinimumEffort = 5;

    /// <summary>
    /// The distance that Gaborish needs to exceed. At smaller distances the filter does not improve the result.
    /// </summary>
    private const float MinimumDistance = .5F;

    /// <summary>
    /// The number of original rows that the in-place filter keeps: the two rows above the current row and the current row.
    /// </summary>
    private const int RingRowCount = 3;

    /// <summary>
    /// The normalized weights of the libjxl inverse Gaborish kernel.
    /// </summary>
    private static readonly JxlSymmetricConvolution.Weights InverseWeights = CreateInverseWeights();

    /// <summary>
    /// Gets a value indicating whether a VarDCT frame uses Gaborish.
    /// </summary>
    /// <remarks>
    /// libjxl enables Gaborish for VarDCT frames at effort 5 and higher when the distance is above 0.5.
    /// Its decoding speed tier and the option that disables perceptual optimizations have their default values here.
    /// </remarks>
    /// <param name="effort">The encoding effort, from 1 to 10.</param>
    /// <param name="distance">The positive perceptual distance of the frame.</param>
    /// <returns><see langword="true"/> when the frame header enables Gaborish and the encoder applies the inverse filter.</returns>
    public static bool IsEnabled(int effort, float distance) => effort >= MinimumEffort && distance > MinimumDistance;

    /// <summary>
    /// Applies the inverse Gaborish kernel in place to each plane.
    /// </summary>
    /// <remarks>
    /// libjxl filters the whole padded XYB image. Samples outside a plane are mirrored about its edges (half-sample reflection),
    /// so the plane size sets the border behavior. Pass the block-padded planes that the forward DCT reads.
    /// </remarks>
    /// <param name="planes">The X, Y and B planes. The filter reads and writes each plane in place.</param>
    /// <param name="allocator">The allocator for the row ring of original samples.</param>
    /// <param name="cancellationToken">The token checked before each row.</param>
    public static void Apply(ReadOnlySpan<Buffer2D<float>> planes, MemoryAllocator allocator, CancellationToken cancellationToken)
    {
        int ringWidth = 0;
        foreach (Buffer2D<float> plane in planes)
        {
            ringWidth = Math.Max(ringWidth, plane.Width);
        }

        // The output of row y replaces row y in the plane. Later rows read rows y-2, y-1 and y again, so the ring keeps their
        // original samples. Rows below y are still original in the plane. Mirroring never maps a neighbor more than two rows
        // above the current row, so three ring rows are sufficient for all plane heights.
        using IMemoryOwner<float> ringOwner = allocator.Allocate<float>(RingRowCount * ringWidth);
        Span<float> ring = ringOwner.Memory.Span;
        foreach (Buffer2D<float> plane in planes)
        {
            int width = plane.Width;
            int height = plane.Height;
            for (int y = 0; y < height; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Span<float> destination = plane.DangerousGetRowSpan(y);
                destination.CopyTo(ring.Slice((y % RingRowCount) * ringWidth, width));

                ReadOnlySpan<float> top2 = GetSourceRow(plane, ring, ringWidth, y, y - JxlSymmetricConvolution.Radius);
                ReadOnlySpan<float> top1 = GetSourceRow(plane, ring, ringWidth, y, y - 1);
                ReadOnlySpan<float> middle = GetSourceRow(plane, ring, ringWidth, y, y);
                ReadOnlySpan<float> bottom1 = GetSourceRow(plane, ring, ringWidth, y, y + 1);
                ReadOnlySpan<float> bottom2 = GetSourceRow(plane, ring, ringWidth, y, y + JxlSymmetricConvolution.Radius);
                JxlSymmetricConvolution.FilterRow(top2, top1, middle, bottom1, bottom2, destination, in InverseWeights);
            }
        }
    }

    /// <summary>
    /// Selects the original samples of one mirrored source row.
    /// </summary>
    /// <param name="plane">The plane that is filtered in place.</param>
    /// <param name="ring">The ring of the original rows y-2, y-1 and y.</param>
    /// <param name="ringWidth">The row stride of the ring.</param>
    /// <param name="y">The current output row. The rows above it already hold filtered samples.</param>
    /// <param name="row">The unmirrored source row, from y-2 to y+2.</param>
    /// <returns>The original samples of the mirrored row.</returns>
    private static ReadOnlySpan<float> GetSourceRow(Buffer2D<float> plane, Span<float> ring, int ringWidth, int y, int row)
    {
        int mirrored = JxlSymmetricConvolution.Mirror(row, plane.Height);
        return mirrored <= y ? ring.Slice((mirrored % RingRowCount) * ringWidth, plane.Width) : plane.DangerousGetRowSpan(mirrored);
    }

    /// <summary>
    /// Creates the normalized weights of the libjxl inverse Gaborish kernel.
    /// </summary>
    /// <returns>The kernel weights.</returns>
    private static JxlSymmetricConvolution.Weights CreateInverseWeights()
    {
        // The libjxl kernel, found by a butteraugli optimization of the whole encoder: the axial weight at distance one,
        // the diagonal weight at distance one, the axial weight at distance two, the knight-move weight and the diagonal
        // weight at distance two.
        const float axial1 = -0.09495815671340026F;
        const float diagonal1 = -0.041031725066768575F;
        const float axial2 = 0.013710004822696948F;
        const float knight = 0.006510206083837737F;
        const float diagonal2 = -0.0014789063378272242F;

        // libjxl uses a multiplier of one for every component. Each nonknight weight occurs four times and the knight
        // weight eight times, so the kernel sum is 1 + 4*(sum). The single-precision sum order and the double-precision
        // reciprocal follow libjxl. The sum is clamped at 1e-5 to avoid a division by zero.
        const float multiplier = 1F;
        float weightSum = axial1 + diagonal1 + axial2 + diagonal2 + (2 * knight);
        double sum = 1D + (multiplier * 4F * weightSum);
        sum = Math.Max(sum, 1e-5);
        float normalize = (float)(1D / sum);
        float normalizeMultiplier = multiplier * normalize;

        return new JxlSymmetricConvolution.Weights(
            normalize,
            normalizeMultiplier * axial1,
            normalizeMultiplier * axial2,
            normalizeMultiplier * diagonal1,
            normalizeMultiplier * diagonal2,
            normalizeMultiplier * knight);
    }
}
