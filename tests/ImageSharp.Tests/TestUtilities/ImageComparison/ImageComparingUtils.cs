// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.InteropServices;
using ImageMagick;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Tests.TestUtilities.ImageComparison;

public static class ImageComparingUtils
{
    /// <summary>
    /// Decodes the source file of a file provider with Magick.NET and compares the result with the image.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="provider">The file provider.</param>
    /// <param name="image">The image to compare.</param>
    /// <param name="useExactComparer">
    /// A value indicating whether to use <see cref="ImageComparer.Exact"/>. When <see langword="false"/>, the method uses a tolerant comparer.
    /// </param>
    /// <param name="compareTolerance">The image threshold of the tolerant comparer.</param>
    /// <exception cref="InvalidOperationException">The provider is not a file provider.</exception>
    /// <exception cref="ImagesSimilarityException">
    /// The size or the frame count of the images is not equal, or the pixel difference is more than the comparer allows.
    /// </exception>
    public static void CompareWithReferenceDecoder<TPixel>(
        TestImageProvider<TPixel> provider,
        Image<TPixel> image,
        bool useExactComparer = true,
        float compareTolerance = 0.01f)
        where TPixel : unmanaged, ImageSharp.PixelFormats.IPixel<TPixel>
    {
        string path = TestImageProvider<TPixel>.GetFilePathOrNull(provider)
            ?? throw new InvalidOperationException("CompareWithReferenceDecoder() works only with file providers!");

        TestFile testFile = TestFile.Create(path);
        using Image<Rgba32> magickImage = DecodeWithMagick<Rgba32>(new FileInfo(testFile.FullPath));
        if (useExactComparer)
        {
            ImageComparer.Exact.VerifySimilarity(magickImage, image);
        }
        else
        {
            ImageComparer.Tolerant(compareTolerance).VerifySimilarity(magickImage, image);
        }
    }

    public static Image<TPixel> DecodeWithMagick<TPixel>(FileInfo fileInfo)
        where TPixel : unmanaged, ImageSharp.PixelFormats.IPixel<TPixel>
    {
        Configuration configuration = Configuration.Default.Clone();
        configuration.PreferContiguousImageBuffers = true;
        using MagickImage magickImage = new(fileInfo);
        magickImage.AutoOrient();
        Image<TPixel> result = new(configuration, (int)magickImage.Width, (int)magickImage.Height);

        Assert.True(result.DangerousTryGetSinglePixelMemory(out Memory<TPixel> resultPixels));

        using (IUnsafePixelCollection<float> pixels = magickImage.GetPixelsUnsafe())
        {
            byte[] data = pixels.ToByteArray(PixelMapping.RGBA);

            PixelOperations<TPixel>.Instance.From(
                configuration,
                MemoryMarshal.Cast<byte, Rgba32>(data)[..resultPixels.Length],
                resultPixels.Span);
        }

        return result;
    }
}
