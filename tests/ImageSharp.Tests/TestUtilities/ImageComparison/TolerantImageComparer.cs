// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Tests.TestUtilities.ImageComparison;

public class TolerantImageComparer : ImageComparer
{
    // The default allows a total difference of one 8-bit unit on each of the four channels of one pixel in each 100 x 100 pixel area.
    // One 8-bit unit is 257 sixteen-bit units: (1 / 255) * 65535.
    public const float DefaultImageThreshold = 257F / (100 * 100 * 65535);

    /// <summary>
    /// Individual manhattan pixel difference is only added to total image difference when the individual difference is over 'perPixelManhattanThreshold'.
    /// </summary>
    /// <param name="imageThreshold">The maximal tolerated difference represented by a value between 0.0 and 1.0 scaled to 0 and 65535.</param>
    /// <param name="perPixelManhattanThreshold">Gets the threshold of the individual pixels before they accumulate towards the overall difference.</param>
    public TolerantImageComparer(float imageThreshold, int perPixelManhattanThreshold = 0)
    {
        Guard.MustBeGreaterThanOrEqualTo(imageThreshold, 0, nameof(imageThreshold));

        this.ImageThreshold = imageThreshold;
        this.PerPixelManhattanThreshold = perPixelManhattanThreshold;
    }

    /// <summary>
    /// <para>
    /// Gets the maximal tolerated difference represented by a value between 0.0 and 1.0 scaled to 0 and 65535.
    /// Examples of percentage differences on a single pixel:
    /// 1. PixelA = (65535,65535,65535,0) PixelB =(0,0,0,65535) leads to 100% difference on a single pixel
    /// 2. PixelA = (65535,65535,65535,0) PixelB =(65535,65535,65535,65535) leads to 25% difference on a single pixel
    /// 3. PixelA = (65535,65535,65535,0) PixelB =(32767,32767,32767,32767) leads to 50% difference on a single pixel
    /// </para>
    /// <para>
    /// The total differences is the sum of all pixel differences normalized by image dimensions!
    /// The individual distances are calculated using the Manhattan function:
    /// <see>
    ///     <cref>https://en.wikipedia.org/wiki/Taxicab_geometry</cref>
    /// </see>
    /// ImageThresholdInPercents = 1/255 =  257/65535 means that we allow one unit difference per channel on a 1x1 image
    /// ImageThresholdInPercents = 1/(100*100*255) = 257/(100*100*65535) means that we allow only one unit difference per channel on a 100x100 image
    /// </para>
    /// </summary>
    public float ImageThreshold { get; }

    /// <summary>
    /// Gets the threshold of the individual pixels before they accumulate towards the overall difference.
    /// Floating-point component differences are expressed in sixteen-bit units to retain existing threshold values.
    /// The value is the sum of the absolute component differences:
    /// <see>
    ///     <cref>https://en.wikipedia.org/wiki/Taxicab_geometry</cref>
    /// </see>
    /// </summary>
    public int PerPixelManhattanThreshold { get; }

    /// <inheritdoc />
    public override ImageSimilarityReport<TPixelA, TPixelB> CompareImagesOrFrames<TPixelA, TPixelB>(
        int index, ImageFrame<TPixelA> expected, ImageFrame<TPixelB> actual)
    {
        if (expected.Size != actual.Size)
        {
            throw new InvalidOperationException("Calling ImageComparer is invalid when dimensions mismatch!");
        }

        // Most comparisons pass. Sum the differences first without recording them; a lossy comparison of a large image can
        // otherwise record one entry for nearly every pixel. Only a failing comparison repeats the pass to record its differences.
        float totalDifference = this.SumDifferences(expected, actual, null);
        float normalizedDifference = totalDifference / (actual.Width * (float)actual.Height);
        normalizedDifference /= 4F * 65535F;

        // A non-finite difference must also fail; comparing only with '>' would silently accept NaN.
        if (normalizedDifference <= this.ImageThreshold)
        {
            return ImageSimilarityReport<TPixelA, TPixelB>.Empty;
        }

        List<PixelDifference> differences = [];
        this.SumDifferences(expected, actual, differences);
        return new ImageSimilarityReport<TPixelA, TPixelB>(index, expected, actual, differences, normalizedDifference);
    }

    /// <summary>
    /// Sums the pixel differences above the per-pixel threshold and optionally records each of them.
    /// </summary>
    /// <typeparam name="TPixelA">The expected pixel format.</typeparam>
    /// <typeparam name="TPixelB">The actual pixel format.</typeparam>
    /// <param name="expected">The expected frame.</param>
    /// <param name="actual">The actual frame with the same size.</param>
    /// <param name="differences">The list that receives each counted difference, or <see langword="null"/> to only sum them.</param>
    /// <returns>The total Manhattan difference in sixteen-bit component units.</returns>
    private float SumDifferences<TPixelA, TPixelB>(ImageFrame<TPixelA> expected, ImageFrame<TPixelB> actual, List<PixelDifference> differences)
        where TPixelA : unmanaged, IPixel<TPixelA>
        where TPixelB : unmanaged, IPixel<TPixelB>
    {
        int width = actual.Width;

        // Reuse floating-point rows so comparison does not quantize or clip the decoded components.
        RgbaVector[] aBuffer = new RgbaVector[width];
        RgbaVector[] bBuffer = new RgbaVector[width];
        Span<Vector4> aVectors = MemoryMarshal.Cast<RgbaVector, Vector4>(aBuffer.AsSpan());
        Span<Vector4> bVectors = MemoryMarshal.Cast<RgbaVector, Vector4>(bBuffer.AsSpan());

        float totalDifference = 0F;
        Buffer2D<TPixelA> expectedBuffer = expected.PixelBuffer;
        Buffer2D<TPixelB> actualBuffer = actual.PixelBuffer;
        bool associated = TPixelA.GetPixelTypeInfo().AlphaRepresentation == PixelAlphaRepresentation.Associated
            && TPixelB.GetPixelTypeInfo().AlphaRepresentation == PixelAlphaRepresentation.Associated;

        for (int y = 0; y < actual.Height; y++)
        {
            Span<TPixelA> aSpan = expectedBuffer.DangerousGetRowSpan(y);
            Span<TPixelB> bSpan = actualBuffer.DangerousGetRowSpan(y);

            if (associated)
            {
                // Compare stored RGB when both formats are associated. Unassociation would amplify differences at low alpha.
                PixelOperations<TPixelA>.Instance.ToVector4WithoutCompanding(
                    expected.Configuration,
                    aSpan,
                    aVectors,
                    PixelVectorRepresentation.AssociatedNormalized);

                PixelOperations<TPixelB>.Instance.ToVector4WithoutCompanding(
                    actual.Configuration,
                    bSpan,
                    bVectors,
                    PixelVectorRepresentation.AssociatedNormalized);
            }
            else
            {
                // Mixed alpha representations need straight RGB on both sides before their components can be compared.
                PixelOperations<TPixelA>.Instance.ToVector4WithoutCompanding(
                    expected.Configuration,
                    aSpan,
                    aVectors,
                    PixelVectorRepresentation.UnassociatedNormalized);

                PixelOperations<TPixelB>.Instance.ToVector4WithoutCompanding(
                    actual.Configuration,
                    bSpan,
                    bVectors,
                    PixelVectorRepresentation.UnassociatedNormalized);
            }

            for (int x = 0; x < width; x++)
            {
                // Equal infinities and matching NaNs have no difference; subtracting them would instead produce NaN.
                if (aBuffer[x] == bBuffer[x])
                {
                    continue;
                }

                float d = GetManhattanDistanceInRgbaSpace(aVectors[x], bVectors[x]);

                if (!(d <= this.PerPixelManhattanThreshold))
                {
                    differences?.Add(new PixelDifference(new Point(x, y), aBuffer[x], bBuffer[x]));
                    totalDifference += d;
                }
            }
        }

        return totalDifference;
    }

    /// <summary>
    /// Calculates the sum of absolute RGBA differences in sixteen-bit component units.
    /// </summary>
    /// <param name="a">The first floating-point pixel.</param>
    /// <param name="b">The second floating-point pixel.</param>
    /// <returns>The component distance, including fractional sixteen-bit codes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float GetManhattanDistanceInRgbaSpace(Vector4 a, Vector4 b)
    {
        // The threshold units are sixteen-bit units. One eight-bit code equals 257 sixteen-bit units.
        Vector4 delta = Vector4.Abs(a - b) * ushort.MaxValue;
        return delta.X + delta.Y + delta.Z + delta.W;
    }
}
