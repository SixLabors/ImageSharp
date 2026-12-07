// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.Common;

public partial class SimdUtilsTests
{
    private ITestOutputHelper Output { get; }

    public SimdUtilsTests(ITestOutputHelper output) => this.Output = output;

    /// <summary>
    /// Verifies four-lane leading-zero counts and independent right shifts on each supported hardware path.
    /// </summary>
    [Fact]
    public void Vector128IntegerBitOperationsMatchScalar()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            ValidateVector128IntegerBitOperations,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Checks zero, unsigned endpoints, power-of-two neighbors and every permitted lane shift count.
    /// </summary>
    private static void ValidateVector128IntegerBitOperations()
    {
        uint[] values = [0, 1, 2, 3, 31, 32, 33, 63, 64, 65, 0x7FFFFFFE, 0x7FFFFFFF, 0x80000000, 0x80000001, uint.MaxValue];

        for (int start = 0; start < values.Length; start += Vector128<uint>.Count)
        {
            Vector128<uint> input = Vector128.Create(
                values[start],
                values[(start + 1) % values.Length],
                values[(start + 2) % values.Length],
                values[(start + 3) % values.Length]);

            Vector128<uint> actual = Vector128_.LeadingZeroCount(input);
            for (int lane = 0; lane < Vector128<uint>.Count; lane++)
            {
                Assert.Equal((uint)BitOperations.LeadingZeroCount(input.GetElement(lane)), actual.GetElement(lane));
            }
        }

        // Counts differ between lanes and cover the complete 0..31 contract. High unsigned bits must shift in zeros.
        Vector128<uint> words = Vector128.Create(uint.MaxValue, 0U, 0x80000001U, uint.MaxValue);
        for (uint start = 0; start < 32; start += (uint)Vector128<uint>.Count)
        {
            Vector128<uint> counts = Vector128.Create(start, start + 1, start + 2, start + 3);
            Vector128<uint> actual = Vector128_.ShiftRightLogicalVariable(words, counts);
            for (int lane = 0; lane < Vector128<uint>.Count; lane++)
            {
                Assert.Equal(words.GetElement(lane) >> (int)counts.GetElement(lane), actual.GetElement(lane));
            }
        }
    }

    /// <summary>
    /// Verifies that each byte is selected by the high bit of its mask byte on each supported hardware path.
    /// </summary>
    [Fact]
    public void Vector128BlendVariableSelectsByHighBit()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            ValidateVector128BlendVariable,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableSSE42 | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Uses mask bytes whose low bits differ from their high bit, and neighbors with different high bits.
    /// </summary>
    private static void ValidateVector128BlendVariable()
    {
        Vector128<byte> left = Vector128.Create((byte)0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15);
        Vector128<byte> right = Vector128.Create((byte)100, 101, 102, 103, 104, 105, 106, 107, 108, 109, 110, 111, 112, 113, 114, 115);
        Vector128<byte> mask = Vector128.Create((byte)0x80, 0x7F, 0xFF, 0x00, 0x01, 0xC0, 0x40, 0xFE, 0x81, 0x00, 0x80, 0x80, 0x7F, 0x7F, 0x3C, 0xA5);

        Vector128<byte> actual = Vector128_.BlendVariable(left, right, mask);

        for (int lane = 0; lane < Vector128<byte>.Count; lane++)
        {
            byte expected = (mask.GetElement(lane) & 0x80) != 0 ? right.GetElement(lane) : left.GetElement(lane);
            Assert.Equal(expected, actual.GetElement(lane));
        }
    }

    public static readonly TheoryData<int> ArraySizesDivisibleBy8 = new() { 0, 8, 16, 1024 };
    public static readonly TheoryData<int> ArraySizesDivisibleBy4 = new() { 0, 4, 8, 28, 1020 };
    public static readonly TheoryData<int> ArraySizesDivisibleBy3 = new() { 0, 3, 9, 36, 957 };
    public static readonly TheoryData<int> ArraySizesDivisibleBy32 = new() { 0, 32, 512 };
    public static readonly TheoryData<int> ArraySizesDivisibleBy64 = new() { 0, 64, 512 };

    public static readonly TheoryData<int> ArbitraryArraySizes = new()
    {
        0,
        1,
        2,
        3,
        4,
        7,
        8,
        9,
        15,
        16,
        17,
        63,
        64,
        255,
        511,
        512,
        513,
        514,
        515,
        516,
        517,
        518,
        519,
        520
    };

    [Theory]
    [MemberData(nameof(ArraySizesDivisibleBy64))]
    public void HwIntrinsics_BulkConvertByteToNormalizedFloat(int count)
    {
        if (!Sse2.IsSupported && !AdvSimd.IsSupported)
        {
            return;
        }

        static void RunTest(string serialized) => TestImpl_BulkConvertByteToNormalizedFloat(
                FeatureTestRunner.Deserialize<int>(serialized),
                (s, d) => SimdUtils.HwIntrinsics.ByteToNormalizedFloat(s.Span, d.Span));

        FeatureTestRunner.RunWithHwIntrinsicsFeature(
            RunTest,
            count,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX);
    }

    [Theory]
    [MemberData(nameof(ArbitraryArraySizes))]
    public void BulkConvertByteToNormalizedFloat(int count) => TestImpl_BulkConvertByteToNormalizedFloat(
            count,
            (s, d) => SimdUtils.ByteToNormalizedFloat(s.Span, d.Span));

    [Fact]
    public void VectorMultiplyAddUsesRuntimeOrderAndFusedContract() =>
        FeatureTestRunner.RunWithHwIntrinsicsFeature(
            RunVectorMultiplyAddUsesRuntimeOrderAndFusedContract,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    private static void RunVectorMultiplyAddUsesRuntimeOrderAndFusedContract()
    {
        Assert.Equal(Vector128.Create(11F), Vector128.MultiplyAddEstimate(Vector128.Create(2F), Vector128.Create(3F), Vector128.Create(5F)));
        Assert.Equal(Vector256.Create(11F), Vector256.MultiplyAddEstimate(Vector256.Create(2F), Vector256.Create(3F), Vector256.Create(5F)));
        Assert.Equal(Vector512.Create(11F), Vector512.MultiplyAddEstimate(Vector512.Create(2F), Vector512.Create(3F), Vector512.Create(5F)));

        // These associated-alpha components produce an exact midpoint that a separate multiply and add rounds incorrectly.
        float left = (68F / byte.MaxValue) * .625F;
        float right = 1F - (160F / byte.MaxValue);
        float addend = ((50F / byte.MaxValue) + (50F / byte.MaxValue)) * left;
        float expected = MathF.FusedMultiplyAdd(left, right, addend);

        Assert.Equal(Vector128.Create(expected), Vector128.FusedMultiplyAdd(Vector128.Create(left), Vector128.Create(right), Vector128.Create(addend)));
        Assert.Equal(Vector256.Create(expected), Vector256.FusedMultiplyAdd(Vector256.Create(left), Vector256.Create(right), Vector256.Create(addend)));
        Assert.Equal(Vector512.Create(expected), Vector512.FusedMultiplyAdd(Vector512.Create(left), Vector512.Create(right), Vector512.Create(addend)));
    }

    private static void TestImpl_BulkConvertByteToNormalizedFloat(
        int count,
        Action<Memory<byte>, Memory<float>> convert)
    {
        byte[] source = [.. Enumerable.Range(0, count).Select(i => (byte)i)];
        float[] result = new float[count];

        // A double-precision oracle keeps this expectation independent from either production implementation.
        float[] expected = [.. source.Select(b => (float)(b / (double)byte.MaxValue))];

        convert(source, result);

        Assert.Equal(expected, result);
    }

    [Theory]
    [MemberData(nameof(ArraySizesDivisibleBy64))]
    public void HwIntrinsics_BulkConvertNormalizedFloatToByteClampOverflows(int count)
    {
        if (!Sse2.IsSupported && !AdvSimd.IsSupported)
        {
            return;
        }

        static void RunTest(string serialized) => TestImpl_BulkConvertNormalizedFloatToByteClampOverflows(
                FeatureTestRunner.Deserialize<int>(serialized),
                (s, d) => SimdUtils.HwIntrinsics.NormalizedFloatToByteSaturate(s.Span, d.Span));

        FeatureTestRunner.RunWithHwIntrinsicsFeature(
            RunTest,
            count,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX2);
    }

    [Theory]
    [MemberData(nameof(ArbitraryArraySizes))]
    public void BulkConvertNormalizedFloatToByteClampOverflows(int count)
    {
        TestImpl_BulkConvertNormalizedFloatToByteClampOverflows(count, (s, d) => SimdUtils.NormalizedFloatToByteSaturate(s.Span, d.Span));

        // For small values, let's stress test the implementation a bit:
        if (count is > 0 and < 10)
        {
            for (int i = 0; i < 20; i++)
            {
                TestImpl_BulkConvertNormalizedFloatToByteClampOverflows(
                    count,
                    (s, d) => SimdUtils.NormalizedFloatToByteSaturate(s.Span, d.Span),
                    i + 42);
            }
        }
    }

    [Fact]
    public void BulkConvertNormalizedFloatToByteRoundsMidpointsToEven()
    {
        float[] midpointValues = [.. Enumerable.Range(0, byte.MaxValue).Select(x => (x + 0.5F) / byte.MaxValue)];
        float[] source = new float[1024];
        byte[] expected = new byte[source.Length];
        byte[] actual = new byte[source.Length];

        for (int i = 0; i < source.Length; i++)
        {
            int value = i % midpointValues.Length;
            source[i] = midpointValues[value];

            // Each source is the midpoint value + 0.5 after the scale by 255. A midpoint rounds to the even byte.
            expected[i] = (byte)Math.Round(value + 0.5D, MidpointRounding.ToEven);
        }

        SimdUtils.NormalizedFloatToByteSaturate(source, actual);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void BulkConvertFloatToByteRoundsMidpointsToEvenAndClampsOverflows()
    {
        float[] source = new float[1027];
        byte[] expected = new byte[source.Length];
        byte[] actual = new byte[source.Length];

        for (int i = 0; i < source.Length; i++)
        {
            float value = (i % 258) - .5F;
            source[i] = value;
            // Each value is an exact midpoint. It rounds to the even integer, then clamps to the byte range.
            expected[i] = (byte)Math.Clamp(Math.Round(value, MidpointRounding.ToEven), 0, byte.MaxValue);
        }

        SimdUtils.FloatToByteSaturate(source, actual);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ByteToNormalizedFloat_EveryShortLength_MatchesOracle_AtEveryVectorWidth() =>
        FeatureTestRunner.RunWithHwIntrinsicsFeature(
            RunByteToNormalizedFloatEveryShortLength,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX2 | HwIntrinsics.DisableHWIntrinsic);

    [Fact]
    public void ByteToNormalizedFloat_EveryByteValue_EqualsScalarDivision_AtEveryVectorWidth() =>
        FeatureTestRunner.RunWithHwIntrinsicsFeature(
            RunByteToNormalizedFloatEveryByteValue,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX2 | HwIntrinsics.DisableHWIntrinsic);

    [Fact]
    public void DivideByReciprocalParts_EqualsDivision_ForEveryByteAndUInt16Value()
    {
        // The scalar contract is x / maximum in single precision. The owner must give the same float for each integer input
        // from 0 to the maximum, at each vector width.
        static void AssertEqualsDivision(int maximum, float high, float low)
        {
            for (int x = 0; x <= maximum; x++)
            {
                float expected = x / (float)maximum;

                Assert.Equal(
                    Vector128.Create(expected),
                    Vector128_.DivideByReciprocalParts(Vector128.Create((float)x), Vector128.Create(high), Vector128.Create(low)));
                Assert.Equal(
                    Vector256.Create(expected),
                    Vector256_.DivideByReciprocalParts(Vector256.Create((float)x), Vector256.Create(high), Vector256.Create(low)));
                Assert.Equal(
                    Vector512.Create(expected),
                    Vector512_.DivideByReciprocalParts(Vector512.Create((float)x), Vector512.Create(high), Vector512.Create(low)));
            }
        }

        AssertEqualsDivision(byte.MaxValue, Numerics.ByteReciprocalHigh, Numerics.ByteReciprocalLow);
        AssertEqualsDivision(ushort.MaxValue, Numerics.UInt16ReciprocalHigh, Numerics.UInt16ReciprocalLow);
    }

    [Fact]
    public void FloatToByteSaturate_EveryShortLength_MatchesOracle_AtEveryVectorWidth() =>
        FeatureTestRunner.RunWithHwIntrinsicsFeature(
            RunFloatToByteSaturateEveryShortLength,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX2 | HwIntrinsics.DisableHWIntrinsic);

    [Fact]
    public void RgbPlanes_EveryShortLength_MatchesSinglePixels_AtEveryVectorWidth() =>
        FeatureTestRunner.RunWithHwIntrinsicsFeature(
            RunRgbPlanesEveryShortLength,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX2 | HwIntrinsics.DisableHWIntrinsic);

    private static void RunRgbPlanesEveryShortLength()
    {
        // The lengths cover rows shorter than one batch and every tail after whole batches of 64, 32, 16 or 8 pixels.
        // Thus, the 4-pixel steps and the scalar remainder of 1 to 3 pixels run at each width.
        // The arrays have the exact row length, so a read or write past the row fails.
        Random random = new(44);
        for (int count = 0; count <= 130; count++)
        {
            byte[] r = random.GenerateRandomByteArray(count);
            byte[] g = random.GenerateRandomByteArray(count);
            byte[] b = random.GenerateRandomByteArray(count);
            byte[] a = random.GenerateRandomByteArray(count);

            Rgb24[] rgb = new Rgb24[count];
            Rgba32[] opaque = new Rgba32[count];
            Rgba32[] rgba = new Rgba32[count];
            SimdUtils.PackFromRgbPlanes(r, g, b, rgb);
            SimdUtils.PackFromRgbPlanes(r, g, b, opaque);
            SimdUtils.PackFromRgbaPlanes(r, g, b, a, rgba);

            float[] red = new float[count];
            float[] green = new float[count];
            float[] blue = new float[count];
            SimdUtils.UnpackToRgbPlanes(red, green, blue, rgb);

            for (int i = 0; i < count; i++)
            {
                Assert.Equal(new Rgb24(r[i], g[i], b[i]), rgb[i]);
                Assert.Equal(new Rgba32(r[i], g[i], b[i], byte.MaxValue), opaque[i]);
                Assert.Equal(new Rgba32(r[i], g[i], b[i], a[i]), rgba[i]);
                Assert.Equal((float)r[i], red[i]);
                Assert.Equal((float)g[i], green[i]);
                Assert.Equal((float)b[i], blue[i]);
            }
        }
    }

    private static void RunByteToNormalizedFloatEveryShortLength()
    {
        // The lengths cover rows shorter than one main-loop step and every tail length after whole steps (64, 32, or 16 bytes
        // per step). Thus, each narrower step, the 4-byte steps, and the scalar remainder of 1 to 3 bytes run.
        Random random = new(42);
        for (int count = 0; count <= 130; count++)
        {
            byte[] source = new byte[count];
            random.NextBytes(source);
            float[] result = new float[count];
            float[] expected = [.. source.Select(b => (float)(b / (double)byte.MaxValue))];

            SimdUtils.ByteToNormalizedFloat(source, result);

            Assert.Equal(expected, result);

            // The alpha forms take whole RGBA pixels; the oracle applies the operator to each pixel of the oracle row.
            int pixelBytes = count & ~3;
            float[] associated = new float[pixelBytes];
            SimdUtils.ByteToNormalizedFloat<PixelOperations.AssociateOperator>(source.AsSpan(0, pixelBytes), associated);
            for (int i = 0; i < pixelBytes; i += 4)
            {
                Vector128<float> pixel = PixelOperations.AssociateOperator.Apply(Vector128.Create(expected, i));
                Assert.Equal(pixel, Vector128.Create(associated, i));
            }
        }
    }

    private static void RunByteToNormalizedFloatEveryByteValue()
    {
        // The scalar contract is Rgba32.ToVector4(): each byte divided by 255 in single precision.
        // A row of 4, 16, 32 or 64 bytes runs only the 4-byte step, the 128-bit, the 256-bit or the 512-bit loop, when that width
        // is accelerated. Each row length goes through all 256 byte values, so every value passes through every step.
        byte[] values = new byte[256];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = (byte)i;
        }

        foreach (int rowLength in (int[])[4, 16, 32, 64])
        {
            for (int start = 0; start < values.Length; start += rowLength)
            {
                ReadOnlySpan<byte> row = values.AsSpan(start, rowLength);
                float[] result = new float[rowLength];

                SimdUtils.ByteToNormalizedFloat(row, result);

                for (int i = 0; i < rowLength; i++)
                {
                    Assert.Equal(row[i] / (float)byte.MaxValue, result[i]);
                }
            }
        }
    }

    private static void RunFloatToByteSaturateEveryShortLength()
    {
        Random random = new(43);
        float[] specials =
        [
            float.NaN, float.PositiveInfinity, float.NegativeInfinity, -0F, 0F, 1F, -1F, 2F, 1e30F, .5F / byte.MaxValue, 254.5F / byte.MaxValue
        ];

        // Scalar rule of the conversion: NaN to 0, clamp to [0, 1], scale by 255, then round to the nearest integer with ties
        // to even.
        static byte Oracle(float x)
        {
            float clamped = x >= 0F ? (x > 1F ? 1F : x) : 0F;
            return (byte)MathF.Round(clamped * byte.MaxValue, MidpointRounding.ToEven);
        }

        for (int count = 0; count <= 130; count++)
        {
            float[] source = new float[count];
            for (int i = 0; i < count; i++)
            {
                source[i] = random.Next(5) == 0 ? specials[random.Next(specials.Length)] : (float)((random.NextDouble() * 1.5) - .25);
            }

            byte[] result = new byte[count];
            SimdUtils.NormalizedFloatToByteSaturate(source, result);

            Assert.Equal([.. source.Select(Oracle)], result);

            // The byte-magnitude form (scale 1, used for associated pixels) clamps to [0, 255] and then rounds the same way.
            // Every third value is an exact midpoint, so the tail steps must round ties to even.
            float[] magnitudes = [.. source.Select((x, i) => i % 3 == 0 ? (i % 258) - .5F : x * byte.MaxValue)];
            byte[] magnitudeResult = new byte[count];
            SimdUtils.FloatToByteSaturate(magnitudes, magnitudeResult);
            Assert.Equal(
                [.. magnitudes.Select(x => (byte)MathF.Round(x >= 0F ? (x > byte.MaxValue ? byte.MaxValue : x) : 0F, MidpointRounding.ToEven))],
                magnitudeResult);

            // The unassociate form takes whole RGBA pixels: the operator per pixel, then the same rule per component.
            int pixelFloats = count & ~3;
            byte[] unassociated = new byte[pixelFloats];
            SimdUtils.NormalizedFloatToByteSaturate<PixelOperations.UnassociateOperator>(source.AsSpan(0, pixelFloats), unassociated);
            for (int i = 0; i < pixelFloats; i += 4)
            {
                Vector128<float> pixel = PixelOperations.UnassociateOperator.Apply(Vector128.Create(source, i));
                for (int c = 0; c < 4; c++)
                {
                    Assert.Equal(Oracle(pixel.GetElement(c)), unassociated[i + c]);
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(ArbitraryArraySizes))]
    public void PackFromRgbPlanes_Rgb24(int count) => TestPackFromRgbPlanes<Rgb24>(
            count,
            (r, g, b, actual) =>
                SimdUtils.PackFromRgbPlanes(r, g, b, actual));

    [Theory]
    [MemberData(nameof(ArbitraryArraySizes))]
    public void PackFromRgbPlanes_Rgba32(int count) => TestPackFromRgbPlanes<Rgba32>(
            count,
            (r, g, b, actual) =>
                SimdUtils.PackFromRgbPlanes(r, g, b, actual));

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(33)]
    public void PackFromRgbPlanes_Rgba32_DoesNotReadOrWritePadding(int count)
    {
        byte[] red = new byte[count + 3];
        byte[] green = new byte[count + 3];
        byte[] blue = new byte[count + 3];
        Rgba32 sentinel = new(17, 18, 19, 20);
        Rgba32[] destination = new Rgba32[count + 3];
        Array.Fill(destination, sentinel);

        for (int i = 0; i < count; i++)
        {
            red[i] = (byte)i;
            green[i] = (byte)(i + 40);
            blue[i] = (byte)(i + 80);
        }

        // Backing arrays extend past the passed source slices, so a stray read stays addressable
        // and becomes visible in the output instead of relying on a memory fault.
        SimdUtils.PackFromRgbPlanes(red.AsSpan(0, count), green.AsSpan(0, count), blue.AsSpan(0, count), destination);

        for (int i = 0; i < count; i++)
        {
            Assert.Equal(new Rgba32(red[i], green[i], blue[i]), destination[i]);
        }

        for (int i = count; i < destination.Length; i++)
        {
            Assert.Equal(sentinel, destination[i]);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(31)]
    public void PackFromRgbPlanes_Rgb24_ScalarRemainderStopsAtSourceLength(int count)
    {
        byte[] red = new byte[count + 3];
        byte[] green = new byte[count + 3];
        byte[] blue = new byte[count + 3];
        Rgb24 sentinel = new(17, 18, 19);
        Rgb24[] destination = new Rgb24[count + 3];
        Array.Fill(destination, sentinel);

        for (int i = 0; i < count; i++)
        {
            red[i] = (byte)i;
            green[i] = (byte)(i + 40);
            blue[i] = (byte)(i + 80);
        }

        // All counts stay below the AVX2 group of 32, whose stores legitimately use
        // the three destination padding pixels; only the scalar remainder runs here.
        SimdUtils.PackFromRgbPlanes(red.AsSpan(0, count), green.AsSpan(0, count), blue.AsSpan(0, count), destination);

        for (int i = 0; i < count; i++)
        {
            Assert.Equal(new Rgb24(red[i], green[i], blue[i]), destination[i]);
        }

        for (int i = count; i < destination.Length; i++)
        {
            Assert.Equal(sentinel, destination[i]);
        }
    }

    [Fact]
    public void PackFromRgbPlanesReduce_Rgb24()
    {
        if (!Avx2.IsSupported)
        {
            return;
        }

        byte[] r = [.. Enumerable.Range(0, 32).Select(x => (byte)x)];
        byte[] g = [.. Enumerable.Range(100, 32).Select(x => (byte)x)];
        byte[] b = [.. Enumerable.Range(200, 32).Select(x => (byte)x)];
        Rgb24[] d = new Rgb24[32];

        ReadOnlySpan<byte> rr = r.AsSpan();
        ReadOnlySpan<byte> gg = g.AsSpan();
        ReadOnlySpan<byte> bb = b.AsSpan();
        Span<Rgb24> dd = d.AsSpan();

        SimdUtils.HwIntrinsics.PackFromRgbPlanesReduce(ref rr, ref gg, ref bb, ref dd);

        for (int i = 0; i < 32; i++)
        {
            Assert.Equal(i, d[i].R);
            Assert.Equal(i + 100, d[i].G);
            Assert.Equal(i + 200, d[i].B);
        }

        Assert.Equal(0, rr.Length);
        Assert.Equal(0, gg.Length);
        Assert.Equal(0, bb.Length);
        Assert.Equal(0, dd.Length);
    }

    [Fact]
    public void PackFromRgbPlanesReduce_Rgba32()
    {
        if (!Avx2.IsSupported)
        {
            return;
        }

        byte[] r = [.. Enumerable.Range(0, 32).Select(x => (byte)x)];
        byte[] g = [.. Enumerable.Range(100, 32).Select(x => (byte)x)];
        byte[] b = [.. Enumerable.Range(200, 32).Select(x => (byte)x)];

        Rgba32[] d = new Rgba32[32];

        ReadOnlySpan<byte> rr = r.AsSpan();
        ReadOnlySpan<byte> gg = g.AsSpan();
        ReadOnlySpan<byte> bb = b.AsSpan();
        Span<Rgba32> dd = d.AsSpan();

        SimdUtils.HwIntrinsics.PackFromRgbPlanesReduce(ref rr, ref gg, ref bb, ref dd);

        for (int i = 0; i < 32; i++)
        {
            Assert.Equal(i, d[i].R);
            Assert.Equal(i + 100, d[i].G);
            Assert.Equal(i + 200, d[i].B);
            Assert.Equal(255, d[i].A);
        }

        Assert.Equal(0, rr.Length);
        Assert.Equal(0, gg.Length);
        Assert.Equal(0, bb.Length);
        Assert.Equal(0, dd.Length);
    }

    internal static void TestPackFromRgbPlanes<TPixel>(int count, Action<byte[], byte[], byte[], TPixel[]> packMethod)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Random rnd = new(42);
        byte[] r = rnd.GenerateRandomByteArray(count);
        byte[] g = rnd.GenerateRandomByteArray(count);
        byte[] b = rnd.GenerateRandomByteArray(count);

        TPixel[] expected = new TPixel[count];
        for (int i = 0; i < count; i++)
        {
            expected[i] = TPixel.FromRgb24(new Rgb24(r[i], g[i], b[i]));
        }

        TPixel[] actual = new TPixel[count];
        packMethod(r, g, b, actual);

        Assert.True(expected.AsSpan().SequenceEqual(actual));
    }

    private static void TestImpl_BulkConvertNormalizedFloatToByteClampOverflows(
        int count,
        Action<Memory<float>,
        Memory<byte>> convert,
        int seed = -1)
    {
        seed = seed > 0 ? seed : count;
        float[] source = new Random(seed).GenerateRandomFloatArray(count, -0.2f, 1.2f);
        ReadOnlySpan<float> specialValues = [float.NaN, float.NegativeInfinity, float.PositiveInfinity, 2F, -2F, -0F];

        // Place exceptional values in successive SIMD blocks while retaining random values in the other lanes.
        for (int i = 0; i < source.Length; i += 16)
        {
            source[i] = specialValues[(i / 16) % specialValues.Length];
        }

        byte[] expected = [.. source.Select(NormalizedFloatToByte)];
        byte[] actual = new byte[count];

        convert(source, actual);

        Assert.Equal(expected, actual);
    }

    private static byte NormalizedFloatToByte(float f) => float.IsNaN(f) ? (byte)0 : (byte)Math.Min(255f, Math.Max(0f, (f * 255f) + 0.5f));
}
