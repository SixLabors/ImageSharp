// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Tests.TestUtilities.ImageComparison;

/// <summary>
/// Compares scaled RGBA components. Two associated formats are compared using their stored associated components;
/// other pairs are compared using unassociated components.
/// </summary>
public abstract class ImageComparer
{
    public static ImageComparer Exact { get; } = Tolerant(0, 0);

    /// <summary>
    /// Returns an instance of <see cref="TolerantImageComparer"/>.
    /// Individual manhattan pixel difference is only added to total image difference when the individual difference is over 'perPixelManhattanThreshold'.
    /// </summary>
    /// <returns>A ImageComparer instance.</returns>
    public static ImageComparer Tolerant(
        float imageThreshold = TolerantImageComparer.DefaultImageThreshold,
        int perPixelManhattanThreshold = 0) =>
        new TolerantImageComparer(imageThreshold, perPixelManhattanThreshold);

    /// <summary>
    /// Returns Tolerant(imageThresholdInPercents/100)
    /// </summary>
    /// <returns>A ImageComparer instance.</returns>
    public static ImageComparer TolerantPercentage(float imageThresholdInPercents, int perPixelManhattanThreshold = 0)
        => Tolerant(imageThresholdInPercents / 100F, perPixelManhattanThreshold);

    public abstract ImageSimilarityReport<TPixelA, TPixelB> CompareImagesOrFrames<TPixelA, TPixelB>(
        int index,
        ImageFrame<TPixelA> expected,
        ImageFrame<TPixelB> actual)
        where TPixelA : unmanaged, IPixel<TPixelA>
        where TPixelB : unmanaged, IPixel<TPixelB>;
}

public static class ImageComparerExtensions
{
    public static ImageSimilarityReport<TPixelA, TPixelB> CompareImagesOrFrames<TPixelA, TPixelB>(
        this ImageComparer comparer,
        Image<TPixelA> expected,
        Image<TPixelB> actual)
        where TPixelA : unmanaged, IPixel<TPixelA>
        where TPixelB : unmanaged, IPixel<TPixelB> => comparer.CompareImagesOrFrames(0, expected.Frames.RootFrame, actual.Frames.RootFrame);

    /// <summary>
    /// Compares each selected frame of the actual image with the next frame of the expected image.
    /// </summary>
    /// <typeparam name="TPixelA">The pixel format of the expected image.</typeparam>
    /// <typeparam name="TPixelB">The pixel format of the actual image.</typeparam>
    /// <param name="comparer">The comparer that sets the allowed difference.</param>
    /// <param name="expected">The expected image. It holds one frame for each selected frame of the actual image, in the same order.</param>
    /// <param name="actual">The actual image.</param>
    /// <param name="predicate">
    /// Selects the frames of the actual image from the frame index and frame count, or <see langword="null"/> for all frames.
    /// </param>
    /// <returns>
    /// One report for each compared frame that the comparer does not accept. The report index is the frame index in the actual image.
    /// </returns>
    /// <exception cref="ImagesSimilarityException">
    /// The frame count of the expected image is not equal to the count of selected frames of the actual image.
    /// </exception>
    public static IEnumerable<ImageSimilarityReport<TPixelA, TPixelB>> CompareImages<TPixelA, TPixelB>(
        this ImageComparer comparer,
        Image<TPixelA> expected,
        Image<TPixelB> actual,
        Func<int, int, bool> predicate = null)
        where TPixelA : unmanaged, IPixel<TPixelA>
        where TPixelB : unmanaged, IPixel<TPixelB>
    {
        List<ImageSimilarityReport<TPixelA, TPixelB>> result = [];

        int expectedFrameCount = actual.Frames.Count;
        if (predicate != null)
        {
            expectedFrameCount = 0;
            for (int i = 0; i < actual.Frames.Count; i++)
            {
                if (predicate(i, actual.Frames.Count))
                {
                    expectedFrameCount++;
                }
            }
        }

        if (expected.Frames.Count != expectedFrameCount)
        {
            throw new ImagesSimilarityException("Frame count does not match!");
        }

        // The expected image holds only the selected frames of the actual image, in the same order. The predicate selects
        // frames by their index in the actual image, so walk the actual frames and pair each selected frame with the next
        // expected frame. The report carries the index of the actual frame.
        int expectedIndex = 0;
        for (int i = 0; i < actual.Frames.Count; i++)
        {
            if (predicate != null && !predicate(i, actual.Frames.Count))
            {
                continue;
            }

            ImageSimilarityReport<TPixelA, TPixelB> report = comparer.CompareImagesOrFrames(i, expected.Frames[expectedIndex], actual.Frames[i]);
            expectedIndex++;

            if (!report.IsEmpty)
            {
                result.Add(report);
            }
        }

        return result;
    }

    /// <summary>
    /// Checks that the size of the images is equal, and that each selected frame of the actual image is similar to the next frame
    /// of the expected image.
    /// </summary>
    /// <typeparam name="TPixelA">The pixel format of the expected image.</typeparam>
    /// <typeparam name="TPixelB">The pixel format of the actual image.</typeparam>
    /// <param name="comparer">The comparer that sets the allowed difference.</param>
    /// <param name="expected">The expected image. It holds one frame for each selected frame of the actual image, in the same order.</param>
    /// <param name="actual">The actual image.</param>
    /// <param name="predicate">
    /// Selects the frames of the actual image from the frame index and frame count, or <see langword="null"/> for all frames.
    /// </param>
    /// <exception cref="ImageDimensionsMismatchException">The size of the images is not equal.</exception>
    /// <exception cref="ImagesSimilarityException">
    /// The frame count of the expected image is not equal to the count of selected frames of the actual image.
    /// </exception>
    /// <exception cref="ImageDifferenceIsOverThresholdException">The comparer does not accept one or more compared frames.</exception>
    public static void VerifySimilarity<TPixelA, TPixelB>(
        this ImageComparer comparer,
        Image<TPixelA> expected,
        Image<TPixelB> actual,
        Func<int, int, bool> predicate = null)
        where TPixelA : unmanaged, IPixel<TPixelA>
        where TPixelB : unmanaged, IPixel<TPixelB>
    {
        if (expected.Size != actual.Size)
        {
            throw new ImageDimensionsMismatchException(expected.Size, actual.Size);
        }

        IEnumerable<ImageSimilarityReport> reports = comparer.CompareImages(expected, actual, predicate);
        if (reports.Any())
        {
            throw new ImageDifferenceIsOverThresholdException(reports);
        }
    }

    public static void VerifySimilarityIgnoreRegion<TPixelA, TPixelB>(
        this ImageComparer comparer,
        Image<TPixelA> expected,
        Image<TPixelB> actual,
        Rectangle ignoredRegion)
        where TPixelA : unmanaged, IPixel<TPixelA>
        where TPixelB : unmanaged, IPixel<TPixelB>
    {
        if (expected.Size != actual.Size)
        {
            throw new ImageDimensionsMismatchException(expected.Size, actual.Size);
        }

        IEnumerable<ImageSimilarityReport<TPixelA, TPixelB>> reports = comparer.CompareImages(expected, actual);
        if (reports.Any())
        {
            List<ImageSimilarityReport<TPixelA, TPixelB>> cleanedReports = new(reports.Count());
            foreach (ImageSimilarityReport<TPixelA, TPixelB> r in reports)
            {
                IEnumerable<PixelDifference> outsideChanges = r.Differences.Where(
                    x =>
                    !(ignoredRegion.X <= x.Position.X
                    && x.Position.X <= ignoredRegion.Right
                    && ignoredRegion.Y <= x.Position.Y
                    && x.Position.Y <= ignoredRegion.Bottom));

                if (outsideChanges.Any())
                {
                    cleanedReports.Add(new ImageSimilarityReport<TPixelA, TPixelB>(r.Index, r.ExpectedImage, r.ActualImage, outsideChanges, null));
                }
            }

            if (cleanedReports.Count > 0)
            {
                throw new ImageDifferenceIsOverThresholdException(cleanedReports);
            }
        }
    }
}
