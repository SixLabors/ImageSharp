// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Exr;
using SixLabors.ImageSharp.Formats.Exr.Constants;
using SixLabors.ImageSharp.Formats.Jxl;
using SixLabors.ImageSharp.Formats.Jxl.Components.Decoder;
using SixLabors.ImageSharp.IO;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.Metadata.Profiles.Cicp;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Tests.Memory;
using SixLabors.ImageSharp.Tests.TestUtilities;
using SixLabors.ImageSharp.Tests.TestUtilities.ImageComparison;
using SixLabors.ImageSharp.Tests.TestUtilities.ReferenceCodecs;

namespace SixLabors.ImageSharp.Tests.Formats.Jxl;

[Trait("Format", "Jxl")]
[ValidateDisposedMemoryAllocations]
public class JxlEncoderTests
{
    /// <summary>
    /// Checks default encoding from decoded color formats and retains or omits stored orientation as requested.
    /// </summary>
    /// <param name="provider">The original JPEG, palette or oriented JPEG XL input.</param>
    /// <param name="skipMetadata">Whether to omit ancillary metadata and its orientation.</param>
    /// <param name="orientation">The expected displayed orientation in the output header.</param>
    [Theory]
    [WithFile(TestImages.Jpeg.Baseline.Jpeg420Small, PixelTypes.Rgba32, false, ExifOrientationMode.TopLeft)]
    [WithFile(TestImages.Jpeg.Baseline.Ycck, PixelTypes.Rgba32, false, ExifOrientationMode.TopLeft)]
    [WithFile(TestImages.Gif.StaticNontransparent, PixelTypes.Rgba32, false, ExifOrientationMode.TopLeft)]
    [WithFile(TestImages.Png.PalettedFourColor, PixelTypes.Rgba32, false, ExifOrientationMode.TopLeft)]
    [WithFile(TestImages.Jxl.Orientation6, PixelTypes.Rgba32, false, ExifOrientationMode.RightTop)]
    [WithFile(TestImages.Jxl.Orientation6, PixelTypes.Rgba32, true, ExifOrientationMode.TopLeft)]
    public void EncodeDecodedFormatsMatchesNativePixels(TestImageProvider<Rgba32> provider, bool skipMetadata, ushort orientation)
        => ValidateDecodedFormatPixels(provider, skipMetadata, orientation);

    /// <summary>
    /// Checks compact RGB and grayscale encodings, RGB input written as luminance, and ICC-defined Other output against native output
    /// through the public encoder.
    /// </summary>
    /// <param name="provider">The original reference pixels decoded by libjxl.</param>
    /// <param name="encoding">
    /// The color description selected for encoding. The value "luminance" writes the sRGB input as one sRGB luminance component.
    /// The value "other" writes the input through the stored ICC profile.
    /// </param>
    /// <param name="distance">Zero for lossless modular output or positive for lossy VarDCT output.</param>
    [Theory]
    [WithFile(TestImages.Jxl.LosslessFloat, PixelTypes.RgbaVector, "p3", 0F)]
    [WithFile(TestImages.Jxl.LosslessFloat, PixelTypes.RgbaVector, "rec2020", 0F)]
    [WithFile(TestImages.Jxl.LosslessFloat, PixelTypes.RgbaVector, "pq", 0F)]
    [WithFile(TestImages.Jxl.LosslessFloat, PixelTypes.RgbaVector, "hlg", 0F)]
    [WithFile(TestImages.Jxl.LosslessFloat, PixelTypes.RgbaVector, "linear", 0F)]
    [WithFile(TestImages.Jxl.LosslessFloat, PixelTypes.RgbaVector, "custom", 0F)]
    [WithFile(TestImages.Jxl.GrayscalePatches, PixelTypes.RgbaVector, "gray", 0F)]
    [WithFile(TestImages.Jxl.Bicycles, PixelTypes.RgbaVector, "luminance", 0F)]
    [WithFile(TestImages.Jxl.Bicycles, PixelTypes.RgbaVector, "luminance", 1F)]
    [WithFile(TestImages.Jxl.LosslessFloat, PixelTypes.RgbaVector, "luminance", 1F)]
    [WithFile(TestImages.Jxl.WithIcc, PixelTypes.RgbaVector, "other", 0F)]
    public void EncodeCompactColorMatchesNativePixels(TestImageProvider<RgbaVector> provider, string encoding, float distance)
        => ValidateCompactColorPixels(provider, encoding, distance);

    /// <summary>
    /// Checks supplied extra-channel samples, spatial resolution and source ownership against native encoding.
    /// </summary>
    /// <param name="provider">The stored input decoded by libjxl.</param>
    /// <param name="type">The extra-channel type.</param>
    /// <param name="shift">The base-two reduction in sample dimensions.</param>
    /// <param name="bits">The stored sample precision.</param>
    /// <param name="exponentBits">The stored floating-point exponent width, or zero for integers.</param>
    /// <param name="progressive">Whether the managed file uses two passes.</param>
    /// <param name="associated">Whether the supplied primary alpha associates the image color components.</param>
    /// <param name="multiple">Whether to supply a second channel with different native sample values.</param>
    /// <param name="distance">Zero for lossless modular output or positive for lossy VarDCT output.</param>
    [Theory]
    [WithFile(TestImages.Jxl.PermutedSections, PixelTypes.Rgb24, JxlExtraChannelType.Depth, 0, 8, 0, false, false, false, 0F)]
    [WithFile(TestImages.Jxl.PermutedSections, PixelTypes.Rgb24, JxlExtraChannelType.Depth, 0, 8, 0, false, false, true, 0F)]
    [WithFile(TestImages.Jxl.OddSizeUpsampling, PixelTypes.Rgb24, JxlExtraChannelType.SpotColor, 1, 16, 0, true, false, false, 0F)]
    [WithFile(TestImages.Jxl.OddSizeUpsampling, PixelTypes.Rgb24, JxlExtraChannelType.SelectionMask, 2, 12, 0, false, false, false, 0F)]
    [WithFile(TestImages.Jxl.OddSizeUpsampling, PixelTypes.Rgb24, JxlExtraChannelType.ColorFilterArray, 3, 16, 0, true, false, false, 0F)]
    [WithFile(TestImages.Jxl.OddSizeUpsampling, PixelTypes.Rgb24, JxlExtraChannelType.Thermal, 1, 16, 5, false, false, false, 0F)]
    [WithFile(TestImages.Jxl.Dice, PixelTypes.Rgb24, JxlExtraChannelType.Optional, 2, 24, 0, true, false, false, 0F)]
    [WithFile(TestImages.Jxl.OddSizeUpsampling, PixelTypes.Rgb24, JxlExtraChannelType.Alpha, 1, 16, 0, false, true, false, 0F)]
    [WithFile(TestImages.Jxl.OddSizeUpsampling, PixelTypes.Rgb24, JxlExtraChannelType.Alpha, 3, 32, 8, true, false, false, 0F)]
    [WithFile(TestImages.Jxl.OddSizeUpsampling, PixelTypes.Rgb24, JxlExtraChannelType.Black, 0, 8, 0, false, false, false, 0F)]
    [WithFile(TestImages.Jxl.OddSizeUpsampling, PixelTypes.Rgb24, JxlExtraChannelType.Black, 2, 16, 0, true, false, false, 0F)]
    [WithFile(TestImages.Jxl.PermutedSections, PixelTypes.Rgb24, JxlExtraChannelType.Depth, 0, 8, 0, true, false, true, 1F)]
    [WithFile(TestImages.Jxl.OddSizeUpsampling, PixelTypes.Rgb24, JxlExtraChannelType.SelectionMask, 2, 12, 0, true, false, false, 1F)]
    [WithFile(TestImages.Jxl.OddSizeUpsampling, PixelTypes.Rgb24, JxlExtraChannelType.ColorFilterArray, 3, 16, 0, true, false, false, 1F)]
    [WithFile(TestImages.Jxl.OddSizeUpsampling, PixelTypes.Rgb24, JxlExtraChannelType.Thermal, 1, 16, 5, false, false, false, 1F)]
    [WithFile(TestImages.Jxl.OddSizeUpsampling, PixelTypes.Rgb24, JxlExtraChannelType.Alpha, 1, 16, 0, false, true, false, 1F)]
    public void EncodeExtraChannelsMatchNativePixels(
        TestImageProvider<Rgb24> provider,
        JxlExtraChannelType type,
        int shift,
        int bits,
        int exponentBits,
        bool progressive,
        bool associated,
        bool multiple,
        float distance)
        => ValidateExtraChannelPixels(provider, type, (byte)shift, (byte)bits, (byte)exponentBits, progressive, associated, multiple, distance);

    /// <summary>
    /// Encodes native reference pixels through Image.Save and checks native and managed reconstruction.
    /// </summary>
    /// <typeparam name="TPixel">The source and comparison pixel type.</typeparam>
    /// <param name="provider">The stored reference image.</param>
    /// <param name="bits">The declared sample precision.</param>
    /// <param name="progressive">Whether to split the encoded components across two resolution passes.</param>
    /// <param name="effort">
    /// The encoding effort. Each step of the libjxl effort ladder changes the entropy coding: the fast lossless mode at 1, ANS from 2,
    /// run copies and the hybrid integer search from 5, greedy copies and the best clustering at 8, and optimal copies from 9.
    /// </param>
    [Theory]
    [WithFile(TestImages.Jxl.Bicycles, PixelTypes.Rgba32 | PixelTypes.L8, 8, false, 7)]
    [WithFile(TestImages.Jxl.LosslessFloat, PixelTypes.Rgba64 | PixelTypes.L16, 16, false, 7)]
    [WithFile(TestImages.Jxl.LosslessFloat, PixelTypes.RgbaVector, 32, false, 7)]
    [WithFile(TestImages.Jxl.Bicycles, PixelTypes.Rgba32, 12, false, 7)]
    [WithFile(TestImages.Jxl.Bicycles, PixelTypes.Rgba32, 24, false, 7)]
    [WithFile(TestImages.Jxl.LosslessFloat, PixelTypes.Rgba32, 24, false, 7)]
    [WithFile(TestImages.Jxl.LosslessFloat, PixelTypes.Rgba32, 31, false, 7)]
    [WithFile(TestImages.Jxl.Dice, PixelTypes.Rgba32, 8, false, 7)]
    [WithFile(TestImages.Jxl.PermutedSections, PixelTypes.Rgb24, 8, false, 7)]
    [WithFile(TestImages.Jxl.OddSizeUpsampling, PixelTypes.Rgba32 | PixelTypes.L8, 8, true, 7)]
    [WithFile(TestImages.Jxl.PermutedSections, PixelTypes.Rgb24, 8, true, 7)]
    [WithFile(TestImages.Jxl.PermutedSections, PixelTypes.Rgba64, 16, true, 7)]
    [WithFile(TestImages.Jxl.PermutedSections, PixelTypes.L16, 16, false, 7)]
    [WithFile(TestImages.Jxl.PermutedSections, PixelTypes.RgbaVector, 32, false, 7)]
    [WithFile(TestImages.Jxl.LosslessFloat, PixelTypes.RgbaVector, 32, true, 7)]
    [WithFile(TestImages.Jxl.LosslessFloat, PixelTypes.Rgba32, 31, true, 7)]
    [WithFile(TestImages.Jxl.Dice, PixelTypes.Rgba32, 8, false, 1)]
    [WithFile(TestImages.Jxl.Dice, PixelTypes.Rgba32, 8, false, 2)]
    [WithFile(TestImages.Jxl.Dice, PixelTypes.Rgba32, 8, false, 5)]
    [WithFile(TestImages.Jxl.Dice, PixelTypes.Rgba32, 8, false, 8)]
    [WithFile(TestImages.Jxl.Dice, PixelTypes.Rgba32, 8, false, 9)]
    [WithFile(TestImages.Jxl.PermutedSections, PixelTypes.Rgb24, 8, true, 2)]
    [WithFile(TestImages.Jxl.PermutedSections, PixelTypes.Rgb24, 8, true, 10)]
    [WithFile(TestImages.Jxl.LosslessFloat, PixelTypes.RgbaVector, 32, false, 9)]
    [WithFile(TestImages.Jxl.Patches, PixelTypes.Rgba32, 8, false, 5)]
    [WithFile(TestImages.Jxl.GrayscalePatches, PixelTypes.Rgba32 | PixelTypes.L8, 8, false, 5)]
    [WithFile(TestImages.Jxl.GrayscalePatches, PixelTypes.Rgba64, 16, true, 7)]
    public void EncodeLosslessMatchesNativePixels<TPixel>(TestImageProvider<TPixel> provider, int bits, bool progressive, int effort)
        where TPixel : unmanaged, IPixel<TPixel>
        => PixelTests<TPixel>.ValidateEncodedPixels(provider, bits, progressive, effort);

    /// <summary>
    /// Checks native reconstruction of lossy XYB output and partial coding groups.
    /// </summary>
    /// <remarks>
    /// The progressive and bike images have more than one DC group, so the encoder codes the frame one DC group at a time. A distance of
    /// 10 and up halves the frame size. The dice image has alpha. Both encoders smooth the color of its transparent pixels.
    /// </remarks>
    /// <param name="provider">The original native pixel input.</param>
    /// <param name="distance">The requested reconstruction distance.</param>
    /// <param name="progressive">Whether to split the AC frequencies across three progressive passes.</param>
    /// <param name="bufferCapacity">
    /// The allocator segment capacity used only during encoding. A limited capacity holds the longest channel row: the transform row of
    /// the AC metadata, with one 4-byte value for each transform of a DC group. The capacity allows one transform for each block of the
    /// largest DC group, rounded up to 256 bytes.
    /// </param>
    /// <param name="effort">
    /// The encoding effort. The AC tokens use prefix codes with at most 4 clusters at efforts 1 and 2, and ANS from 3. From 9 they use the
    /// best clustering and the hybrid integer search, and run copies when the frame has one DC group.
    /// </param>
    /// <param name="tolerance">
    /// The largest total difference from the expected pixels. It covers the largest difference measured on Windows x64 and on the
    /// Linux and macOS CI runners. The rows are not bit-exact with libjxl, because float rounding differs. At effort 4 and higher,
    /// each DC value rounds against the weighted predictor, so a value at a rounding boundary can round the other way. That changes
    /// the predictions of the next values and the later block decisions. Dice at distance 10 and effort 10 matched libjxl exactly,
    /// so it uses the limit of dice at distance 10 and effort 7.
    /// </param>
    [Theory]
    [WithFile(TestImages.Jxl.Bicycles, PixelTypes.RgbaVector, 1F, false, int.MaxValue, 7, 0.000004F)]
    [WithFile(TestImages.Jxl.Bicycles, PixelTypes.RgbaVector, .01F, false, int.MaxValue, 7, 0.000056F)]
    [WithFile(TestImages.Jxl.Bicycles, PixelTypes.RgbaVector, 3F, false, int.MaxValue, 7, 0.000186F)]
    [WithFile(TestImages.Jxl.LosslessFloat, PixelTypes.RgbaVector, 1F, false, int.MaxValue, 7, 0.00011F)]
    [WithFile(TestImages.Jxl.LosslessFloat, PixelTypes.RgbaVector, 3F, false, int.MaxValue, 7, 0.000008F)]
    [WithFile(TestImages.Jxl.Bicycles, PixelTypes.RgbaVector, 1F, true, int.MaxValue, 7, 0.000004F)]
    [WithFile(TestImages.Jxl.LosslessFloat, PixelTypes.RgbaVector, 1F, true, int.MaxValue, 7, 0.00011F)]
    [WithFile(TestImages.Jxl.Dice, PixelTypes.RgbaVector, 1F, false, 30208, 7, 0.000034F)]
    [WithFile(TestImages.Jxl.Dice, PixelTypes.RgbaVector, 1F, true, 30208, 7, 0.000034F)]
    [WithFile(TestImages.Jxl.PermutedSections, PixelTypes.RgbaVector, 1F, false, 135168, 7, 0.000015F)]
    [WithFile(TestImages.Jxl.Dice, PixelTypes.RgbaVector, 1F, false, int.MaxValue, 1, 0.000003F)]
    [WithFile(TestImages.Jxl.Dice, PixelTypes.RgbaVector, 1F, false, int.MaxValue, 3, 0.000003F)]
    [WithFile(TestImages.Jxl.Dice, PixelTypes.RgbaVector, 1F, true, int.MaxValue, 3, 0.000003F)]
    [WithFile(TestImages.Jxl.Dice, PixelTypes.RgbaVector, 1F, false, int.MaxValue, 4, 0.00007F)]
    [WithFile(TestImages.Jxl.Dice, PixelTypes.RgbaVector, 1F, false, int.MaxValue, 5, 0.000054F)]
    [WithFile(TestImages.Jxl.Dice, PixelTypes.RgbaVector, 1F, false, int.MaxValue, 6, 0.000045F)]
    [WithFile(TestImages.Jxl.Dice, PixelTypes.RgbaVector, 1F, false, int.MaxValue, 8, 0.000078F)]
    [WithFile(TestImages.Jxl.Dice, PixelTypes.RgbaVector, 1F, false, int.MaxValue, 9, 0.000061F)]
    [WithFile(TestImages.Jxl.Dice, PixelTypes.RgbaVector, 1F, true, 30208, 10, 0.000061F)]
    [WithFile(TestImages.Jxl.Patches, PixelTypes.RgbaVector, 1F, false, int.MaxValue, 7, 0.0000008F)]
    [WithFile(TestImages.Jxl.Patches, PixelTypes.RgbaVector, 3F, false, int.MaxValue, 7, 0.000002F)]
    [WithFile(TestImages.Jxl.Patches, PixelTypes.RgbaVector, 3F, false, int.MaxValue, 8, 0.000002F)]
    [WithFile(TestImages.Jxl.GrayscalePatchesVarDct, PixelTypes.RgbaVector, 3F, false, int.MaxValue, 7, 0.000001F)]
    [WithFile(TestImages.Jxl.SpotColor, PixelTypes.RgbaVector, 3F, false, int.MaxValue, 7, 0.0003F)]
    [WithFile(TestImages.Jxl.ProgressiveCrop, PixelTypes.RgbaVector, 1F, false, int.MaxValue, 7, 0.000311F)]
    [WithFile(TestImages.Jxl.Bike, PixelTypes.RgbaVector, 1F, false, int.MaxValue, 3, 0.000002F)]
    [WithFile(TestImages.Jxl.Dice, PixelTypes.RgbaVector, 10F, false, int.MaxValue, 7, 0.0000023F)]
    [WithFile(TestImages.Jxl.Dice, PixelTypes.RgbaVector, 10F, false, int.MaxValue, 10, 0.0000023F)]
    public void EncodeLossyMatchesNativePixels(
        TestImageProvider<RgbaVector> provider,
        float distance,
        bool progressive,
        int bufferCapacity,
        int effort,
        float tolerance)
        => ValidateLossyPixels(provider, distance, progressive, bufferCapacity, effort, tolerance);

    /// <summary>
    /// Checks binary16 rounding against native output and checks other float layouts with both decoders through the public encoder.
    /// </summary>
    /// <param name="provider">The original floating-point reference image.</param>
    /// <param name="bits">The declared sample precision.</param>
    /// <param name="exponentBits">The declared exponent precision.</param>
    [Theory]
    [WithFile(TestImages.Jxl.LosslessFloat, PixelTypes.RgbaVector, 16, 5)]
    [WithFile(TestImages.Jxl.LosslessFloat, PixelTypes.RgbaVector, 24, 8)]
    [WithFile(TestImages.Jxl.LosslessFloat, PixelTypes.RgbaVector, 16, 6)]
    public void EncodeFloatingPointMatchesNativePixels(TestImageProvider<RgbaVector> provider, int bits, int exponentBits)
        => ValidateFloatingPointPixels(provider, (byte)bits, (byte)exponentBits);

    /// <summary>
    /// Checks integer output bounds for native extended RGB pixels through the public encoder.
    /// </summary>
    /// <param name="provider">The original reference image with negative and extended RGB samples.</param>
    /// <param name="bits">The declared integer precision.</param>
    [Theory]
    [WithFile(TestImages.Jxl.SpotColor, PixelTypes.RgbaVector, 8)]
    [WithFile(TestImages.Jxl.SpotColor, PixelTypes.RgbaVector, 31)]
    public void EncodeIntegerBoundsMatchesNativePixels(TestImageProvider<RgbaVector> provider, int bits)
        => ValidateIntegerBounds(provider, (byte)bits);

    /// <summary>
    /// Checks that retained XYB metadata does not change the source pixel layout during lossless encoding.
    /// </summary>
    /// <param name="provider">The original XYB reference image.</param>
    [Theory]
    [WithFile(TestImages.Jxl.Bicycles, PixelTypes.Rgba32)]
    public void EncodeDecodedXybMatchesNativePixels(TestImageProvider<Rgba32> provider)
    {
        provider.Configuration = new(new JxlConfigurationModule());
        DecoderOptions options = new(provider.Configuration) { MaxFrames = 1, ColorProfileHandling = ColorProfileHandling.Convert, SkipMetadata = true };

        TestFile input = TestFile.Create(provider.SourceFileOrDescription);
        using MemoryStream inputStream = new(input.Bytes, false);
        ImageInfo info = Image.Identify(options, inputStream);

        using Image<Rgba32> source = provider.GetImage(LibJxlReferenceDecoder.Instance, options);
        source.Metadata.SetFormatMetadata(JxlFormat.Instance, info.Metadata.GetFormatMetadata(JxlFormat.Instance).DeepClone());
        JxlMetadata metadata = source.Metadata.GetFormatMetadata(JxlFormat.Instance);
        JxlColorType colorType = metadata.ColorType;
        JxlEncoder encoder = new() { TransparentColorMode = TransparentColorMode.Preserve, SkipMetadata = true };
        string path = provider.Utility.SaveTestOutputFile(source, "jxl", encoder);

        using FileStream stream = File.OpenRead(path);
        using Image<Rgba32> native = LibJxlReferenceDecoder.Instance.Decode<Rgba32>(options, stream);

        Assert.Equal(JxlColorType.Xyb, colorType);
        ImageComparer.Exact.VerifySimilarity(source, native);
        Assert.Equal(colorType, metadata.ColorType);
    }

    /// <summary>
    /// Checks the default transparent color mode: lossless output stores fully transparent pixels as zero, as WebP does.
    /// </summary>
    [Fact]
    public void EncodeLosslessClearsTransparentColorsByDefault()
    {
        Configuration configuration = new(new JxlConfigurationModule());
        DecoderOptions options = new(configuration) { SkipMetadata = true };

        // The right half is transparent but has color. The default mode must clear it and keep the opaque half exact.
        Rectangle transparent = new(128, 0, 128, 256);
        using Image<Rgba32> source = new(configuration, 256, 256, new Rgba32(20, 120, 220, 255));
        source.Frames.RootFrame.PixelBuffer.GetRegion(transparent).Fill(new Rgba32(200, 40, 90, 0));
        using Image<Rgba32> expected = source.Clone();
        expected.Frames.RootFrame.PixelBuffer.GetRegion(transparent).Fill(default);

        JxlEncoder encoder = new() { Distance = 0F, SkipMetadata = true };
        Assert.Equal(TransparentColorMode.Clear, encoder.TransparentColorMode);

        using MemoryStream stream = new();
        source.Save(stream, encoder);
        stream.Position = 0;
        using Image<Rgba32> actual = Image.Load<Rgba32>(options, stream);
        stream.Position = 0;
        using Image<Rgba32> native = LibJxlReferenceDecoder.Instance.Decode<Rgba32>(options, stream);

        ImageComparer.Exact.VerifySimilarity(expected, actual);
        ImageComparer.Exact.VerifySimilarity(expected, native);
    }

    /// <summary>
    /// Checks profile retention and the existing SkipMetadata contract with original reference profiles.
    /// </summary>
    /// <typeparam name="TPixel">The native source pixel type and its alpha representation.</typeparam>
    /// <param name="provider">The original profile-bearing image.</param>
    /// <param name="skipMetadata">Whether to omit ancillary metadata.</param>
    /// <param name="associated">Whether the caller selects associated alpha for the encoded components.</param>
    /// <param name="requiresIcc">Whether the stored input must supply an ICC profile for this case.</param>
    [Theory]
    [WithFile(TestImages.Jxl.WithIcc, PixelTypes.RgbaVector, false, false, true)]
    [WithFile(TestImages.Jxl.Exif, PixelTypes.RgbaVector, false, false, false)]
    [WithFile(TestImages.Jxl.Exif, PixelTypes.RgbaVector, true, false, false)]
    [WithFile(TestImages.Jxl.LinearRgbaWithIcc, PixelTypes.RgbaVectorP, false, true, true)]
    public void EncodeRetainsProfiles<TPixel>(TestImageProvider<TPixel> provider, bool skipMetadata, bool associated, bool requiresIcc)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        provider.Configuration = new(new JxlConfigurationModule());
        DecoderOptions options = new(provider.Configuration) { MaxFrames = 1, ColorProfileHandling = ColorProfileHandling.Preserve };

        TestFile input = TestFile.Create(provider.SourceFileOrDescription);
        using MemoryStream inputStream = new(input.Bytes, false);
        ImageInfo info = Image.Identify(options, inputStream);

        if (requiresIcc)
        {
            Assert.NotNull(info.Metadata.IccProfile);
        }

        using Image<TPixel> source = provider.GetImage(LibJxlReferenceDecoder.Instance, options);
        source.Metadata.SetFormatMetadata(JxlFormat.Instance, info.Metadata.GetFormatMetadata(JxlFormat.Instance).DeepClone());
        source.Metadata.IccProfile = info.Metadata.IccProfile;
        source.Metadata.ExifProfile = info.Metadata.ExifProfile;
        source.Metadata.XmpProfile = info.Metadata.XmpProfile;

        if (associated)
        {
            JxlMetadata metadata = source.Metadata.GetFormatMetadata(JxlFormat.Instance);

            // The caller selects associated float alpha. The associated pixel type also removes undefined
            // hidden RGB at zero alpha from the comparison, through the normal pixel conversion contract.
            metadata.ExtraChannels.Clear();
            metadata.ExtraChannels.Add(new JxlExtraChannelMetadata(
                JxlExtraChannelType.Alpha,
                new JxlBitDepth(32, 8),
                PixelAlphaRepresentation.Associated));
        }

        JxlEncoder encoder = new() { BitDepth = new JxlBitDepth(32, 8), TransparentColorMode = TransparentColorMode.Preserve, SkipMetadata = skipMetadata };
        string path = provider.Utility.SaveTestOutputFile(
            source, "jxl", encoder, testOutputDetails: FormattableString.Invariant($"{skipMetadata}_{associated}_{requiresIcc}"));

        using Image<TPixel> actual = Image.Load<TPixel>(options, path);
        using FileStream stream = File.OpenRead(path);
        using Image<TPixel> native = LibJxlReferenceDecoder.Instance.Decode<TPixel>(options, stream);

        ImageComparer.Tolerant(0.0000053F).VerifySimilarity(native, actual);
        ImageComparer.Tolerant(0.0000053F).VerifySimilarity(source, native);

        if (source.Metadata.IccProfile is not null)
        {
            Assert.Equal(source.Metadata.IccProfile.ToByteArray(), Assert.IsType<IccProfile>(actual.Metadata.IccProfile).ToByteArray());
        }

        if (skipMetadata)
        {
            Assert.Null(actual.Metadata.ExifProfile);
            Assert.Null(actual.Metadata.XmpProfile);
        }
        else
        {
            Assert.Equal(source.Metadata.ExifProfile?.ToByteArray(), actual.Metadata.ExifProfile?.ToByteArray());
            Assert.Equal(source.Metadata.XmpProfile?.Data, actual.Metadata.XmpProfile?.Data);
        }
    }

    /// <summary>
    /// Checks native acceptance and retained CMYK metadata with separate color, black and alpha precisions.
    /// </summary>
    /// <param name="provider">The original CMYK profile and native displayed pixels.</param>
    [Theory]
    [WithFile(TestImages.Jxl.CmykLayers, PixelTypes.RgbaVector)]
    public void EncodeCmykRetainsIndependentChannelPrecisions(TestImageProvider<RgbaVector> provider)
    {
        provider.Configuration = new(new JxlConfigurationModule());
        DecoderOptions options = new(provider.Configuration) { MaxFrames = 1, ColorProfileHandling = ColorProfileHandling.Preserve };
        TestFile input = TestFile.Create(provider.SourceFileOrDescription);
        using MemoryStream inputStream = new(input.Bytes, false);
        ImageInfo info = Image.Identify(options, inputStream);
        IccProfile profile = Assert.IsType<IccProfile>(info.Metadata.IccProfile);

        using Image<RgbaVector> source = provider.GetImage(LibJxlReferenceDecoder.Instance, options);
        source.Metadata.IccProfile = profile;
        JxlMetadata metadata = source.Metadata.GetFormatMetadata(JxlFormat.Instance);
        metadata.BitDepth = new JxlBitDepth(32, 8);
        metadata.ExtraChannels.Add(new JxlExtraChannelMetadata(JxlExtraChannelType.Black, new JxlBitDepth(16, 0), PixelAlphaRepresentation.None));
        metadata.ExtraChannels.Add(new JxlExtraChannelMetadata(JxlExtraChannelType.Alpha, new JxlBitDepth(8, 0), PixelAlphaRepresentation.Unassociated));
        JxlEncoder encoder = new() { SkipMetadata = true };
        string path = provider.Utility.SaveTestOutputFile(source, "jxl", encoder);

        using Image<RgbaVector> actual = Image.Load<RgbaVector>(options, path);
        using FileStream stream = File.OpenRead(path);

        // The native CMYK pixel comparison remains disabled for the profile-scale error in
        // https://github.com/libjxl/libjxl/issues/5113. Native decoding must still accept the complete emitted file.
        using Image<RgbaVector> native = LibJxlReferenceDecoder.Instance.Decode<RgbaVector>(options, stream);

        Assert.Equal(profile.ToByteArray(), Assert.IsType<IccProfile>(actual.Metadata.IccProfile).ToByteArray());
        JxlMetadata encoded = actual.Metadata.GetFormatMetadata(JxlFormat.Instance);
        Assert.Equal(new JxlBitDepth(32, 8), encoded.BitDepth);
        Assert.Collection(
            encoded.ExtraChannels,
            black =>
            {
                Assert.Equal(JxlExtraChannelType.Black, black.Type);
                Assert.Equal(new JxlBitDepth(16, 0), black.BitDepth);
            },
            alpha =>
            {
                Assert.Equal(JxlExtraChannelType.Alpha, alpha.Type);
                Assert.Equal(new JxlBitDepth(8, 0), alpha.BitDepth);
                Assert.Equal(PixelAlphaRepresentation.Unassociated, alpha.AlphaRepresentation);
            });
    }

    /// <summary>
    /// Checks the pixels and exact positive delays of original animation frames after a full-canvas encoding.
    /// </summary>
    /// <param name="provider">The original animation reference.</param>
    /// <param name="distance">Zero for lossless modular output or positive for lossy VarDCT output.</param>
    /// <param name="progressive">Whether the frame uses progressive passes.</param>
    [Theory]
    [WithFile(TestImages.Jxl.CroppedTrafficLight, PixelTypes.Rgba32, 0F, false)]
    [WithFile(TestImages.Jxl.CroppedTrafficLightLongDuration, PixelTypes.Rgba32, 0F, false)]
    [WithFile(TestImages.Jxl.AnimationIcos4d, PixelTypes.Rgba32, 0F, false)]
    [WithFile(TestImages.Jxl.AnimationNewtonsCradle, PixelTypes.Rgba32, 1F, true)]
    [WithFile(TestImages.Jxl.AnimationNewtonsCradle, PixelTypes.Rgba32, 1F, false)]
    public void EncodeAnimationMatchesNativePixels(TestImageProvider<Rgba32> provider, float distance, bool progressive)
        => ValidateAnimationPixels(provider, distance, progressive);

    /// <summary>
    /// Checks that zero-delay source frames remain displayed without changing their source metadata.
    /// </summary>
    /// <param name="provider">The original animation that supplies two distinct canvases.</param>
    [Theory]
    [WithFile(TestImages.Jxl.CroppedTrafficLight, PixelTypes.Rgba32)]
    public void EncodeZeroDelayAnimationMatchesNativePixels(TestImageProvider<Rgba32> provider)
    {
        provider.Configuration = new(new JxlConfigurationModule());
        DecoderOptions options = new(provider.Configuration) { MaxFrames = 2, ColorProfileHandling = ColorProfileHandling.Convert, SkipMetadata = true };

        using Image<Rgba32> source = provider.GetImage(LibJxlReferenceDecoder.Instance, options);

        foreach (ImageFrame<Rgba32> frame in source.Frames)
        {
            frame.Metadata.GetFormatMetadata(JxlFormat.Instance).FrameDelay = new LongRational(0, 1);
        }

        JxlEncoder encoder = new()
        {
            ColorType = JxlColorType.Rgb,
            BitDepth = new JxlBitDepth(8, 0),
            TransparentColorMode = TransparentColorMode.Preserve,
            SkipMetadata = true
        };

        string path = provider.Utility.SaveTestOutputFile(source, "jxl", encoder);

        using Image<Rgba32> actual = Image.Load<Rgba32>(options, path);
        using FileStream stream = File.OpenRead(path);
        using Image<Rgba32> native = LibJxlReferenceDecoder.Instance.Decode<Rgba32>(options, stream);

        Assert.Equal(2, source.Frames.Count);
        ImageComparer.Exact.VerifySimilarity(source, native);
        ImageComparer.Exact.VerifySimilarity(source, actual);

        // JPEG XL hides a non-final zero-duration frame. A positive encoded duration must keep the
        // first source canvas displayed; the final canvas can retain a zero duration.
        LongRational firstDelay = actual.Frames[0].Metadata.GetFormatMetadata(JxlFormat.Instance).FrameDelay;
        Assert.True(firstDelay.Numerator > 0);
        Assert.True(firstDelay.Denominator > 0);
        Assert.Equal(new LongRational(0, 1), actual.Frames[1].Metadata.GetFormatMetadata(JxlFormat.Instance).FrameDelay);

        foreach (ImageFrame<Rgba32> frame in source.Frames)
        {
            Assert.Equal(new LongRational(0, 1), frame.Metadata.GetFormatMetadata(JxlFormat.Instance).FrameDelay);
        }
    }

    /// <summary>
    /// Checks that encoding uses zero for negative and indeterminate durations without changing source metadata.
    /// </summary>
    /// <param name="provider">The stored animation that supplies two frames.</param>
    /// <param name="numerator">The stored duration numerator.</param>
    /// <param name="denominator">The stored duration denominator.</param>
    [Theory]
    [WithFile(TestImages.Jxl.CroppedTrafficLight, PixelTypes.Rgba32, 0L, 0L)]
    [WithFile(TestImages.Jxl.CroppedTrafficLight, PixelTypes.Rgba32, -1L, 0L)]
    [WithFile(TestImages.Jxl.CroppedTrafficLight, PixelTypes.Rgba32, -1L, 1L)]
    [WithFile(TestImages.Jxl.CroppedTrafficLight, PixelTypes.Rgba32, 1L, -1L)]
    public void EncodeAnimationNormalizesSpecialDelays(TestImageProvider<Rgba32> provider, long numerator, long denominator)
    {
        provider.Configuration = new(new JxlConfigurationModule());
        DecoderOptions options = new(provider.Configuration) { MaxFrames = 2, ColorProfileHandling = ColorProfileHandling.Convert, SkipMetadata = true };
        using Image<Rgba32> source = provider.GetImage(LibJxlReferenceDecoder.Instance, options);
        LongRational delay = new(numerator, denominator);
        source.Frames[1].Metadata.GetJxlMetadata().FrameDelay = delay;
        JxlEncoder encoder = new() { ColorType = JxlColorType.Rgb, Distance = 0F, SkipMetadata = true };
        using MemoryStream stream = new();
        source.Save(stream, encoder);
        stream.Position = 0;
        using Image<Rgba32> actual = Image.Load<Rgba32>(options, stream);
        stream.Position = 0;
        using Image<Rgba32> native = LibJxlReferenceDecoder.Instance.Decode<Rgba32>(options, stream);

        Assert.Equal(new LongRational(0, 1), actual.Frames[1].Metadata.GetJxlMetadata().FrameDelay);
        Assert.Equal(delay, source.Frames[1].Metadata.GetJxlMetadata().FrameDelay);
        Assert.Equal(source.Frames.Count, native.Frames.Count);
    }

    /// <summary>
    /// Checks that equivalent positive fractions retain their duration and leave source metadata unchanged.
    /// </summary>
    /// <param name="provider">The stored animation that supplies two frames.</param>
    /// <param name="numerator">The original signed duration numerator.</param>
    /// <param name="denominator">The original signed duration denominator.</param>
    /// <param name="expectedDenominator">The denominator of the expected duration with numerator one.</param>
    [Theory]
    [WithFile(TestImages.Jxl.CroppedTrafficLight, PixelTypes.Rgba32, 1L, 2L, 2L)]
    [WithFile(TestImages.Jxl.CroppedTrafficLight, PixelTypes.Rgba32, -1L, -2L, 2L)]
    [WithFile(TestImages.Jxl.CroppedTrafficLight, PixelTypes.Rgba32, long.MinValue, long.MinValue, 1L)]
    public void EncodeAnimationRetainsEquivalentDelays(TestImageProvider<Rgba32> provider, long numerator, long denominator, long expectedDenominator)
    {
        provider.Configuration = new(new JxlConfigurationModule());
        DecoderOptions options = new(provider.Configuration) { MaxFrames = 2, ColorProfileHandling = ColorProfileHandling.Convert, SkipMetadata = true };
        using Image<Rgba32> source = provider.GetImage(LibJxlReferenceDecoder.Instance, options);
        LongRational delay = new(numerator, denominator);

        foreach (ImageFrame<Rgba32> frame in source.Frames)
        {
            frame.Metadata.GetJxlMetadata().FrameDelay = delay;
        }

        JxlEncoder encoder = new() { ColorType = JxlColorType.Rgb, Distance = 0F, SkipMetadata = true };
        using MemoryStream stream = new();
        source.Save(stream, encoder);
        stream.Position = 0;
        using Image<Rgba32> actual = Image.Load<Rgba32>(options, stream);
        stream.Position = 0;
        using Image<Rgba32> native = LibJxlReferenceDecoder.Instance.Decode<Rgba32>(options, stream);

        Assert.Equal(source.Frames.Count, actual.Frames.Count);
        Assert.Equal(source.Frames.Count, native.Frames.Count);

        for (int i = 0; i < source.Frames.Count; i++)
        {
            Assert.Equal(new LongRational(1, expectedDenominator), actual.Frames[i].Metadata.GetJxlMetadata().FrameDelay);
            Assert.Equal(delay, source.Frames[i].Metadata.GetJxlMetadata().FrameDelay);
        }
    }

    /// <summary>
    /// Checks that a displayed zero-delay frame cannot erase the clock used for a saturated long duration.
    /// </summary>
    /// <param name="provider">The stored animation that supplies two frames.</param>
    [Theory]
    [WithFile(TestImages.Jxl.CroppedTrafficLight, PixelTypes.Rgba32)]
    public void EncodeAnimationRetainsClockForSaturatedAndZeroDelays(TestImageProvider<Rgba32> provider)
    {
        provider.Configuration = new(new JxlConfigurationModule());
        DecoderOptions options = new(provider.Configuration) { MaxFrames = 2, ColorProfileHandling = ColorProfileHandling.Convert, SkipMetadata = true };
        using Image<Rgba32> source = provider.GetImage(LibJxlReferenceDecoder.Instance, options);
        source.Frames[0].Metadata.GetJxlMetadata().FrameDelay = new LongRational(long.MaxValue, 1);
        source.Frames[1].Metadata.GetJxlMetadata().FrameDelay = new LongRational(0, 1);
        JxlEncoder encoder = new() { ColorType = JxlColorType.Rgb, Distance = 0F, SkipMetadata = true };
        using MemoryStream stream = new();
        source.Save(stream, encoder);
        stream.Position = 0;
        using Image<Rgba32> actual = Image.Load<Rgba32>(options, stream);
        stream.Position = 0;
        using Image<Rgba32> native = LibJxlReferenceDecoder.Instance.Decode<Rgba32>(options, stream);

        // A uint duration at the slowest allowed clock, one tick per 1024 seconds, defines the encoded maximum.
        LongRational maximum = new((long)uint.MaxValue * 1024, 1);
        Assert.Equal(maximum, actual.Frames[0].Metadata.GetJxlMetadata().FrameDelay);
        Assert.Equal(new LongRational(0, 1), actual.Frames[1].Metadata.GetJxlMetadata().FrameDelay);
        Assert.Equal(new LongRational(long.MaxValue, 1), source.Frames[0].Metadata.GetJxlMetadata().FrameDelay);
        Assert.Equal(source.Frames.Count, native.Frames.Count);
    }

    /// <summary>
    /// Checks that each animation frame decodes as the source frame after each disposal mode of the frame before it.
    /// </summary>
    /// <param name="disposal">The disposal mode of the second frame.</param>
    [Theory]
    [InlineData(FrameDisposalMode.DoNotDispose)]
    [InlineData(FrameDisposalMode.RestoreToPrevious)]
    [InlineData(FrameDisposalMode.RestoreToBackground)]
    public void EncodeAnimationMatchesSourceAfterEachDisposal(FrameDisposalMode disposal)
    {
        Configuration configuration = new(new JxlConfigurationModule());
        DecoderOptions options = new(configuration) { SkipMetadata = true };
        Rectangle rightHalf = new(128, 0, 128, 256);
        Rectangle square = new(32, 32, 64, 64);

        // The first frame is red. The second frame makes the right half blue.
        using Image<Rgba32> source = new(configuration, 256, 256, Color.Red.ToPixel<Rgba32>());
        using Image<Rgba32> second = new(configuration, 256, 256, Color.Red.ToPixel<Rgba32>());
        second.Frames.RootFrame.PixelBuffer.GetRegion(rightHalf).Fill(Color.Blue.ToPixel<Rgba32>());
        ImageFrame<Rgba32> secondFrame = source.Frames.AddFrame(second.Frames.RootFrame);
        secondFrame.Metadata.GetJxlMetadata().BlendMode = FrameBlendMode.Over;
        secondFrame.Metadata.GetJxlMetadata().DisposalMode = disposal;

        // The third frame is the second frame with a green square. Its right half is the same as in the second frame. After a
        // restore to the previous frame, the decoder builds the third frame on the red first frame, so the encoder must write the
        // blue right half again.
        using Image<Rgba32> third = second.Clone();
        third.Frames.RootFrame.PixelBuffer.GetRegion(square).Fill(Color.Green.ToPixel<Rgba32>());
        source.Frames.AddFrame(third.Frames.RootFrame).Metadata.GetJxlMetadata().BlendMode = FrameBlendMode.Over;

        foreach (ImageFrame<Rgba32> frame in source.Frames)
        {
            frame.Metadata.GetJxlMetadata().FrameDelay = new LongRational(1, 10);
        }

        using MemoryStream stream = new();
        source.Save(stream, new JxlEncoder { Distance = 0F, SkipMetadata = true });
        stream.Position = 0;
        using Image<Rgba32> actual = Image.Load<Rgba32>(options, stream);
        stream.Position = 0;
        using Image<Rgba32> native = LibJxlReferenceDecoder.Instance.Decode<Rgba32>(options, stream);

        Assert.Equal(source.Frames.Count, actual.Frames.Count);
        Assert.Equal(source.Frames.Count, native.Frames.Count);
        ImageComparer.Exact.VerifySimilarity(source, actual);
        ImageComparer.Exact.VerifySimilarity(source, native);
    }

    /// <summary>
    /// Checks the frame index box: it lists the first frame and the keyframes, with the times and frame counts to the next listed frame.
    /// </summary>
    [Fact]
    public void EncodeFrameIndexListsKeyframes()
    {
        Configuration configuration = new(new JxlConfigurationModule());

        // The second frame changes a square, so it is cropped and is not a keyframe. The third frame replaces the whole canvas.
        using Image<Rgba32> source = new(configuration, 256, 256, new Rgba32(255, 0, 0, 255));
        using Image<Rgba32> second = new(configuration, 256, 256, new Rgba32(255, 0, 0, 255));
        second.Frames.RootFrame.PixelBuffer.GetRegion(new Rectangle(32, 32, 64, 64)).Fill(new Rgba32(0, 255, 0, 255));
        source.Frames.AddFrame(second.Frames.RootFrame);
        using Image<Rgba32> third = new(configuration, 256, 256, new Rgba32(0, 0, 255, 255));
        source.Frames.AddFrame(third.Frames.RootFrame);

        source.Frames[0].Metadata.GetJxlMetadata().FrameDelay = new LongRational(1, 10);
        source.Frames[1].Metadata.GetJxlMetadata().FrameDelay = new LongRational(2, 10);
        source.Frames[2].Metadata.GetJxlMetadata().FrameDelay = new LongRational(4, 10);

        using MemoryStream stream = new();
        source.Save(stream, new JxlEncoder { Distance = 0F, SkipMetadata = true, WriteFrameIndex = true });
        byte[] file = stream.ToArray();

        // Find the frame index box and the codestream length. A partial codestream box has a 4-byte counter before its data.
        int position = 0;
        int indexStart = -1;
        long codestreamLength = 0;
        while (position < file.Length)
        {
            int size = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(position));
            uint type = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(position + 4));
            if (type == 0x6A786C63U)
            {
                codestreamLength += size - 8;
            }
            else if (type == 0x6A786C70U)
            {
                codestreamLength += size - 12;
            }
            else if (type == 0x6A786C69U)
            {
                indexStart = position + 8;
            }

            position += size;
        }

        Assert.True(indexStart > 0);
        int cursor = indexStart;

        // A varint holds seven bits in each byte, low bits first. The high bit marks that another byte follows.
        ulong ReadVarint()
        {
            ulong value = 0;
            int shift = 0;
            byte next;
            do
            {
                next = file[cursor++];
                value |= (ulong)(next & 0x7F) << shift;
                shift += 7;
            }
            while ((next & 0x80) != 0);

            return value;
        }

        // The first and the last frame are listed. The second frame is cropped, so it is not.
        Assert.Equal(2UL, ReadVarint());
        uint tickNumerator = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(cursor));
        uint tickDenominator = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(cursor + 4));
        cursor += 8;

        ulong firstOffset = ReadVarint();
        ulong firstTicks = ReadVarint();
        ulong firstFrames = ReadVarint();
        ulong lastOffset = ReadVarint();
        ulong lastTicks = ReadVarint();
        ulong lastFrames = ReadVarint();

        // A tick lasts the numerator over the denominator in seconds. The first entry lasts until the third frame starts, after
        // 0.3 seconds. The last entry lasts until the end, 0.4 seconds.
        Assert.Equal(3UL * tickDenominator, 10UL * firstTicks * tickNumerator);
        Assert.Equal(4UL * tickDenominator, 10UL * lastTicks * tickNumerator);
        Assert.Equal(2UL, firstFrames);
        Assert.Equal(1UL, lastFrames);
        Assert.True(firstOffset > 0);
        Assert.True(lastOffset > 0);
        Assert.True((long)(firstOffset + lastOffset) < codestreamLength);
        Assert.Equal(file.Length, position);
    }

    /// <summary>
    /// Makes sure that the encoder disposes its buffers when a workspace rent fails, and does not dispose the image and the stream of the
    /// caller.
    /// </summary>
    /// <param name="provider">The stored native pixel input.</param>
    /// <param name="failedAllocation">The encoder allocation attempt that fails, counted after caller-owned inputs are prepared.</param>
    /// <param name="progressive">Whether to prepare retained progressive channel planes.</param>
    /// <param name="reducedAlpha">Whether to supply a reduced primary alpha channel that requires expansion.</param>
    /// <param name="distance">Zero for lossless modular output or positive for lossy VarDCT output.</param>
    [Theory]
    [WithFile(TestImages.Jxl.LossyRgb3x3, PixelTypes.Rgba32, 2, false, false, 0F)]
    [WithFile(TestImages.Jxl.LossyRgb3x3, PixelTypes.Rgba32, 8, false, false, 0F)]
    [WithFile(TestImages.Jxl.LossyRgb3x3, PixelTypes.Rgba32, 6, true, false, 0F)]
    [WithFile(TestImages.Jxl.LossyRgb3x3, PixelTypes.Rgba32, 5, false, true, 0F)]
    [WithFile(TestImages.Jxl.LossyRgb3x3, PixelTypes.Rgba32, 4, false, false, 1F)]
    [WithFile(TestImages.Jxl.LossyRgb3x3, PixelTypes.Rgba32, 5, true, false, 1F)]
    [WithFile(TestImages.Jxl.LossyRgb3x3, PixelTypes.Rgba32, 6, false, false, 1F)]
    public void EncodeReturnsBuffersAfterAllocationFailure(
        TestImageProvider<Rgba32> provider,
        int failedAllocation,
        bool progressive,
        bool reducedAlpha,
        float distance)
    {
        TestMemoryAllocator allocator = new();
        allocator.EnableNonThreadSafeLogging();
        provider.Configuration = new(new JxlConfigurationModule()) { MemoryAllocator = allocator };
        DecoderOptions options = new(provider.Configuration) { MaxFrames = 1, ColorProfileHandling = ColorProfileHandling.Convert, SkipMetadata = true };
        using MemoryStream stream = new();

        using (Image<Rgba32> source = provider.GetImage(LibJxlReferenceDecoder.Instance, options))
        {
            using Buffer2D<float> alpha = reducedAlpha
                ? allocator.Allocate2D<float>(((source.Width - 1) >> 1) + 1, ((source.Height - 1) >> 1) + 1)
                : null;

            JxlExtraChannel[] channels = [];

            if (alpha is not null)
            {
                for (int y = 0; y < alpha.Height; y++)
                {
                    Span<float> row = alpha.DangerousGetRowSpan(y);

                    for (int x = 0; x < row.Length; x++)
                    {
                        row[x] = PixelOperations<Rgba32>.Instance.ToVector4(
                            Configuration.Default,
                            source[x << 1, y << 1],
                            PixelVectorRepresentation.UnassociatedNormalized).W;
                    }
                }

                JxlExtraChannelMetadata metadata = new(JxlExtraChannelType.Alpha, new JxlBitDepth(8, 0), PixelAlphaRepresentation.Associated)
                {
                    DimensionShift = 1
                };

                channels = [new JxlExtraChannel(metadata, [alpha])];
            }

            // Retain caller alpha in this baseline. Progressive rent six follows two retained channel rents;
            // reduced-alpha rent five follows its expanded plane and fails while preparing the filter workspace.
            // VarDCT rents four, five and six fail its coefficient, DC and derived-alpha owners in turn.
            long sourceBytes = allocator.LiveBufferBytes;
            allocator.FailAtAllocation = allocator.AllocationLog[^1].AllocationId + failedAllocation;
            JxlEncoder encoder = new() { Distance = distance, Progressive = progressive, ExtraChannels = channels, SkipMetadata = true };

            Assert.Throws<InvalidMemoryOperationException>(() => source.Save(stream, encoder));
            Assert.Equal(sourceBytes, allocator.LiveBufferBytes);
            Assert.True(stream.CanWrite);

            if (alpha is not null)
            {
                Assert.False(alpha.IsDisposed);
            }
        }

        Assert.Equal(0, allocator.LiveBufferBytes);
    }

    /// <summary>
    /// Makes sure that the encoder disposes every encoder buffer when any encoder allocation fails at effort 9.
    /// </summary>
    /// <remarks>
    /// The grayscale images are large enough for the butteraugli search, the EPF sharpness search and the coefficient order counts.
    /// Their text has repeated glyphs for the patch search. The 264x64 crop has two AC groups, so the token buffers grow. The color crop
    /// tries the color palette and runs the lossless RCT search.
    /// </remarks>
    /// <param name="provider">The stored native pixel input.</param>
    /// <param name="width">The width of the encoded top-left crop.</param>
    /// <param name="height">The height of the encoded top-left crop.</param>
    /// <param name="distance">Zero for lossless modular output or positive for lossy VarDCT output.</param>
    /// <param name="progressive">Whether the frame is progressive.</param>
    [Theory]
    [WithFile(TestImages.Jxl.GrayscalePatches, PixelTypes.Rgba32, 169, 118, 0F, false)]
    [WithFile(TestImages.Jxl.GrayscalePatches, PixelTypes.Rgba32, 169, 118, 1F, true)]
    [WithFile(TestImages.Jxl.GrayscalePatchesVarDct, PixelTypes.Rgba32, 264, 64, 1F, false)]
    [WithFile(TestImages.Jxl.Dice, PixelTypes.Rgba32, 64, 64, 0F, false)]
    public void EncodeReturnsBuffersAfterEveryAllocationFailure(
        TestImageProvider<Rgba32> provider,
        int width,
        int height,
        float distance,
        bool progressive)
    {
        TestMemoryAllocator allocator = new();
        allocator.EnableNonThreadSafeLogging();
        provider.Configuration = new(new JxlConfigurationModule()) { MemoryAllocator = allocator };
        DecoderOptions options = new(provider.Configuration) { MaxFrames = 1, ColorProfileHandling = ColorProfileHandling.Convert, SkipMetadata = true };
        JxlEncoder encoder = new() { Distance = distance, Effort = 9, Progressive = progressive, SkipMetadata = true };

        using (Image<Rgba32> source = provider.GetImage(LibJxlReferenceDecoder.Instance, options))
        {
            source.Mutate(x => x.Crop(width, height));
            long sourceBytes = allocator.LiveBufferBytes;

            // Attempt n fails only the nth encoder allocation. The first attempt that does not fail passes every allocation of the
            // encoder.
            for (int failedAllocation = 1; ; failedAllocation++)
            {
                using MemoryStream stream = new();
                allocator.FailAtAllocation = allocator.AllocationAttemptCount + failedAllocation;
                try
                {
                    source.Save(stream, encoder);
                }
                catch (InvalidMemoryOperationException)
                {
                    Assert.Equal(sourceBytes, allocator.LiveBufferBytes);
                    continue;
                }

                Assert.Equal(sourceBytes, allocator.LiveBufferBytes);
                Assert.True(failedAllocation > 1);
                break;
            }
        }

        Assert.Equal(0, allocator.LiveBufferBytes);
    }

    /// <summary>
    /// Checks cancellation before encoding and during output, including cleanup of allocator-owned workspace.
    /// </summary>
    /// <param name="provider">The stored native pixel input.</param>
    /// <param name="beforeStart">Whether to cancel before the encoder creates its workspace.</param>
    /// <returns>A task that completes when the check is done.</returns>
    [Theory]
    [WithFile(TestImages.Jxl.LossyRgb3x3, PixelTypes.Rgba32, true)]
    [WithFile(TestImages.Jxl.LossyRgb3x3, PixelTypes.Rgba32, false)]
    public async Task EncodeHonorsCancellation(TestImageProvider<Rgba32> provider, bool beforeStart)
    {
        TestMemoryAllocator allocator = new();
        allocator.EnableNonThreadSafeLogging();
        provider.Configuration = new(new JxlConfigurationModule()) { MemoryAllocator = allocator };
        DecoderOptions options = new(provider.Configuration) { MaxFrames = 1, ColorProfileHandling = ColorProfileHandling.Convert, SkipMetadata = true };
        using PausedStream stream = new(new MemoryStream());
        using CancellationTokenSource cancellation = new();

        stream.OnWaiting(() =>
        {
            // The first underlying output write occurs after the encoder acquires its working buffers.
            // Release disables further pauses, so the next cancellation check can dispose every owner.
            cancellation.Cancel();
            stream.Release();
        });

        if (beforeStart)
        {
            cancellation.Cancel();
        }

        using (Image<Rgba32> source = provider.GetImage(LibJxlReferenceDecoder.Instance, options))
        {
            long sourceBytes = allocator.LiveBufferBytes;
            JxlEncoder encoder = new() { SkipMetadata = true };

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.SaveAsync(stream, encoder, cancellation.Token));

            Assert.Equal(sourceBytes, allocator.LiveBufferBytes);
            Assert.True(stream.CanWrite);
        }

        Assert.Equal(0, allocator.LiveBufferBytes);
    }

    /// <summary>
    /// Checks that explicit XYB coding rejects a lossless reconstruction distance.
    /// </summary>
    /// <param name="provider">The stored native pixel input.</param>
    [Theory]
    [WithFile(TestImages.Jxl.LossyRgb3x3, PixelTypes.RgbaVector)]
    [WithFile(TestImages.Jxl.LosslessFloat, PixelTypes.RgbaVector)]
    public void EncodeRejectsIncompatibleOptions(TestImageProvider<RgbaVector> provider)
    {
        provider.Configuration = new(new JxlConfigurationModule());
        DecoderOptions options = new(provider.Configuration) { MaxFrames = 1, ColorProfileHandling = ColorProfileHandling.Convert, SkipMetadata = true };
        using Image<RgbaVector> source = provider.GetImage(LibJxlReferenceDecoder.Instance, options);
        JxlEncoder encoder = new() { ColorType = JxlColorType.Xyb, Distance = 0F, BitDepth = new JxlBitDepth(32, 8) };
        using MemoryStream stream = new();

        Assert.Throws<ArgumentException>(() => source.Save(stream, encoder));
    }

    /// <summary>
    /// Checks that explicit color and precision options take precedence without changing source metadata.
    /// </summary>
    /// <typeparam name="TPixel">The source and comparison pixel type.</typeparam>
    /// <param name="provider">The stored image decoded by libjxl.</param>
    /// <param name="colorType">The explicit output color model.</param>
    /// <param name="distance">The reconstruction distance.</param>
    /// <param name="bits">The explicit sample precision.</param>
    /// <param name="expectedColorType">The expected encoded color model.</param>
    [Theory]
    [WithFile(TestImages.Jxl.Bicycles, PixelTypes.L16, JxlColorType.Luminance, 0F, 16, JxlColorType.Luminance)]
    [WithFile(TestImages.Jxl.Bicycles, PixelTypes.RgbaVector, JxlColorType.Rgb, 0F, 32, JxlColorType.Rgb)]
    [WithFile(TestImages.Jxl.Bicycles, PixelTypes.RgbaVector, JxlColorType.Luminance, 0F, 32, JxlColorType.Luminance)]
    [WithFile(TestImages.Jxl.Bicycles, PixelTypes.RgbaVector, JxlColorType.Rgb, 1F, 32, JxlColorType.Rgb)]
    [WithFile(TestImages.Jxl.Bicycles, PixelTypes.RgbaVector, JxlColorType.Xyb, 1F, 32, JxlColorType.Rgb)]
    [WithFile(TestImages.Jxl.Bicycles, PixelTypes.RgbaVector, JxlColorType.Luminance, 1F, 32, JxlColorType.Luminance)]
    [WithFile(TestImages.Jxl.LosslessFloat, PixelTypes.RgbaVector, JxlColorType.Luminance, 1F, 32, JxlColorType.Luminance)]
    [WithFile(TestImages.Jxl.WithIcc, PixelTypes.RgbaVector, JxlColorType.Other, 0F, 32, JxlColorType.Luminance)]
    public void EncoderOptionsOverrideMetadata<TPixel>(
        TestImageProvider<TPixel> provider, JxlColorType colorType, float distance, int bits, JxlColorType expectedColorType)
        where TPixel : unmanaged, IPixel<TPixel>
        => PixelTests<TPixel>.ValidateEncoderOptions(provider, colorType, distance, (byte)bits, expectedColorType);

    /// <summary>
    /// Checks default JPEG XL encoding of decoded RGB pixels and their retained display orientation.
    /// </summary>
    /// <param name="provider">The original file provider.</param>
    /// <param name="skipMetadata">Whether optional metadata is omitted.</param>
    /// <param name="orientation">The expected display orientation.</param>
    private static void ValidateDecodedFormatPixels(TestImageProvider<Rgba32> provider, bool skipMetadata, ushort orientation)
    {
        provider.Configuration = Configuration.Default.Clone();
        DecoderOptions options = new(provider.Configuration) { MaxFrames = 1, ColorProfileHandling = ColorProfileHandling.Convert };
        TestFile input = TestFile.Create(provider.SourceFileOrDescription);
        using MemoryStream inputStream = new(input.Bytes, false);
        using Image<Rgba32> source = Image.Load<Rgba32>(options, inputStream);
        using Image<Rgba32> original = source.Clone();
        JxlBitDepth depth = source.Metadata.DecodedImageFormat is JxlFormat
            ? source.Metadata.GetFormatMetadata(JxlFormat.Instance).BitDepth : new JxlBitDepth(8, 0);

        ushort sourceOrientation = source.Metadata.ExifProfile?.GetValue(ExifTag.Orientation)?.Value ?? ExifOrientationMode.TopLeft;
        JxlEncoder encoder = new() { SkipMetadata = skipMetadata };
        string details = FormattableString.Invariant($"{skipMetadata}_{orientation}");
        string path = provider.Utility.SaveTestOutputFile(source, "jxl", encoder, testOutputDetails: details);

        using FileStream nativeStream = File.OpenRead(path);
        using Image<Rgba32> native = LibJxlReferenceDecoder.Instance.Decode<Rgba32>(options, nativeStream);
        using Image<Rgba32> actual = Image.Load<Rgba32>(options, path);
        using MemoryStream referenceStream = new();

        // The input pixels and metadata come from normal file loading. Native encoding supplies the
        // independent expected pixels, including all eight palette color bits and the retained alpha values.
        source.Save(referenceStream, new LibJxlReferenceEncoder { BitDepth = depth });
        referenceStream.Position = 0;
        using Image<Rgba32> expected = LibJxlReferenceDecoder.Instance.Decode<Rgba32>(options, referenceStream);

        ImageComparer.Exact.VerifySimilarity(expected, native);
        ImageComparer.Exact.VerifySimilarity(expected, actual);
        ImageComparer.Exact.VerifySimilarity(original, source);

        using FileStream headerStream = File.OpenRead(path);
        using BufferedReadStream buffered = new(provider.Configuration, headerStream);
        JxlBitReader reader = new(new JxlCodestreamReader(buffered, SegmentIntegrityHandling.Strict));
        JxlHeader header = JxlHeader.Read(ref reader, provider.Configuration.MemoryAllocator, SegmentIntegrityHandling.Strict, CancellationToken.None);

        Assert.Equal(orientation, header.Orientation);
        Assert.Equal(JxlColorType.Rgb, header.ProfileColorType);
        Assert.Equal(depth, header.Metadata.BitDepth);
        Assert.Equal(sourceOrientation, source.Metadata.ExifProfile?.GetValue(ExifTag.Orientation)?.Value ?? ExifOrientationMode.TopLeft);

        if (skipMetadata)
        {
            Assert.Null(actual.Metadata.ExifProfile);
        }
        else
        {
            Assert.Equal(orientation, actual.Metadata.ExifProfile?.GetValue(ExifTag.Orientation)?.Value ?? ExifOrientationMode.TopLeft);
        }
    }

    /// <summary>
    /// Checks compact, luminance and ICC-defined encoding, native pixel reconstruction and the output color labels.
    /// </summary>
    /// <param name="provider">The original file provider.</param>
    /// <param name="encoding">The color description selected by the theory.</param>
    /// <param name="distance">The reconstruction distance.</param>
    private static void ValidateCompactColorPixels(TestImageProvider<RgbaVector> provider, string encoding, float distance)
    {
        provider.Configuration = new(new JxlConfigurationModule());
        DecoderOptions options = new(provider.Configuration) { MaxFrames = 1, ColorProfileHandling = ColorProfileHandling.Convert };
        using Image<RgbaVector> source = provider.GetImage(LibJxlReferenceDecoder.Instance, options);
        IccProfile profile = null;

        if (encoding == "other")
        {
            // Native decoding supplies working-sRGB pixels. Identification retains the original ICC bytes
            // needed to declare Other output; the encoder owns the conversion back to that device profile.
            TestFile file = TestFile.Create(provider.SourceFileOrDescription);
            using MemoryStream inputStream = new(file.Bytes, false);
            DecoderOptions identifyOptions = new(provider.Configuration) { MaxFrames = 1, ColorProfileHandling = ColorProfileHandling.Preserve };
            profile = Assert.IsType<IccProfile>(Image.Identify(identifyOptions, inputStream).Metadata.IccProfile);
        }
        else if (encoding == "luminance")
        {
            // The luminance inputs have an even width. An odd width leaves scalar samples after each enabled SIMD width of the
            // color conversion.
            source.Mutate(x => x.Crop(source.Width - 1, source.Height));
        }

        // The source pixels always come from native working-sRGB output. These options select the
        // file's original encoding; the encoder must convert those pixels before writing its components.
        source.Metadata.IccProfile = profile;
        source.Metadata.CicpProfile = encoding switch
        {
            "p3" => new(12, 13, 0, true),
            "rec2020" => new(9, 1, 0, true),
            "pq" => new(9, 16, 0, true),
            "hlg" => new(9, 18, 0, true),
            "luminance" => new(1, 13, 0, true),
            _ => null
        };

        JxlMetadata metadata = new() { BitDepth = new JxlBitDepth(32, 8) };
        if (encoding is "linear" or "gray")
        {
            metadata.Gamma = new Rational(1, 1);
            metadata.ColorType = encoding == "gray" ? JxlColorType.Luminance : JxlColorType.Rgb;
        }
        else if (encoding == "custom")
        {
            metadata.WhitePoint = new CieXyChromaticityCoordinates(0.31F, 0.33F);
            metadata.Primaries = new RgbPrimariesChromaticityCoordinates(
                new CieXyChromaticityCoordinates(0.63F, 0.33F),
                new CieXyChromaticityCoordinates(0.30F, 0.60F),
                new CieXyChromaticityCoordinates(0.15F, 0.06F));
        }
        else if (encoding == "luminance")
        {
            metadata.ColorType = JxlColorType.Luminance;
        }
        else if (encoding == "other")
        {
            metadata.ColorType = JxlColorType.Other;
        }

        source.Metadata.SetFormatMetadata(JxlFormat.Instance, metadata);
        JxlEncoder encoder = new() { Distance = distance, TransparentColorMode = TransparentColorMode.Preserve, SkipMetadata = true };

        // Lossless rows keep the encoding name as the output name. Lossy rows add the distance, because one encoding has both.
        string details = distance > 0F ? FormattableString.Invariant($"{encoding}_{distance}") : encoding;
        string path = provider.Utility.SaveTestOutputFile(source, "jxl", encoder, details);

        using Image<RgbaVector> actual = Image.Load<RgbaVector>(options, path);
        using FileStream stream = File.OpenRead(path);
        using Image<RgbaVector> native = LibJxlReferenceDecoder.Instance.Decode<RgbaVector>(options, stream);

        // libjxl converts linear light to sRGB output with a rational polynomial (TF_SRGB in cms/transfer_functions-inl.h). Its error
        // is below 0.0000001 on [0, 1] and grows above 1, to 0.00004 at 2. lossless_pfm has samples above 1, so its rows differ more. Each
        // limit covers the largest difference measured on Windows x64 and on the Linux and macOS CI runners.
        bool hdr = provider.SourceFileOrDescription == TestImages.Jxl.LosslessFloat;
        ImageComparer.Tolerant(hdr ? 0.00011F : 0.000001F).VerifySimilarity(native, actual);

        if (encoding is "luminance" or "other")
        {
            if (encoding == "luminance")
            {
                // The managed file is complete, so the source can supply the reference input. The public processing API makes the
                // grayscale pixels. The reference encoder receives them unchanged; libjxl alone produces the expected output.
                source.Mutate(x => x.Luminance());
            }

            // Luminance and lossy output do not reproduce the source pixels, and libjxl owns an independent conversion to the ICC
            // profile. The libjxl encode of the same pixels, profile, precision and distance gives the expected pixels.
            using MemoryStream referenceStream = new();
            LibJxlReferenceEncoder referenceEncoder = new()
            {
                BitDepth = metadata.BitDepth,
                Distance = distance,
                Effort = encoder.Effort,
                IccProfile = profile
            };

            source.Save(referenceStream, referenceEncoder);
            referenceStream.Position = 0;
            using Image<RgbaVector> expected = LibJxlReferenceDecoder.Instance.Decode<RgbaVector>(options, referenceStream);

            ImageComparer.Tolerant(hdr ? 0.000057F : 0.000003F).VerifySimilarity(expected, native);
        }
        else
        {
            ImageComparer.Tolerant(hdr ? 0.00011F : 0.00000012F).VerifySimilarity(source, native);
        }

        // Decode returns sRGB pixels even when the file declares another original encoding.
        CicpProfile output = Assert.IsType<CicpProfile>(actual.Metadata.CicpProfile);
        Assert.Equal(CicpColorPrimaries.ItuRBt709_6, output.ColorPrimaries);
        Assert.Equal(CicpTransferCharacteristics.Iec61966_2_1, output.TransferCharacteristics);

        stream.Position = 0;
        ImageInfo info = Image.Identify(options, stream);
        JxlMetadata encoded = info.Metadata.GetFormatMetadata(JxlFormat.Instance);

        // Lossy output codes XYB. The WithIcc profile is grayscale, so its Other output has one luminance component.
        JxlColorType expectedColorType = distance > 0F ? JxlColorType.Xyb
            : encoding is "gray" or "luminance" or "other" ? JxlColorType.Luminance : JxlColorType.Rgb;

        Assert.Equal(expectedColorType, encoded.ColorType);

        if (source.Metadata.CicpProfile is CicpProfile input)
        {
            CicpProfile retained = Assert.IsType<CicpProfile>(info.Metadata.CicpProfile);
            Assert.Equal(input.ColorPrimaries, retained.ColorPrimaries);
            Assert.Equal(input.TransferCharacteristics, retained.TransferCharacteristics);
        }
        else if (encoding is "linear" or "gray")
        {
            Assert.Equal(new Rational(1, 1), encoded.Gamma);
        }
        else
        {
            Assert.Null(info.Metadata.CicpProfile);
        }
    }

    /// <summary>
    /// Checks native and managed frame reconstruction and metadata across reused encoder workspace.
    /// </summary>
    /// <param name="provider">The original animation provider.</param>
    /// <param name="distance">The reconstruction distance.</param>
    /// <param name="progressive">Whether progressive encoding is enabled.</param>
    private static void ValidateAnimationPixels(TestImageProvider<Rgba32> provider, float distance, bool progressive)
    {
        provider.Configuration = new(new JxlConfigurationModule());
        DecoderOptions options = new(provider.Configuration) { MaxFrames = 2, ColorProfileHandling = ColorProfileHandling.Convert, SkipMetadata = true };

        TestFile input = TestFile.Create(provider.SourceFileOrDescription);
        using MemoryStream inputStream = new(input.Bytes, false);
        ImageInfo info = Image.Identify(options, inputStream);

        using Image<Rgba32> source = provider.GetImage(LibJxlReferenceDecoder.Instance, options);
        source.Metadata.SetFormatMetadata(JxlFormat.Instance, info.Metadata.GetFormatMetadata(JxlFormat.Instance).DeepClone());

        for (int i = 0; i < source.Frames.Count; i++)
        {
            source.Frames[i].Metadata.SetFormatMetadata(JxlFormat.Instance, info.FrameMetadataCollection[i].GetFormatMetadata(JxlFormat.Instance).DeepClone());
        }

        JxlEncoder encoder = new()
        {
            ColorType = JxlColorType.Rgb,
            BitDepth = new JxlBitDepth(8, 0),
            Distance = distance,
            Progressive = progressive,
            TransparentColorMode = TransparentColorMode.Preserve,
            SkipMetadata = true
        };

        string details = FormattableString.Invariant($"{distance}_{progressive}");
        string path = provider.Utility.SaveTestOutputFile(source, "jxl", encoder, testOutputDetails: details);

        using Image<Rgba32> actual = Image.Load<Rgba32>(options, path);
        using FileStream stream = File.OpenRead(path);
        using Image<Rgba32> native = LibJxlReferenceDecoder.Instance.Decode<Rgba32>(options, stream);

        Assert.Equal(2, source.Frames.Count);

        if (distance == 0F)
        {
            ImageComparer.Exact.VerifySimilarity(source, native);
            ImageComparer.Exact.VerifySimilarity(source, actual);
        }
        else
        {
            ImageComparer.Tolerant(0.000001F).VerifySimilarity(native, actual);
        }

        Assert.Equal(source.Metadata.GetFormatMetadata(JxlFormat.Instance).RepeatCount, actual.Metadata.GetFormatMetadata(JxlFormat.Instance).RepeatCount);

        for (int i = 0; i < source.Frames.Count; i++)
        {
            Assert.Equal(
                info.FrameMetadataCollection[i].GetFormatMetadata(JxlFormat.Instance).FrameDelay,
                actual.Frames[i].Metadata.GetFormatMetadata(JxlFormat.Instance).FrameDelay);

            Assert.Equal(
                info.FrameMetadataCollection[i].GetFormatMetadata(JxlFormat.Instance).FrameDelay,
                source.Frames[i].Metadata.GetFormatMetadata(JxlFormat.Instance).FrameDelay);
        }
    }

    /// <summary>
    /// Compares native and managed decoding of lossy output and checks source preservation.
    /// </summary>
    /// <param name="provider">The original file provider.</param>
    /// <param name="distance">The reconstruction distance.</param>
    /// <param name="progressive">Whether progressive encoding is enabled.</param>
    /// <param name="bufferCapacity">The encoder allocator buffer capacity in bytes.</param>
    /// <param name="effort">The encoding effort.</param>
    private static void ValidateLossyPixels(
        TestImageProvider<RgbaVector> provider,
        float distance,
        bool progressive,
        int bufferCapacity,
        int effort,
        float tolerance)
    {
        provider.Configuration = new(new JxlConfigurationModule());
        DecoderOptions options = new(provider.Configuration) { MaxFrames = 1, ColorProfileHandling = ColorProfileHandling.Convert, SkipMetadata = true };
        JxlEncoder encoder = new() { Distance = distance, Effort = effort, Progressive = progressive, BitDepth = new JxlBitDepth(32, 8), SkipMetadata = true };
        string details = FormattableString.Invariant($"{distance}_{progressive}_{bufferCapacity}_{effort}");
        string path;
        using MemoryStream referenceStream = new();

        // The source and its copy are full-size float images. Release them before the decodes, so at most two decoded images are
        // live at the same time.
        using (Image<RgbaVector> source = provider.GetImage(LibJxlReferenceDecoder.Instance, options))
        {
            if (provider.SourceFileOrDescription == TestImages.Jxl.LosslessFloat)
            {
                // An odd width leaves scalar samples after the widest SIMD conversion.
                source.Mutate(x => x.Crop(source.Width - 1, source.Height));
            }

            JxlMetadata metadata = source.Metadata.GetFormatMetadata(JxlFormat.Instance);
            JxlColorType sourceColorType = metadata.ColorType;
            JxlBitDepth sourceBitDepth = metadata.BitDepth;
            MemoryAllocator allocator = source.Configuration.MemoryAllocator;

            using (Image<RgbaVector> original = source.Clone())
            {
                // Prepare the source with its normal allocator. Restrict only encoding so the whole-frame planes must cross allocator
                // segments even when the original pixel rows are contiguous. A Buffer2D row is contiguous, so one row must fit a segment.
                source.Configuration.MemoryAllocator = new TestMemoryAllocator { BufferCapacityInBytes = bufferCapacity };

                try
                {
                    path = provider.Utility.SaveTestOutputFile(source, "jxl", encoder, testOutputDetails: details);
                }
                finally
                {
                    source.Configuration.MemoryAllocator = allocator;
                }

                // The encoder must leave the source pixels and metadata unchanged.
                ImageComparer.Exact.VerifySimilarity(original, source);
                Assert.Equal(sourceColorType, metadata.ColorType);
                Assert.Equal(sourceBitDepth, metadata.BitDepth);
            }

            LibJxlReferenceEncoder referenceEncoder = new()
            {
                BitDepth = new JxlBitDepth(32, 8),
                Distance = distance,
                Progressive = progressive,
                Effort = effort,
                KeepInvisible = false
            };

            source.Save(referenceStream, referenceEncoder);
        }

        VerifyPassCount(path, provider.Configuration, progressive, distance);

        using FileStream stream = File.OpenRead(path);
        using Image<RgbaVector> native = LibJxlReferenceDecoder.Instance.Decode<RgbaVector>(options, stream);
        referenceStream.Position = 0;

        if (provider.SourceFileOrDescription is TestImages.Jxl.LosslessFloat or TestImages.Jxl.Patches or TestImages.Jxl.GrayscalePatchesVarDct)
        {
            // The libjxl encode cannot give the expected pixels for these sources. The expected pixels are the approved libjxl
            // decode of the encoder output. Float EXR with lossless ZIP compression keeps all samples, also the samples above 1,
            // at full precision.
            // - lossless_pfm: libjxl expands sRGB to linear light with a polynomial that is fitted only on [0, 1]. This HDR source
            //   has samples above 1, where that polynomial gives wrong linear values and the encoder uses the exact power curve.
            // - Patch sources: libjxl sorts the patches by area with std::sort (enc_patch_dictionary.cc), which does not keep the
            //   order of equal areas. Thus the reference frame layout can depend on the C++ standard library. On Windows the libjxl
            //   encode matched the encoder output within 0.0000001. On the Linux x64 and arm64 CI runners, the libjxl encode of
            //   patches.jxl at distance 3 and effort 8 differed by 0.00069, with the same pixel differences on both runners.
            native.DebugSave(provider, details, "exr", true, true, new ExrEncoder { PixelType = ExrPixelType.Float, Compression = ExrCompression.Zip });
            native.CompareToReferenceOutput(ImageComparer.Tolerant(tolerance), provider, details, "exr");
        }
        else
        {
            using Image<RgbaVector> expected = LibJxlReferenceDecoder.Instance.Decode<RgbaVector>(options, referenceStream);
            ImageComparer.Tolerant(tolerance).VerifySimilarity(expected, native);
        }

        // Both decoders read the same file. lossless_pfm has samples above 1, where the libjxl sRGB output polynomial loses accuracy.
        float decodeTolerance = provider.SourceFileOrDescription == TestImages.Jxl.LosslessFloat ? 0.000017F : 0.000003F;
        using (Image<RgbaVector> actual = Image.Load<RgbaVector>(options, path))
        {
            ImageComparer.Tolerant(decodeTolerance).VerifySimilarity(native, actual);
            Assert.Equal(JxlColorType.Xyb, actual.Metadata.GetFormatMetadata(JxlFormat.Instance).ColorType);
        }

        referenceStream.Position = 0;
        VerifyFramesMatchNative(path, referenceStream, provider.Configuration);
    }

    /// <summary>
    /// Checks precision packing through both independent decoding and native binary16 reference encoding.
    /// </summary>
    /// <param name="provider">The original floating-point image provider.</param>
    /// <param name="bits">The declared sample precision.</param>
    /// <param name="exponentBits">The declared exponent precision.</param>
    private static void ValidateFloatingPointPixels(TestImageProvider<RgbaVector> provider, byte bits, byte exponentBits)
    {
        JxlBitDepth depth = new(bits, exponentBits);
        provider.Configuration = new(new JxlConfigurationModule());
        DecoderOptions options = new(provider.Configuration) { MaxFrames = 1, ColorProfileHandling = ColorProfileHandling.Convert, SkipMetadata = true };

        using Image<RgbaVector> source = provider.GetImage(LibJxlReferenceDecoder.Instance, options);

        // Remove one column through the image API so the final group has a scalar tail after SIMD conversion.
        source.Mutate(x => x.Crop(source.Width - 1, source.Height));

        JxlEncoder encoder = new()
        {
            ColorType = JxlColorType.Rgb,
            BitDepth = depth,
            TransparentColorMode = TransparentColorMode.Preserve,
            SkipMetadata = true
        };

        string path = provider.Utility.SaveTestOutputFile(source, "jxl", encoder, testOutputDetails: FormattableString.Invariant($"{bits}_{exponentBits}"));

        using FileStream stream = File.OpenRead(path);
        using Image<RgbaVector> native = LibJxlReferenceDecoder.Instance.Decode<RgbaVector>(options, stream);
        using Image<RgbaVector> actual = Image.Load<RgbaVector>(options, path);

        ImageComparer.Exact.VerifySimilarity(native, actual);
        Assert.Equal(depth, actual.Metadata.GetFormatMetadata(JxlFormat.Instance).BitDepth);

        if (depth == new JxlBitDepth(16, 5))
        {
            // Libjxl requires already prepared samples for shortened float layouts. The reference encoder
            // uses the established RgbaHalf pixel conversion and native FLOAT16 input to supply that precision.
            using MemoryStream referenceStream = new();
            source.Save(referenceStream, LibJxlReferenceEncoder.Instance);
            referenceStream.Position = 0;

            using Image<RgbaVector> expected = LibJxlReferenceDecoder.Instance.Decode<RgbaVector>(options, referenceStream);
            ImageComparer.Exact.VerifySimilarity(expected, native);
        }
    }

    /// <summary>
    /// Checks that declared unsigned samples bound extended source colors before integer packing.
    /// </summary>
    /// <param name="provider">The original extended-RGB image provider.</param>
    /// <param name="bits">The declared integer precision.</param>
    private static void ValidateIntegerBounds(TestImageProvider<RgbaVector> provider, byte bits)
    {
        provider.Configuration = new(new JxlConfigurationModule());
        DecoderOptions options = new(provider.Configuration) { MaxFrames = 1, ColorProfileHandling = ColorProfileHandling.Convert, SkipMetadata = true };

        using Image<RgbaVector> source = provider.GetImage(LibJxlReferenceDecoder.Instance, options);
        TestFile file = TestFile.Create(provider.SourceFileOrDescription);
        using MemoryStream originalStream = new(file.Bytes, false);
        using Image<Rgba32> expected = LibJxlReferenceDecoder.Instance.Decode<Rgba32>(options, originalStream);
        JxlEncoder encoder = new()
        {
            ColorType = JxlColorType.Rgb,
            BitDepth = new JxlBitDepth(bits, 0),
            TransparentColorMode = TransparentColorMode.Preserve,
            SkipMetadata = true
        };

        string path = provider.Utility.SaveTestOutputFile(source, "jxl", encoder, bits);

        using FileStream stream = File.OpenRead(path);
        using Image<Rgba32> native = LibJxlReferenceDecoder.Instance.Decode<Rgba32>(options, stream);
        using Image<Rgba32> actual = Image.Load<Rgba32>(options, path);

        ImageComparer.Exact.VerifySimilarity(expected, native);
        ImageComparer.Exact.VerifySimilarity(expected, actual);
    }

    /// <summary>
    /// Compares native extra-channel reconstruction and displayed pixels without reference-side color or upsampling math.
    /// </summary>
    /// <param name="provider">The original file provider.</param>
    /// <param name="type">The supplied extra-channel type.</param>
    /// <param name="shift">The base-two reduction in sample dimensions.</param>
    /// <param name="bits">The stored sample precision.</param>
    /// <param name="exponentBits">The stored exponent precision, or zero for integers.</param>
    /// <param name="progressive">Whether progressive encoding is enabled.</param>
    /// <param name="associated">Whether alpha associates the color components.</param>
    /// <param name="multiple">Whether a second extra channel is supplied.</param>
    /// <param name="distance">The reconstruction distance.</param>
    private static void ValidateExtraChannelPixels(
        TestImageProvider<Rgb24> provider,
        JxlExtraChannelType type,
        byte shift,
        byte bits,
        byte exponentBits,
        bool progressive,
        bool associated,
        bool multiple,
        float distance)
    {
        JxlBitDepth depth = new(bits, exponentBits);
        provider.Configuration = new(new JxlConfigurationModule());
        DecoderOptions options = new(provider.Configuration) { ColorProfileHandling = ColorProfileHandling.Convert, SkipMetadata = true };

        using Image<Rgb24> source = provider.GetImage(LibJxlReferenceDecoder.Instance, options);
        using Image<Rgb24> original = source.Clone();
        using IMemoryOwner<Vector4> rowOwner = provider.Configuration.MemoryAllocator.Allocate<Vector4>(source.Width);

        Span<Vector4> row = rowOwner.Memory.Span[..source.Width];
        List<Buffer2D<float>> planes = [];
        List<float[]> snapshots = [];
        List<Buffer2D<float>> secondPlanes = [];
        List<float[]> secondSnapshots = [];

        try
        {
            int width = ((source.Width - 1) >> shift) + 1;
            int height = ((source.Height - 1) >> shift) + 1;

            foreach (ImageFrame<Rgb24> frame in source.Frames)
            {
                Buffer2D<float> plane = provider.Configuration.MemoryAllocator.Allocate2D<float>(width, height);
                planes.Add(plane);
                float[] snapshot = new float[checked(width * height)];
                snapshots.Add(snapshot);
                Buffer2D<float> secondPlane = multiple ? provider.Configuration.MemoryAllocator.Allocate2D<float>(width, height) : null;

                if (secondPlane is not null)
                {
                    secondPlanes.Add(secondPlane);
                    secondSnapshots.Add(new float[checked(width * height)]);
                }

                for (int y = 0; y < height; y++)
                {
                    // The native source supplies every sample value. Select its grid positions without a
                    // reference-side filter; native decoding owns the expected spatial reconstruction.
                    PixelOperations<Rgb24>.Instance.ToVector4(
                        provider.Configuration, frame.PixelBuffer.DangerousGetRowSpan(y << shift), row, PixelVectorRepresentation.UnassociatedNormalized);

                    Span<float> samples = plane.DangerousGetRowSpan(y);
                    Span<float> secondSamples = secondPlane is null ? [] : secondPlane.DangerousGetRowSpan(y);

                    for (int x = 0; x < width; x++)
                    {
                        samples[x] = row[x << shift].X;

                        if (multiple)
                        {
                            secondSamples[x] = row[x << shift].Y;
                        }
                    }

                    samples.CopyTo(snapshot.AsSpan(y * width, width));

                    if (multiple)
                    {
                        secondSamples.CopyTo(secondSnapshots[^1].AsSpan(y * width, width));
                    }
                }
            }

            PixelAlphaRepresentation representation = type == JxlExtraChannelType.Alpha
                ? associated ? PixelAlphaRepresentation.Associated : PixelAlphaRepresentation.Unassociated
                : PixelAlphaRepresentation.None;

            JxlExtraChannelMetadata metadata = new(type, depth, representation)
            {
                DimensionShift = shift,
                Name = $"extra_{type}",
                SpotColor = new Vector4(0.25F, 0.5F, 0.75F, 0.5F),
                ColorFilterArrayChannel = type == JxlExtraChannelType.ColorFilterArray ? (ushort)2 : (ushort)0
            };

            List<JxlExtraChannel> suppliedChannels = [new JxlExtraChannel(metadata, planes)];
            JxlExtraChannelMetadata secondMetadata = new(JxlExtraChannelType.SelectionMask, depth, PixelAlphaRepresentation.None)
            {
                DimensionShift = shift,
                Name = "extra_SelectionMask"
            };

            if (multiple)
            {
                suppliedChannels.Add(new JxlExtraChannel(secondMetadata, secondPlanes));
            }

            // Float color storage isolates association from an additional integer color quantization.
            JxlEncoder encoder = new()
            {
                ColorType = JxlColorType.Rgb,
                BitDepth = new JxlBitDepth(32, 8),
                Progressive = progressive,
                Distance = distance,
                ExtraChannels = suppliedChannels,
                TransparentColorMode = TransparentColorMode.Preserve,
                SkipMetadata = true
            };

            string details = FormattableString.Invariant($"{type}_{shift}_{bits}_{exponentBits}_{progressive}_{associated}_{multiple}_{distance}");
            string path = provider.Utility.SaveTestOutputFile(source, "jxl", encoder, testOutputDetails: details);

            // Association changes the stored color components, but not their displayed color. Native
            // unassociated encoding supplies the same displayed pixels without a reference-side multiply.
            JxlExtraChannelMetadata referenceMetadata = associated
                ? new(type, depth, PixelAlphaRepresentation.Unassociated) { DimensionShift = shift, Name = metadata.Name }
                : metadata;

            LibJxlReferenceEncoder referenceEncoder = new()
            {
                BitDepth = new JxlBitDepth(32, 8),
                ExtraChannel = new JxlExtraChannel(referenceMetadata, planes),
                Distance = distance,
                Progressive = progressive,
                Effort = encoder.Effort
            };

            using MemoryStream referenceStream = new();
            source.Save(referenceStream, referenceEncoder);
            referenceStream.Position = 0;

            using Image<RgbaVectorP> expected = LibJxlReferenceDecoder.Instance.Decode<RgbaVectorP>(options, referenceStream);
            using FileStream stream = File.OpenRead(path);
            using Image<RgbaVectorP> native = LibJxlReferenceDecoder.Instance.Decode<RgbaVectorP>(options, stream);
            using Image<RgbaVectorP> actual = Image.Load<RgbaVectorP>(options, path);

            // The reference encoder receives unassociated RGB. Association preserves displayed lossless
            // pixels, but changes the RGB values quantized by VarDCT. Compare those color encodings only
            // when their quantizer inputs match. Native decoding still verifies every emitted file below.
            if (!associated || distance == 0F)
            {
                ImageComparer.Tolerant(0.00000081F).VerifySimilarity(expected, native);
            }

            ImageComparer.Tolerant(0.000005F).VerifySimilarity(native, actual);
            ImageComparer.Exact.VerifySimilarity(original, source);

            referenceStream.Position = 0;
            stream.Position = 0;

            using Image<RgbaVector> expectedExtra =
                LibJxlReferenceDecoder.Instance.DecodeExtraChannel(options, referenceStream, 0, CancellationToken.None);

            using Image<RgbaVector> actualExtra =
                LibJxlReferenceDecoder.Instance.DecodeExtraChannel(options, stream, 0, CancellationToken.None);

            ImageComparer.Exact.VerifySimilarity(expectedExtra, actualExtra);

            if (multiple)
            {
                // Encode each plane independently through native index zero. The combined managed file
                // must retain each plane's samples at its own encoded channel index after scratch reuse.
                using MemoryStream secondReference = new();
                source.Save(secondReference, new LibJxlReferenceEncoder
                {
                    BitDepth = new JxlBitDepth(32, 8),
                    ExtraChannel = new JxlExtraChannel(secondMetadata, secondPlanes)
                });

                secondReference.Position = 0;
                stream.Position = 0;

                using Image<RgbaVector> expectedSecond =
                    LibJxlReferenceDecoder.Instance.DecodeExtraChannel(options, secondReference, 0, CancellationToken.None);

                using Image<RgbaVector> actualSecond =
                    LibJxlReferenceDecoder.Instance.DecodeExtraChannel(options, stream, 1, CancellationToken.None);

                ImageComparer.Exact.VerifySimilarity(expectedSecond, actualSecond);
            }

            JxlExtraChannelMetadata decoded = actual.Metadata.GetFormatMetadata(JxlFormat.Instance).ExtraChannels[0];
            Assert.Equal(type, decoded.Type);
            Assert.Equal(depth, decoded.BitDepth);
            Assert.Equal(shift, decoded.DimensionShift);
            Assert.Equal(metadata.Name, decoded.Name);
            Assert.Equal(representation, decoded.AlphaRepresentation);

            if (type == JxlExtraChannelType.ColorFilterArray)
            {
                Assert.Equal(metadata.ColorFilterArrayChannel, decoded.ColorFilterArrayChannel);
            }

            if (type == JxlExtraChannelType.SpotColor)
            {
                Assert.Equal(metadata.SpotColor, decoded.SpotColor);
            }

            for (int i = 0; i < planes.Count; i++)
            {
                Buffer2D<float> plane = planes[i];
                Assert.False(plane.IsDisposed);

                for (int y = 0; y < height; y++)
                {
                    Assert.True(snapshots[i].AsSpan(y * width, width).SequenceEqual(plane.DangerousGetRowSpan(y)));
                }
            }

            for (int i = 0; i < secondPlanes.Count; i++)
            {
                Buffer2D<float> plane = secondPlanes[i];
                Assert.False(plane.IsDisposed);

                for (int y = 0; y < height; y++)
                {
                    Assert.True(secondSnapshots[i].AsSpan(y * width, width).SequenceEqual(plane.DangerousGetRowSpan(y)));
                }
            }
        }
        finally
        {
            foreach (Buffer2D<float> plane in planes)
            {
                plane.Dispose();
            }

            foreach (Buffer2D<float> plane in secondPlanes)
            {
                plane.Dispose();
            }
        }
    }

    /// <summary>
    /// Checks the encoding and the pass count of the image frame in the file produced through Image.Save.
    /// </summary>
    /// <param name="path">The emitted file in the normal test output directory.</param>
    /// <param name="configuration">The configuration used to encode and decode the image.</param>
    /// <param name="progressive">Whether the requested output has progressive passes.</param>
    /// <param name="distance">Zero for lossless modular coding or positive for lossy VarDCT coding.</param>
    /// <remarks>
    /// A frame with patches comes after its patch reference frame. That frame is always modular and has one pass, so the check skips
    /// the reference-only frames.
    /// </remarks>
    private static void VerifyPassCount(string path, Configuration configuration, bool progressive, float distance)
    {
        using FileStream stream = File.OpenRead(path);
        using BufferedReadStream buffered = new(configuration, stream);
        JxlBitReader reader = new(new JxlCodestreamReader(buffered, SegmentIntegrityHandling.Strict));
        JxlHeader header = JxlHeader.Read(ref reader, configuration.MemoryAllocator, SegmentIntegrityHandling.Strict, CancellationToken.None);
        MemoryAllocator allocator = configuration.MemoryAllocator;
        JxlFrameHeader frame = JxlFrameHeader.Read(ref reader, header, false, SegmentIntegrityHandling.Strict, false)!;
        while (frame.Type == JxlFrameHeader.FrameType.ReferenceOnly)
        {
            JxlFrameSections.Skip(ref reader, allocator, frame.SectionCount, SegmentIntegrityHandling.Strict, false, CancellationToken.None);
            frame = JxlFrameHeader.Read(ref reader, header, false, SegmentIntegrityHandling.Strict, false)!;
        }

        Assert.Equal(distance == 0, frame.Modular);
        Assert.Equal(progressive ? distance > 0 ? 3 : 2 : 1, frame.PassCount);
    }

    /// <summary>
    /// Checks that the managed file has the frames of the libjxl file at the same settings: the type, the size and the encoding of
    /// each frame, in order.
    /// </summary>
    /// <param name="path">The managed file.</param>
    /// <param name="reference">The libjxl file, read from its current position.</param>
    /// <param name="configuration">The configuration used to read the headers.</param>
    /// <remarks>
    /// A frame with patches comes after its patch reference frame. That frame has the size of the packed patches, so equal frames
    /// show that the patch search kept the same patches as libjxl.
    /// </remarks>
    private static void VerifyFramesMatchNative(string path, Stream reference, Configuration configuration)
    {
        using FileStream stream = File.OpenRead(path);
        Assert.Equal(ReadFrames(reference, configuration), ReadFrames(stream, configuration));
    }

    /// <summary>
    /// Reads the type, the size and the encoding of each frame of a file.
    /// </summary>
    /// <param name="stream">The file, read from its current position.</param>
    /// <param name="configuration">The configuration used to read the headers.</param>
    /// <returns>The frames in file order.</returns>
    private static List<(JxlFrameHeader.FrameType Type, Size Size, bool Modular)> ReadFrames(Stream stream, Configuration configuration)
    {
        MemoryAllocator allocator = configuration.MemoryAllocator;
        using BufferedReadStream buffered = new(configuration, stream);
        JxlBitReader reader = new(new JxlCodestreamReader(buffered, SegmentIntegrityHandling.Strict));
        JxlHeader header = JxlHeader.Read(ref reader, allocator, SegmentIntegrityHandling.Strict, CancellationToken.None);
        List<(JxlFrameHeader.FrameType Type, Size Size, bool Modular)> frames = [];
        JxlFrameHeader frame;
        do
        {
            frame = JxlFrameHeader.Read(ref reader, header, false, SegmentIntegrityHandling.Strict, false)!;
            frames.Add((frame.Type, frame.Size, frame.Modular));
            JxlFrameSections.Skip(ref reader, allocator, frame.SectionCount, SegmentIntegrityHandling.Strict, false, CancellationToken.None);
        }
        while (!frame.IsLast);

        return frames;
    }

    /// <summary>
    /// Provides encoder checks for each requested pixel type.
    /// </summary>
    /// <typeparam name="TPixel">The source and comparison pixel type.</typeparam>
    private static class PixelTests<TPixel>
        where TPixel : unmanaged, IPixel<TPixel>
    {
        /// <summary>
        /// Checks that explicit color and precision options replace the source metadata in the output header and leave the source unchanged.
        /// </summary>
        /// <param name="provider">The original file provider.</param>
        /// <param name="colorType">The requested color model.</param>
        /// <param name="distance">The reconstruction distance.</param>
        /// <param name="bits">The requested sample precision.</param>
        /// <param name="expectedColorType">The expected encoded color model.</param>
        /// <remarks>
        /// This test checks option precedence, like the BMP and TGA tests that check the encoder options override metadata.
        /// <see cref="EncodeLosslessMatchesNativePixels"/>, <see cref="EncodeLossyMatchesNativePixels"/> and
        /// <see cref="EncodeCompactColorMatchesNativePixels"/> check the reconstructed pixels of each color type and distance of this test.
        /// </remarks>
        public static void ValidateEncoderOptions(
            TestImageProvider<TPixel> provider, JxlColorType colorType, float distance, byte bits, JxlColorType expectedColorType)
        {
            JxlBitDepth depth = new(bits, bits == 32 ? (byte)8 : (byte)0);
            provider.Configuration = new(new JxlConfigurationModule());
            DecoderOptions options = new(provider.Configuration) { MaxFrames = 1, ColorProfileHandling = ColorProfileHandling.Convert };
            using Image<TPixel> source = provider.GetImage(LibJxlReferenceDecoder.Instance, options);

            if (colorType == JxlColorType.Other)
            {
                // Native decoding supplies working-sRGB pixels. Identification retains the original ICC bytes
                // needed to declare Other output; the encoder owns the conversion back to that device profile.
                TestFile input = TestFile.Create(provider.SourceFileOrDescription);
                using MemoryStream inputStream = new(input.Bytes, false);
                DecoderOptions identifyOptions = new(provider.Configuration) { MaxFrames = 1, ColorProfileHandling = ColorProfileHandling.Preserve };
                ImageInfo info = Image.Identify(identifyOptions, inputStream);
                source.Metadata.IccProfile = Assert.IsType<IccProfile>(info.Metadata.IccProfile);
            }

            using Image<TPixel> original = source.Clone();
            JxlMetadata metadata = source.Metadata.GetFormatMetadata(JxlFormat.Instance);

            // Give the metadata a different color model and precision, so the header shows which values the encoder used.
            JxlColorType metadataColorType = expectedColorType == JxlColorType.Luminance ? JxlColorType.Rgb : JxlColorType.Luminance;
            metadata.ColorType = metadataColorType;
            metadata.BitDepth = new JxlBitDepth(8, 0);
            JxlEncoder encoder = new()
            {
                ColorType = colorType,
                Distance = distance,
                BitDepth = depth,
                TransparentColorMode = TransparentColorMode.Preserve,
                SkipMetadata = true
            };

            using MemoryStream stream = new();
            source.Save(stream, encoder);
            stream.Position = 0;

            using BufferedReadStream buffered = new(provider.Configuration, stream);
            JxlBitReader reader = new(new JxlCodestreamReader(buffered, SegmentIntegrityHandling.Strict));
            JxlHeader header = JxlHeader.Read(ref reader, provider.Configuration.MemoryAllocator, SegmentIntegrityHandling.Strict, CancellationToken.None);

            Assert.Equal(expectedColorType, header.ProfileColorType);
            Assert.Equal(distance > 0, header.UsesXybTransform);
            Assert.Equal(depth, header.Metadata.BitDepth);
            ImageComparer.Exact.VerifySimilarity(original, source);
            Assert.Equal(metadataColorType, metadata.ColorType);
            Assert.Equal(new JxlBitDepth(8, 0), metadata.BitDepth);
        }

        /// <summary>
        /// Checks emitted pixels and source preservation through the public encoder path.
        /// </summary>
        /// <param name="provider">The original file provider.</param>
        /// <param name="bits">The requested sample precision.</param>
        /// <param name="progressive">Whether progressive encoding is enabled.</param>
        /// <param name="effort">The encoding effort.</param>
        public static void ValidateEncodedPixels(TestImageProvider<TPixel> provider, int bits, bool progressive, int effort)
        {
            provider.Configuration = new(new JxlConfigurationModule());
            DecoderOptions options = new(provider.Configuration) { MaxFrames = 1, ColorProfileHandling = ColorProfileHandling.Convert, SkipMetadata = true };

            using Image<TPixel> source = provider.GetImage(LibJxlReferenceDecoder.Instance, options);
            using Image<TPixel> original = source.Clone();
            JxlColorType colorType = (TPixel.GetPixelTypeInfo().ColorType & ~PixelColorType.Alpha) == PixelColorType.Luminance
                ? JxlColorType.Luminance : JxlColorType.Rgb;

            JxlBitDepth depth = new((byte)bits, bits == 32 ? (byte)8 : (byte)0);
            JxlMetadata metadata = source.Metadata.GetFormatMetadata(JxlFormat.Instance);
            metadata.ColorType = colorType;
            metadata.BitDepth = depth;
            JxlEncoder encoder = new()
            {
                Effort = effort,
                Progressive = progressive,
                TransparentColorMode = TransparentColorMode.Preserve,
                SkipMetadata = true
            };

            // Keep the emitted file in the normal test output location for independent jxl-rs verification.
            string path = provider.Utility.SaveTestOutputFile(source, "jxl", encoder, FormattableString.Invariant($"{bits}_{progressive}_{effort}"));

            VerifyPassCount(path, provider.Configuration, progressive, 0F);
            using FileStream nativeStream = File.OpenRead(path);
            using Image<TPixel> native = LibJxlReferenceDecoder.Instance.Decode<TPixel>(options, nativeStream);
            using Image<TPixel> actual = Image.Load<TPixel>(options, path);

            ImageComparer.Exact.VerifySimilarity(source, native);
            ImageComparer.Exact.VerifySimilarity(source, actual);
            ImageComparer.Exact.VerifySimilarity(original, source);

            // libjxl at the same effort gives the frames to expect, for example a patch reference frame at effort 5 and up. The libjxl
            // encoder accepts integer samples with at most 24 bits.
            if (depth.ExponentBits != 0 || bits <= 24)
            {
                using MemoryStream referenceStream = new();
                source.Save(referenceStream, new LibJxlReferenceEncoder { BitDepth = depth, Progressive = progressive, Effort = effort });
                referenceStream.Position = 0;
                VerifyFramesMatchNative(path, referenceStream, provider.Configuration);
            }

            Assert.Equal(depth, actual.Metadata.GetFormatMetadata(JxlFormat.Instance).BitDepth);
            Assert.Equal(colorType, actual.Metadata.GetFormatMetadata(JxlFormat.Instance).ColorType);
            Assert.Equal(depth, metadata.BitDepth);
            Assert.Equal(colorType, metadata.ColorType);
        }
    }
}
