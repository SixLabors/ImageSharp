// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Common.Helpers.Shuffle;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.PixelFormats.Operations;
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
        Vector128<byte> mask = Vector128.Create(0x80, 0x7F, 0xFF, 0x00, 0x01, 0xC0, 0x40, 0xFE, 0x81, 0x00, 0x80, 0x80, 0x7F, 0x7F, 0x3C, 0xA5);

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
                (s, d) => SimdUtils.HwIntrinsics.PackByteMagnitudes<PixelOperations.WriteUnassociatedUnormOperator<byte>, XYZWShuffle4>(s.Span, d.Span));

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
    public void DivideByReciprocalParts_EqualsDivision_ForEveryIntegerValue_AtEveryVectorWidth() =>
        FeatureTestRunner.RunWithHwIntrinsicsFeature(
            RunDivideByReciprocalPartsEveryIntegerValue,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX);

    [Fact]
    public void DivideByReciprocalParts_EqualsDivision_ForEveryJpegOperatorInput_AtEveryVectorWidth() =>
        FeatureTestRunner.RunWithHwIntrinsicsFeature(
            RunDivideByReciprocalPartsEveryJpegOperatorInput,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX);

    /// <summary>
    /// Checks every integer value against the divisors that the codecs use for integer sample codes.
    /// </summary>
    private static void RunDivideByReciprocalPartsEveryIntegerValue()
    {
        // The byte and ushort constants are the parts of 255 and 65535.
        Numerics.GetReciprocalParts(byte.MaxValue, out float byteHigh, out float byteLow);
        Numerics.GetReciprocalParts(ushort.MaxValue, out float uint16High, out float uint16Low);
        Assert.Equal(Numerics.ByteReciprocalHigh, byteHigh);
        Assert.Equal(Numerics.ByteReciprocalLow, byteLow);
        Assert.Equal(Numerics.UInt16ReciprocalHigh, uint16High);
        Assert.Equal(Numerics.UInt16ReciprocalLow, uint16Low);

        // Codecs divide integer codes by 2^n - 1 and by 219 or 224 times a power of two. A float with a magnitude of more than
        // 2^24 is an integer of at most 2^24, multiplied by a power of two. A power of two changes only the exponent of the value
        // and of the quotient. Thus, the integers from 0 to 2^24 of either sign cover every integer float.
        List<float> divisors = [219F, 224F];
        for (int bits = 1; bits <= 31; bits++)
        {
            divisors.Add((1U << bits) - 1U);
        }

        foreach (float divisor in divisors)
        {
            AssertDivideByReciprocalPartsEqualsDivision(divisor, 0, 1U << 24, true);
        }
    }

    /// <summary>
    /// Checks every value that a JPEG operator divides by its maximum sample value.
    /// </summary>
    private static void RunDivideByReciprocalPartsEveryJpegOperatorInput()
    {
        // The IDCT does not round samples. It adds the level offset and clamps to [0, maximum], so a sample is zero or at least
        // 2^-17 (2^-13 at 12 bits). The operators divide samples, maximum - sample, and YCbCr matrix output. Each nonzero input
        // has a magnitude from 2^-64 to 2^16. The check covers zero and every float of either sign in that range.
        uint first = BitConverter.SingleToUInt32Bits(MathF.ScaleB(1F, -64));
        uint last = BitConverter.SingleToUInt32Bits(MathF.ScaleB(1F, 16));

        AssertDivideByReciprocalPartsEqualsDivision(255F, 0, 0, false);
        AssertDivideByReciprocalPartsEqualsDivision(255F, first, last, false);
        AssertDivideByReciprocalPartsEqualsDivision(4095F, 0, 0, false);
        AssertDivideByReciprocalPartsEqualsDivision(4095F, first, last, false);
    }

    /// <summary>
    /// Checks <c>DivideByReciprocalParts</c> against the scalar division at each accelerated vector width.
    /// </summary>
    /// <param name="divisor">The divisor.</param>
    /// <param name="first">The first integer, or the first float bit pattern.</param>
    /// <param name="last">The last integer, or the last float bit pattern.</param>
    /// <param name="integers">Whether the range holds integers, or float bit patterns.</param>
    private static void AssertDivideByReciprocalPartsEqualsDivision(float divisor, uint first, uint last, bool integers)
    {
        Numerics.GetReciprocalParts(divisor, out float high, out float low);

        // Each block holds consecutive values. The last block repeats the last value in the lanes past it, so no lane is outside
        // the range. Each value and its negation must give the same value as the division. The float comparison accepts a zero
        // of the other sign. All other floats are equal only when their bits are equal.
        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<float> d = Vector512.Create(divisor);
            Vector512<float> h = Vector512.Create(high);
            Vector512<float> l = Vector512.Create(low);

            for (ulong n = first; n <= last; n += (uint)Vector512<uint>.Count)
            {
                Vector512<uint> next = Vector512.Min(Vector512.Create((uint)n) + Vector512<uint>.Indices, Vector512.Create(last));
                Vector512<float> value = integers ? Vector512.ConvertToSingle(next.AsInt32()) : next.AsSingle();
                Vector512<float> actual = Vector512_.DivideByReciprocalParts(value, h, l);
                Vector512<float> negativeActual = Vector512_.DivideByReciprocalParts(-value, h, l);

                if (!Vector512.EqualsAll(value / d, actual) || !Vector512.EqualsAll(-value / d, negativeActual))
                {
                    Assert.Fail($"Vector512, divisor {divisor}: {value} gave {actual} and {negativeActual}.");
                }
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<float> d = Vector256.Create(divisor);
            Vector256<float> h = Vector256.Create(high);
            Vector256<float> l = Vector256.Create(low);

            for (ulong n = first; n <= last; n += (uint)Vector256<uint>.Count)
            {
                Vector256<uint> next = Vector256.Min(Vector256.Create((uint)n) + Vector256<uint>.Indices, Vector256.Create(last));
                Vector256<float> value = integers ? Vector256.ConvertToSingle(next.AsInt32()) : next.AsSingle();
                Vector256<float> actual = Vector256_.DivideByReciprocalParts(value, d, h, l);
                Vector256<float> negativeActual = Vector256_.DivideByReciprocalParts(-value, d, h, l);

                if (!Vector256.EqualsAll(value / d, actual) || !Vector256.EqualsAll(-value / d, negativeActual))
                {
                    Assert.Fail($"Vector256, divisor {divisor}: {value} gave {actual} and {negativeActual}.");
                }
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<float> d = Vector128.Create(divisor);
            Vector128<float> h = Vector128.Create(high);
            Vector128<float> l = Vector128.Create(low);

            for (ulong n = first; n <= last; n += (uint)Vector128<uint>.Count)
            {
                Vector128<uint> next = Vector128.Min(Vector128.Create((uint)n) + Vector128<uint>.Indices, Vector128.Create(last));
                Vector128<float> value = integers ? Vector128.ConvertToSingle(next.AsInt32()) : next.AsSingle();
                Vector128<float> actual = Vector128_.DivideByReciprocalParts(value, d, h, l);
                Vector128<float> negativeActual = Vector128_.DivideByReciprocalParts(-value, d, h, l);

                if (!Vector128.EqualsAll(value / d, actual) || !Vector128.EqualsAll(-value / d, negativeActual))
                {
                    Assert.Fail($"Vector128, divisor {divisor}: {value} gave {actual} and {negativeActual}.");
                }
            }
        }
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
            SimdUtils.UnpackToRgbPlanes(rgb, red, green, blue);

            for (int i = 0; i < count; i++)
            {
                Assert.Equal(new Rgb24(r[i], g[i], b[i]), rgb[i]);
                Assert.Equal(new Rgba32(r[i], g[i], b[i], byte.MaxValue), opaque[i]);
                Assert.Equal(new Rgba32(r[i], g[i], b[i], a[i]), rgba[i]);
                Assert.Equal(r[i], red[i]);
                Assert.Equal(g[i], green[i]);
                Assert.Equal(b[i], blue[i]);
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

            // Association multiplies each normalized color by alpha and preserves alpha.
            int pixelBytes = count & ~3;
            float[] associated = new float[pixelBytes];
            PixelOperations<Rgba32>.Instance.ToVector4WithoutCompanding(
                Configuration.Default,
                MemoryMarshal.Cast<byte, Rgba32>(source.AsSpan(0, pixelBytes)),
                MemoryMarshal.Cast<float, Vector4>(associated.AsSpan()),
                PixelVectorRepresentation.AssociatedNormalized);

            for (int i = 0; i < pixelBytes; i += 4)
            {
                float alpha = expected[i + 3];
                Assert.Equal(expected[i] * alpha, associated[i]);
                Assert.Equal(expected[i + 1] * alpha, associated[i + 1]);
                Assert.Equal(expected[i + 2] * alpha, associated[i + 2]);
                Assert.Equal(alpha, associated[i + 3]);
            }
        }
    }

    private static void RunByteToNormalizedFloatEveryByteValue()
    {
        // Each byte represents its value divided by 255 in single precision.
        // When a width is accelerated, a row of 4, 16, 32 or 64 bytes runs only one step: the 4-byte step, or the 128-bit,
        // 256-bit or 512-bit loop. Each row length goes through all 256 byte values, so every value passes through every step.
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

        for (int count = 0; count <= 130; count++)
        {
            float[] source = new float[count];
            for (int i = 0; i < count; i++)
            {
                source[i] = random.Next(5) == 0 ? specials[random.Next(specials.Length)] : (float)((random.NextDouble() * 1.5) - .25);
            }

            byte[] result = new byte[count];
            SimdUtils.NormalizedFloatToByteSaturate(source, result);

            Assert.Equal([.. source.Select(NormalizedFloatToByte)], result);

            // The byte-magnitude form (scale 1, used for associated pixels) clamps to [0, 255] and then rounds the same way.
            // Every third value is an exact midpoint, so the tail steps must round ties to even.
            float[] magnitudes = [.. source.Select((x, i) => i % 3 == 0 ? (i % 258) - .5F : x * byte.MaxValue)];
            byte[] magnitudeResult = new byte[count];
            SimdUtils.FloatToByteSaturate(magnitudes, magnitudeResult);
            Assert.Equal(
                [.. magnitudes.Select(x => (byte)MathF.Round(x >= 0F ? (x > byte.MaxValue ? byte.MaxValue : x) : 0F, MidpointRounding.ToEven))],
                magnitudeResult);

            // Use the full positive alpha for division. Only the final byte conversion limits it to one.
            int pixelFloats = count & ~3;
            byte[] unassociated = new byte[pixelFloats];
            PixelOperations<Rgba32>.Instance.FromVector4WithoutCompanding(
                Configuration.Default,
                MemoryMarshal.Cast<float, Vector4>(source.AsSpan(0, pixelFloats)),
                MemoryMarshal.Cast<byte, Rgba32>(unassociated.AsSpan()),
                PixelVectorRepresentation.AssociatedNormalized);

            for (int i = 0; i < pixelFloats; i += 4)
            {
                float alpha = source[i + 3];
                float divisor = alpha > 0F ? MathF.Min(alpha, float.MaxValue) : 1F;
                for (int c = 0; c < 3; c++)
                {
                    Assert.Equal(NormalizedFloatToByte(source[i + c] / divisor), unassociated[i + c]);
                }

                Assert.Equal(NormalizedFloatToByte(alpha), unassociated[i + 3]);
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
    [InlineData(32)]
    [InlineData(64)]
    [InlineData(65)]
    public void PackFromRgbPlanes_Rgb24_StopsAtSourceLength(int count)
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

        // The last SIMD store and the scalar remainder must both stop before the sentinel.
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
            expected[i] = PixelOperations<TPixel>.Instance.From(Configuration.Default, new Rgb24(r[i], g[i], b[i]));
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

    /// <summary>
    /// Calculates the expected byte. NaN maps to zero and exact midpoints round to even.
    /// </summary>
    /// <param name="value">The normalized component.</param>
    /// <returns>The nearest byte in the storage range.</returns>
    private static byte NormalizedFloatToByte(float value)
        => float.IsNaN(value) ? (byte)0 : (byte)MathF.Round(Math.Clamp(value, 0F, 1F) * byte.MaxValue, MidpointRounding.ToEven);
}
