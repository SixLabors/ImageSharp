// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

/// <summary>
/// Verifies the shared contract for pixel formats that store associated alpha.
/// </summary>
/// <typeparam name="TPixel">The associated-alpha pixel format.</typeparam>
[Trait("Category", "PixelFormats")]
public abstract class AssociatedAlphaPixelTests<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <summary>
    /// Gets the color channels described by the pixel format.
    /// </summary>
    protected virtual PixelColorType ExpectedColorType => PixelColorType.RGB | PixelColorType.Alpha;

    /// <summary>
    /// Gets the color range supported by the pixel format.
    /// </summary>
    protected virtual PixelColorRange ExpectedColorRange => PixelColorRange.Sdr;

    [Fact]
    public void PixelInformationDescribesAssociatedAlpha()
    {
        PixelTypeInfo info = TPixel.GetPixelTypeInfo();
        PixelComponentInfo componentInfo = info.ComponentInfo.Value;
        int expectedComponentPrecision = (Unsafe.SizeOf<TPixel>() * 8) / 4;

        Assert.Equal(Unsafe.SizeOf<TPixel>() * 8, info.BitsPerPixel);
        Assert.Equal(PixelAlphaRepresentation.Associated, info.AlphaRepresentation);
        Assert.Equal(this.ExpectedColorType, info.ColorType);
        Assert.Equal(this.ExpectedColorRange, info.ColorRange);
        Assert.Equal(4, componentInfo.ComponentCount);
        Assert.Equal(0, componentInfo.Padding);

        for (int i = 0; i < componentInfo.ComponentCount; i++)
        {
            Assert.Equal(expectedComponentPrecision, componentInfo.GetComponentPrecision(i));
        }
    }
}

/// <summary>
/// Tests the <see cref="Rgba32P"/> pixel format.
/// </summary>
public class Rgba32PTests : AssociatedAlphaPixelTests<Rgba32P>
{
    [Fact]
    public void ByteLayoutAndPackedValue()
    {
        Rgba32P[] pixels = [new(1, 2, 3, 4)];

        Assert.Equal(new byte[] { 1, 2, 3, 4 }, MemoryMarshal.AsBytes(pixels.AsSpan()).ToArray());
        Assert.Equal(0x04030201U, pixels[0].PackedValue);
    }
}

/// <summary>
/// Tests the <see cref="Rgba64P"/> pixel format.
/// </summary>
public class Rgba64PTests : AssociatedAlphaPixelTests<Rgba64P>
{
    [Fact]
    public void WordLayoutAndPackedValue()
    {
        Rgba64P[] pixels = [new(0x0201, 0x0403, 0x0605, 0x0807)];

        Assert.Equal(new ushort[] { 0x0201, 0x0403, 0x0605, 0x0807 }, MemoryMarshal.Cast<Rgba64P, ushort>(pixels.AsSpan()).ToArray());
        Assert.Equal(0x0807_0605_0403_0201UL, pixels[0].PackedValue);
    }
}

/// <summary>
/// Tests the <see cref="Bgra32P"/> pixel format.
/// </summary>
public class Bgra32PTests : AssociatedAlphaPixelTests<Bgra32P>
{
    /// <inheritdoc />
    protected override PixelColorType ExpectedColorType => PixelColorType.BGR | PixelColorType.Alpha;

    [Fact]
    public void ByteLayoutAndPackedValue()
    {
        Bgra32P[] pixels = [new(1, 2, 3, 4)];

        Assert.Equal(new byte[] { 3, 2, 1, 4 }, MemoryMarshal.AsBytes(pixels.AsSpan()).ToArray());
        Assert.Equal(0x04010203U, pixels[0].PackedValue);
    }
}

/// <summary>
/// Tests the <see cref="Argb32P"/> pixel format.
/// </summary>
public class Argb32PTests : AssociatedAlphaPixelTests<Argb32P>
{
    /// <inheritdoc />
    protected override PixelColorType ExpectedColorType => PixelColorType.Alpha | PixelColorType.RGB;

    [Fact]
    public void ByteLayoutAndPackedValue()
    {
        Argb32P[] pixels = [new(1, 2, 3, 4)];

        Assert.Equal(new byte[] { 4, 1, 2, 3 }, MemoryMarshal.AsBytes(pixels.AsSpan()).ToArray());
        Assert.Equal(0x03020104U, pixels[0].PackedValue);
    }
}

/// <summary>
/// Tests the <see cref="Abgr32P"/> pixel format.
/// </summary>
public class Abgr32PTests : AssociatedAlphaPixelTests<Abgr32P>
{
    /// <inheritdoc />
    protected override PixelColorType ExpectedColorType => PixelColorType.Alpha | PixelColorType.BGR;

    [Fact]
    public void ByteLayoutAndPackedValue()
    {
        Abgr32P[] pixels = [new(1, 2, 3, 4)];

        Assert.Equal(new byte[] { 4, 3, 2, 1 }, MemoryMarshal.AsBytes(pixels.AsSpan()).ToArray());
        Assert.Equal(0x01020304U, pixels[0].PackedValue);
    }
}

/// <summary>
/// Tests the <see cref="NormalizedByte4P"/> pixel format.
/// </summary>
public class NormalizedByte4PTests : AssociatedAlphaPixelTests<NormalizedByte4P>
{
    /// <summary>
    /// Verifies that packed construction retains every stored bit without numeric conversion.
    /// </summary>
    [Theory]
    [InlineData(0U)]
    [InlineData(uint.MaxValue)]
    [InlineData(0xA17E_80FDU)]
    public void Constructor_FromPackedValue(uint packed)
    {
        NormalizedByte4P pixel = new(packed);

        Assert.Equal(packed, pixel.PackedValue);
    }

    [Fact]
    public void NativeReadPreservesStoredSignedComponents()
    {
        // The signed codes are 13, -38, 64 and -89. A native read preserves RGB even above the stored alpha.
        NormalizedByte4P pixel = new(0xA740DA0D);
        Vector4 actual = PixelOperations<NormalizedByte4P>.Instance.ToVector4WithoutCompanding(
            Configuration.Default,
            pixel,
            PixelVectorRepresentation.Native);

        Assert.Equal(new Vector4(13F, -38F, 64F, -89F) / 127F, actual);
    }

    [Fact]
    public void MinimumStorageCodeDecodesAsNegativeOne()
    {
        NormalizedByte4P pixel = new() { PackedValue = 0x80808080 };

        Assert.Equal(-Vector4.One, PixelOperations<NormalizedByte4P>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Native));
        Assert.Equal(Vector4.Zero, PixelOperations<NormalizedByte4P>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized));
        Assert.Equal(-Vector4.One, PixelOperations<NormalizedByte4P>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Unassociated));
        Assert.Equal(
            Vector4.Zero,
            PixelOperations<NormalizedByte4P>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.UnassociatedNormalized));
    }

    [Fact]
    public void AssociatedScaledVectorsMatchUnassociatedVectorsWithinTwoUlpsForEveryValidComponentAndAlpha()
    {
        for (int alpha = 0; alpha < byte.MaxValue; alpha++)
        {
            for (int associated = 0; associated <= alpha; associated++)
            {
                uint component = (byte)(associated - 127);
                uint alphaComponent = (byte)(alpha - 127);
                NormalizedByte4P pixel = new() { PackedValue = component | (component << 8) | (component << 16) | (alphaComponent << 24) };
                Vector4 expected = PixelOperations<NormalizedByte4P>.Instance.ToVector4(
                    Configuration.Default,
                    pixel,
                    PixelVectorRepresentation.UnassociatedNormalized);

                expected.X *= expected.W;
                expected.Y *= expected.W;
                expected.Z *= expected.W;
                Vector4 actual = PixelOperations<NormalizedByte4P>.Instance.ToVector4(
                    Configuration.Default,
                    pixel,
                    PixelVectorRepresentation.AssociatedNormalized);

                // All 32,640 valid storage pairs are covered. Two ULP is the measured maximum from the independently ordered division and multiplication.
                AlphaRepresentationTestAssertions.EqualWithinTwoUlps(expected, actual);
                Assert.Equal(BitConverter.SingleToInt32Bits(expected.W), BitConverter.SingleToInt32Bits(actual.W));
            }
        }
    }

    [Fact]
    public void BulkConversionsMatchScalarAcrossHardwareWidths() =>
        FeatureTestRunner.RunWithHwIntrinsicsFeature(
            AssertBulkConversionsMatchScalar,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    private static void AssertBulkConversionsMatchScalar()
    {
        // Values immediately below, at, and above each vector width force every hardware regime through its vector body and scalar tail.
        int[] lengths = [0, 1, 2, 3, 4, 5, 7, 8, 9, 15, 16, 17, 259];
        PixelOperations<NormalizedByte4P> operations = PixelOperations<NormalizedByte4P>.Instance;

        // Stored alpha is 124. The straight red value gives 0.5 * 251 - 127 = -1.5.
        // Round to the even signed code -2 in every SIMD group and its remainder.
        Vector4 midpoint = new(0.5F, 0F, 0F, 251F / 254F);
        NormalizedByte4P expected = new(0x7C8181FE);
        Assert.Equal(expected, operations.FromVector4WithoutCompanding(Configuration.Default, midpoint, PixelVectorRepresentation.UnassociatedNormalized));

        Vector4[] midpoints = new Vector4[17];
        Array.Fill(midpoints, midpoint);
        NormalizedByte4P[] results = new NormalizedByte4P[midpoints.Length];
        operations.FromVector4WithoutCompanding(Configuration.Default, midpoints, results, PixelVectorRepresentation.UnassociatedNormalized);
        Assert.All(results, value => Assert.Equal(expected, value));

        foreach (int length in lengths)
        {
            NormalizedByte4P[] pixels = new NormalizedByte4P[length];
            Vector4[] expectedNative = new Vector4[length];
            Vector4[] expectedAssociatedNative = new Vector4[length];
            Vector4[] expectedAssociatedScaled = new Vector4[length];
            Vector4[] expectedUnassociatedNative = new Vector4[length];
            Vector4[] expectedUnassociatedScaled = new Vector4[length];
            Vector4[] actualNative = new Vector4[length];
            Vector4[] actualAssociatedNative = new Vector4[length];
            Vector4[] actualAssociatedScaled = new Vector4[length];
            Vector4[] actualUnassociatedNative = new Vector4[length];
            Vector4[] actualUnassociatedScaled = new Vector4[length];

            for (int i = 0; i < length; i++)
            {
                pixels[i].PackedValue = (uint)(
                    (byte)((i * 37) + 128) |
                    ((byte)((i * 73) + 64) << 8) |
                    ((byte)((i * 109) + 192) << 16) |
                    ((byte)((i * 151) + 128) << 24));

                expectedNative[i] = PixelOperations<NormalizedByte4P>.Instance.ToVector4(Configuration.Default, pixels[i], PixelVectorRepresentation.Native);
                expectedAssociatedNative[i] = PixelOperations<NormalizedByte4P>.Instance.ToVector4(
                    Configuration.Default,
                    pixels[i],
                    PixelVectorRepresentation.Associated);

                expectedAssociatedScaled[i] = PixelOperations<NormalizedByte4P>.Instance.ToVector4(
                    Configuration.Default,
                    pixels[i],
                    PixelVectorRepresentation.AssociatedNormalized);

                expectedUnassociatedNative[i] = PixelOperations<NormalizedByte4P>.Instance.ToVector4(
                    Configuration.Default,
                    pixels[i],
                    PixelVectorRepresentation.Unassociated);

                expectedUnassociatedScaled[i] = PixelOperations<NormalizedByte4P>.Instance.ToVector4(
                    Configuration.Default,
                    pixels[i],
                    PixelVectorRepresentation.UnassociatedNormalized);
            }

            if (length > 0)
            {
                // PackedValue accepts every signed-byte pattern. Explicit -128 components check sign extension,
                // although packing never writes -128.
                pixels[0].PackedValue = 0x80808080;
                expectedNative[0] = PixelOperations<NormalizedByte4P>.Instance.ToVector4(Configuration.Default, pixels[0], PixelVectorRepresentation.Native);
                expectedAssociatedNative[0] = PixelOperations<NormalizedByte4P>.Instance.ToVector4(
                    Configuration.Default,
                    pixels[0],
                    PixelVectorRepresentation.Associated);

                expectedAssociatedScaled[0] = PixelOperations<NormalizedByte4P>.Instance.ToVector4(
                    Configuration.Default,
                    pixels[0],
                    PixelVectorRepresentation.AssociatedNormalized);

                expectedUnassociatedNative[0] = PixelOperations<NormalizedByte4P>.Instance.ToVector4(
                    Configuration.Default,
                    pixels[0],
                    PixelVectorRepresentation.Unassociated);

                expectedUnassociatedScaled[0] = PixelOperations<NormalizedByte4P>.Instance.ToVector4(
                    Configuration.Default,
                    pixels[0],
                    PixelVectorRepresentation.UnassociatedNormalized);
            }

            operations.ToVector4(Configuration.Default, pixels, actualNative, PixelVectorRepresentation.Native);
            operations.ToVector4(Configuration.Default, pixels, actualAssociatedNative, PixelVectorRepresentation.Associated);
            operations.ToVector4(Configuration.Default, pixels, actualAssociatedScaled, PixelVectorRepresentation.AssociatedNormalized);
            operations.ToVector4(Configuration.Default, pixels, actualUnassociatedNative, PixelVectorRepresentation.Unassociated);
            operations.ToVector4(Configuration.Default, pixels, actualUnassociatedScaled, PixelVectorRepresentation.UnassociatedNormalized);

            Assert.Equal(expectedNative, actualNative);
            Assert.Equal(expectedAssociatedNative, actualAssociatedNative);
            Assert.Equal(expectedAssociatedScaled, actualAssociatedScaled);
            Assert.Equal(expectedUnassociatedNative, actualUnassociatedNative);
            Assert.Equal(expectedUnassociatedScaled, actualUnassociatedScaled);

            Vector4[] unassociatedScaled = new Vector4[length];
            Vector4[] associatedScaled = new Vector4[length];
            Vector4[] unassociatedNative = new Vector4[length];
            Vector4[] associatedNative = new Vector4[length];
            NormalizedByte4P[] expectedFromUnassociatedNative = new NormalizedByte4P[length];
            NormalizedByte4P[] expectedFromAssociatedNative = new NormalizedByte4P[length];
            NormalizedByte4P[] expectedFromUnassociatedScaled = new NormalizedByte4P[length];
            NormalizedByte4P[] expectedFromAssociatedScaled = new NormalizedByte4P[length];
            NormalizedByte4P[] actualFromUnassociatedNative = new NormalizedByte4P[length];
            NormalizedByte4P[] actualFromAssociatedNative = new NormalizedByte4P[length];
            NormalizedByte4P[] actualFromUnassociatedScaled = new NormalizedByte4P[length];
            NormalizedByte4P[] actualFromAssociatedScaled = new NormalizedByte4P[length];

            for (int i = 0; i < length; i++)
            {
                float alpha = ((i * 151) % 1021) / 1020F;
                unassociatedScaled[i] = new Vector4(((i * 37) % 1021) / 1020F, ((i * 73) % 1021) / 1020F, ((i * 109) % 1021) / 1020F, alpha);
                associatedScaled[i] = new Vector4(unassociatedScaled[i].X * alpha, unassociatedScaled[i].Y * alpha, unassociatedScaled[i].Z * alpha, alpha);

                // Signed-native formats encode the common scaled domain over [-1, 1], so native inputs must be derived before invoking the native entry points.
                unassociatedNative[i] = (unassociatedScaled[i] * 2F) - Vector4.One;
                associatedNative[i] = (associatedScaled[i] * 2F) - Vector4.One;
                expectedFromUnassociatedNative[i]
                    = PixelOperations<NormalizedByte4P>.Instance.FromVector4(
                        Configuration.Default,
                        unassociatedNative[i],
                        PixelVectorRepresentation.Unassociated);

                expectedFromAssociatedNative[i] = PixelOperations<NormalizedByte4P>.Instance.FromVector4(
                    Configuration.Default,
                    associatedNative[i],
                    PixelVectorRepresentation.Associated);

                expectedFromUnassociatedScaled[i]
                    = PixelOperations<NormalizedByte4P>.Instance.FromVector4(
                        Configuration.Default,
                        unassociatedScaled[i],
                        PixelVectorRepresentation.UnassociatedNormalized);

                expectedFromAssociatedScaled[i]
                    = PixelOperations<NormalizedByte4P>.Instance.FromVector4(
                        Configuration.Default,
                        associatedScaled[i],
                        PixelVectorRepresentation.AssociatedNormalized);
            }

            Vector4[] unassociatedNativeSource = [.. unassociatedNative];
            Vector4[] associatedNativeSource = [.. associatedNative];
            Vector4[] unassociatedScaledSource = [.. unassociatedScaled];
            Vector4[] associatedScaledSource = [.. associatedScaled];

            operations.FromVector4(Configuration.Default, unassociatedNativeSource, actualFromUnassociatedNative, PixelVectorRepresentation.Unassociated);
            operations.FromVector4(Configuration.Default, associatedNativeSource, actualFromAssociatedNative, PixelVectorRepresentation.Associated);
            operations.FromVector4(
                Configuration.Default,
                unassociatedScaledSource,
                actualFromUnassociatedScaled,
                PixelVectorRepresentation.UnassociatedNormalized);

            operations.FromVector4(Configuration.Default, associatedScaledSource, actualFromAssociatedScaled, PixelVectorRepresentation.AssociatedNormalized);

            Assert.Equal(expectedFromUnassociatedNative, actualFromUnassociatedNative);
            Assert.Equal(expectedFromAssociatedNative, actualFromAssociatedNative);
            Assert.Equal(expectedFromUnassociatedScaled, actualFromUnassociatedScaled);
            Assert.Equal(expectedFromAssociatedScaled, actualFromAssociatedScaled);

            NormalizedByte4P[] expectedFromNative = new NormalizedByte4P[length];
            NormalizedByte4P[] expectedFromScaled = new NormalizedByte4P[length];
            NormalizedByte4P[] actualFromNative = new NormalizedByte4P[length];
            NormalizedByte4P[] actualFromScaled = new NormalizedByte4P[length];

            for (int i = 0; i < length; i++)
            {
                expectedFromNative[i] = PixelOperations<NormalizedByte4P>.Instance.FromVector4(
                    Configuration.Default,
                    expectedNative[i],
                    PixelVectorRepresentation.Native);

                expectedFromScaled[i] = PixelOperations<NormalizedByte4P>.Instance.FromVector4(
                    Configuration.Default,
                    expectedAssociatedScaled[i],
                    PixelVectorRepresentation.Normalized);
            }

            Vector4[] actualNativeSource = [.. expectedNative];
            Vector4[] actualScaledSource = [.. expectedAssociatedScaled];

            operations.FromVector4(Configuration.Default, actualNativeSource, actualFromNative, PixelVectorRepresentation.Native);
            operations.FromVector4(Configuration.Default, actualScaledSource, actualFromScaled, PixelVectorRepresentation.Normalized);

            Assert.Equal(expectedFromNative, actualFromNative);
            Assert.Equal(expectedFromScaled, actualFromScaled);
        }
    }
}

/// <summary>
/// Tests the <see cref="HalfVector4P"/> pixel format.
/// </summary>
public class HalfVector4PTests : AssociatedAlphaPixelTests<HalfVector4P>
{
    /// <summary>
    /// Verifies that packed construction retains every stored bit without numeric conversion.
    /// </summary>
    [Theory]
    [InlineData(0UL)]
    [InlineData(ulong.MaxValue)]
    [InlineData(0x7E01_8000_A53C_1234UL)]
    public void Constructor_FromPackedValue(ulong packed)
    {
        HalfVector4P pixel = new(packed);

        Assert.Equal(packed, pixel.PackedValue);
    }

    /// <inheritdoc />
    protected override PixelColorRange ExpectedColorRange => PixelColorRange.Extended;

    [Fact]
    public void PackedValueMatchesHalfVector4ForAssociatedVector()
    {
        Vector4 associated = new(.1F, -.3F, .5F, -.7F);

        Assert.Equal(TestPixel<HalfVector4>.FromNative(associated).PackedValue, TestPixel<HalfVector4P>.FromNative(associated).PackedValue);
    }

    [Fact]
    public void ColorRoundTripDoesNotIntroduceAdditionalAssociationLoss()
    {
        HalfVector4P source = PixelOperations<HalfVector4P>.Instance.FromVector4(
            Configuration.Default,
            new Vector4(.125F, .25F, .375F, .5F),
            PixelVectorRepresentation.AssociatedNormalized);

        HalfVector4P expected = PixelOperations<HalfVector4P>.Instance.FromVector4(
            Configuration.Default,
            PixelOperations<HalfVector4P>.Instance.ToVector4(
                Configuration.Default,
                source,
                PixelVectorRepresentation.Normalized),
            PixelVectorRepresentation.Normalized);

        Color color = Color.FromPixel(source);
        Color[] bulkColors = new Color[1];

        Color.FromPixel([source], bulkColors);

        Assert.Equal(
            PixelOperations<HalfVector4P>.Instance.ToVector4(Configuration.Default, source, PixelVectorRepresentation.Normalized),
            color.ToNormalizedVector4());

        Assert.Equal(expected, color.ToPixel<HalfVector4P>());
        Assert.Equal(
            PixelOperations<HalfVector4P>.Instance.ToVector4(Configuration.Default, source, PixelVectorRepresentation.Normalized),
            bulkColors[0].ToNormalizedVector4());

        Assert.Equal(expected, bulkColors[0].ToPixel<HalfVector4P>());
    }

    [Fact]
    public void BulkConversionsMatchScalarAcrossHardwareWidths() =>
        FeatureTestRunner.RunWithHwIntrinsicsFeature(
            AssertBulkConversionsMatchScalar,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    private static void AssertBulkConversionsMatchScalar()
    {
        AssertEveryHalfBitPatternUnpacksExactly();
        AssertHalfPackingMatchesScalar();
        AssertAlphaConversionsMatchScalar();
    }

    private static void AssertEveryHalfBitPatternUnpacksExactly()
    {
        HalfVector4P[] pixels = new HalfVector4P[(ushort.MaxValue + 1) / 4];
        Vector4[] expectedNative = new Vector4[pixels.Length];
        Vector4[] expectedScaled = new Vector4[pixels.Length];
        Vector4[] actualNative = new Vector4[pixels.Length];
        Vector4[] actualScaled = new Vector4[pixels.Length];

        for (int i = 0; i < pixels.Length; i++)
        {
            ulong x = (ushort)(i * 4);
            ulong y = (ushort)((i * 4) + 1);
            ulong z = (ushort)((i * 4) + 2);
            ulong w = (ushort)((i * 4) + 3);
            pixels[i].PackedValue = x | (y << 16) | (z << 32) | (w << 48);
            expectedNative[i] = PixelOperations<HalfVector4P>.Instance.ToVector4(Configuration.Default, pixels[i], PixelVectorRepresentation.Native);
            expectedScaled[i] = PixelOperations<HalfVector4P>.Instance.ToVector4(Configuration.Default, pixels[i], PixelVectorRepresentation.Normalized);
        }

        PixelOperations<HalfVector4P>.Instance.ToVector4(Configuration.Default, pixels, actualNative, PixelVectorRepresentation.Native);
        PixelOperations<HalfVector4P>.Instance.ToVector4(Configuration.Default, pixels, actualScaled, PixelVectorRepresentation.Normalized);

        AssertVectorBitsEqual(expectedNative, actualNative);
        AssertVectorBitsEqual(expectedScaled, actualScaled);
    }

    private static void AssertHalfPackingMatchesScalar()
    {
        const int finitePositiveHalfCount = 0x7BFF;
        const int distributedFloatCount = ushort.MaxValue + 1;
        const int componentCount = (ushort.MaxValue + 1) + (finitePositiveHalfCount * 2) + distributedFloatCount + 2;
        Vector4[] source = new Vector4[componentCount / 4];
        Span<float> components = MemoryMarshal.Cast<Vector4, float>(source.AsSpan());
        int index = 0;

        for (int bits = 0; bits <= ushort.MaxValue; bits++)
        {
            components[index++] = (float)BitConverter.UInt16BitsToHalf((ushort)bits);
        }

        for (int bits = 0; bits < finitePositiveHalfCount; bits++)
        {
            float lower = (float)BitConverter.UInt16BitsToHalf((ushort)bits);
            float upper = (float)BitConverter.UInt16BitsToHalf((ushort)(bits + 1));

            // Every midpoint exercises half-precision round-to-nearest-even; negating it covers the symmetric sign path.
            float midpoint = (lower + upper) * .5F;
            components[index++] = midpoint;
            components[index++] = -midpoint;
        }

        // Equal high and low words distribute samples across the complete binary32 sign, exponent, and fraction space.
        for (uint bits = 0; bits <= ushort.MaxValue; bits++)
        {
            components[index++] = BitConverter.UInt32BitsToSingle(bits * 0x0001_0001U);
        }

        // The two padding components also verify finite overflow in both directions.
        components[index++] = float.MaxValue;
        components[index] = float.MinValue;

        HalfVector4P[] expected = new HalfVector4P[source.Length];
        HalfVector4P[] actual = new HalfVector4P[source.Length];

        for (int i = 0; i < source.Length; i++)
        {
            expected[i] = PixelOperations<HalfVector4P>.Instance.FromVector4(Configuration.Default, source[i], PixelVectorRepresentation.Native);
        }

        Vector4[] destructiveSource = [.. source];

        PixelOperations<HalfVector4P>.Instance.FromVector4(Configuration.Default, destructiveSource, actual, PixelVectorRepresentation.Native);

        for (int i = 0; i < expected.Length; i++)
        {
            for (int component = 0; component < 4; component++)
            {
                int shift = component * 16;
                ushort expectedBits = (ushort)(expected[i].PackedValue >> shift);
                ushort actualBits = (ushort)(actual[i].PackedValue >> shift);

                // Association applies floating-point arithmetic before packing. IEEE 754 permits different NaN payloads after that arithmetic.
                if (Half.IsNaN(BitConverter.UInt16BitsToHalf(expectedBits)))
                {
                    Assert.True(Half.IsNaN(BitConverter.UInt16BitsToHalf(actualBits)), $"Pixel {i}, component {component} should be NaN.");
                }
                else
                {
                    Assert.Equal(expectedBits, actualBits);
                }
            }
        }
    }

    private static void AssertAlphaConversionsMatchScalar()
    {
        // Values immediately below, at, and above each vector width force every hardware regime through its vector body and scalar tail.
        int[] lengths = [0, 1, 2, 3, 4, 5, 7, 8, 9, 15, 16, 17, 259];
        PixelOperations<HalfVector4P> operations = PixelOperations<HalfVector4P>.Instance;

        foreach (int length in lengths)
        {
            Vector4[] unassociatedScaled = new Vector4[length];
            Vector4[] associatedScaled = new Vector4[length];
            Vector4[] unassociatedNative = new Vector4[length];
            Vector4[] associatedNative = new Vector4[length];
            HalfVector4P[] expectedFromUnassociatedNative = new HalfVector4P[length];
            HalfVector4P[] expectedFromAssociatedNative = new HalfVector4P[length];
            HalfVector4P[] expectedFromUnassociatedScaled = new HalfVector4P[length];
            HalfVector4P[] expectedFromAssociatedScaled = new HalfVector4P[length];
            HalfVector4P[] actualFromUnassociatedNative = new HalfVector4P[length];
            HalfVector4P[] actualFromAssociatedNative = new HalfVector4P[length];
            HalfVector4P[] actualFromUnassociatedScaled = new HalfVector4P[length];
            HalfVector4P[] actualFromAssociatedScaled = new HalfVector4P[length];

            for (int i = 0; i < length; i++)
            {
                float alpha = ((i * 151) % 4093) / 4092F;
                unassociatedScaled[i] = new Vector4(((i * 37) % 4093) / 4092F, ((i * 73) % 4093) / 4092F, ((i * 109) % 4093) / 4092F, alpha);
                associatedScaled[i] = new Vector4(unassociatedScaled[i].X * alpha, unassociatedScaled[i].Y * alpha, unassociatedScaled[i].Z * alpha, alpha);

                unassociatedNative[i] = unassociatedScaled[i];
                associatedNative[i] = associatedScaled[i];
                expectedFromUnassociatedNative[i]
                    = PixelOperations<HalfVector4P>.Instance.FromVector4(Configuration.Default, unassociatedNative[i], PixelVectorRepresentation.Unassociated);
                expectedFromAssociatedNative[i] = PixelOperations<HalfVector4P>.Instance.FromVector4(
                    Configuration.Default,
                    associatedNative[i],
                    PixelVectorRepresentation.Associated);

                expectedFromUnassociatedScaled[i]
                    = PixelOperations<HalfVector4P>.Instance.FromVector4(
                        Configuration.Default,
                        unassociatedScaled[i],
                        PixelVectorRepresentation.UnassociatedNormalized);

                expectedFromAssociatedScaled[i]
                    = PixelOperations<HalfVector4P>.Instance.FromVector4(
                        Configuration.Default,
                        associatedScaled[i],
                        PixelVectorRepresentation.AssociatedNormalized);
            }

            Vector4[] unassociatedNativeSource = [.. unassociatedNative];
            Vector4[] associatedNativeSource = [.. associatedNative];
            Vector4[] unassociatedScaledSource = [.. unassociatedScaled];
            Vector4[] associatedScaledSource = [.. associatedScaled];

            operations.FromVector4(Configuration.Default, unassociatedNativeSource, actualFromUnassociatedNative, PixelVectorRepresentation.Unassociated);
            operations.FromVector4(Configuration.Default, associatedNativeSource, actualFromAssociatedNative, PixelVectorRepresentation.Associated);
            operations.FromVector4(
                Configuration.Default,
                unassociatedScaledSource,
                actualFromUnassociatedScaled,
                PixelVectorRepresentation.UnassociatedNormalized);

            operations.FromVector4(Configuration.Default, associatedScaledSource, actualFromAssociatedScaled, PixelVectorRepresentation.AssociatedNormalized);

            Assert.Equal(expectedFromUnassociatedNative, actualFromUnassociatedNative);
            Assert.Equal(expectedFromAssociatedNative, actualFromAssociatedNative);
            Assert.Equal(expectedFromUnassociatedScaled, actualFromUnassociatedScaled);
            Assert.Equal(expectedFromAssociatedScaled, actualFromAssociatedScaled);

            Vector4[] expectedAssociatedNative = new Vector4[length];
            Vector4[] expectedAssociatedScaled = new Vector4[length];
            Vector4[] expectedUnassociatedNative = new Vector4[length];
            Vector4[] expectedUnassociatedScaled = new Vector4[length];
            Vector4[] actualAssociatedNative = new Vector4[length];
            Vector4[] actualAssociatedScaled = new Vector4[length];
            Vector4[] actualUnassociatedNative = new Vector4[length];
            Vector4[] actualUnassociatedScaled = new Vector4[length];

            for (int i = 0; i < length; i++)
            {
                expectedAssociatedNative[i]
                    = PixelOperations<HalfVector4P>.Instance.ToVector4(
                        Configuration.Default,
                        expectedFromAssociatedScaled[i],
                        PixelVectorRepresentation.Associated);

                expectedAssociatedScaled[i]
                    = PixelOperations<HalfVector4P>.Instance.ToVector4(
                        Configuration.Default,
                        expectedFromAssociatedScaled[i],
                        PixelVectorRepresentation.AssociatedNormalized);

                expectedUnassociatedNative[i]
                    = PixelOperations<HalfVector4P>.Instance.ToVector4(
                        Configuration.Default,
                        expectedFromAssociatedScaled[i],
                        PixelVectorRepresentation.Unassociated);

                expectedUnassociatedScaled[i]
                    = PixelOperations<HalfVector4P>.Instance.ToVector4(
                        Configuration.Default,
                        expectedFromAssociatedScaled[i],
                        PixelVectorRepresentation.UnassociatedNormalized);
            }

            operations.ToVector4(Configuration.Default, expectedFromAssociatedScaled, actualAssociatedNative, PixelVectorRepresentation.Associated);
            operations.ToVector4(Configuration.Default, expectedFromAssociatedScaled, actualAssociatedScaled, PixelVectorRepresentation.AssociatedNormalized);
            operations.ToVector4(Configuration.Default, expectedFromAssociatedScaled, actualUnassociatedNative, PixelVectorRepresentation.Unassociated);
            operations.ToVector4(
                Configuration.Default,
                expectedFromAssociatedScaled,
                actualUnassociatedScaled,
                PixelVectorRepresentation.UnassociatedNormalized);

            AssertVectorBitsEqual(expectedAssociatedNative, actualAssociatedNative);
            AssertVectorBitsEqual(expectedAssociatedScaled, actualAssociatedScaled);
            AssertVectorBitsEqual(expectedUnassociatedNative, actualUnassociatedNative);
            AssertVectorBitsEqual(expectedUnassociatedScaled, actualUnassociatedScaled);
        }
    }

    private static void AssertVectorBitsEqual(ReadOnlySpan<Vector4> expected, ReadOnlySpan<Vector4> actual)
    {
        ReadOnlySpan<uint> expectedBits = MemoryMarshal.Cast<Vector4, uint>(expected);
        ReadOnlySpan<uint> actualBits = MemoryMarshal.Cast<Vector4, uint>(actual);

        Assert.Equal(expectedBits.ToArray(), actualBits.ToArray());
    }
}

/// <summary>
/// Tests conversion between associated-alpha packed byte layouts.
/// </summary>
public class AssociatedAlphaPackedPixelConversionTests
{
    [Fact]
    public void Rgba32PToBgra32PRoundTripIsLossless() => AssertLosslessRoundTrip<Bgra32P>();

    [Fact]
    public void Rgba32PToArgb32PRoundTripIsLossless() => AssertLosslessRoundTrip<Argb32P>();

    [Fact]
    public void Rgba32PToAbgr32PRoundTripIsLossless() => AssertLosslessRoundTrip<Abgr32P>();

    [Fact]
    public void Rgba32PScalarAndBulkAssociatedVectorsAreEqual() => AssertScalarAndBulkAssociatedVectorsAreEqual((r, g, b, a) => new Rgba32P(r, g, b, a));

    [Fact]
    public void Bgra32PScalarAndBulkAssociatedVectorsAreEqual() => AssertScalarAndBulkAssociatedVectorsAreEqual((r, g, b, a) => new Bgra32P(r, g, b, a));

    [Fact]
    public void Argb32PScalarAndBulkAssociatedVectorsAreEqual() => AssertScalarAndBulkAssociatedVectorsAreEqual((r, g, b, a) => new Argb32P(r, g, b, a));

    [Fact]
    public void Abgr32PScalarAndBulkAssociatedVectorsAreEqual() => AssertScalarAndBulkAssociatedVectorsAreEqual((r, g, b, a) => new Abgr32P(r, g, b, a));

    [Fact]
    public void Rgba32PScalarAndBulkFromAssociatedVectorsAreEqual() => AssertScalarAndBulkFromAssociatedVectorsAreEqual<Rgba32P>();

    [Fact]
    public void Bgra32PScalarAndBulkFromAssociatedVectorsAreEqual() => AssertScalarAndBulkFromAssociatedVectorsAreEqual<Bgra32P>();

    [Fact]
    public void Argb32PScalarAndBulkFromAssociatedVectorsAreEqual() => AssertScalarAndBulkFromAssociatedVectorsAreEqual<Argb32P>();

    [Fact]
    public void Abgr32PScalarAndBulkFromAssociatedVectorsAreEqual() => AssertScalarAndBulkFromAssociatedVectorsAreEqual<Abgr32P>();

    [Fact]
    public void Rgba32PScalarAndBulkUnassociatedVectorsAreEqual() => AssertScalarAndBulkUnassociatedVectorsAreEqual((r, g, b, a) => new Rgba32P(r, g, b, a));

    [Fact]
    public void Bgra32PScalarAndBulkUnassociatedVectorsAreEqual() => AssertScalarAndBulkUnassociatedVectorsAreEqual((r, g, b, a) => new Bgra32P(r, g, b, a));

    [Fact]
    public void Argb32PScalarAndBulkUnassociatedVectorsAreEqual() => AssertScalarAndBulkUnassociatedVectorsAreEqual((r, g, b, a) => new Argb32P(r, g, b, a));

    [Fact]
    public void Abgr32PScalarAndBulkUnassociatedVectorsAreEqual() => AssertScalarAndBulkUnassociatedVectorsAreEqual((r, g, b, a) => new Abgr32P(r, g, b, a));

    [Fact]
    public void Rgba32PScalarAndBulkFromUnassociatedVectorsAreEqual() => AssertScalarAndBulkFromUnassociatedVectorsAreEqual<Rgba32P>();

    [Fact]
    public void Bgra32PScalarAndBulkFromUnassociatedVectorsAreEqual() => AssertScalarAndBulkFromUnassociatedVectorsAreEqual<Bgra32P>();

    [Fact]
    public void Argb32PScalarAndBulkFromUnassociatedVectorsAreEqual() => AssertScalarAndBulkFromUnassociatedVectorsAreEqual<Argb32P>();

    [Fact]
    public void Abgr32PScalarAndBulkFromUnassociatedVectorsAreEqual() => AssertScalarAndBulkFromUnassociatedVectorsAreEqual<Abgr32P>();

    // RemoteExecutor resolves the delegate by method name alone, so its entry point must not share the generic worker's name.
    [Fact]
    public void BulkConversionsMatchScalarAcrossHardwareWidths() =>
        FeatureTestRunner.RunWithHwIntrinsicsFeature(
            AssertPackedBulkConversionsMatchScalar,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    private static void AssertPackedBulkConversionsMatchScalar()
    {
        AssertBulkConversionsMatchScalar((r, g, b, a) => new Rgba32P(r, g, b, a));
        AssertBulkConversionsMatchScalar((r, g, b, a) => new Bgra32P(r, g, b, a));
        AssertBulkConversionsMatchScalar((r, g, b, a) => new Argb32P(r, g, b, a));
        AssertBulkConversionsMatchScalar((r, g, b, a) => new Abgr32P(r, g, b, a));
    }

    private static void AssertBulkConversionsMatchScalar<TPixel>(Func<byte, byte, byte, byte, TPixel> createPixel)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        AssertPackedLayoutConversions(createPixel);
        AssertScalarAndBulkAssociatedVectorsAreEqual(createPixel);
        AssertScalarAndBulkFromAssociatedVectorsAreEqual<TPixel>();
        AssertScalarAndBulkUnassociatedVectorsAreEqual(createPixel);
        AssertScalarAndBulkFromUnassociatedVectorsAreEqual<TPixel>();
    }

    /// <summary>
    /// Checks all packed destination layouts using independently specified associated channel bytes.
    /// </summary>
    /// <typeparam name="TSourcePixel">The source byte layout.</typeparam>
    /// <param name="createPixel">The constructor for the source layout.</param>
    private static void AssertPackedLayoutConversions<TSourcePixel>(Func<byte, byte, byte, byte, TSourcePixel> createPixel)
        where TSourcePixel : unmanaged, IPixel<TSourcePixel>
    {
        // Distinct channel values expose incorrect shuffles. Include zero, partial and opaque alpha without changing association.
        Rgba32P[] samples = [new(0, 0, 0, 0), new(1, 2, 3, 4), new(12, 23, 34, 64), new(37, 73, 109, 151), new(211, 89, 173, 255)];

        // Four-byte pixels fill 128, 256 and 512 bits at 4, 8 and 16 pixels. Test both sides of each boundary and a longer tail.
        int[] lengths = [0, 1, 3, 4, 5, 7, 8, 9, 15, 16, 17, 65];
        TSourcePixel[] source = new TSourcePixel[lengths[^1]];
        Vector4[] expected = new Vector4[source.Length];

        for (int i = 0; i < source.Length; i++)
        {
            Rgba32P sample = samples[i % samples.Length];
            source[i] = createPixel(sample.R, sample.G, sample.B, sample.A);
            expected[i] = PixelOperations<Rgba32P>.Instance.ToVector4(Configuration.Default, sample, PixelVectorRepresentation.AssociatedNormalized);
        }

        foreach (int length in lengths)
        {
            ReadOnlySpan<TSourcePixel> pixels = source.AsSpan(0, length);
            ReadOnlySpan<Vector4> expectedPixels = expected.AsSpan(0, length);
            AssertPackedLayoutDestination<TSourcePixel, Rgba32P>(pixels, expectedPixels);
            AssertPackedLayoutDestination<TSourcePixel, Bgra32P>(pixels, expectedPixels);
            AssertPackedLayoutDestination<TSourcePixel, Argb32P>(pixels, expectedPixels);
            AssertPackedLayoutDestination<TSourcePixel, Abgr32P>(pixels, expectedPixels);
        }
    }

    /// <summary>
    /// Checks that bulk layout conversion retains each stored channel and leaves spare destination pixels untouched.
    /// </summary>
    /// <typeparam name="TSourcePixel">The source byte layout.</typeparam>
    /// <typeparam name="TDestinationPixel">The destination byte layout.</typeparam>
    /// <param name="source">The associated source pixels.</param>
    /// <param name="expected">The expected associated channel values.</param>
    private static void AssertPackedLayoutDestination<TSourcePixel, TDestinationPixel>(ReadOnlySpan<TSourcePixel> source, ReadOnlySpan<Vector4> expected)
        where TSourcePixel : unmanaged, IPixel<TSourcePixel>
        where TDestinationPixel : unmanaged, IPixel<TDestinationPixel>
    {
        TDestinationPixel[] destination = new TDestinationPixel[source.Length + 1];

        // A nonzero sentinel detects tail stores even when the converted pixel is transparent black.
        TDestinationPixel sentinel = PixelOperations<TDestinationPixel>.Instance.From(Configuration.Default, new Rgba32P(19, 23, 29, 37));
        destination[^1] = sentinel;
        PixelOperations<TDestinationPixel>.Instance.From(Configuration.Default, source, destination);

        for (int i = 0; i < source.Length; i++)
        {
            Assert.Equal(
                expected[i],
                PixelOperations<TDestinationPixel>.Instance.ToVector4(Configuration.Default, destination[i], PixelVectorRepresentation.AssociatedNormalized));
        }

        // The source length defines the conversion. A SIMD tail must not overwrite the extra destination pixel.
        Assert.Equal(sentinel, destination[^1]);
    }

    private static void AssertLosslessRoundTrip<TIntermediate>()
        where TIntermediate : unmanaged, IPixel<TIntermediate>
    {
        const int componentAlphaPairCount = ((byte.MaxValue + 1) * (byte.MaxValue + 2)) / 2;
        const int colorChannelCount = 3;
        Rgba32P[] expected = new Rgba32P[componentAlphaPairCount * colorChannelCount];
        TIntermediate[] intermediate = new TIntermediate[expected.Length];
        Rgba32P[] actual = new Rgba32P[expected.Length];
        int index = 0;

        // Every component/alpha pair in the valid associated-byte domain must survive a layout
        // conversion exactly. Exercising each color lane also catches an incorrect channel map.
        for (int alpha = 0; alpha <= byte.MaxValue; alpha++)
        {
            for (int component = 0; component <= alpha; component++)
            {
                expected[index++] = new Rgba32P((byte)component, 0, 0, (byte)alpha);
                expected[index++] = new Rgba32P(0, (byte)component, 0, (byte)alpha);
                expected[index++] = new Rgba32P(0, 0, (byte)component, (byte)alpha);
            }
        }

        PixelOperations<TIntermediate>.Instance.From(Configuration.Default, expected, intermediate);
        PixelOperations<Rgba32P>.Instance.From(Configuration.Default, intermediate, actual);

        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(
                PixelOperations<Rgba32P>.Instance.ToVector4(Configuration.Default, expected[i], PixelVectorRepresentation.Normalized),
                PixelOperations<TIntermediate>.Instance.ToVector4(Configuration.Default, intermediate[i], PixelVectorRepresentation.Normalized));
        }

        Assert.Equal(expected, actual);
    }

    private static void AssertScalarAndBulkAssociatedVectorsAreEqual<TPixel>(Func<byte, byte, byte, byte, TPixel> createPixel)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Prefixes straddle every vector width; the final length also preserves exhaustive byte-component coverage and adds a scalar tail.
        int[] lengths = [0, 1, 2, 3, 4, 5, 7, 8, 9, 15, 16, 17, 259, (byte.MaxValue * 4) + 5];
        TPixel[] source = new TPixel[lengths[^1]];
        PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;

        for (int component = 0; component <= byte.MaxValue; component++)
        {
            int index = component * 4;
            source[index] = createPixel((byte)component, 0, 0, byte.MaxValue);
            source[index + 1] = createPixel(0, (byte)component, 0, byte.MaxValue);
            source[index + 2] = createPixel(0, 0, (byte)component, byte.MaxValue);
            source[index + 3] = createPixel(0, 0, 0, (byte)component);
        }

        source[^1] = createPixel(37, 73, 109, 151);

        foreach (int length in lengths)
        {
            ReadOnlySpan<TPixel> pixels = source.AsSpan(0, length);
            Vector4[] expectedNative = new Vector4[length];
            Vector4[] expectedScaled = new Vector4[length];
            Vector4[] actualNative = new Vector4[length];
            Vector4[] actualScaled = new Vector4[length];

            for (int i = 0; i < pixels.Length; i++)
            {
                expectedNative[i] = PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixels[i], PixelVectorRepresentation.Associated);
                expectedScaled[i] = PixelOperations<TPixel>.Instance.ToVector4(
                    Configuration.Default,
                    pixels[i],
                    PixelVectorRepresentation.AssociatedNormalized);
            }

            operations.ToVector4(Configuration.Default, pixels, actualNative, PixelVectorRepresentation.Associated);
            operations.ToVector4(Configuration.Default, pixels, actualScaled, PixelVectorRepresentation.AssociatedNormalized);

            Assert.Equal(expectedNative, actualNative);
            Assert.Equal(expectedScaled, actualScaled);
        }
    }

    private static void AssertScalarAndBulkFromAssociatedVectorsAreEqual<TPixel>()
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Values immediately below, at, and above each vector width force every hardware regime through its vector body and scalar tail.
        int[] lengths = [0, 1, 2, 3, 4, 5, 7, 8, 9, 15, 16, 17, 259];
        Vector4[] source = new Vector4[lengths[^1]];
        PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;

        for (int i = 0; i < source.Length; i++)
        {
            // Alternating exact byte alpha values with fractional values covers both reassociation branches.
            float alpha = (i & 1) == 0 ? (i % 256) / 255F : ((i % 255) + .375F) / 255F;
            source[i] = new Vector4(((i * 37) % 256) / 255F, ((i * 73) % 256) / 255F, ((i * 109) % 256) / 255F, 1F) * alpha;
            source[i].W = alpha;
        }

        foreach (int length in lengths)
        {
            Vector4[] nativeSource = [.. source.AsSpan(0, length)];
            Vector4[] scaledSource = [.. source.AsSpan(0, length)];
            TPixel[] expectedNative = new TPixel[length];
            TPixel[] expectedScaled = new TPixel[length];
            TPixel[] actualNative = new TPixel[length];
            TPixel[] actualScaled = new TPixel[length];

            for (int i = 0; i < length; i++)
            {
                expectedNative[i] = PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, nativeSource[i], PixelVectorRepresentation.Associated);
                expectedScaled[i] = PixelOperations<TPixel>.Instance.FromVector4(
                    Configuration.Default,
                    scaledSource[i],
                    PixelVectorRepresentation.AssociatedNormalized);
            }

            operations.FromVector4(Configuration.Default, nativeSource, actualNative, PixelVectorRepresentation.Associated);
            operations.FromVector4(Configuration.Default, scaledSource, actualScaled, PixelVectorRepresentation.AssociatedNormalized);

            Assert.Equal(expectedNative, actualNative);
            Assert.Equal(expectedScaled, actualScaled);
        }
    }

    private static void AssertScalarAndBulkUnassociatedVectorsAreEqual<TPixel>(Func<byte, byte, byte, byte, TPixel> createPixel)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        int[] lengths = [0, 1, 2, 3, 4, 5, 7, 8, 9, 15, 16, 17, 259];
        PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;

        foreach (int length in lengths)
        {
            TPixel[] pixels = new TPixel[length];
            Vector4[] expectedNative = new Vector4[length];
            Vector4[] expectedScaled = new Vector4[length];
            Vector4[] actualNative = new Vector4[length];
            Vector4[] actualScaled = new Vector4[length];

            for (int i = 0; i < pixels.Length; i++)
            {
                // Independent component sequences exercise every packed layout across each SIMD width and remainder.
                pixels[i] = createPixel((byte)((i * 37) % 256), (byte)((i * 73) % 256), (byte)((i * 109) % 256), (byte)((i * 151) % 256));
                expectedNative[i] = PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixels[i], PixelVectorRepresentation.Unassociated);
                expectedScaled[i] = PixelOperations<TPixel>.Instance.ToVector4(
                    Configuration.Default,
                    pixels[i],
                    PixelVectorRepresentation.UnassociatedNormalized);
            }

            if (length > 0)
            {
                // Stored RGB at zero alpha checks the defined zero-divisor behavior.
                // Such samples cannot preserve straight RGB through a round trip.
                pixels[0] = createPixel(37, 73, 109, 0);
                expectedNative[0] = PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixels[0], PixelVectorRepresentation.Unassociated);
                expectedScaled[0] = PixelOperations<TPixel>.Instance.ToVector4(
                    Configuration.Default,
                    pixels[0],
                    PixelVectorRepresentation.UnassociatedNormalized);
            }

            operations.ToVector4(Configuration.Default, pixels, actualNative, PixelVectorRepresentation.Unassociated);
            operations.ToVector4(Configuration.Default, pixels, actualScaled, PixelVectorRepresentation.UnassociatedNormalized);

            Assert.Equal(expectedNative, actualNative);
            Assert.Equal(expectedScaled, actualScaled);
        }
    }

    private static void AssertScalarAndBulkFromUnassociatedVectorsAreEqual<TPixel>()
        where TPixel : unmanaged, IPixel<TPixel>
    {
        int[] lengths = [0, 1, 2, 3, 4, 5, 7, 8, 9, 15, 16, 17, 259];
        PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;

        foreach (int length in lengths)
        {
            Vector4[] vectors = new Vector4[length];
            TPixel[] expectedNative = new TPixel[length];
            TPixel[] expectedScaled = new TPixel[length];
            TPixel[] actualNative = new TPixel[length];
            TPixel[] actualScaled = new TPixel[length];

            for (int i = 0; i < vectors.Length; i++)
            {
                // Fractional alpha values verify destination-alpha quantization across each SIMD width and remainder.
                vectors[i] = new Vector4(((i * 37) % 1021) / 1020F, ((i * 73) % 1021) / 1020F, ((i * 109) % 1021) / 1020F, ((i * 151) % 1021) / 1020F);
                expectedNative[i] = PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, vectors[i], PixelVectorRepresentation.Unassociated);
                expectedScaled[i] = PixelOperations<TPixel>.Instance.FromVector4(
                    Configuration.Default,
                    vectors[i],
                    PixelVectorRepresentation.UnassociatedNormalized);
            }

            Vector4[] nativeSource = [.. vectors];
            Vector4[] scaledSource = [.. vectors];

            operations.FromVector4(Configuration.Default, nativeSource, actualNative, PixelVectorRepresentation.Unassociated);
            operations.FromVector4(Configuration.Default, scaledSource, actualScaled, PixelVectorRepresentation.UnassociatedNormalized);

            Assert.Equal(expectedNative, actualNative);
            Assert.Equal(expectedScaled, actualScaled);
        }
    }
}

/// <summary>
/// Tests conversion between associated and unassociated packed byte formats.
/// </summary>
public class AssociatedToUnassociatedPackedPixelConversionTests
{
    [Fact]
    public void Rgba32ToRgba32PMatchesExactAssociationForEveryComponentAndAlpha()
        => AssertUnsignedByteAssociation((red, green, blue, alpha) => new Rgba32P(red, green, blue, alpha));

    [Fact]
    public void Rgba32ToBgra32PMatchesExactAssociationForEveryComponentAndAlpha()
        => AssertUnsignedByteAssociation((red, green, blue, alpha) => new Bgra32P(red, green, blue, alpha));

    [Fact]
    public void Rgba32ToArgb32PMatchesExactAssociationForEveryComponentAndAlpha()
        => AssertUnsignedByteAssociation((red, green, blue, alpha) => new Argb32P(red, green, blue, alpha));

    [Fact]
    public void Rgba32ToAbgr32PMatchesExactAssociationForEveryComponentAndAlpha()
        => AssertUnsignedByteAssociation((red, green, blue, alpha) => new Abgr32P(red, green, blue, alpha));

    [Fact]
    public void Rgba32ToNormalizedByte4PMatchesExactAssociationForEveryComponentAndAlpha()
    {
        const int pairCount = 65536;
        const int channelCount = 3;
        Rgba32[] source = new Rgba32[pairCount * channelCount];
        NormalizedByte4P[] expected = new NormalizedByte4P[source.Length];
        NormalizedByte4P[] actualBulk = new NormalizedByte4P[source.Length];
        int index = 0;

        for (int alpha = 0; alpha <= byte.MaxValue; alpha++)
        {
            // NormalizedByte4 has 254 intervals from -1 through 1, so alpha is first rounded to that destination grid.
            int destinationAlpha = ((alpha * 254) + 127) / byte.MaxValue;

            for (int unassociated = 0; unassociated <= byte.MaxValue; unassociated++)
            {
                // Association uses the alpha representable by the destination, then rounds the result to the same 254-interval grid.
                int associated = ((unassociated * destinationAlpha) + 127) / byte.MaxValue;

                source[index] = new Rgba32((byte)unassociated, 0, 0, (byte)alpha);
                expected[index++] = CreateNormalizedByte4P(associated, 0, 0, destinationAlpha);
                source[index] = new Rgba32(0, (byte)unassociated, 0, (byte)alpha);
                expected[index++] = CreateNormalizedByte4P(0, associated, 0, destinationAlpha);
                source[index] = new Rgba32(0, 0, (byte)unassociated, (byte)alpha);
                expected[index++] = CreateNormalizedByte4P(0, 0, associated, destinationAlpha);
            }
        }

        PixelOperations<NormalizedByte4P>.Instance.From(Configuration.Default, source, actualBulk);

        Assert.Equal(expected, actualBulk);

        for (int i = 0; i < source.Length; i++)
        {
            Assert.Equal(expected[i], PixelOperations<NormalizedByte4P>.Instance.From(Configuration.Default, source[i]));
            Assert.Equal(expected[i], Color.FromPixel(source[i]).ToPixel<NormalizedByte4P>());
        }
    }

    [Fact]
    public void Rgba32ToHalfVector4PMatchesExactAssociationForEveryComponentAndAlpha()
    {
        const int pairCount = 65536;
        const int channelCount = 3;

        const ulong zeroComponentBits = 0;
        Rgba32[] source = new Rgba32[pairCount * channelCount];
        HalfVector4P[] expected = new HalfVector4P[source.Length];
        HalfVector4P[] actualBulk = new HalfVector4P[source.Length];
        int index = 0;

        for (int alpha = 0; alpha <= byte.MaxValue; alpha++)
        {
            // Association must use the alpha value recovered from the destination half, rather than the higher-precision source alpha.
            float normalizedAlpha = (float)(alpha / (double)byte.MaxValue);
            ushort alphaBits = BitConverter.HalfToUInt16Bits((Half)normalizedAlpha);
            float destinationAlpha = (float)BitConverter.UInt16BitsToHalf(alphaBits);

            for (int unassociated = 0; unassociated <= byte.MaxValue; unassociated++)
            {
                float normalizedComponent = (float)(unassociated / (double)byte.MaxValue);
                float associated = normalizedComponent * destinationAlpha;
                ushort associatedBits = BitConverter.HalfToUInt16Bits((Half)associated);
                ulong alphaPacked = (ulong)alphaBits << 48;

                source[index] = new Rgba32((byte)unassociated, 0, 0, (byte)alpha);
                expected[index++] = new HalfVector4P { PackedValue = associatedBits | (zeroComponentBits << 16) | (zeroComponentBits << 32) | alphaPacked };
                source[index] = new Rgba32(0, (byte)unassociated, 0, (byte)alpha);
                expected[index++] = new HalfVector4P
                {
                    PackedValue = zeroComponentBits | ((ulong)associatedBits << 16) | (zeroComponentBits << 32) | alphaPacked
                };

                source[index] = new Rgba32(0, 0, (byte)unassociated, (byte)alpha);
                expected[index++] = new HalfVector4P
                {
                    PackedValue = zeroComponentBits | (zeroComponentBits << 16) | ((ulong)associatedBits << 32) | alphaPacked
                };
            }
        }

        PixelOperations<HalfVector4P>.Instance.From(Configuration.Default, source, actualBulk);

        for (int i = 0; i < source.Length; i++)
        {
            Assert.Equal(expected[i], PixelOperations<HalfVector4P>.Instance.From(Configuration.Default, source[i]));
            Assert.Equal(expected[i], Color.FromPixel(source[i]).ToPixel<HalfVector4P>());
            Assert.Equal(expected[i], actualBulk[i]);
        }
    }

    [Fact]
    public void Rgba32PToRgba32ScalarRoundTripPreservesEveryLosslesslyRoundTrippableAssociatedComponent()
    {
        for (int alpha = 0; alpha <= byte.MaxValue; alpha++)
        {
            // Components greater than alpha are valid for additive blending but cannot round-trip losslessly through an 8-bit unassociated pixel.
            // The exhaustive lossless domain is therefore triangular rather than 256 squared.
            for (int associated = 0; associated <= alpha; associated++)
            {
                // This integer expression is the exact nearest 8-bit unassociated value for associated * 255 / alpha.
                // A midpoint rounds to the even value, as the byte packers do.
                byte unassociated = alpha == 0 ? (byte)0 : (byte)DivideRoundToEven(associated * byte.MaxValue, alpha);
                Rgba32P source = new((byte)associated, 0, 0, (byte)alpha);
                Rgba32 expectedUnassociated = new(unassociated, 0, 0, (byte)alpha);

                Rgba32 actualUnassociated = PixelOperations<Rgba32P>.Instance.To<Rgba32>(Configuration.Default, source);
                Rgba32P actualRoundTrip = PixelOperations<Rgba32P>.Instance.From(Configuration.Default, actualUnassociated);

                Assert.Equal(expectedUnassociated, actualUnassociated);
                Assert.Equal(source, actualRoundTrip);
            }
        }
    }

    [Fact]
    public void ColorFromRgba32PPreservesEveryLosslesslyRoundTrippableAssociatedComponent()
    {
        const int pairCount = 32896;
        Rgba32P[] sourcePixels = new Rgba32P[pairCount];
        Color[] bulkColors = new Color[pairCount];
        int index = 0;

        for (int alpha = 0; alpha <= byte.MaxValue; alpha++)
        {
            for (int associated = 0; associated <= alpha; associated++)
            {
                byte unassociated = alpha == 0 ? (byte)0 : (byte)DivideRoundToEven(associated * byte.MaxValue, alpha);
                Rgba32P source = new((byte)associated, 0, 0, (byte)alpha);
                Color color = Color.FromPixel(source);
                sourcePixels[index++] = source;

                Assert.Equal(new Rgba32(unassociated, 0, 0, (byte)alpha), color.ToPixel<Rgba32>());
                Assert.Equal(source, color.ToPixel<Rgba32P>());
            }
        }

        Color.FromPixel(sourcePixels, bulkColors);

        for (int i = 0; i < sourcePixels.Length; i++)
        {
            Assert.Equal(sourcePixels[i], bulkColors[i].ToPixel<Rgba32P>());
        }
    }

    [Fact]
    public void Rgba32PToBgra32RoundTripPreservesEveryLosslesslyRoundTrippableAssociatedComponent()
        => AssertUnsignedByteBulkRoundTrip((red, green, blue, alpha) => new Rgba32P(red, green, blue, alpha));

    [Fact]
    public void Bgra32PToBgra32RoundTripPreservesEveryLosslesslyRoundTrippableAssociatedComponent()
        => AssertUnsignedByteBulkRoundTrip((red, green, blue, alpha) => new Bgra32P(red, green, blue, alpha));

    [Fact]
    public void Argb32PToBgra32RoundTripPreservesEveryLosslesslyRoundTrippableAssociatedComponent()
        => AssertUnsignedByteBulkRoundTrip((red, green, blue, alpha) => new Argb32P(red, green, blue, alpha));

    [Fact]
    public void Abgr32PToBgra32RoundTripPreservesEveryLosslesslyRoundTrippableAssociatedComponent()
        => AssertUnsignedByteBulkRoundTrip((red, green, blue, alpha) => new Abgr32P(red, green, blue, alpha));

    [Fact]
    public void NormalizedByte4PToRgba32ScalarRoundTripPreservesEveryLosslesslyRoundTrippableAssociatedComponent()
    {
        for (int alpha = 0; alpha < byte.MaxValue; alpha++)
        {
            for (int associated = 0; associated <= alpha; associated++)
            {
                byte unassociated = alpha == 0 ? (byte)0 : (byte)DivideRoundToEven(associated * byte.MaxValue, alpha);
                byte unassociatedAlpha = (byte)DivideRoundToEven(alpha * byte.MaxValue, 254);
                NormalizedByte4P source = CreateNormalizedByte4P(associated, 0, 0, alpha);

                Rgba32 actualUnassociated = PixelOperations<NormalizedByte4P>.Instance.To<Rgba32>(Configuration.Default, source);
                NormalizedByte4P actualRoundTrip = PixelOperations<NormalizedByte4P>.Instance.From(Configuration.Default, actualUnassociated);

                Assert.Equal(new Rgba32(unassociated, 0, 0, unassociatedAlpha), actualUnassociated);
                Assert.Equal(source, actualRoundTrip);
            }
        }
    }

    [Fact]
    public void ColorFromNormalizedByte4PPreservesEveryLosslesslyRoundTrippableAssociatedComponent()
    {
        const int pairCount = 32640;
        NormalizedByte4P[] sourcePixels = new NormalizedByte4P[pairCount];
        Color[] bulkColors = new Color[pairCount];
        int index = 0;

        for (int alpha = 0; alpha < byte.MaxValue; alpha++)
        {
            for (int associated = 0; associated <= alpha; associated++)
            {
                byte unassociated = alpha == 0 ? (byte)0 : (byte)DivideRoundToEven(associated * byte.MaxValue, alpha);
                byte unassociatedAlpha = (byte)DivideRoundToEven(alpha * byte.MaxValue, 254);
                NormalizedByte4P source = CreateNormalizedByte4P(associated, 0, 0, alpha);
                Color color = Color.FromPixel(source);
                sourcePixels[index++] = source;

                Assert.Equal(new Rgba32(unassociated, 0, 0, unassociatedAlpha), color.ToPixel<Rgba32>());
                Assert.Equal(source, color.ToPixel<NormalizedByte4P>());
            }
        }

        Color.FromPixel(sourcePixels, bulkColors);

        for (int i = 0; i < sourcePixels.Length; i++)
        {
            Assert.Equal(sourcePixels[i], bulkColors[i].ToPixel<NormalizedByte4P>());
        }
    }

    [Fact]
    public void NormalizedByte4PToBgra32RoundTripPreservesEveryLosslesslyRoundTrippableAssociatedComponent()
    {
        const int pairCount = 32640;
        const int channelCount = 3;
        NormalizedByte4P[] source = new NormalizedByte4P[pairCount * channelCount];
        Bgra32[] expectedUnassociated = new Bgra32[source.Length];
        Bgra32[] actualUnassociated = new Bgra32[source.Length];
        NormalizedByte4P[] actualRoundTrip = new NormalizedByte4P[source.Length];
        int index = 0;

        for (int alpha = 0; alpha < byte.MaxValue; alpha++)
        {
            for (int associated = 0; associated <= alpha; associated++)
            {
                byte unassociated = alpha == 0 ? (byte)0 : (byte)DivideRoundToEven(associated * byte.MaxValue, alpha);
                byte unassociatedAlpha = (byte)DivideRoundToEven(alpha * byte.MaxValue, 254);

                source[index] = CreateNormalizedByte4P(associated, 0, 0, alpha);
                expectedUnassociated[index++] = new Bgra32(unassociated, 0, 0, unassociatedAlpha);
                source[index] = CreateNormalizedByte4P(0, associated, 0, alpha);
                expectedUnassociated[index++] = new Bgra32(0, unassociated, 0, unassociatedAlpha);
                source[index] = CreateNormalizedByte4P(0, 0, associated, alpha);
                expectedUnassociated[index++] = new Bgra32(0, 0, unassociated, unassociatedAlpha);
            }
        }

        PixelOperations<Bgra32>.Instance.From(Configuration.Default, source, actualUnassociated);
        PixelOperations<NormalizedByte4P>.Instance.From(Configuration.Default, actualUnassociated, actualRoundTrip);

        Assert.Equal(expectedUnassociated, actualUnassociated);
        Assert.Equal(source, actualRoundTrip);

        for (int i = 0; i < source.Length; i++)
        {
            Bgra32 expected = expectedUnassociated[i];

            // Scalar conversion and Color must preserve the same exact canonical value proven for the bulk path.
            Assert.Equal(
                new Rgba32(expected.R, expected.G, expected.B, expected.A),
                PixelOperations<NormalizedByte4P>.Instance.To<Rgba32>(Configuration.Default, source[i]));

            Assert.Equal(expected, Color.FromPixel(source[i]).ToPixel<Bgra32>());
        }
    }

    private static void AssertUnsignedByteBulkRoundTrip<TPixel>(Func<byte, byte, byte, byte, TPixel> createPixel)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        const int pairCount = 32896;
        const int channelCount = 3;
        TPixel[] source = new TPixel[pairCount * channelCount];
        Bgra32[] expectedUnassociated = new Bgra32[source.Length];
        Bgra32[] actualUnassociated = new Bgra32[source.Length];
        TPixel[] actualRoundTrip = new TPixel[source.Length];
        int index = 0;

        for (int alpha = 0; alpha <= byte.MaxValue; alpha++)
        {
            // Components greater than alpha are valid for additive blending but cannot round-trip losslessly through an 8-bit unassociated pixel.
            // The exhaustive lossless domain is therefore triangular rather than 256 squared.
            for (int associated = 0; associated <= alpha; associated++)
            {
                // This integer expression is the exact nearest 8-bit unassociated value for associated * 255 / alpha.
                // A midpoint rounds to the even value, as the byte packers do.
                byte unassociated = alpha == 0 ? (byte)0 : (byte)DivideRoundToEven(associated * byte.MaxValue, alpha);

                source[index] = createPixel((byte)associated, 0, 0, (byte)alpha);
                expectedUnassociated[index++] = new Bgra32(unassociated, 0, 0, (byte)alpha);
                source[index] = createPixel(0, (byte)associated, 0, (byte)alpha);
                expectedUnassociated[index++] = new Bgra32(0, unassociated, 0, (byte)alpha);
                source[index] = createPixel(0, 0, (byte)associated, (byte)alpha);
                expectedUnassociated[index++] = new Bgra32(0, 0, unassociated, (byte)alpha);
            }
        }

        PixelOperations<Bgra32>.Instance.From(Configuration.Default, source, actualUnassociated);
        PixelOperations<TPixel>.Instance.From(Configuration.Default, actualUnassociated, actualRoundTrip);

        Assert.Equal(expectedUnassociated, actualUnassociated);
        Assert.Equal(source, actualRoundTrip);

        for (int i = 0; i < source.Length; i++)
        {
            Bgra32 expected = expectedUnassociated[i];

            // Scalar conversion and Color must use the same exact canonical byte as the independently calculated bulk oracle.
            Assert.Equal(
                new Rgba32(expected.R, expected.G, expected.B, expected.A),
                PixelOperations<TPixel>.Instance.To<Rgba32>(Configuration.Default, source[i]));

            Assert.Equal(expected, Color.FromPixel(source[i]).ToPixel<Bgra32>());
        }
    }

    private static void AssertUnsignedByteAssociation<TPixel>(Func<byte, byte, byte, byte, TPixel> createPixel)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        const int pairCount = 65536;
        const int channelCount = 3;
        Rgba32[] source = new Rgba32[pairCount * channelCount];
        TPixel[] expected = new TPixel[source.Length];
        TPixel[] actualBulk = new TPixel[source.Length];
        int index = 0;

        for (int alpha = 0; alpha <= byte.MaxValue; alpha++)
        {
            for (int unassociated = 0; unassociated <= byte.MaxValue; unassociated++)
            {
                // The destination stores round(unassociated * alpha / 255). The integer numerator adds half
                // the divisor so the expected value is independent of the floating-point implementation.
                byte associated = (byte)(((unassociated * alpha) + 127) / byte.MaxValue);

                source[index] = new Rgba32((byte)unassociated, 0, 0, (byte)alpha);
                expected[index++] = createPixel(associated, 0, 0, (byte)alpha);
                source[index] = new Rgba32(0, (byte)unassociated, 0, (byte)alpha);
                expected[index++] = createPixel(0, associated, 0, (byte)alpha);
                source[index] = new Rgba32(0, 0, (byte)unassociated, (byte)alpha);
                expected[index++] = createPixel(0, 0, associated, (byte)alpha);
            }
        }

        PixelOperations<TPixel>.Instance.From(Configuration.Default, source, actualBulk);

        Assert.Equal(expected, actualBulk);

        for (int i = 0; i < source.Length; i++)
        {
            Assert.Equal(expected[i], PixelOperations<TPixel>.Instance.From(Configuration.Default, source[i]));
            Assert.Equal(expected[i], Color.FromPixel(source[i]).ToPixel<TPixel>());
        }
    }

    /// <summary>
    /// Divides two nonnegative integers and rounds the quotient to the nearest integer. A midpoint rounds to the even integer,
    /// as the byte packers do. The integer arithmetic keeps the expected value independent of the floating-point implementation.
    /// </summary>
    /// <param name="numerator">The nonnegative numerator.</param>
    /// <param name="denominator">The positive denominator.</param>
    /// <returns>The rounded quotient.</returns>
    private static int DivideRoundToEven(int numerator, int denominator)
    {
        int quotient = numerator / denominator;
        int twiceRemainder = 2 * (numerator % denominator);

        return twiceRemainder > denominator || (twiceRemainder == denominator && (quotient & 1) == 1) ? quotient + 1 : quotient;
    }

    private static NormalizedByte4P CreateNormalizedByte4P(int red, int green, int blue, int alpha)
    {
        uint packed = (byte)(red - 127)
            | ((uint)(byte)(green - 127) << 8)
            | ((uint)(byte)(blue - 127) << 16)
            | ((uint)(byte)(alpha - 127) << 24);

        return new NormalizedByte4P { PackedValue = packed };
    }
}

/// <summary>
/// Tests that associated destinations use their stored alpha value when associating color components.
/// </summary>
public class AssociatedDestinationAlphaQuantizationTests
{
    [Fact]
    public void Rgba32PQuantizesDestinationAlphaBeforeAssociation() => AssertUnsignedByteDestinationQuantizesAlphaBeforeAssociation<Rgba32P>();

    [Fact]
    public void Bgra32PQuantizesDestinationAlphaBeforeAssociation() => AssertUnsignedByteDestinationQuantizesAlphaBeforeAssociation<Bgra32P>();

    [Fact]
    public void Argb32PQuantizesDestinationAlphaBeforeAssociation() => AssertUnsignedByteDestinationQuantizesAlphaBeforeAssociation<Argb32P>();

    [Fact]
    public void Abgr32PQuantizesDestinationAlphaBeforeAssociation() => AssertUnsignedByteDestinationQuantizesAlphaBeforeAssociation<Abgr32P>();

    [Fact]
    public void NormalizedByte4PQuantizesDestinationAlphaBeforeAssociation()
    {
        ReadOnlySpan<byte> components = [64, 127, 191];
        Rgba64[] source = new Rgba64[(ushort.MaxValue + 1) * components.Length];
        NormalizedByte4P[] actualBulk = new NormalizedByte4P[source.Length];
        int index = 0;

        for (int alpha = 0; alpha <= ushort.MaxValue; alpha++)
        {
            foreach (byte component in components)
            {
                source[index++] = new Rgba64((ushort)(component * 257), 0, 0, (ushort)alpha);
            }
        }

        PixelOperations<NormalizedByte4P>.Instance.From(Configuration.Default, source, actualBulk);
        index = 0;

        for (int alpha = 0; alpha <= ushort.MaxValue; alpha++)
        {
            int expectedAlpha = ((alpha * 254) + 32767) / ushort.MaxValue;

            foreach (byte component in components)
            {
                int expectedRed = ((component * expectedAlpha) + 127) / byte.MaxValue;
                NormalizedByte4P actualScalar = PixelOperations<NormalizedByte4P>.Instance.From(Configuration.Default, source[index]);
                int scalarRed = (sbyte)actualScalar.PackedValue + 127;
                int scalarAlpha = (sbyte)(actualScalar.PackedValue >> 24) + 127;
                int bulkRed = (sbyte)actualBulk[index].PackedValue + 127;
                int bulkAlpha = (sbyte)(actualBulk[index].PackedValue >> 24) + 127;

                Assert.Equal(expectedRed, scalarRed);
                Assert.Equal(expectedAlpha, scalarAlpha);
                Assert.Equal(expectedRed, bulkRed);
                Assert.Equal(expectedAlpha, bulkAlpha);
                index++;
            }
        }
    }

    [Fact]
    public void HalfVector4PQuantizesDestinationAlphaBeforeAssociation()
    {
        ReadOnlySpan<byte> components = [64, 127, 191];
        Rgba64[] source = new Rgba64[(ushort.MaxValue + 1) * components.Length];
        HalfVector4P[] actualBulk = new HalfVector4P[source.Length];
        int index = 0;

        for (int alpha = 0; alpha <= ushort.MaxValue; alpha++)
        {
            foreach (byte component in components)
            {
                source[index++] = new Rgba64((ushort)(component * 257), 0, 0, (ushort)alpha);
            }
        }

        PixelOperations<HalfVector4P>.Instance.From(Configuration.Default, source, actualBulk);
        index = 0;

        for (int alpha = 0; alpha <= ushort.MaxValue; alpha++)
        {
            float normalizedAlpha = alpha / (float)ushort.MaxValue;
            ushort expectedAlpha = BitConverter.HalfToUInt16Bits((Half)normalizedAlpha);
            float storedAlpha = (float)BitConverter.UInt16BitsToHalf(expectedAlpha);

            foreach (byte component in components)
            {
                float associatedRed = (component / (float)byte.MaxValue) * storedAlpha;
                ushort expectedRed = BitConverter.HalfToUInt16Bits((Half)associatedRed);
                HalfVector4P actualScalar = PixelOperations<HalfVector4P>.Instance.From(Configuration.Default, source[index]);

                Assert.Equal(expectedRed, (ushort)actualScalar.PackedValue);
                Assert.Equal(expectedAlpha, (ushort)(actualScalar.PackedValue >> 48));
                Assert.Equal(expectedRed, (ushort)actualBulk[index].PackedValue);
                Assert.Equal(expectedAlpha, (ushort)(actualBulk[index].PackedValue >> 48));
                index++;
            }
        }
    }

    [Fact]
    public void RgbaHalfPQuantizesDestinationAlphaBeforeAssociation()
    {
        ReadOnlySpan<byte> components = [64, 127, 191];
        Rgba64[] source = new Rgba64[(ushort.MaxValue + 1) * components.Length];
        RgbaHalfP[] actualBulk = new RgbaHalfP[source.Length];
        int index = 0;

        for (int alpha = 0; alpha <= ushort.MaxValue; alpha++)
        {
            foreach (byte component in components)
            {
                source[index++] = new Rgba64((ushort)(component * 257), 0, 0, (ushort)alpha);
            }
        }

        PixelOperations<RgbaHalfP>.Instance.From(Configuration.Default, source, actualBulk);
        index = 0;

        for (int alpha = 0; alpha <= ushort.MaxValue; alpha++)
        {
            float normalizedAlpha = alpha / (float)ushort.MaxValue;
            Half expectedAlpha = (Half)normalizedAlpha;
            float storedAlpha = (float)expectedAlpha;

            foreach (byte component in components)
            {
                Half expectedRed = (Half)((component / (float)byte.MaxValue) * storedAlpha);
                RgbaHalfP actualScalar = PixelOperations<RgbaHalfP>.Instance.From(Configuration.Default, source[index]);

                Assert.Equal(expectedRed, actualScalar.R);
                Assert.Equal(expectedAlpha, actualScalar.A);
                Assert.Equal(expectedRed, actualBulk[index].R);
                Assert.Equal(expectedAlpha, actualBulk[index].A);
                index++;
            }
        }
    }

    [Fact]
    public void ColorToRgba32PUsesDestinationAlphaRepresentation() => AssertColorUsesDestinationAlphaRepresentation<Rgba32P>();

    [Fact]
    public void ColorToBgra32PUsesDestinationAlphaRepresentation() => AssertColorUsesDestinationAlphaRepresentation<Bgra32P>();

    [Fact]
    public void ColorToArgb32PUsesDestinationAlphaRepresentation() => AssertColorUsesDestinationAlphaRepresentation<Argb32P>();

    [Fact]
    public void ColorToAbgr32PUsesDestinationAlphaRepresentation() => AssertColorUsesDestinationAlphaRepresentation<Abgr32P>();

    [Fact]
    public void ColorToNormalizedByte4PUsesDestinationAlphaRepresentation() => AssertColorUsesDestinationAlphaRepresentation<NormalizedByte4P>();

    [Fact]
    public void ColorToHalfVector4PUsesDestinationAlphaRepresentation() => AssertColorUsesDestinationAlphaRepresentation<HalfVector4P>();

    [Fact]
    public void ColorToRgbaHalfPUsesDestinationAlphaRepresentation() => AssertColorUsesDestinationAlphaRepresentation<RgbaHalfP>();

    /// <summary>
    /// Verifies the unsigned-byte destination grid through scalar and bulk conversion entry points.
    /// </summary>
    /// <typeparam name="TPixel">The associated unsigned-byte pixel format.</typeparam>
    private static void AssertUnsignedByteDestinationQuantizesAlphaBeforeAssociation<TPixel>()
        where TPixel : unmanaged, IPixel<TPixel>
    {
        ReadOnlySpan<byte> components = [64, 127, 191];
        Rgba64[] source = new Rgba64[(ushort.MaxValue + 1) * components.Length];
        TPixel[] actualBulk = new TPixel[source.Length];
        int index = 0;

        for (int alpha = 0; alpha <= ushort.MaxValue; alpha++)
        {
            foreach (byte component in components)
            {
                source[index++] = new Rgba64((ushort)(component * 257), 0, 0, (ushort)alpha);
            }
        }

        PixelOperations<TPixel>.Instance.From(Configuration.Default, source, actualBulk);
        index = 0;

        for (int alpha = 0; alpha <= ushort.MaxValue; alpha++)
        {
            int expectedAlpha = ((alpha * byte.MaxValue) + 32767) / ushort.MaxValue;

            foreach (byte component in components)
            {
                int expectedRed = ((component * expectedAlpha) + 127) / byte.MaxValue;
                Vector4 expected = new Vector4(expectedRed, 0, 0, expectedAlpha) / byte.MaxValue;

                TPixel scalar = PixelOperations<TPixel>.Instance.From(Configuration.Default, source[index]);
                Assert.Equal(expected, PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, scalar, PixelVectorRepresentation.Normalized));
                Assert.Equal(
                    expected,
                    PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, actualBulk[index], PixelVectorRepresentation.Normalized));

                index++;
            }
        }
    }

    /// <summary>
    /// Verifies that <see cref="Color"/> delegates association to the destination pixel operations.
    /// </summary>
    /// <typeparam name="TPixel">The associated destination pixel format.</typeparam>
    private static void AssertColorUsesDestinationAlphaRepresentation<TPixel>()
        where TPixel : unmanaged, IPixel<TPixel>
    {
        for (int alpha = 0; alpha <= ushort.MaxValue; alpha++)
        {
            ushort component = (ushort)((byte)alpha * 257);
            Rgba64 source = new(component, 0, 0, (ushort)alpha);
            TPixel expected = PixelOperations<TPixel>.Instance.From(Configuration.Default, source);
            TPixel actual = Color.FromPixel(source).ToPixel<TPixel>();

            Assert.Equal(expected, actual);
        }
    }
}
