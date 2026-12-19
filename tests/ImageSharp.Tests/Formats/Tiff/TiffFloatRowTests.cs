// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.Formats.Tiff;
using SixLabors.ImageSharp.Formats.Tiff.ColorConverters;
using SixLabors.ImageSharp.Formats.Tiff.Constants;
using SixLabors.ImageSharp.Formats.Tiff.Readers;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.Common;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.Formats.Tiff;

[Trait("Format", "Tiff")]
public class TiffFloatRowTests
{
    /// <summary>
    /// Checks that the default floating-point layout preserves the source components.
    /// </summary>
    [Fact]
    public void FloatEncoder_SelectsDepthFromSourceComponents()
    {
        // Alpha needs RGBA even if the source has no color or only luminance.
        Verify(new A8(85), TiffBitsPerPixel.Bit128, new Rgba32(0, 0, 0, 85));
        Verify(new La16(85, 170), TiffBitsPerPixel.Bit128, new Rgba32(85, 85, 85, 170));

        // The low word stores red and the high word stores green. Both need independent samples.
        Verify(new Rg32(0xAAAA5555), TiffBitsPerPixel.Bit96, new Rgba32(85, 170, 0, 255));

        static void Verify<TPixel>(TPixel pixel, TiffBitsPerPixel depth, Rgba32 expected)
            where TPixel : unmanaged, IPixel<TPixel>
        {
            using Image<TPixel> input = new(1, 1, pixel);
            TiffEncoder encoder = new() { SampleFormat = TiffSampleFormat.Float };
            using Image<Rgba32> output = input.RoundTripThroughEncoder<Rgba32>(encoder);
            TiffFrameMetadata metadata = output.Frames.RootFrame.Metadata.GetTiffMetadata();

            Assert.Equal(TiffSampleFormat.Float, metadata.SampleFormat);
            Assert.Equal(depth, metadata.BitsPerPixel);
            Assert.Equal(expected, output[0, 0]);
        }
    }

    /// <summary>
    /// Checks finite color bounds and exact finite samples through the float writer at each SIMD width and scalar fallback.
    /// </summary>
    [Fact]
    public void FloatRgbWriter_AppliesFiniteColorBoundsAcrossSimdAndTail()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            RunFloatRgbWriter,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Checks four-component associated float output at zero and nonzero alpha.
    /// </summary>
    [Fact]
    public void FloatRgbaWriter_PreservesAssociatedSamplesAcrossSimdAndTail()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            RunFloatRgbaWriter,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Checks grayscale output from single-channel and luminance-alpha pixels.
    /// </summary>
    /// <param name="whiteIsZero">Whether the stored grayscale samples are inverted.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FloatSingleComponentWriter_PreservesSamplesAcrossSimdAndTail(bool whiteIsZero)
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            RunFloatSingleComponentWriter,
            whiteIsZero,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Checks BT.709 grayscale output from a four-component floating-point source.
    /// </summary>
    [Fact]
    public void FloatColorToGrayscaleWriter_UsesBt709AcrossSimdAndTail()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            RunFloatColorToGrayscaleWriter,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Encodes three-component float samples and checks finite color bounds and unchanged finite component bits.
    /// </summary>
    private static void RunFloatRgbWriter()
    {
        // The writer uses 64-pixel blocks. Width 71 gives a full block, then
        // a four-pixel SIMD group and a three-pixel scalar tail.
        const int width = 71;

        // Signed zero must survive finite color conversion. The NaN payload verifies that invalid input
        // becomes the finite minimum rather than surviving through a raw storage path.
        float[] samples =
        [
            2.5F,
            -.5F,
            0.1F,
            BitConverter.Int32BitsToSingle(unchecked((int)0x80000000)),
            float.PositiveInfinity,
            float.NegativeInfinity,
            BitConverter.Int32BitsToSingle(unchecked(0x7FC01234)),
            .25F
        ];

        using Image<RgbaVector> input = new(width, 1);
        for (int x = 0; x < width; x++)
        {
            input[x, 0] = new RgbaVector
            {
                R = samples[x % samples.Length],
                G = samples[(x + 2) % samples.Length],
                B = samples[(x + 4) % samples.Length],
                A = .5F
            };
        }

        using Image<RgbaVector> output = input.RoundTripThroughEncoder<RgbaVector>(
            new TiffEncoder { SampleFormat = TiffSampleFormat.Float, BitsPerPixel = TiffBitsPerPixel.Bit96, Compression = TiffCompression.None });

        for (int x = 0; x < width; x++)
        {
            RgbaVector expected = input[x, 0];
            RgbaVector actual = output[x, 0];
            Assert.Equal(GetExpectedFiniteColorBits(expected.R), BitConverter.SingleToInt32Bits(actual.R));
            Assert.Equal(GetExpectedFiniteColorBits(expected.G), BitConverter.SingleToInt32Bits(actual.G));
            Assert.Equal(GetExpectedFiniteColorBits(expected.B), BitConverter.SingleToInt32Bits(actual.B));
            Assert.Equal(1F, actual.A);
        }
    }

    /// <summary>
    /// Encodes associated samples without losing stored color at zero alpha.
    /// </summary>
    private static void RunFloatRgbaWriter()
    {
        // The second block includes one full SIMD group and a three-pixel tail.
        const int width = 71;

        using Image<RgbaVectorP> input = new(width, 1);
        for (int x = 0; x < width; x++)
        {
            input[x, 0] = new RgbaVectorP { R = 2.5F + (x * .125F), G = -.5F, B = .25F, A = x % 2 == 0 ? 0F : .5F };
        }

        using Image<RgbaVectorP> output = input.RoundTripThroughEncoder<RgbaVectorP>(
            new TiffEncoder { SampleFormat = TiffSampleFormat.Float, BitsPerPixel = TiffBitsPerPixel.Bit128, Compression = TiffCompression.None });

        for (int x = 0; x < width; x++)
        {
            RgbaVectorP expected = input[x, 0];
            RgbaVectorP actual = output[x, 0];
            Assert.Equal(BitConverter.SingleToInt32Bits(expected.R), BitConverter.SingleToInt32Bits(actual.R));
            Assert.Equal(BitConverter.SingleToInt32Bits(expected.G), BitConverter.SingleToInt32Bits(actual.G));
            Assert.Equal(BitConverter.SingleToInt32Bits(expected.B), BitConverter.SingleToInt32Bits(actual.B));
            Assert.Equal(BitConverter.SingleToInt32Bits(expected.A), BitConverter.SingleToInt32Bits(actual.A));
        }
    }

    /// <summary>
    /// Checks that a grayscale TIFF preserves each intensity when it drops alpha.
    /// </summary>
    /// <param name="serialized">Whether to use the WhiteIsZero interpretation.</param>
    private static void RunFloatSingleComponentWriter(string serialized)
    {
        bool whiteIsZero = FeatureTestRunner.Deserialize<bool>(serialized);

        // Exercise the 64-pixel block boundary, a full SIMD group, and its tail.
        const int width = 71;
        float[] samples = [2.5F, -.5F, .25F, 1F, 0F, 4F];

        using Image<HalfSingle> input = new(width, 1);
        for (int x = 0; x < width; x++)
        {
            input[x, 0] = PixelOperations<HalfSingle>.Instance.FromVector4WithoutCompanding(
                input.Configuration,
                new Vector4(samples[x % samples.Length], 0F, 0F, 1F),
                PixelVectorRepresentation.Native);
        }

        TiffEncoder encoder = new()
        {
            SampleFormat = TiffSampleFormat.Float,
            BitsPerPixel = TiffBitsPerPixel.Bit32,
            PhotometricInterpretation = whiteIsZero ? TiffPhotometricInterpretation.WhiteIsZero : TiffPhotometricInterpretation.BlackIsZero,
            Compression = TiffCompression.None
        };

        using Image<RgbaVector> output = input.RoundTripThroughEncoder<RgbaVector>(encoder);

        // A second BT.709 calculation on three copies of 140 / 255 changes the last bit.
        // The same intensity in 16-bit storage is 140 * 257. Alpha must not change either sample.
        using Image<La16> bytes = new(width, 1, new La16(140, 127));
        using Image<La32> words = new(width, 1, new La32(140 * 257, 32768));
        using Image<RgbaVector> byteOutput = bytes.RoundTripThroughEncoder<RgbaVector>(encoder);
        using Image<RgbaVector> wordOutput = words.RoundTripThroughEncoder<RgbaVector>(encoder);

        for (int x = 0; x < width; x++)
        {
            float expectedSample = PixelOperations<HalfSingle>.Instance.ToVector4(input.Configuration, input[x, 0], PixelVectorRepresentation.Native).X;
            Assert.Equal(BitConverter.SingleToInt32Bits(expectedSample), BitConverter.SingleToInt32Bits(output[x, 0].R));
            Assert.Equal(140F / 255F, byteOutput[x, 0].R);
            Assert.Equal(140F / 255F, wordOutput[x, 0].R);
        }
    }

    /// <summary>
    /// Encodes color as grayscale and checks the stored BT.709 intensity through decoding.
    /// </summary>
    private static void RunFloatColorToGrayscaleWriter()
    {
        // The seven pixels after the first block exercise both SIMD and scalar packing.
        const int width = 71;
        using Image<RgbaVector> input = new(width, 1);

        // A single active channel distinguishes clamping before the weighted sum from clamping after it.
        // The first three samples also check that extended values keep their original magnitude.
        ReadOnlySpan<RgbaVector> samples =
        [
            new() { R = 2F, G = 0F, B = 0F, A = 1F },
            new() { R = 0F, G = -2F, B = 0F, A = 1F },
            new() { R = 0F, G = 0F, B = 4F, A = 1F },
            new() { R = float.PositiveInfinity, G = 0F, B = 0F, A = 1F },
            new() { R = 0F, G = float.NegativeInfinity, B = 0F, A = 1F },
            new() { R = 0F, G = 0F, B = float.NaN, A = 1F },
            new() { R = float.MaxValue, G = 0F, B = 0F, A = 0.5F }
        ];

        for (int x = 0; x < width; x++)
        {
            input[x, 0] = samples[x % samples.Length];
        }

        using Image<RgbaVector> output = input.RoundTripThroughEncoder<RgbaVector>(
            new TiffEncoder
            {
                SampleFormat = TiffSampleFormat.Float,
                BitsPerPixel = TiffBitsPerPixel.Bit32,
                PhotometricInterpretation = TiffPhotometricInterpretation.BlackIsZero,
                Compression = TiffCompression.None
            });

        // NaN maps to the lower bound. Each finite component contributes its BT.709 weight.
        ReadOnlySpan<float> expected =
        [
            2F * .2126F,
            -2F * .7152F,
            4F * .0722F,
            65504F * .2126F,
            -65504F * .7152F,
            -65504F * .0722F,
            65504F * .2126F
        ];

        for (int x = 0; x < width; x++)
        {
            float luminance = expected[x % expected.Length];
            Assert.Equal(BitConverter.SingleToInt32Bits(luminance), BitConverter.SingleToInt32Bits(output[x, 0].R));
        }
    }

    /// <summary>
    /// Float row decoding applies finite RGB and opacity bounds consistently at SIMD widths and scalar tails.
    /// </summary>
    /// <param name="count">The decoded row length.</param>
    [Theory]
    [MemberData(nameof(SimdUtilsTests.ArbitraryArraySizes), MemberType = typeof(SimdUtilsTests))]
    public void FloatDecoderRows_ApplyFiniteColorBoundsAcrossSimdAndTail(int count)
    {
        static void RunTest(string serialized) => AssertFloatDecoderRows(FeatureTestRunner.Deserialize<int>(serialized));

        FeatureTestRunner.RunWithHwIntrinsicsFeature(
            RunTest,
            count,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);
    }

    /// <summary>
    /// Checks the TIFF row decoders through their Decode contract at SIMD widths and tails.
    /// </summary>
    /// <param name="count">The number of pixels in the row.</param>
    private static void AssertFloatDecoderRows(int count)
    {
        // Nonfinite samples must use finite RGB bounds. Bit comparisons also detect changes to signed zero
        // and finite HDR samples, which must not be clipped to the SDR interval.
        float[] values =
        [
            BitConverter.Int32BitsToSingle(unchecked(0x7FC01234)),
            float.PositiveInfinity,
            float.NegativeInfinity,
            BitConverter.Int32BitsToSingle(unchecked((int)0x80000000)),
            -2.5F,
            0.1F,
            1F,
            65504F
        ];

        float[] triplets = new float[count * 3];
        float[] quads = new float[count * 4];
        float[] singles = new float[count];
        for (int i = 0; i < count; i++)
        {
            for (int component = 0; component < 4; component++)
            {
                float sample = values[((i * 4) + component) % values.Length];
                quads[(i * 4) + component] = sample;
                if (component < 3)
                {
                    triplets[(i * 3) + component] = sample;
                }
            }

            singles[i] = values[i % values.Length];
        }

        Configuration configuration = Configuration.Default;
        using Buffer2D<RgbaVector> pixels = configuration.MemoryAllocator.Allocate2D<RgbaVector>(Math.Max(count, 1), 1);

        for (int byteOrder = 0; byteOrder < 2; byteOrder++)
        {
            bool reverseEndianness = byteOrder != 0;
            bool isBigEndian = reverseEndianness == BitConverter.IsLittleEndian;
            byte[] packedTriplets = MemoryMarshal.AsBytes(triplets.AsSpan()).ToArray();
            byte[] packedQuads = MemoryMarshal.AsBytes(quads.AsSpan()).ToArray();
            byte[] packedSingles = MemoryMarshal.AsBytes(singles.AsSpan()).ToArray();
            if (reverseEndianness)
            {
                ReverseSamples(packedTriplets);
                ReverseSamples(packedQuads);
                ReverseSamples(packedSingles);
            }

            TiffColorDecoder<RgbaVector, TiffFloat32Source, TiffFloatRgbOperator> rgb = new(
                configuration,
                new TiffFloat32Source(isBigEndian, hasAlpha: false),
                default(TiffFloatRgbOperator));

            rgb.Decode(packedTriplets, pixels, 0, 0, count, 1);
            for (int i = 0; i < count; i++)
            {
                RgbaVector actual = pixels.DangerousGetRowSpan(0)[i];
                Assert.Equal(GetExpectedFiniteColorBits(triplets[i * 3]), BitConverter.SingleToInt32Bits(actual.R));
                Assert.Equal(GetExpectedFiniteColorBits(triplets[(i * 3) + 1]), BitConverter.SingleToInt32Bits(actual.G));
                Assert.Equal(GetExpectedFiniteColorBits(triplets[(i * 3) + 2]), BitConverter.SingleToInt32Bits(actual.B));
                Assert.Equal(1F, actual.A);
            }

            TiffColorDecoder<RgbaVector, TiffFloat32Source, TiffFloatRgbaOperator> rgba = new(
                configuration,
                new TiffFloat32Source(isBigEndian, hasAlpha: true),
                new TiffFloatRgbaOperator(associated: false));

            rgba.Decode(packedQuads, pixels, 0, 0, count, 1);
            for (int i = 0; i < count; i++)
            {
                RgbaVector actual = pixels.DangerousGetRowSpan(0)[i];
                Assert.Equal(GetExpectedFiniteColorBits(quads[i * 4]), BitConverter.SingleToInt32Bits(actual.R));
                Assert.Equal(GetExpectedFiniteColorBits(quads[(i * 4) + 1]), BitConverter.SingleToInt32Bits(actual.G));
                Assert.Equal(GetExpectedFiniteColorBits(quads[(i * 4) + 2]), BitConverter.SingleToInt32Bits(actual.B));

                // Alpha represents opacity in [0,1]; RGB uses the finite color range [-65504,65504].
                float alpha = quads[(i * 4) + 3];
                float expectedAlpha = float.IsNaN(alpha) ? 0F : Math.Clamp(alpha, 0F, 1F);
                Assert.Equal(BitConverter.SingleToInt32Bits(expectedAlpha), BitConverter.SingleToInt32Bits(actual.A));
            }

            TiffColorDecoder<RgbaVector, TiffGrayFloat32Source, TiffGrayFloatOperator> grayscale = new(
                configuration,
                new TiffGrayFloat32Source(isBigEndian),
                new TiffGrayFloatOperator(whiteIsZero: false));

            grayscale.Decode(packedSingles, pixels, 0, 0, count, 1);
            for (int i = 0; i < count; i++)
            {
                RgbaVector actual = pixels.DangerousGetRowSpan(0)[i];
                int expected = GetExpectedFiniteColorBits(singles[i]);
                Assert.Equal(expected, BitConverter.SingleToInt32Bits(actual.R));
                Assert.Equal(expected, BitConverter.SingleToInt32Bits(actual.G));
                Assert.Equal(expected, BitConverter.SingleToInt32Bits(actual.B));
                Assert.Equal(1F, actual.A);
            }
        }
    }

    /// <summary>
    /// Applies the finite color range [-65504,65504] independently of pixel packing and retains in-range component bits.
    /// </summary>
    /// <param name="value">The stored TIFF sample.</param>
    /// <returns>The expected bits after NaN and infinity use finite color bounds.</returns>
    private static int GetExpectedFiniteColorBits(float value)
        => BitConverter.SingleToInt32Bits(float.IsNaN(value) ? -65504F : Math.Clamp(value, -65504F, 65504F));

    [Theory]
    [MemberData(nameof(SimdUtilsTests.ArbitraryArraySizes), MemberType = typeof(SimdUtilsTests))]
    public void WhiteIsZeroFloatRows_InvertAcrossSimdAndTail(int count)
    {
        static void RunTest(string serialized) => AssertWhiteIsZeroFloatRows(FeatureTestRunner.Deserialize<int>(serialized));

        FeatureTestRunner.RunWithHwIntrinsicsFeature(
            RunTest,
            count,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);
    }

    /// <summary>
    /// Checks WhiteIsZero using finite samples, including values outside zero to one.
    /// </summary>
    /// <param name="count">The number of pixels in the row.</param>
    private static void AssertWhiteIsZeroFloatRows(int count)
    {
        float[] values = [0F, 0.25F, 0.5F, 1F, 2F];
        float[] samples = new float[count];
        for (int i = 0; i < count; i++)
        {
            samples[i] = values[i % values.Length];
        }

        Configuration configuration = Configuration.Default;
        using Buffer2D<RgbaVector> pixels = configuration.MemoryAllocator.Allocate2D<RgbaVector>(Math.Max(count, 1), 1);
        TiffColorDecoder<RgbaVector, TiffGrayFloat32Source, TiffGrayFloatOperator> decoder = new(
            configuration,
            new TiffGrayFloat32Source(!BitConverter.IsLittleEndian),
            new TiffGrayFloatOperator(whiteIsZero: true));

        decoder.Decode(MemoryMarshal.AsBytes(samples.AsSpan()), pixels, 0, 0, count, 1);

        for (int i = 0; i < count; i++)
        {
            RgbaVector actual = pixels.DangerousGetRowSpan(0)[i];
            Assert.Equal(1F - samples[i], actual.R);
            Assert.Equal(actual.R, actual.G);
            Assert.Equal(actual.R, actual.B);
            Assert.Equal(1F, actual.A);
        }
    }

    /// <summary>
    /// Reverses each stored float sample without changing sample order.
    /// </summary>
    /// <param name="samples">The packed sample bytes.</param>
    private static void ReverseSamples(Span<byte> samples)
    {
        for (int i = 0; i < samples.Length; i += sizeof(float))
        {
            samples.Slice(i, sizeof(float)).Reverse();
        }
    }
}
