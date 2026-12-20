// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.PixelFormats.Operations.BitPacked;
using SixLabors.ImageSharp.PixelFormats.Operations.FloatingPoint;
using SixLabors.ImageSharp.PixelFormats.Operations.Luminance;
using SixLabors.ImageSharp.PixelFormats.Operations.Unsigned;

namespace SixLabors.ImageSharp.PublicApi.Tests;

/// <summary>
/// Verifies that representation-aware pixel operations can be implemented outside the ImageSharp assembly.
/// </summary>
public class PixelOperationsExtensibilityTests
{
    /// <summary>
    /// Verifies that a packed RGB pixel cannot supply three components to a single-word luminance reader.
    /// </summary>
    [Fact]
    public void LuminanceUInt16RejectsPackedRgbWithTheSamePixelSize()
        => Assert.Throws<InvalidOperationException>(() => new LuminanceUInt16PixelOperations<Bgr565>());

    /// <summary>
    /// Verifies that a two-component format can use the word family without a custom converter.
    /// </summary>
    [Fact]
    public void BlueAlphaPreservesBothWordsAndClearsMissingColors()
    {
        Configuration configuration = Configuration.Default;
        PixelOperations<BlueAlpha> operations = PixelOperations<BlueAlpha>.Instance;

        // The word writer can process 32, 16 and 8 pixels in turn. Leave one pixel for the scalar tail.
        BlueAlpha[] source = new BlueAlpha[32 + 16 + 8 + 1];
        Rgba64[] expanded = new Rgba64[source.Length];
        BlueAlpha[] restored = new BlueAlpha[source.Length];
        for (int i = 0; i < source.Length; i++)
        {
            source[i] = new BlueAlpha((ushort)(1000 + i), (ushort)(60000 - i));
        }

        operations.To(configuration, source, expanded);
        operations.From(configuration, expanded, restored);
        for (int i = 0; i < source.Length; i++)
        {
            Rgba64 expected = new(0, 0, source[i].Blue, source[i].Alpha);
            Assert.Equal(expected, expanded[i]);
            Assert.Equal(expected, operations.To<Rgba64>(configuration, source[i]));
            Assert.Equal(source[i], restored[i]);
            Assert.Equal(source[i], operations.From(configuration, expected));
        }
    }

    /// <summary>
    /// Verifies that an external custom pixel implementing only the minimal <see cref="IPixel{TSelf}"/> and
    /// <see cref="PixelOperations{TPixel}"/> contracts supports single-pixel overloads, bulk format conversion,
    /// and global sRGB companding via <see cref="GraphicsOptions.Compand"/>.
    /// </summary>
    [Fact]
    public void MinimalExternalCustomPixelSupportsBulkSingleAndCompandingApis()
    {
        PixelOperations<MinimalExternalPixel> operations = PixelOperations<MinimalExternalPixel>.Instance;
        Rgba32 source = new(128, 64, 192, 255);

        MinimalExternalPixel converted = operations.From(Configuration.Default, source);
        Assert.Equal(source, operations.To<Rgba32>(Configuration.Default, converted));

        Configuration companded = Configuration.Default.Clone();
        companded.SetGraphicsOptions(options => options.Compand = true);

        Vector4 uncompandedVector = operations.ToVector4WithoutCompanding(companded, converted, PixelVectorRepresentation.UnassociatedNormalized);
        Assert.Equal(new Vector4(converted.R, converted.G, converted.B, converted.A), uncompandedVector);
        Assert.Equal(converted, operations.FromVector4WithoutCompanding(companded, uncompandedVector, PixelVectorRepresentation.UnassociatedNormalized));

        Vector4 compandedVector = operations.ToVector4(companded, converted, PixelVectorRepresentation.UnassociatedNormalized);
        Assert.True(compandedVector.X < uncompandedVector.X);
        Assert.Equal(uncompandedVector.W, compandedVector.W);

        MinimalExternalPixel roundTripped = operations.FromVector4(companded, compandedVector, PixelVectorRepresentation.UnassociatedNormalized);
        Assert.InRange(MathF.Abs(roundTripped.R - converted.R), 0F, 1e-4F);
        Assert.InRange(MathF.Abs(roundTripped.G - converted.G), 0F, 1e-4F);
        Assert.InRange(MathF.Abs(roundTripped.B - converted.B), 0F, 1e-4F);
        Assert.Equal(converted.A, roundTripped.A);

        // Extended sRGB applies the same transfer curve to both signs.
        MinimalExternalPixel signed = new(-0.5F, 0.5F, 0F, 0.75F);
        Vector4 linear = operations.ToVector4(companded, signed, PixelVectorRepresentation.UnassociatedNormalized);
        Assert.Equal(-linear.Y, linear.X);
        Assert.Equal(signed.A, linear.W);

        // Native copies preserve the stored values. Normalized reads and writes bound RGB and alpha independently.
        Vector4 native = new(70000F, -70000F, 2F, 1.5F);
        Vector4 bounded = new(65504F, -65504F, 2F, 1F);
        MinimalExternalPixel stored = operations.FromVector4WithoutCompanding(companded, native, PixelVectorRepresentation.Native);
        Assert.Equal(native, operations.ToVector4WithoutCompanding(companded, stored, PixelVectorRepresentation.Native));
        Assert.Equal(bounded, operations.ToVector4WithoutCompanding(companded, stored, PixelVectorRepresentation.Normalized));

        MinimalExternalPixel normalized = operations.FromVector4WithoutCompanding(companded, native, PixelVectorRepresentation.Normalized);
        Assert.Equal(bounded, operations.ToVector4WithoutCompanding(companded, normalized, PixelVectorRepresentation.Native));
    }

    /// <summary>
    /// Checks that the external operations control the channel order when both pixels have four 32-bit components.
    /// </summary>
    [Fact]
    public void ExternalPixelUsesItsOwnChannelOrder()
    {
        Configuration configuration = Configuration.Default;
        PixelOperations<MinimalExternalPixel> operations = PixelOperations<MinimalExternalPixel>.Instance;

        // These fractions are exact in a float. The unsigned components round to the nearest even integer.
        MinimalExternalPixel pixel = new(0.25F, 0.5F, 0.75F, 1F);
        Rgba128 expected = new(0x40000000, 0x80000000, 0xBFFFFFFF, uint.MaxValue);
        Assert.Equal(expected, operations.To<Rgba128>(configuration, pixel));
        Assert.Equal(pixel, operations.From(configuration, expected));

        Rgba128[] packed = new Rgba128[1];
        MinimalExternalPixel[] unpacked = new MinimalExternalPixel[1];
        operations.To(configuration, [pixel], packed);
        operations.From(configuration, packed, unpacked);
        Assert.Equal(expected, packed[0]);
        Assert.Equal(pixel, unpacked[0]);
    }

    /// <summary>
    /// Verifies that standalone depth and stencil pixel types unpack into channel 0 (Red) with opaque alpha
    /// when backed by ImageSharp's standard unsigned and floating-point families.
    /// </summary>
    [Fact]
    public void DepthAndStencilFormatsUseStandardPixelOperationsFamilies()
    {
        Configuration configuration = Configuration.Default;

        Vector4 depth16 = PixelOperations<Depth16>.Instance.ToVector4WithoutCompanding(
            configuration,
            new Depth16(ushort.MaxValue),
            PixelVectorRepresentation.Native);
        Assert.Equal(new Vector4(1F, 0F, 0F, 1F), depth16);

        Vector4 depth32 = PixelOperations<Depth32Float>.Instance.ToVector4WithoutCompanding(
            configuration,
            new Depth32Float(0.75F),
            PixelVectorRepresentation.Native);
        Assert.Equal(new Vector4(0.75F, 0F, 0F, 1F), depth32);

        // Standalone stencil maps to slot 0 (Red), matching shader single-channel texture sampling.
        Vector4 stencil8 = PixelOperations<Stencil8>.Instance.ToVector4WithoutCompanding(
            configuration,
            new Stencil8(byte.MaxValue),
            PixelVectorRepresentation.Native);
        Assert.Equal(new Vector4(1F, 0F, 0F, 1F), stencil8);
    }

    /// <summary>
    /// Verifies that <see cref="BitPackedFloatUInt32PixelOperations{TPixel}"/> matches the DXGI / OpenGL
    /// <c>R11G11B10_FLOAT</c> bit encoding for zero, unit, subnormals, max finite clamping, negatives, infinity,
    /// normalized NaN/Inf clamping, and reversed BGR bitfield metadata.
    /// </summary>
    [Fact]
    public void BitPackedFloatUInt32MatchesSpecVectorsAndFieldOrderMetadata()
    {
        Configuration configuration = Configuration.Default;
        PixelOperations<PackedR11G11B10Float> ops = PixelOperations<PackedR11G11B10Float>.Instance;

        // Zero encodes to 0 and unpacks with opaque alpha.
        Vector4 black = new(0F, 0F, 0F, 1F);
        Assert.Equal(0U, ops.FromVector4WithoutCompanding(configuration, black, PixelVectorRepresentation.Native).PackedValue);
        Assert.Equal(black, ops.ToVector4WithoutCompanding(configuration, new PackedR11G11B10Float(0U), PixelVectorRepresentation.Native));

        // 1.0 uses biased exponent 15 with mantissa 0: 0x3C0 for 11-bit R/G and 0x1E0 for 10-bit B.
        uint onePacked = 0x3C0U | (0x3C0U << 11) | (0x1E0U << 22);
        Assert.Equal(onePacked, ops.FromVector4WithoutCompanding(configuration, Vector4.One, PixelVectorRepresentation.Native).PackedValue);
        Assert.Equal(Vector4.One, ops.ToVector4WithoutCompanding(configuration, new PackedR11G11B10Float(onePacked), PixelVectorRepresentation.Native));

        // Smallest subnormals: 2^-20 for 6-bit mantissa (R/G) and 2^-19 for 5-bit mantissa (B).
        uint minSubPacked = 0x001U | (0x001U << 11) | (0x001U << 22);
        Vector4 minSub = ops.ToVector4WithoutCompanding(configuration, new PackedR11G11B10Float(minSubPacked), PixelVectorRepresentation.Native);
        Assert.Equal(1F / 1048576F, minSub.X);
        Assert.Equal(1F / 1048576F, minSub.Y);
        Assert.Equal(1F / 524288F, minSub.Z);
        Assert.Equal(minSubPacked, ops.FromVector4WithoutCompanding(configuration, minSub, PixelVectorRepresentation.Native).PackedValue);

        // Max finite is 65024 (R/G) and 64512 (B); finite overflow clamps to max finite instead of infinity.
        uint maxFinitePacked = 0x7BFU | (0x7BFU << 11) | (0x3DFU << 22);
        Vector4 maxFinite = new(65024F, 65024F, 64512F, 1F);
        Vector4 overflow = new(100000F, 100000F, 100000F, 1F);
        Assert.Equal(maxFinitePacked, ops.FromVector4WithoutCompanding(configuration, maxFinite, PixelVectorRepresentation.Native).PackedValue);
        Assert.Equal(maxFinitePacked, ops.FromVector4WithoutCompanding(configuration, overflow, PixelVectorRepresentation.Native).PackedValue);

        // Negative values clamp to 0; positive infinity stays infinity in Native mode.
        Vector4 negative = new(-1F, -0.001F, float.NegativeInfinity, 1F);
        Vector4 posInf = new(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity, 1F);
        Assert.Equal(0U, ops.FromVector4WithoutCompanding(configuration, negative, PixelVectorRepresentation.Native).PackedValue);
        uint infPacked = 0x7C0U | (0x7C0U << 11) | (0x3E0U << 22);
        Assert.Equal(infPacked, ops.FromVector4WithoutCompanding(configuration, posInf, PixelVectorRepresentation.Native).PackedValue);

        // UnassociatedNormalized clamps +Inf to 65504 and maps NaN to -65504.
        PackedR11G11B10Float infAndNan = new(0x7C0U | (0x7E0U << 11) | (0x1E0U << 22));
        Vector4 normalized = ops.ToVector4WithoutCompanding(configuration, infAndNan, PixelVectorRepresentation.UnassociatedNormalized);
        Assert.Equal(new Vector4(65504F, -65504F, 1F, 1F), normalized);

        // Reversed B10G11R11 layout is driven purely by PixelComponentInfo metadata.
        PixelOperations<PackedB10G11R11Float> bgrOps = PixelOperations<PackedB10G11R11Float>.Instance;
        uint bgrPacked = 0x1E0U | (0x000U << 10) | (0x3C0U << 21);
        Vector4 bgrUnpacked = bgrOps.ToVector4WithoutCompanding(configuration, new PackedB10G11R11Float(bgrPacked), PixelVectorRepresentation.Native);
        Assert.Equal(new Vector4(1F, 0F, 1F, 1F), bgrUnpacked);
        Assert.Equal(bgrPacked, bgrOps.FromVector4WithoutCompanding(configuration, bgrUnpacked, PixelVectorRepresentation.Native).PackedValue);
    }

    /// <summary>
    /// Verifies that <see cref="LuminanceUInt32PixelOperations{TPixel}"/> preserves full 32-bit unsigned precision
    /// across L32, LA64, and AL64 layouts and matches single-pixel conversions on bulk rows.
    /// </summary>
    [Fact]
    public void LuminanceUInt32Preserves32BitPrecisionAcrossComponentOrders()
    {
        Configuration configuration = Configuration.Default;
        PixelOperations<Luminance32> l32Ops = PixelOperations<Luminance32>.Instance;
        PixelOperations<LuminanceAlpha64> la64Ops = PixelOperations<LuminanceAlpha64>.Instance;
        PixelOperations<AlphaLuminance64> al64Ops = PixelOperations<AlphaLuminance64>.Instance;

        // Include black, white, pure primaries, and arbitrary 32-bit values to exercise rounding and alpha passthrough.
        Rgba128[] source =
        [
            new(0, 0, 0, 0),
            new(uint.MaxValue, uint.MaxValue, uint.MaxValue, uint.MaxValue),
            new(uint.MaxValue, 0, 0, 1_000_000_000U),
            new(0, uint.MaxValue, 0, 2_000_000_000U),
            new(0, 0, uint.MaxValue, 3_000_000_000U),
            new(1_234_567_890U, 2_345_678_901U, 3_456_789_012U, 4_000_000_000U)
        ];

        Luminance32[] l32Bulk = new Luminance32[source.Length];
        LuminanceAlpha64[] la64Bulk = new LuminanceAlpha64[source.Length];
        AlphaLuminance64[] al64Bulk = new AlphaLuminance64[source.Length];

        l32Ops.From(configuration, source, l32Bulk);
        la64Ops.From(configuration, source, la64Bulk);
        al64Ops.From(configuration, source, al64Bulk);

        for (int i = 0; i < source.Length; i++)
        {
            Assert.Equal(l32Ops.From(configuration, source[i]), l32Bulk[i]);
            Assert.Equal(la64Ops.From(configuration, source[i]), la64Bulk[i]);
            Assert.Equal(al64Ops.From(configuration, source[i]), al64Bulk[i]);
            Assert.Equal(l32Bulk[i].PackedValue, la64Bulk[i].L);
            Assert.Equal(source[i].A, la64Bulk[i].A);
            Assert.Equal(la64Bulk[i].L, al64Bulk[i].L);
            Assert.Equal(la64Bulk[i].A, al64Bulk[i].A);
        }

        // Round-tripping L32 -> Rgba128 -> L32 must be exact for every 32-bit code.
        Rgba128[] expanded = new Rgba128[source.Length];
        Luminance32[] roundTripped = new Luminance32[source.Length];
        l32Ops.To(configuration, l32Bulk, expanded);
        l32Ops.From(configuration, expanded, roundTripped);

        for (int i = 0; i < source.Length; i++)
        {
            Assert.Equal(l32Bulk[i], roundTripped[i]);
            Assert.Equal(uint.MaxValue, expanded[i].A);
        }
    }

    /// <summary>
    /// Verifies that SIMD row conversions in <see cref="BitPackedFloatUInt32PixelOperations{TPixel}"/> and
    /// <see cref="LuminanceUInt32PixelOperations{TPixel}"/> match scalar single-pixel conversions bit-for-bit across
    /// all SIMD widths, remainder lengths, vector representations, and companding settings.
    /// </summary>
    /// <param name="length">The row length exercising Vector512, Vector256, Vector128, and scalar tail boundaries.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(33)]
    public void ExtendedBaseFamiliesSimdRowsMatchScalarBitForBit(int length)
    {
        VerifySimdMatchesScalar<PackedR11G11B10Float>(length, BuildHdrVectors(length));
        VerifySimdMatchesScalar<PackedB10G11R11Float>(length, BuildHdrVectors(length));
        VerifySimdMatchesScalar<Luminance32>(length, BuildSdrVectors(length));
        VerifySimdMatchesScalar<LuminanceAlpha64>(length, BuildSdrVectors(length));
        VerifySimdMatchesScalar<AlphaLuminance64>(length, BuildSdrVectors(length));
    }

    /// <summary>
    /// Checks that a stored copy preserves encoded RGB and rounds to the nearest even byte.
    /// </summary>
    [Fact]
    public void ExternalPixelRoundTripPreservesEncodedBytes()
    {
        Configuration configuration = Configuration.Default.Clone();
        configuration.SetGraphicsOptions(options => options.Compand = true);

        // The last pixel follows a full block. Exercise both sides of an even rounding boundary.
        MinimalExternalPixel[] source = new MinimalExternalPixel[65];
        Array.Fill(source, new MinimalExternalPixel(25.5F / 255F, 126.5F / 255F, 256F / 255F, 1F));
        Rgb24[] bytes = new Rgb24[source.Length];
        MinimalExternalPixel[] result = new MinimalExternalPixel[source.Length];

        PixelOperations<MinimalExternalPixel> operations = PixelOperations<MinimalExternalPixel>.Instance;
        operations.To(configuration, source, bytes);
        operations.From(configuration, bytes, result);

        for (int i = 0; i < result.Length; i++)
        {
            Assert.Equal(new Rgb24(26, 126, 255), bytes[i]);
            Assert.Equal(26F / 255F, result[i].R, 6);
            Assert.Equal(126F / 255F, result[i].G, 6);
            Assert.Equal(1F, result[i].B);
            Assert.Equal(1F, result[i].A);
        }
    }

    /// <summary>
    /// Checks that an independent operations instance controls the native units of scalar and row conversions.
    /// </summary>
    /// <param name="representation">The requested units and alpha representation.</param>
    /// <param name="red">The expected red component.</param>
    /// <param name="alpha">The expected opacity.</param>
    [Theory]
    [InlineData(PixelVectorRepresentation.Native, 63.75F, 127.5F)]
    [InlineData(PixelVectorRepresentation.Associated, 63.75F, 127.5F)]
    [InlineData(PixelVectorRepresentation.Unassociated, 127.5F, 127.5F)]
    [InlineData(PixelVectorRepresentation.Normalized, 0.25F, 0.5F)]
    [InlineData(PixelVectorRepresentation.AssociatedNormalized, 0.25F, 0.5F)]
    [InlineData(PixelVectorRepresentation.UnassociatedNormalized, 0.5F, 0.5F)]
    public void ExternalOperationsSelectNativeUnits(PixelVectorRepresentation representation, float red, float alpha)
    {
        Configuration configuration = new();
        ExternalOperations operations = new();
        RgbaVectorP pixel = new() { R = 0.25F, A = 0.5F };
        Vector4 expected = new(red, 0F, 0F, alpha);

        Assert.Equal(expected, operations.ToVector4(configuration, pixel, representation));
        Assert.Equal(pixel, operations.FromVector4(configuration, expected, representation));

        Vector4[] vectors = new Vector4[1];
        RgbaVectorP[] result = new RgbaVectorP[1];
        operations.ToVector4(configuration, [pixel], vectors, representation);
        Assert.Equal(expected, vectors[0]);
        operations.FromVector4(configuration, vectors, result, representation);
        Assert.Equal(pixel, result[0]);
    }

    /// <summary>
    /// Checks that a separate unsigned reader or writer keeps all 32 bits of each component.
    /// </summary>
    [Fact]
    public void IndependentUnsignedOperationsPreserveComponentPrecision()
    {
        Configuration configuration = new();
        UInt32PixelOperations<Rgba128> operations = new();

        // These codes differ from the nearest values a float can store.
        Rgba128 pixel = new(0x7FFFFFFF, 0x80000001, 0xFFFFFFFE, uint.MaxValue);
        Assert.Equal(pixel, operations.From(configuration, pixel));
        Assert.Equal(pixel, operations.To<Rgba128>(configuration, pixel));

        Rgba128[] source = [pixel, default, pixel];
        Rgba128[] destination = new Rgba128[source.Length];
        operations.From(configuration, source, destination);
        Assert.Equal(source, destination);

        destination.AsSpan().Clear();
        operations.To(configuration, source, destination);
        Assert.Equal(source, destination);
    }

    /// <summary>
    /// Checks that the destination converts normalized RGB to its own units for one pixel and a row.
    /// </summary>
    [Fact]
    public void PixelConversionsUseTheSuppliedWriterUnits()
    {
        Configuration configuration = new();
        ByteRangeFloatWriter writer = new();
        RgbaVector expected = new() { R = 255F, A = 1F };

        // The second source has the same storage as the destination but uses different RGB units.
        Verify(new Rgba32(255, 0, 0, 255));
        Verify(new RgbaVector { R = 1F, A = 1F });

        void Verify<TPixel>(TPixel red)
            where TPixel : unmanaged, IPixel<TPixel>
        {
            Assert.Equal(expected, writer.From(configuration, red));

            // Include a full block and a final pixel. Alpha stays in the unit interval.
            TPixel[] source = new TPixel[65];
            Array.Fill(source, red);
            RgbaVector[] destination = new RgbaVector[source.Length];
            writer.From(configuration, source, destination);
            Assert.All(destination, pixel => Assert.Equal(expected, pixel));
        }
    }

    /// <summary>
    /// Builds deterministic HDR test vectors covering zero, subnormals, overflow, negatives, infinity, NaN, and normal values.
    /// </summary>
    /// <param name="length">The number of vectors to generate.</param>
    /// <returns>The test vectors.</returns>
    private static Vector4[] BuildHdrVectors(int length)
    {
        Vector4[] vectors = new Vector4[length];
        for (int i = 0; i < length; i++)
        {
            vectors[i] = (i % 11) switch
            {
                0 => new Vector4(0F, 0F, 0F, 1F),
                1 => new Vector4(1F, 0.5F, 0.25F, 1F),
                2 => new Vector4(1F / 1048576F, 1F / 32768F, 1F / 524288F, 0.5F),
                3 => new Vector4(65024F, 32000F, 64512F, 1F),
                4 => new Vector4(100000F, -5F, float.NegativeInfinity, 0.75F),
                5 => new Vector4(float.PositiveInfinity, 2.5F, 0.125F, 1F),
                6 => new Vector4(float.NaN, 1.25F, 3.75F, 0.5F),
                7 => new Vector4(0.01F, 0.2F, 0.8F, 0.25F),
                8 => new Vector4(12.345F, 678.9F, 0.0002F, 1F),
                9 => new Vector4(511.6F / 256F, 0.999F, 0.00001F, 0F),
                _ => new Vector4(i * 0.37F, i * 0.13F, i * 0.07F, 1F)
            };
        }

        return vectors;
    }

    /// <summary>
    /// Builds deterministic SDR test vectors covering endpoints, midtones, out-of-range inputs, NaN, and zero alpha.
    /// </summary>
    /// <param name="length">The number of vectors to generate.</param>
    /// <returns>The test vectors.</returns>
    private static Vector4[] BuildSdrVectors(int length)
    {
        Vector4[] vectors = new Vector4[length];
        for (int i = 0; i < length; i++)
        {
            vectors[i] = (i % 7) switch
            {
                0 => new Vector4(0F, 0F, 0F, 1F),
                1 => new Vector4(1F, 1F, 1F, 1F),
                2 => new Vector4(0.25F, 0.5F, 0.75F, 0.5F),
                3 => new Vector4(-0.5F, 1.5F, float.NaN, 0.8F),
                4 => new Vector4(0.1F, 0.2F, 0.3F, 0F),
                5 => new Vector4(0.9F, 0.4F, 0.2F, 0.25F),
                _ => new Vector4((i % 17) / 16F, (i % 13) / 12F, (i % 11) / 10F, 0.75F)
            };
        }

        return vectors;
    }

    /// <summary>
    /// Compares bulk row <c>FromVector4</c> and <c>ToVector4</c> outputs against single-pixel scalar calls
    /// across representations and companding modes.
    /// </summary>
    /// <typeparam name="TPixel">The external pixel format under test.</typeparam>
    /// <param name="length">The row length.</param>
    /// <param name="inputVectors">The input vectors to pack and unpack.</param>
    private static void VerifySimdMatchesScalar<TPixel>(int length, Vector4[] inputVectors)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        PixelOperations<TPixel> ops = PixelOperations<TPixel>.Instance;
        Configuration defaultConfig = Configuration.Default;
        Configuration compandConfig = Configuration.Default.Clone();
        compandConfig.SetGraphicsOptions(options => options.Compand = true);

        PixelVectorRepresentation[] representations =
        [
            PixelVectorRepresentation.Native,
            PixelVectorRepresentation.UnassociatedNormalized,
            PixelVectorRepresentation.AssociatedNormalized
        ];

        TPixel[] bulkPacked = new TPixel[length];
        TPixel[] scalarPacked = new TPixel[length];
        Vector4[] bulkUnpacked = new Vector4[length];
        Vector4[] scalarUnpacked = new Vector4[length];

        foreach (PixelVectorRepresentation representation in representations)
        {
            foreach (bool compand in new[] { false, true })
            {
                Configuration configuration = compand ? compandConfig : defaultConfig;

                if (compand)
                {
                    ops.FromVector4(configuration, inputVectors, bulkPacked, representation);
                    for (int i = 0; i < length; i++)
                    {
                        scalarPacked[i] = ops.FromVector4(configuration, inputVectors[i], representation);
                    }
                }
                else
                {
                    ops.FromVector4WithoutCompanding(configuration, inputVectors, bulkPacked, representation);
                    for (int i = 0; i < length; i++)
                    {
                        scalarPacked[i] = ops.FromVector4WithoutCompanding(configuration, inputVectors[i], representation);
                    }
                }

                for (int i = 0; i < length; i++)
                {
                    Assert.Equal(scalarPacked[i], bulkPacked[i]);
                }

                if (compand)
                {
                    ops.ToVector4(configuration, bulkPacked, bulkUnpacked, representation);
                    for (int i = 0; i < length; i++)
                    {
                        scalarUnpacked[i] = ops.ToVector4(configuration, bulkPacked[i], representation);
                    }
                }
                else
                {
                    ops.ToVector4WithoutCompanding(configuration, bulkPacked, bulkUnpacked, representation);
                    for (int i = 0; i < length; i++)
                    {
                        scalarUnpacked[i] = ops.ToVector4WithoutCompanding(configuration, bulkPacked[i], representation);
                    }
                }

                for (int i = 0; i < length; i++)
                {
                    AssertVectorEqual(scalarUnpacked[i], bulkUnpacked[i]);
                }
            }
        }
    }

    /// <summary>
    /// Asserts exact component equality between two vectors, treating matching NaNs as equal.
    /// </summary>
    /// <param name="expected">The scalar reference vector.</param>
    /// <param name="actual">The SIMD row vector.</param>
    private static void AssertVectorEqual(Vector4 expected, Vector4 actual)
    {
        AssertFloatEqual(expected.X, actual.X);
        AssertFloatEqual(expected.Y, actual.Y);
        AssertFloatEqual(expected.Z, actual.Z);
        AssertFloatEqual(expected.W, actual.W);
    }

    /// <summary>
    /// Asserts exact float equality, treating matching NaNs as equal.
    /// </summary>
    /// <param name="expected">The scalar reference value.</param>
    /// <param name="actual">The SIMD row value.</param>
    private static void AssertFloatEqual(float expected, float actual)
    {
        if (float.IsNaN(expected))
        {
            Assert.True(float.IsNaN(actual));
            return;
        }

        Assert.Equal(expected, actual);
    }

    /// <summary>
    /// Stores RGB in floating-point byte units and alpha as a fraction.
    /// </summary>
    private sealed class ByteRangeFloatWriter : FloatPixelOperations<RgbaVector>
    {
        /// <inheritdoc />
        protected override RgbaVector FromVector4Core(
            Configuration configuration,
            Vector4 source,
            PixelVectorRepresentation representation,
            bool compand)
        {
            RgbaVector pixel = base.FromVector4Core(configuration, source, representation, compand);
            if (representation is PixelVectorRepresentation.UnassociatedNormalized or PixelVectorRepresentation.AssociatedNormalized)
            {
                pixel.R *= byte.MaxValue;
                pixel.G *= byte.MaxValue;
                pixel.B *= byte.MaxValue;
            }

            return pixel;
        }

        /// <inheritdoc />
        protected override void FromVector4Core(
            Configuration configuration,
            ReadOnlySpan<Vector4> source,
            Span<RgbaVector> destination,
            PixelVectorRepresentation representation,
            bool compand)
        {
            for (int i = 0; i < source.Length; i++)
            {
                destination[i] = this.FromVector4Core(configuration, source[i], representation, compand);
            }
        }
    }

    /// <summary>
    /// Reports associated float pixels in byte units for native conversions.
    /// </summary>
    private sealed class ExternalOperations : PixelOperations<RgbaVectorP>
    {
        /// <inheritdoc />
        protected override Vector4 Unpack(RgbaVectorP source)
            => source.A == 0F
                ? new Vector4(source.R, source.G, source.B, source.A)
                : new Vector4(source.R / source.A, source.G / source.A, source.B / source.A, source.A);

        /// <inheritdoc />
        protected override RgbaVectorP Pack(Vector4 source)
            => new() { R = source.X * source.W, G = source.Y * source.W, B = source.Z * source.W, A = source.W };

        /// <inheritdoc />
        protected override Vector4 ToVector4Core(
            Configuration configuration,
            RgbaVectorP source,
            PixelVectorRepresentation representation,
            bool compand)
        {
            Vector4 value = base.ToVector4Core(configuration, source, representation, compand);
            return representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.Unassociated
                ? value * byte.MaxValue
                : value;
        }

        /// <inheritdoc />
        protected override RgbaVectorP FromVector4Core(
            Configuration configuration,
            Vector4 source,
            PixelVectorRepresentation representation,
            bool compand)
        {
            if (representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.Unassociated)
            {
                source /= byte.MaxValue;
            }

            return base.FromVector4Core(configuration, source, representation, compand);
        }
    }

    /// <summary>
    /// Stores blue and unassociated alpha as consecutive words.
    /// </summary>
    /// <param name="blue">The blue component.</param>
    /// <param name="alpha">The alpha component.</param>
    private readonly struct BlueAlpha(ushort blue, ushort alpha) : IPixel<BlueAlpha>
    {
        /// <summary>
        /// Gets the blue component.
        /// </summary>
        public ushort Blue { get; } = blue;

        /// <summary>
        /// Gets the alpha component.
        /// </summary>
        public ushort Alpha { get; } = alpha;

        /// <inheritdoc/>
        public static PixelTypeInfo GetPixelTypeInfo()
            => PixelTypeInfo.Create<BlueAlpha>(
                PixelComponentInfo.Create<BlueAlpha>((PixelColorType.Blue, 16), (PixelColorType.Alpha, 16)),
                PixelColorType.Blue | PixelColorType.Alpha,
                PixelColorRange.Sdr,
                PixelAlphaRepresentation.Unassociated);

        /// <inheritdoc/>
        public static PixelOperations<BlueAlpha> CreatePixelOperations() => new UInt16PixelOperations<BlueAlpha>();

        /// <inheritdoc/>
        public bool Equals(BlueAlpha other) => this.Blue == other.Blue && this.Alpha == other.Alpha;

        /// <inheritdoc/>
        public override bool Equals(object obj) => obj is BlueAlpha other && this.Equals(other);

        /// <inheritdoc/>
        public override int GetHashCode() => HashCode.Combine(this.Blue, this.Alpha);
    }

    /// <summary>
    /// Minimal external custom pixel implementing only <see cref="IPixel{TSelf}"/> metadata and operations factory.
    /// </summary>
    private readonly struct MinimalExternalPixel(float r, float g, float b, float a) : IPixel<MinimalExternalPixel>
    {
        // Store green first so a direct RGBA copy cannot pass the conversion tests.
        public float G { get; } = g;

        public float B { get; } = b;

        public float A { get; } = a;

        public float R { get; } = r;

        /// <inheritdoc />
        public static PixelTypeInfo GetPixelTypeInfo()
            => PixelTypeInfo.Create<MinimalExternalPixel>(
                PixelComponentInfo.Create<MinimalExternalPixel>(
                    (PixelColorType.Green, 32),
                    (PixelColorType.Blue, 32),
                    (PixelColorType.Alpha, 32),
                    (PixelColorType.Red, 32)),
                PixelColorType.RGB | PixelColorType.Alpha,
                PixelColorRange.Extended,
                PixelAlphaRepresentation.Unassociated);

        /// <inheritdoc />
        public static PixelOperations<MinimalExternalPixel> CreatePixelOperations() => new Operations();

        /// <inheritdoc />
        public bool Equals(MinimalExternalPixel other)
            => this.R.Equals(other.R) && this.G.Equals(other.G) && this.B.Equals(other.B) && this.A.Equals(other.A);

        /// <inheritdoc />
        public override bool Equals(object obj) => obj is MinimalExternalPixel other && this.Equals(other);

        /// <inheritdoc />
        public override int GetHashCode() => HashCode.Combine(this.R, this.G, this.B, this.A);

        /// <summary>
        /// Minimal external <see cref="PixelOperations{TPixel}"/> implementing only the two required single-pixel methods.
        /// </summary>
        private sealed class Operations : PixelOperations<MinimalExternalPixel>
        {
            /// <inheritdoc />
            protected override Vector4 Unpack(MinimalExternalPixel source)
                => new(source.R, source.G, source.B, source.A);

            /// <inheritdoc />
            protected override MinimalExternalPixel Pack(Vector4 source)
                => new(source.X, source.Y, source.Z, source.W);
        }
    }

    /// <summary>
    /// External test pixel representing <c>DXGI_FORMAT_R11G11B10_FLOAT</c>.
    /// </summary>
    private struct PackedR11G11B10Float(uint packed) : IPixel<PackedR11G11B10Float>, IPackedPixel<uint>
    {
        /// <inheritdoc />
        public uint PackedValue { get; set; } = packed;

        /// <inheritdoc />
        public static PixelTypeInfo GetPixelTypeInfo()
            => PixelTypeInfo.Create<PackedR11G11B10Float>(
                PixelComponentInfo.Create<PackedR11G11B10Float>(
                    (PixelColorType.Red, 11),
                    (PixelColorType.Green, 11),
                    (PixelColorType.Blue, 10)),
                PixelColorType.RGB,
                PixelColorRange.Extended,
                PixelAlphaRepresentation.None);

        /// <inheritdoc />
        public static PixelOperations<PackedR11G11B10Float> CreatePixelOperations()
            => new BitPackedFloatUInt32PixelOperations<PackedR11G11B10Float>();

        /// <inheritdoc />
        public readonly bool Equals(PackedR11G11B10Float other) => this.PackedValue == other.PackedValue;

        /// <inheritdoc />
        public override readonly bool Equals(object obj) => obj is PackedR11G11B10Float other && this.Equals(other);

        /// <inheritdoc />
        public override readonly int GetHashCode() => this.PackedValue.GetHashCode();
    }

    /// <summary>
    /// External test pixel with reversed B10G11R11 field ordering to verify metadata-driven bitfield extraction.
    /// </summary>
    private struct PackedB10G11R11Float(uint packed) : IPixel<PackedB10G11R11Float>, IPackedPixel<uint>
    {
        /// <inheritdoc />
        public uint PackedValue { get; set; } = packed;

        /// <inheritdoc />
        public static PixelTypeInfo GetPixelTypeInfo()
            => PixelTypeInfo.Create<PackedB10G11R11Float>(
                PixelComponentInfo.Create<PackedB10G11R11Float>(
                    (PixelColorType.Blue, 10),
                    (PixelColorType.Green, 11),
                    (PixelColorType.Red, 11)),
                PixelColorType.BGR,
                PixelColorRange.Extended,
                PixelAlphaRepresentation.None);

        /// <inheritdoc />
        public static PixelOperations<PackedB10G11R11Float> CreatePixelOperations()
            => new BitPackedFloatUInt32PixelOperations<PackedB10G11R11Float>();

        /// <inheritdoc />
        public readonly bool Equals(PackedB10G11R11Float other) => this.PackedValue == other.PackedValue;

        /// <inheritdoc />
        public override readonly bool Equals(object obj) => obj is PackedB10G11R11Float other && this.Equals(other);

        /// <inheritdoc />
        public override readonly int GetHashCode() => this.PackedValue.GetHashCode();
    }

    /// <summary>
    /// External test pixel storing a single 32-bit unsigned luminance component.
    /// </summary>
    private struct Luminance32(uint packed) : IPixel<Luminance32>, IPackedPixel<uint>
    {
        /// <inheritdoc />
        public uint PackedValue { get; set; } = packed;

        /// <inheritdoc />
        public static PixelTypeInfo GetPixelTypeInfo()
            => PixelTypeInfo.Create<Luminance32>(
                PixelComponentInfo.Create<Luminance32>((PixelColorType.Luminance, 32)),
                PixelColorType.Luminance,
                PixelColorRange.Sdr,
                PixelAlphaRepresentation.None);

        /// <inheritdoc />
        public static PixelOperations<Luminance32> CreatePixelOperations()
            => new LuminanceUInt32PixelOperations<Luminance32>();

        /// <inheritdoc />
        public readonly bool Equals(Luminance32 other) => this.PackedValue == other.PackedValue;

        /// <inheritdoc />
        public override readonly bool Equals(object obj) => obj is Luminance32 other && this.Equals(other);

        /// <inheritdoc />
        public override readonly int GetHashCode() => this.PackedValue.GetHashCode();
    }

    /// <summary>
    /// External test pixel storing 32-bit luminance followed by 32-bit unassociated alpha.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct LuminanceAlpha64 : IPixel<LuminanceAlpha64>
    {
        /// <summary>The luminance component.</summary>
        public uint L;

        /// <summary>The unassociated alpha component.</summary>
        public uint A;

        /// <inheritdoc />
        public static PixelTypeInfo GetPixelTypeInfo()
            => PixelTypeInfo.Create<LuminanceAlpha64>(
                PixelComponentInfo.Create<LuminanceAlpha64>((PixelColorType.Luminance, 32), (PixelColorType.Alpha, 32)),
                PixelColorType.Luminance | PixelColorType.Alpha,
                PixelColorRange.Sdr,
                PixelAlphaRepresentation.Unassociated);

        /// <inheritdoc />
        public static PixelOperations<LuminanceAlpha64> CreatePixelOperations()
            => new LuminanceUInt32PixelOperations<LuminanceAlpha64>();

        /// <inheritdoc />
        public readonly bool Equals(LuminanceAlpha64 other) => this.L == other.L && this.A == other.A;

        /// <inheritdoc />
        public override readonly bool Equals(object obj) => obj is LuminanceAlpha64 other && this.Equals(other);

        /// <inheritdoc />
        public override readonly int GetHashCode() => HashCode.Combine(this.L, this.A);
    }

    /// <summary>
    /// External test pixel storing 32-bit unassociated alpha followed by 32-bit luminance.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct AlphaLuminance64 : IPixel<AlphaLuminance64>
    {
        /// <summary>The unassociated alpha component.</summary>
        public uint A;

        /// <summary>The luminance component.</summary>
        public uint L;

        /// <inheritdoc />
        public static PixelTypeInfo GetPixelTypeInfo()
            => PixelTypeInfo.Create<AlphaLuminance64>(
                PixelComponentInfo.Create<AlphaLuminance64>((PixelColorType.Alpha, 32), (PixelColorType.Luminance, 32)),
                PixelColorType.Luminance | PixelColorType.Alpha,
                PixelColorRange.Sdr,
                PixelAlphaRepresentation.Unassociated);

        /// <inheritdoc />
        public static PixelOperations<AlphaLuminance64> CreatePixelOperations()
            => new LuminanceUInt32PixelOperations<AlphaLuminance64>();

        /// <inheritdoc />
        public readonly bool Equals(AlphaLuminance64 other) => this.A == other.A && this.L == other.L;

        /// <inheritdoc />
        public override readonly bool Equals(object obj) => obj is AlphaLuminance64 other && this.Equals(other);

        /// <inheritdoc />
        public override readonly int GetHashCode() => HashCode.Combine(this.A, this.L);
    }

    /// <summary>
    /// External test pixel storing a 16-bit unsigned depth component.
    /// </summary>
    private struct Depth16(ushort packed) : IPixel<Depth16>, IPackedPixel<ushort>
    {
        /// <inheritdoc />
        public ushort PackedValue { get; set; } = packed;

        /// <inheritdoc />
        public static PixelTypeInfo GetPixelTypeInfo()
            => PixelTypeInfo.Create<Depth16>(
                PixelComponentInfo.Create<Depth16>((PixelColorType.Depth, 16)),
                PixelColorType.Depth,
                PixelColorRange.Sdr,
                PixelAlphaRepresentation.None);

        /// <inheritdoc />
        public static PixelOperations<Depth16> CreatePixelOperations()
            => new UInt16PixelOperations<Depth16>();

        /// <inheritdoc />
        public readonly bool Equals(Depth16 other) => this.PackedValue == other.PackedValue;

        /// <inheritdoc />
        public override readonly bool Equals(object obj) => obj is Depth16 other && this.Equals(other);

        /// <inheritdoc />
        public override readonly int GetHashCode() => this.PackedValue.GetHashCode();
    }

    /// <summary>
    /// External test pixel storing a 32-bit floating-point depth component.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Depth32Float(float depth) : IPixel<Depth32Float>
    {
        /// <summary>The depth component.</summary>
        public float Depth = depth;

        /// <inheritdoc />
        public static PixelTypeInfo GetPixelTypeInfo()
            => PixelTypeInfo.Create<Depth32Float>(
                PixelComponentInfo.Create<Depth32Float>((PixelColorType.Depth, 32)),
                PixelColorType.Depth,
                PixelColorRange.Extended,
                PixelAlphaRepresentation.None);

        /// <inheritdoc />
        public static PixelOperations<Depth32Float> CreatePixelOperations()
            => new FloatPixelOperations<Depth32Float>();

        /// <inheritdoc />
        public readonly bool Equals(Depth32Float other) => this.Depth.Equals(other.Depth);

        /// <inheritdoc />
        public override readonly bool Equals(object obj) => obj is Depth32Float other && this.Equals(other);

        /// <inheritdoc />
        public override readonly int GetHashCode() => this.Depth.GetHashCode();
    }

    /// <summary>
    /// External test pixel storing an 8-bit unsigned stencil component.
    /// </summary>
    private struct Stencil8(byte packed) : IPixel<Stencil8>, IPackedPixel<byte>
    {
        /// <inheritdoc />
        public byte PackedValue { get; set; } = packed;

        /// <inheritdoc />
        public static PixelTypeInfo GetPixelTypeInfo()
            => PixelTypeInfo.Create<Stencil8>(
                PixelComponentInfo.Create<Stencil8>((PixelColorType.Stencil, 8)),
                PixelColorType.Stencil,
                PixelColorRange.Sdr,
                PixelAlphaRepresentation.None);

        /// <inheritdoc />
        public static PixelOperations<Stencil8> CreatePixelOperations()
            => new BytePixelOperations<Stencil8>();

        /// <inheritdoc />
        public readonly bool Equals(Stencil8 other) => this.PackedValue == other.PackedValue;

        /// <inheritdoc />
        public override readonly bool Equals(object obj) => obj is Stencil8 other && this.Equals(other);

        /// <inheritdoc />
        public override readonly int GetHashCode() => this.PackedValue.GetHashCode();
    }
}
