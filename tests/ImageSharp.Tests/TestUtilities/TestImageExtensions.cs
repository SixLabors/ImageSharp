// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors;
using SixLabors.ImageSharp.Tests.Memory;
using SixLabors.ImageSharp.Tests.TestUtilities.ImageComparison;

namespace SixLabors.ImageSharp.Tests;

/// <summary>
/// Saves, loads and compares test images through the shared test output and reference output folders.
/// </summary>
public static class TestImageExtensions
{
    /// <summary>
    /// Sets the alpha of every pixel to fully opaque and keeps the unassociated color.
    /// </summary>
    /// <param name="ctx">The image processing context.</param>
    public static void MakeOpaque(this IImageProcessingContext ctx) =>
        ctx.ApplyProcessor(new MakeOpaqueProcessor());

    /// <summary>
    /// Saves the image to the test output folder with invariant formatting of the output details.
    /// </summary>
    /// <param name="image">The image.</param>
    /// <param name="provider">The image provider.</param>
    /// <param name="testOutputDetails">The test parameters to add to the output file name.</param>
    /// <param name="extension">The output file extension.</param>
    /// <param name="appendPixelTypeToFileName">A value indicating whether to add the pixel type to the output file name.</param>
    /// <param name="appendSourceFileOrDescription">A value indicating whether to add the provider source to the output file name.</param>
    /// <param name="encoder">The encoder, or <see langword="null"/> to select the test encoder for the extension.</param>
    public static void DebugSave(
        this Image image,
        ITestImageProvider provider,
        FormattableString testOutputDetails,
        string extension = "png",
        bool appendPixelTypeToFileName = true,
        bool appendSourceFileOrDescription = true,
        IImageEncoder encoder = null)
        => image.DebugSave(
            provider,
            (object)testOutputDetails,
            extension,
            appendPixelTypeToFileName,
            appendSourceFileOrDescription,
            encoder);

    /// <summary>
    /// Saves the image to the test output folder.
    /// </summary>
    /// <param name="image">The image.</param>
    /// <param name="provider">The image provider.</param>
    /// <param name="testOutputDetails">The test parameters to add to the output file name.</param>
    /// <param name="extension">The output file extension.</param>
    /// <param name="appendPixelTypeToFileName">A value indicating whether to add the pixel type to the output file name.</param>
    /// <param name="appendSourceFileOrDescription">A value indicating whether to add the provider source to the output file name.</param>
    /// <param name="encoder">The encoder, or <see langword="null"/> to select the test encoder for the extension.</param>
    /// <returns>The input image.</returns>
    public static Image DebugSave(
        this Image image,
        ITestImageProvider provider,
        object testOutputDetails = null,
        string extension = "png",
        bool appendPixelTypeToFileName = true,
        bool appendSourceFileOrDescription = true,
        IImageEncoder encoder = null)
    {
        provider.Utility.SaveTestOutputFile(
            image,
            extension,
            encoder: encoder,
            testOutputDetails: testOutputDetails,
            appendPixelTypeToFileName: appendPixelTypeToFileName,
            appendSourceFileOrDescription: appendSourceFileOrDescription);
        return image;
    }

    /// <summary>
    /// Saves each selected frame of the image to its own file in the test output folder.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="image">The image.</param>
    /// <param name="provider">The image provider.</param>
    /// <param name="testOutputDetails">The test parameters to add to the output file names.</param>
    /// <param name="extension">The output file extension.</param>
    /// <param name="encoder">The encoder, or <see langword="null"/> to select the test encoder for the extension.</param>
    /// <param name="appendPixelTypeToFileName">A value indicating whether to add the pixel type to the output file names.</param>
    /// <param name="predicate">Selects the frames to save from the frame index and frame count, or <see langword="null"/> for all frames.</param>
    /// <returns>The input image.</returns>
    public static Image<TPixel> DebugSaveMultiFrame<TPixel>(
        this Image<TPixel> image,
        ITestImageProvider provider,
        object testOutputDetails = null,
        string extension = "png",
        IImageEncoder encoder = null,
        bool appendPixelTypeToFileName = true,
        Func<int, int, bool> predicate = null)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        provider.Utility.SaveTestOutputFileMultiFrame(
            image,
            extension,
            encoder: encoder,
            testOutputDetails: testOutputDetails,
            appendPixelTypeToFileName: appendPixelTypeToFileName,
            predicate: predicate);

        return image;
    }

    /// <summary>
    /// Compares the image with its reference output file with the default tolerance, with invariant formatting of the output details.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="image">The image to compare with the reference output.</param>
    /// <param name="provider">The image provider.</param>
    /// <param name="testOutputDetails">The test parameters in the reference file name.</param>
    /// <param name="extension">The reference file extension.</param>
    /// <param name="appendPixelTypeToFileName">A value indicating whether the reference file name contains the pixel type.</param>
    /// <param name="appendSourceFileOrDescription">A value indicating whether the reference file name contains the provider source.</param>
    /// <returns>The input image.</returns>
    public static Image<TPixel> CompareToReferenceOutput<TPixel>(
        this Image<TPixel> image,
        ITestImageProvider provider,
        FormattableString testOutputDetails,
        string extension = "png",
        bool appendPixelTypeToFileName = true,
        bool appendSourceFileOrDescription = true)
        where TPixel : unmanaged, IPixel<TPixel>
        => image.CompareToReferenceOutput(
            ImageComparer.Tolerant(),
            provider,
            testOutputDetails,
            extension,
            appendPixelTypeToFileName,
            appendSourceFileOrDescription);

    /// <summary>
    /// Compares the image with its reference output file with the default tolerance.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="image">The image to compare with the reference output.</param>
    /// <param name="provider">The image provider.</param>
    /// <param name="testOutputDetails">The test parameters in the reference file name.</param>
    /// <param name="extension">The reference file extension.</param>
    /// <param name="appendPixelTypeToFileName">A value indicating whether the reference file name contains the pixel type.</param>
    /// <param name="appendSourceFileOrDescription">A value indicating whether the reference file name contains the provider source.</param>
    /// <returns>The input image.</returns>
    public static Image<TPixel> CompareToReferenceOutput<TPixel>(
        this Image<TPixel> image,
        ITestImageProvider provider,
        object testOutputDetails = null,
        string extension = "png",
        bool appendPixelTypeToFileName = true,
        bool appendSourceFileOrDescription = true)
        where TPixel : unmanaged, IPixel<TPixel>
        => image.CompareToReferenceOutput(
            ImageComparer.Tolerant(),
            provider,
            testOutputDetails,
            extension,
            appendPixelTypeToFileName,
            appendSourceFileOrDescription);

    /// <summary>
    /// Compares the image with its reference output file, with invariant formatting of the output details.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="image">The image to compare with the reference output.</param>
    /// <param name="comparer">The comparer that sets the allowed difference.</param>
    /// <param name="provider">The image provider.</param>
    /// <param name="testOutputDetails">The test parameters in the reference file name.</param>
    /// <param name="extension">The reference file extension.</param>
    /// <param name="appendPixelTypeToFileName">A value indicating whether the reference file name contains the pixel type.</param>
    /// <returns>The input image.</returns>
    /// <exception cref="FileNotFoundException">The reference output file does not exist.</exception>
    /// <exception cref="ImageDimensionsMismatchException">The size of the image is not equal to the size of the reference image.</exception>
    /// <exception cref="ImagesSimilarityException">The frame count of the image is not equal to the frame count of the reference image.</exception>
    /// <exception cref="ImageDifferenceIsOverThresholdException">The difference of one or more frames is more than the comparer allows.</exception>
    public static Image<TPixel> CompareToReferenceOutput<TPixel>(
        this Image<TPixel> image,
        ImageComparer comparer,
        ITestImageProvider provider,
        FormattableString testOutputDetails,
        string extension = "png",
        bool appendPixelTypeToFileName = true)
        where TPixel : unmanaged, IPixel<TPixel>
        => image.CompareToReferenceOutput(
            comparer,
            provider,
            (object)testOutputDetails,
            extension,
            appendPixelTypeToFileName);

    /// <summary>
    /// Compares the image with its reference output file. The reference file has the name that <see cref="DebugSave"/> gives to the
    /// test output with the same arguments.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="image">The image to compare with the reference output.</param>
    /// <param name="comparer">The comparer that sets the allowed difference.</param>
    /// <param name="provider">The image provider.</param>
    /// <param name="testOutputDetails">The test parameters in the reference file name.</param>
    /// <param name="extension">The reference file extension.</param>
    /// <param name="appendPixelTypeToFileName">A value indicating whether the reference file name contains the pixel type.</param>
    /// <param name="appendSourceFileOrDescription">A value indicating whether the reference file name contains the provider source.</param>
    /// <param name="decoder">The reference decoder, or <see langword="null"/> to select it from the extension.</param>
    /// <returns>The input image.</returns>
    /// <exception cref="FileNotFoundException">The reference output file does not exist.</exception>
    /// <exception cref="ImageDimensionsMismatchException">The size of the image is not equal to the size of the reference image.</exception>
    /// <exception cref="ImagesSimilarityException">The frame count of the image is not equal to the frame count of the reference image.</exception>
    /// <exception cref="ImageDifferenceIsOverThresholdException">The difference of one or more frames is more than the comparer allows.</exception>
    public static Image<TPixel> CompareToReferenceOutput<TPixel>(
        this Image<TPixel> image,
        ImageComparer comparer,
        ITestImageProvider provider,
        object testOutputDetails = null,
        string extension = "png",
        bool appendPixelTypeToFileName = true,
        bool appendSourceFileOrDescription = true,
        IImageDecoder decoder = null)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> referenceImage = GetReferenceOutputImage<TPixel>(
            provider,
            testOutputDetails,
            extension,
            appendPixelTypeToFileName,
            appendSourceFileOrDescription,
            decoder))
        {
            comparer.VerifySimilarity(referenceImage, image);
        }

        return image;
    }

    /// <summary>
    /// Compares the root frame of the image with a single-frame reference output file, with invariant formatting of the output details.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="image">The image whose root frame is compared.</param>
    /// <param name="comparer">The comparer that sets the allowed difference.</param>
    /// <param name="provider">The image provider.</param>
    /// <param name="testOutputDetails">The test parameters in the reference file name.</param>
    /// <param name="extension">The reference file extension.</param>
    /// <param name="appendPixelTypeToFileName">A value indicating whether the reference file name contains the pixel type.</param>
    /// <param name="appendSourceFileOrDescription">A value indicating whether the reference file name contains the provider source.</param>
    /// <returns>The input image.</returns>
    public static Image<TPixel> CompareFirstFrameToReferenceOutput<TPixel>(
        this Image<TPixel> image,
        ImageComparer comparer,
        ITestImageProvider provider,
        FormattableString testOutputDetails,
        string extension = "png",
        bool appendPixelTypeToFileName = true,
        bool appendSourceFileOrDescription = true)
        where TPixel : unmanaged, IPixel<TPixel>
        => image.CompareFirstFrameToReferenceOutput(
            comparer,
            provider,
            (object)testOutputDetails,
            extension,
            appendPixelTypeToFileName,
            appendSourceFileOrDescription);

    /// <summary>
    /// Compares the root frame of the image with a single-frame reference output file.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="image">The image whose root frame is compared.</param>
    /// <param name="comparer">The comparer that sets the allowed difference.</param>
    /// <param name="provider">The image provider.</param>
    /// <param name="testOutputDetails">The test parameters in the reference file name.</param>
    /// <param name="extension">The reference file extension.</param>
    /// <param name="appendPixelTypeToFileName">A value indicating whether the reference file name contains the pixel type.</param>
    /// <param name="appendSourceFileOrDescription">A value indicating whether the reference file name contains the provider source.</param>
    /// <returns>The input image.</returns>
    public static Image<TPixel> CompareFirstFrameToReferenceOutput<TPixel>(
        this Image<TPixel> image,
        ImageComparer comparer,
        ITestImageProvider provider,
        object testOutputDetails = null,
        string extension = "png",
        bool appendPixelTypeToFileName = true,
        bool appendSourceFileOrDescription = true)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> referenceImage = GetReferenceOutputImage<TPixel>(
            provider,
            testOutputDetails,
            extension,
            appendPixelTypeToFileName,
            appendSourceFileOrDescription);

        comparer.VerifySimilarity(referenceImage, image, (index, _) => index == 0);

        return image;
    }

    /// <summary>
    /// Saves the selected frames to the test output folder, decodes the saved files with the reference decoder, and compares them
    /// with the reference output frames. This checks the encoded files, not only the image in memory.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="image">The image to save and compare.</param>
    /// <param name="provider">The image provider.</param>
    /// <param name="comparer">The comparer that sets the allowed difference.</param>
    /// <param name="testOutputDetails">The test parameters in the output and reference file names.</param>
    /// <param name="extension">The file extension.</param>
    /// <param name="encoder">The encoder, or <see langword="null"/> to select the test encoder for the extension.</param>
    /// <param name="appendPixelTypeToFileName">A value indicating whether the file names contain the pixel type.</param>
    /// <param name="predicate">Selects the frames from the frame index and frame count, or <see langword="null"/> for all frames.</param>
    /// <returns>The input image.</returns>
    public static Image<TPixel> CompareDebugOutputToReferenceOutputMultiFrame<TPixel>(
        this Image<TPixel> image,
        ITestImageProvider provider,
        ImageComparer comparer,
        object testOutputDetails = null,
        string extension = "png",
        IImageEncoder encoder = null,
        bool appendPixelTypeToFileName = true,
        Func<int, int, bool> predicate = null)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        (int Index, string FileName)[] debugFiles = provider.Utility.SaveTestOutputFileMultiFrame(
            image,
            extension,
            encoder,
            testOutputDetails,
            appendPixelTypeToFileName,
            predicate);

        using Image<TPixel> debugImage = LoadFrames<TPixel>(debugFiles);
        using Image<TPixel> referenceImage = GetReferenceOutputImageMultiFrame<TPixel>(
            provider,
            image.Frames.Count,
            testOutputDetails,
            extension,
            appendPixelTypeToFileName,
            predicate);

        comparer.VerifySimilarity(referenceImage, debugImage);

        return image;
    }

    /// <summary>
    /// Compares the selected frames of the image with the reference output frames. Each reference frame is in its own file.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="image">The image to compare.</param>
    /// <param name="provider">The image provider.</param>
    /// <param name="comparer">The comparer that sets the allowed difference.</param>
    /// <param name="testOutputDetails">The test parameters in the reference file names.</param>
    /// <param name="extension">The reference file extension.</param>
    /// <param name="appendPixelTypeToFileName">A value indicating whether the reference file names contain the pixel type.</param>
    /// <param name="predicate">Selects the frames from the frame index and frame count, or <see langword="null"/> for all frames.</param>
    /// <returns>The input image.</returns>
    public static Image<TPixel> CompareToReferenceOutputMultiFrame<TPixel>(
        this Image<TPixel> image,
        ITestImageProvider provider,
        ImageComparer comparer,
        object testOutputDetails = null,
        string extension = "png",
        bool appendPixelTypeToFileName = true,
        Func<int, int, bool> predicate = null)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> referenceImage = GetReferenceOutputImageMultiFrame<TPixel>(
            provider,
            image.Frames.Count,
            testOutputDetails,
            extension,
            appendPixelTypeToFileName,
            predicate);

        comparer.VerifySimilarity(referenceImage, image, predicate);

        return image;
    }

    /// <summary>
    /// Decodes the reference output file of the test case.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="provider">The image provider.</param>
    /// <param name="testOutputDetails">The test parameters in the reference file name.</param>
    /// <param name="extension">The reference file extension.</param>
    /// <param name="appendPixelTypeToFileName">A value indicating whether the reference file name contains the pixel type.</param>
    /// <param name="appendSourceFileOrDescription">A value indicating whether the reference file name contains the provider source.</param>
    /// <param name="decoder">The reference decoder, or <see langword="null"/> to select it from the extension.</param>
    /// <returns>The decoded reference image. The caller owns it.</returns>
    /// <exception cref="FileNotFoundException">The reference output file does not exist.</exception>
    public static Image<TPixel> GetReferenceOutputImage<TPixel>(
        this ITestImageProvider provider,
        object testOutputDetails = null,
        string extension = "png",
        bool appendPixelTypeToFileName = true,
        bool appendSourceFileOrDescription = true,
        IImageDecoder decoder = null)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        string referenceOutputFile = provider.Utility.GetReferenceOutputFileName(
            extension,
            testOutputDetails,
            appendPixelTypeToFileName,
            appendSourceFileOrDescription);

        if (!File.Exists(referenceOutputFile))
        {
            throw new FileNotFoundException("Reference output file missing: " + referenceOutputFile, referenceOutputFile);
        }

        decoder ??= TestEnvironment.GetReferenceDecoder(referenceOutputFile);

        using FileStream stream = File.OpenRead(referenceOutputFile);
        return decoder.Decode<TPixel>(DecoderOptions.Default, stream);
    }

    /// <summary>
    /// Decodes the selected reference output frames of the test case into one image. Each reference frame is in its own file.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="provider">The image provider.</param>
    /// <param name="frameCount">The frame count of the image under test.</param>
    /// <param name="testOutputDetails">The test parameters in the reference file names.</param>
    /// <param name="extension">The reference file extension.</param>
    /// <param name="appendPixelTypeToFileName">A value indicating whether the reference file names contain the pixel type.</param>
    /// <param name="predicate">Selects the frames from the frame index and frame count, or <see langword="null"/> for all frames.</param>
    /// <returns>The image with one frame for each selected reference file. The caller owns it.</returns>
    /// <exception cref="FileNotFoundException">A reference output file does not exist.</exception>
    public static Image<TPixel> GetReferenceOutputImageMultiFrame<TPixel>(
        this ITestImageProvider provider,
        int frameCount,
        object testOutputDetails = null,
        string extension = "png",
        bool appendPixelTypeToFileName = true,
        Func<int, int, bool> predicate = null)
        where TPixel : unmanaged, IPixel<TPixel>
        => LoadFrames<TPixel>(
        [
            .. provider.Utility.GetTestOutputFileNamesMultiFrame(frameCount, extension, testOutputDetails, appendPixelTypeToFileName, true, predicate)
                .Select(x => (x.Index, TestEnvironment.GetReferenceOutputFileName(x.FileName)))
        ]);

    /// <summary>
    /// Decodes one file for each frame into one image, in file order. The image decoded from the first file is the result.
    /// The root frame of each other file is copied into the result.
    /// </summary>
    /// <remarks>
    /// The debug output and the reference output use the same layout, so both comparisons load their frames here.
    /// Each file holds one frame, so the result has one frame for each file.
    /// <see cref="ImageFrameCollection{TPixel}.AddFrame(ImageFrame{TPixel})"/> copies the frame, so each other decoded image is
    /// disposed after the copy. When an exception occurs, the method disposes the result before it throws.
    /// </remarks>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="frameFiles">The frame files. The array must contain one or more files.</param>
    /// <returns>The image with one frame for each file. The caller owns it.</returns>
    /// <exception cref="FileNotFoundException">A frame file does not exist.</exception>
    private static Image<TPixel> LoadFrames<TPixel>((int Index, string FileName)[] frameFiles)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        IImageDecoder decoder = TestEnvironment.GetReferenceDecoder(frameFiles[0].FileName);
        Image<TPixel> result = null;

        try
        {
            foreach ((int _, string path) in frameFiles)
            {
                if (!File.Exists(path))
                {
                    throw new FileNotFoundException("Frame file missing: " + path, path);
                }

                using FileStream stream = File.OpenRead(path);
                Image<TPixel> frameImage = decoder.Decode<TPixel>(DecoderOptions.Default, stream);

                if (result is null)
                {
                    result = frameImage;
                }
                else
                {
                    using (frameImage)
                    {
                        result.Frames.AddFrame(frameImage.Frames.RootFrame);
                    }
                }
            }

            return result;
        }
        catch
        {
            result?.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Compares the pixels of the root frame of the image with the expected pixels. The pixels must be exactly equal.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="image">The image. The pixels of its root frame must be in one contiguous buffer.</param>
    /// <param name="expectedPixels">The expected pixels of the root frame in row-major order.</param>
    /// <returns>The input image.</returns>
    public static Image<TPixel> ComparePixelBufferTo<TPixel>(
        this Image<TPixel> image,
        Span<TPixel> expectedPixels)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        image.Frames.RootFrame.ComparePixelBufferTo(expectedPixels);

        return image;
    }

    /// <summary>
    /// Compares two buffers element by element. The elements must be exactly equal.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="expected">The expected elements.</param>
    /// <param name="actual">The actual elements.</param>
    public static void CompareBuffers<T>(Span<T> expected, Span<T> actual)
        where T : struct, IEquatable<T>
    {
        Assert.True(expected.Length == actual.Length, "Buffer sizes are not equal!");

        // Assert.True with an interpolated message builds the message for each element. Build the message only for the first difference.
        for (int i = 0; i < expected.Length; i++)
        {
            if (!expected[i].Equals(actual[i]))
            {
                Assert.Fail($"Buffers differ at position {i}! Expected: {expected[i]} | Actual: {actual[i]}");
            }
        }
    }

    /// <summary>
    /// Compares two 2D buffers element by element. The sizes and the elements must be exactly equal.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="expected">The expected buffer.</param>
    /// <param name="actual">The actual buffer.</param>
    public static void CompareBuffers<T>(Buffer2D<T> expected, Buffer2D<T> actual)
        where T : struct, IEquatable<T>
    {
        Assert.True(expected.Size == actual.Size, "Buffer sizes are not equal!");

        for (int y = 0; y < expected.Height; y++)
        {
            Span<T> expectedRow = expected.DangerousGetRowSpan(y);
            Span<T> actualRow = actual.DangerousGetRowSpan(y);
            for (int x = 0; x < expectedRow.Length; x++)
            {
                if (!expectedRow[x].Equals(actualRow[x]))
                {
                    Assert.Fail($"Buffers differ at position ({x},{y})! Expected: {expectedRow[x]} | Actual: {actualRow[x]}");
                }
            }
        }
    }

    /// <summary>
    /// Checks that each pixel in each frame is exactly equal to the expected pixel.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="image">The image. The pixels of each frame must be in one contiguous buffer.</param>
    /// <param name="expectedPixel">The expected pixel.</param>
    /// <returns>The input image.</returns>
    public static Image<TPixel> ComparePixelBufferTo<TPixel>(this Image<TPixel> image, TPixel expectedPixel)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        foreach (ImageFrame<TPixel> imageFrame in image.Frames)
        {
            imageFrame.ComparePixelBufferTo(expectedPixel);
        }

        return image;
    }

    /// <summary>
    /// Checks that each pixel in the frame is exactly equal to the expected pixel.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="imageFrame">The frame. Its pixels must be in one contiguous buffer.</param>
    /// <param name="expectedPixel">The expected pixel.</param>
    /// <returns>The input frame.</returns>
    public static ImageFrame<TPixel> ComparePixelBufferTo<TPixel>(this ImageFrame<TPixel> imageFrame, TPixel expectedPixel)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Assert.True(imageFrame.DangerousTryGetSinglePixelMemory(out Memory<TPixel> actualPixelMem));
        Span<TPixel> actualPixels = actualPixelMem.Span;

        for (int i = 0; i < actualPixels.Length; i++)
        {
            if (!expectedPixel.Equals(actualPixels[i]))
            {
                Assert.Fail($"Pixels are different on position {i}! Expected: {expectedPixel} | Actual: {actualPixels[i]}");
            }
        }

        return imageFrame;
    }

    /// <summary>
    /// Compares the pixels of a single-buffer frame with the expected pixels. The pixels must be exactly equal.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="image">The frame. Its pixels must be in one contiguous buffer.</param>
    /// <param name="expectedPixels">The expected pixels in row-major order.</param>
    /// <returns>The input frame.</returns>
    public static ImageFrame<TPixel> ComparePixelBufferTo<TPixel>(
        this ImageFrame<TPixel> image,
        Span<TPixel> expectedPixels)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Assert.True(image.DangerousTryGetSinglePixelMemory(out Memory<TPixel> actualMem));
        CompareBuffers(expectedPixels, actualMem.Span);

        return image;
    }

    /// <summary>
    /// Compares the image with the source file of a file provider, decoded by the reference decoder, with the default tolerance.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="image">The image to compare.</param>
    /// <param name="provider">The file provider.</param>
    /// <param name="referenceDecoder">The reference decoder, or <see langword="null"/> to select it from the file extension.</param>
    /// <returns>The input image.</returns>
    public static Image<TPixel> CompareToOriginal<TPixel>(
        this Image<TPixel> image,
        ITestImageProvider provider,
        IImageDecoder referenceDecoder = null)
        where TPixel : unmanaged, IPixel<TPixel>
        => CompareToOriginal(image, provider, ImageComparer.Tolerant(), referenceDecoder);

    /// <summary>
    /// Compares each frame of the image with the source file of a file provider, decoded by the reference decoder.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="image">The image to compare.</param>
    /// <param name="provider">The file provider.</param>
    /// <param name="comparer">The comparer that sets the allowed difference.</param>
    /// <param name="referenceDecoder">The reference decoder, or <see langword="null"/> to select it from the file extension.</param>
    /// <param name="referenceDecoderOptions">The reference decoder options, or <see langword="null"/> for the defaults.</param>
    /// <returns>The input image.</returns>
    /// <exception cref="InvalidOperationException">The provider is not a file provider.</exception>
    public static Image<TPixel> CompareToOriginal<TPixel>(
        this Image<TPixel> image,
        ITestImageProvider provider,
        ImageComparer comparer,
        IImageDecoder referenceDecoder = null,
        DecoderOptions referenceDecoderOptions = null)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        string path = TestImageProvider<TPixel>.GetFilePathOrNull(provider);
        if (path == null)
        {
            throw new InvalidOperationException("CompareToOriginal() works only with file providers!");
        }

        TestFile testFile = TestFile.Create(path);

        referenceDecoder ??= TestEnvironment.GetReferenceDecoder(path);

        using MemoryStream stream = new(testFile.Bytes);
        using Image<TPixel> original = referenceDecoder.Decode<TPixel>(referenceDecoderOptions ?? DecoderOptions.Default, stream);
        comparer.VerifySimilarity(original, image);

        return image;
    }

    /// <summary>
    /// Encodes the image to the test output folder, decodes the encoded file with the reference decoder, and compares the result
    /// with the image.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="image">The image to encode.</param>
    /// <param name="provider">The image provider.</param>
    /// <param name="extension">The output file extension.</param>
    /// <param name="testOutputDetails">The test parameters to add to the output file name.</param>
    /// <param name="encoder">The encoder under test.</param>
    /// <param name="customComparer">The comparer that sets the allowed difference, or <see langword="null"/> for an exact comparison.</param>
    /// <param name="appendPixelTypeToFileName">A value indicating whether to add the pixel type to the output file name.</param>
    /// <param name="referenceDecoder">The reference decoder, or <see langword="null"/> to select it from the extension.</param>
    /// <returns>The path to the encoded output file.</returns>
    internal static string VerifyEncoder<TPixel>(
        this Image<TPixel> image,
        ITestImageProvider provider,
        string extension,
        object testOutputDetails,
        IImageEncoder encoder,
        ImageComparer customComparer = null,
        bool appendPixelTypeToFileName = true,
        IImageDecoder referenceDecoder = null)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        string actualOutputFile = provider.Utility.SaveTestOutputFile(
            image,
            extension,
            encoder,
            testOutputDetails,
            appendPixelTypeToFileName);

        referenceDecoder ??= TestEnvironment.GetReferenceDecoder(actualOutputFile);

        using FileStream stream = File.OpenRead(actualOutputFile);
        using Image<TPixel> encodedImage = referenceDecoder.Decode<TPixel>(DecoderOptions.Default, stream);

        ImageComparer comparer = customComparer ?? ImageComparer.Exact;
        comparer.VerifySimilarity(encodedImage, image);

        return actualOutputFile;
    }

    /// <summary>
    /// Saves the image to a memory stream with the encoder, then loads the image from that stream with the default configuration.
    /// </summary>
    /// <param name="image">The image to encode.</param>
    /// <param name="encoder">The encoder to test.</param>
    /// <returns>The loaded image. The caller owns it.</returns>
    internal static Image RoundTripThroughEncoder(this Image image, IImageEncoder encoder)
    {
        using MemoryStream stream = new();
        image.Save(stream, encoder);
        stream.Position = 0;
        return Image.Load(stream);
    }

    /// <summary>
    /// Saves the image to a memory stream with the encoder, then loads the image from that stream with the default configuration.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format of the decoded image.</typeparam>
    /// <param name="image">The image to encode.</param>
    /// <param name="encoder">The encoder to test.</param>
    /// <returns>The loaded image. The caller owns it.</returns>
    internal static Image<TPixel> RoundTripThroughEncoder<TPixel>(this Image image, IImageEncoder encoder)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using MemoryStream stream = new();
        image.Save(stream, encoder);
        stream.Position = 0;
        return Image.Load<TPixel>(stream);
    }

    /// <summary>
    /// Sets a <see cref="TestMemoryAllocator"/> on the provider configuration, so that a test can limit the buffer capacity.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="provider">The image provider.</param>
    /// <returns>The object that sets the capacity limit.</returns>
    internal static AllocatorBufferCapacityConfigurator LimitAllocatorBufferCapacity<TPixel>(
        this TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TestMemoryAllocator allocator = new();
        provider.Configuration.MemoryAllocator = allocator;
        return new AllocatorBufferCapacityConfigurator(allocator, Unsafe.SizeOf<TPixel>());
    }

    /// <summary>
    /// Sets the alpha of every pixel to fully opaque.
    /// </summary>
    private class MakeOpaqueProcessor : IImageProcessor
    {
        /// <inheritdoc/>
        public IImageProcessor<TPixel> CreatePixelSpecificProcessor<TPixel>(Configuration configuration, Image<TPixel> source, Rectangle sourceRectangle)
            where TPixel : unmanaged, IPixel<TPixel>
            => new MakeOpaqueProcessor<TPixel>(configuration, source, sourceRectangle);
    }

    /// <summary>
    /// Sets the alpha of every pixel to fully opaque for one pixel format.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    private class MakeOpaqueProcessor<TPixel> : ImageProcessor<TPixel>
        where TPixel : unmanaged, IPixel<TPixel>
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="MakeOpaqueProcessor{TPixel}"/> class.
        /// </summary>
        /// <param name="configuration">The configuration.</param>
        /// <param name="source">The source image.</param>
        /// <param name="sourceRectangle">The area to change.</param>
        public MakeOpaqueProcessor(Configuration configuration, Image<TPixel> source, Rectangle sourceRectangle)
            : base(configuration, source, sourceRectangle)
        {
        }

        /// <inheritdoc/>
        protected override void OnFrameApply(ImageFrame<TPixel> source)
        {
            Rectangle sourceRectangle = this.SourceRectangle;
            Configuration configuration = this.Configuration;

            RowOperation operation = new(configuration, sourceRectangle, source.PixelBuffer);

            ParallelRowIterator.IterateRowIntervals<RowOperation, Vector4>(
                configuration,
                sourceRectangle,
                in operation);
        }

        /// <summary>
        /// Sets the alpha of the pixels in a range of rows.
        /// </summary>
        private readonly struct RowOperation : IRowIntervalOperation<Vector4>
        {
            private readonly Configuration configuration;
            private readonly Rectangle bounds;
            private readonly Buffer2D<TPixel> source;

            /// <summary>
            /// Initializes a new instance of the <see cref="RowOperation"/> struct.
            /// </summary>
            /// <param name="configuration">The configuration.</param>
            /// <param name="bounds">The area to change.</param>
            /// <param name="source">The pixel buffer to change.</param>
            public RowOperation(Configuration configuration, Rectangle bounds, Buffer2D<TPixel> source)
            {
                this.configuration = configuration;
                this.bounds = bounds;
                this.source = source;
            }

            /// <inheritdoc/>
            public int GetRequiredBufferLength(Rectangle bounds)
                => bounds.Width;

            /// <inheritdoc/>
            public void Invoke(in RowInterval rows, Span<Vector4> span)
            {
                for (int y = rows.Min; y < rows.Max; y++)
                {
                    Span<TPixel> rowSpan = this.source.DangerousGetRowSpan(y).Slice(this.bounds.Left, this.bounds.Width);
                    PixelOperations<TPixel>.Instance.ToVector4(this.configuration, rowSpan, span, PixelVectorRepresentation.UnassociatedNormalized);

                    for (int i = 0; i < span.Length; i++)
                    {
                        ref Vector4 v = ref span[i];
                        v.W = 1F;
                    }

                    // Changing opacity must operate on logical RGB. The representation-aware bulk conversion prevents associated
                    // formats from retaining the darker RGB values that belonged to the old alpha.
                    PixelOperations<TPixel>.Instance.FromVector4(this.configuration, span, rowSpan, PixelVectorRepresentation.UnassociatedNormalized);
                }
            }
        }
    }
}

/// <summary>
/// Sets the buffer capacity limit of a <see cref="TestMemoryAllocator"/>.
/// </summary>
internal class AllocatorBufferCapacityConfigurator
{
    private readonly TestMemoryAllocator allocator;
    private readonly int pixelSizeInBytes;

    /// <summary>
    /// Initializes a new instance of the <see cref="AllocatorBufferCapacityConfigurator"/> class.
    /// </summary>
    /// <param name="allocator">The allocator to limit.</param>
    /// <param name="pixelSizeInBytes">The size of one pixel in bytes.</param>
    public AllocatorBufferCapacityConfigurator(TestMemoryAllocator allocator, int pixelSizeInBytes)
    {
        this.allocator = allocator;
        this.pixelSizeInBytes = pixelSizeInBytes;
    }

    /// <summary>
    /// Sets the maximum buffer capacity in bytes.
    /// </summary>
    /// <param name="totalBytes">The capacity in bytes.</param>
    public void InBytes(int totalBytes) => this.allocator.BufferCapacityInBytes = totalBytes;

    /// <summary>
    /// Sets the maximum buffer capacity in pixels.
    /// </summary>
    /// <param name="totalPixels">The capacity in pixels.</param>
    public void InPixels(int totalPixels) => this.InBytes(totalPixels * this.pixelSizeInBytes);

    /// <summary>
    /// Set the maximum buffer capacity to bytesSqrt^2 bytes.
    /// </summary>
    public void InBytesSqrt(int bytesSqrt) => this.InBytes(bytesSqrt * bytesSqrt);

    /// <summary>
    /// Set the maximum buffer capacity to pixelsSqrt^2 x sizeof(TPixel) bytes.
    /// </summary>
    public void InPixelsSqrt(int pixelsSqrt) => this.InPixels(pixelsSqrt * pixelsSqrt);
}
