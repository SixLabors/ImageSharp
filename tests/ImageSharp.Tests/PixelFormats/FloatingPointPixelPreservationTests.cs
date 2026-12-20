// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

[Trait("Category", "PixelFormats")]
public class FloatingPointPixelPreservationTests
{
    /// <summary>
    /// The four half-precision pixel types keep the same DirectX component order and bit layout.
    /// </summary>
    [Fact]
    public void FourComponentHalfPixelsKeepDirectXLayout()
    {
        Vector4 components = new(1F, 2F, -0F, -1F);
        const ulong expected = 0xBC00800040003C00UL;

        Assert.Equal(expected, TestPixel<HalfVector4>.FromNative(components).PackedValue);
        Assert.Equal(expected, TestPixel<HalfVector4P>.FromNative(components).PackedValue);
        Assert.Equal(expected, TestPixel<RgbaHalf>.FromNative(components).PackedValue);
        Assert.Equal(expected, TestPixel<RgbaHalfP>.FromNative(components).PackedValue);
    }

    /// <summary>
    /// Associated binary32 pixels keep the DirectX component order and signed zero.
    /// </summary>
    [Fact]
    public void AssociatedFloatPixelsKeepDirectXLayout()
    {
        RgbaVectorP[] pixels = [new() { R = 1F, G = 2F, B = -0F, A = -1F }];
        ReadOnlySpan<float> components = MemoryMarshal.Cast<RgbaVectorP, float>(pixels);

        Assert.Equal(4, components.Length);
        Assert.Equal(BitConverter.SingleToInt32Bits(1F), BitConverter.SingleToInt32Bits(components[0]));
        Assert.Equal(BitConverter.SingleToInt32Bits(2F), BitConverter.SingleToInt32Bits(components[1]));
        Assert.Equal(BitConverter.SingleToInt32Bits(-0F), BitConverter.SingleToInt32Bits(components[2]));
        Assert.Equal(BitConverter.SingleToInt32Bits(-1F), BitConverter.SingleToInt32Bits(components[3]));
    }

    /// <summary>
    /// Floating-point formats preserve finite component values outside the unit interval.
    /// </summary>
    [Fact]
    public void ScaledFloatStoragePreservesOutOfRangeComponents()
    {
        Vector4 source = new(2F, -1F, .5F, 1F);

        Assert.Equal(new Vector4(2F, 0F, 0F, 1F), RoundTrip<HalfSingle>(source, PixelVectorRepresentation.UnassociatedNormalized));
        Assert.Equal(new Vector4(2F, -1F, 0F, 1F), RoundTrip<HalfVector2>(source, PixelVectorRepresentation.UnassociatedNormalized));
        Assert.Equal(source, RoundTrip<HalfVector4>(source, PixelVectorRepresentation.UnassociatedNormalized));
        Assert.Equal(source, RoundTrip<RgbaHalf>(source, PixelVectorRepresentation.UnassociatedNormalized));
        Assert.Equal(source, RoundTrip<RgbaVector>(source, PixelVectorRepresentation.UnassociatedNormalized));
        Assert.Equal(source, RoundTrip<HalfVector4P>(source, PixelVectorRepresentation.UnassociatedNormalized));
        Assert.Equal(source, RoundTrip<RgbaHalfP>(source, PixelVectorRepresentation.UnassociatedNormalized));
        Assert.Equal(source, RoundTrip<RgbaVectorP>(source, PixelVectorRepresentation.UnassociatedNormalized));
    }

    /// <summary>
    /// Color conversion bounds alpha to [0,1] while retaining finite HDR RGB values.
    /// </summary>
    [Fact]
    public void ScaledFloatStorageClampsAlpha()
    {
        Vector4 source = new(2F, -1F, .5F, 2F);
        Vector4 expected = new(2F, -1F, .5F, 1F);

        Assert.Equal(expected, RoundTrip<HalfVector4>(source, PixelVectorRepresentation.UnassociatedNormalized));
        Assert.Equal(expected, RoundTrip<RgbaHalf>(source, PixelVectorRepresentation.UnassociatedNormalized));
        Assert.Equal(expected, RoundTrip<RgbaVector>(source, PixelVectorRepresentation.UnassociatedNormalized));
        Assert.Equal(expected, RoundTrip<HalfVector4P>(source, PixelVectorRepresentation.AssociatedNormalized));
        Assert.Equal(expected, RoundTrip<RgbaHalfP>(source, PixelVectorRepresentation.AssociatedNormalized));
        Assert.Equal(expected, RoundTrip<RgbaVectorP>(source, PixelVectorRepresentation.AssociatedNormalized));
    }

    /// <summary>
    /// Associated color input uses a finite alpha divisor and bounds RGB after division.
    /// </summary>
    [Fact]
    public void AssociatedColorInputMakesAlphaFiniteBeforeDivision()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            AssertAssociatedColorInputMakesAlphaFiniteBeforeDivision,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Checks destinations that require division to restore straight RGB or pack associated bytes.
    /// </summary>
    private static void AssertAssociatedColorInputMakesAlphaFiniteBeforeDivision()
    {
        AssertFiniteAssociatedAlpha<HalfSingle>();
        AssertFiniteAssociatedAlpha<HalfVector2>();
        AssertFiniteAssociatedAlpha<HalfVector4>();
        AssertFiniteAssociatedAlpha<RgbaHalf>();
        AssertFiniteAssociatedAlpha<RgbaVector>();

        AssertFiniteAssociatedAlpha<Rgba32P>();
        AssertFiniteAssociatedAlpha<Bgra32P>();
        AssertFiniteAssociatedAlpha<Argb32P>();
        AssertFiniteAssociatedAlpha<Abgr32P>();
        AssertFiniteAssociatedAlpha<NormalizedByte4P>();

        AssertHalfAssociatedInputKeepsRgb<HalfVector4P>();
        AssertHalfAssociatedInputKeepsRgb<RgbaHalfP>();

        // A finite divisor does not ensure a finite quotient: 1 / float.Epsilon overflows.
        // Check the common pixel operation before packing, then the bulk conversion with mixed pixels and a scalar tail.
        Vector4[] inputs =
        [
            new(1F, -1F, -0F, float.Epsilon),
            new(65504F, -65504F, -0F, .5F),
            new(1F, -1F, -0F, 0F),
            new(2F, -1F, -0F, .5F)
        ];

        Vector4[] expected =
        [
            new(65504F, -65504F, -0F, float.Epsilon),
            new(65504F, -65504F, -0F, .5F),
            new(1F, -1F, -0F, 0F),
            new(4F, -2F, -0F, .5F)
        ];

        Vector4[] source = new Vector4[65];
        RgbaVector[] actual = new RgbaVector[source.Length];

        for (int i = 0; i < source.Length; i++)
        {
            source[i] = inputs[i % inputs.Length];
            Vector4 result = source[i];
            result = ImageSharp.PixelFormats.Operations.PixelOperations.UnassociatedAlphaOperator.Apply(result.AsVector128()).AsVector4();
            Assert.Equal(expected[i % expected.Length], result);
            Assert.Equal(BitConverter.SingleToInt32Bits(-0F), BitConverter.SingleToInt32Bits(result.Z));
        }

        PixelOperations<RgbaVector>.Instance.FromVector4(Configuration.Default, source, actual, PixelVectorRepresentation.AssociatedNormalized);

        for (int i = 0; i < actual.Length; i++)
        {
            Vector4 result = PixelOperations<RgbaVector>.Instance.ToVector4(Configuration.Default, actual[i], PixelVectorRepresentation.Native);
            Assert.Equal(expected[i % expected.Length], result);
            Assert.Equal(BitConverter.SingleToInt32Bits(-0F), BitConverter.SingleToInt32Bits(result.Z));
        }
    }

    /// <summary>
    /// Checks that half packing rounds alpha without rescaling already-associated RGB.
    /// </summary>
    /// <typeparam name="TPixel">The associated half-precision destination.</typeparam>
    private static void AssertHalfAssociatedInputKeepsRgb<TPixel>()
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Half's smallest positive alpha is 2^-24. Values below its midpoint round to zero.
        // The next float above that midpoint rounds upward. Neither case changes the supplied associated RGB.
        float minimumAlpha = 1F / (1 << 24);
        Vector4[] inputs = [new(1F, 1F, 1F, float.Epsilon), new(1F, 1F, 1F, MathF.BitIncrement(minimumAlpha / 2F)), new(1F, 1F, 1F, 0F)];
        Vector4[] expected = [new(1F, 1F, 1F, 0F), new(1F, 1F, 1F, minimumAlpha), new(1F, 1F, 1F, 0F)];
        Vector4[] source = new Vector4[65];
        TPixel[] actual = new TPixel[source.Length];

        for (int i = 0; i < source.Length; i++)
        {
            source[i] = inputs[i % inputs.Length];
            Assert.Equal(
                expected[i % expected.Length],
                RoundTrip<TPixel>(source[i], PixelVectorRepresentation.AssociatedNormalized, PixelVectorRepresentation.Native));
        }

        // Mixed SIMD groups and the scalar tail must retain RGB, including when stored alpha rounds to zero.
        PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, source, actual, PixelVectorRepresentation.AssociatedNormalized);

        for (int i = 0; i < actual.Length; i++)
        {
            Assert.Equal(
                expected[i % expected.Length],
                PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, actual[i], PixelVectorRepresentation.Native));
        }
    }

    /// <summary>
    /// Checks scalar and bulk packing against a known straight color, including a scalar remainder.
    /// </summary>
    /// <typeparam name="TPixel">The destination pixel format.</typeparam>
    private static void AssertFiniteAssociatedAlpha<TPixel>()
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Both inputs must produce straight RGB (1, 0.5, 0). Infinity becomes float.MaxValue before division;
        // an already finite alpha at that limit stays unchanged. A divisor of infinity would incorrectly produce black.
        Vector4[] source = new Vector4[65];
        TPixel[] destination = new TPixel[source.Length];
        TPixel expected = PixelOperations<TPixel>.Instance.FromVector4(
            Configuration.Default,
            new Vector4(1F, .5F, 0F, 1F),
            PixelVectorRepresentation.UnassociatedNormalized);

        for (int i = 0; i < source.Length; i++)
        {
            source[i] = new Vector4(float.MaxValue, float.MaxValue / 2F, 0F, i % 2 == 0 ? float.PositiveInfinity : float.MaxValue);
            Assert.Equal(
                expected,
                PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, source[i], PixelVectorRepresentation.AssociatedNormalized));
        }

        // Only the expected destination packing uses the unassociated API. The input under test always uses associated conversion.
        PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, source, destination, PixelVectorRepresentation.AssociatedNormalized);
        Assert.All(destination, pixel => Assert.Equal(expected, pixel));
    }

    /// <summary>
    /// Bounded destinations saturate finite floating-point values outside the unit interval.
    /// </summary>
    [Fact]
    public void FloatToBoundedBulkConversionSaturatesOutOfRangeComponents()
    {
        Rgba32[] expectedSingle32 = [new(255, 0, 0, 255), new(0, 0, 0, 255), new(0, 0, 0, 255), new(128, 0, 0, 255), new(255, 0, 0, 255)];
        Rgba64[] expectedSingle64 = [new(65535, 0, 0, 65535), new(0, 0, 0, 65535), new(0, 0, 0, 65535), new(32768, 0, 0, 65535), new(65535, 0, 0, 65535)];
        Rgba32[] expectedTwo32 = [new(255, 0, 0, 255), new(0, 255, 0, 255), new(0, 191, 0, 255), new(128, 0, 0, 255), new(255, 0, 0, 255)];
        Rgba64[] expectedTwo64 = [new(65535, 0, 0, 65535), new(0, 65535, 0, 65535), new(0, 49151, 0, 65535), new(32768, 0, 0, 65535), new(65535, 0, 0, 65535)];
        Rgba32[] expectedFour32 = [new(255, 0, 128, 255), new(0, 255, 64, 255), new(0, 191, 255, 255), new(128, 0, 255, 128), new(255, 0, 191, 64)];
        Rgba64[] expectedFour64 = [new(
            65535,
            0,
            32768,
            65535), new(0, 65535, 16384, 65535), new(0, 49151, 65535, 65535), new(32768, 0, 65535, 32768), new(65535, 0, 49151, 16384)];

        AssertBoundedConversion<HalfSingle>(expectedSingle32, expectedSingle64);
        AssertBoundedConversion<HalfVector2>(expectedTwo32, expectedTwo64);
        AssertBoundedConversion<HalfVector4>(expectedFour32, expectedFour64);
        AssertBoundedConversion<RgbaHalf>(expectedFour32, expectedFour64);
        AssertBoundedConversion<RgbaVector>(expectedFour32, expectedFour64);
        AssertBoundedConversion<HalfVector4P>(expectedFour32, expectedFour64);
        AssertBoundedConversion<RgbaHalfP>(expectedFour32, expectedFour64);
        AssertBoundedConversion<RgbaVectorP>(expectedFour32, expectedFour64);
    }

    /// <summary>
    /// Bounded pixel formats saturate nonfinite components in both scalar and bulk conversions.
    /// </summary>
    [Fact]
    public void BoundedPixelFormatsSaturateNonfiniteComponents()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            AssertBoundedPixelFormatsSaturateNonfiniteComponents,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Checks each bounded color or vector destination through its scalar and bulk entry points.
    /// </summary>
    private static void AssertBoundedPixelFormatsSaturateNonfiniteComponents()
    {
        Vector4 input = new(float.NaN, float.PositiveInfinity, float.NegativeInfinity, float.PositiveInfinity);
        RgbaVector[] source = new RgbaVector[65];
        Array.Fill(source, PixelOperations<RgbaVector>.Instance.FromVector4(Configuration.Default, input, PixelVectorRepresentation.UnassociatedNormalized));

        AssertBoundedSaturation<Abgr32>(input, source);
        AssertBoundedSaturation<Abgr32P>(input, source);
        AssertBoundedSaturation<Argb32>(input, source);
        AssertBoundedSaturation<Argb32P>(input, source);
        AssertBoundedSaturation<Bgr24>(input, source);
        AssertBoundedSaturation<Bgr565>(input, source);
        AssertBoundedSaturation<Bgra32>(input, source);
        AssertBoundedSaturation<Bgra32P>(input, source);
        AssertBoundedSaturation<Bgra4444>(input, source);
        AssertBoundedSaturation<Bgra5551>(input, source);
        AssertBoundedSaturation<Rg32>(input, source);
        AssertBoundedSaturation<Rgb24>(input, source);
        AssertBoundedSaturation<Rgb48>(input, source);
        AssertBoundedSaturation<Rgb96>(input, source);
        AssertBoundedSaturation<Rgba1010102>(input, source);
        AssertBoundedSaturation<Rgba32>(input, source);
        AssertBoundedSaturation<Rgba32P>(input, source);
        AssertBoundedSaturation<Rgba64>(input, source);
        AssertBoundedSaturation<Rgba128>(input, source);
        AssertBoundedSaturation<Byte4>(input, source);
        AssertBoundedSaturation<Short2>(input, source);
        AssertBoundedSaturation<Short4>(input, source);
        AssertBoundedSaturation<NormalizedByte2>(input, source);
        AssertBoundedSaturation<NormalizedByte4>(input, source);
        AssertBoundedSaturation<NormalizedByte4P>(input, source);
        AssertBoundedSaturation<NormalizedShort2>(input, source);
        AssertBoundedSaturation<NormalizedShort4>(input, source);

        // An all-NaN color input isolates the lower endpoint of luminance and alpha-only storage.
        Vector4 monochromeInput = new(float.NaN, float.NaN, float.NaN, float.PositiveInfinity);
        Array.Fill(
            source,
            PixelOperations<RgbaVector>.Instance.FromVector4(Configuration.Default, monochromeInput, PixelVectorRepresentation.UnassociatedNormalized));

        AssertBoundedSaturation<A8>(monochromeInput, source, Vector4.UnitW);
        AssertBoundedSaturation<L8>(monochromeInput, source, Vector4.UnitW);
        AssertBoundedSaturation<L16>(monochromeInput, source, Vector4.UnitW);
        AssertBoundedSaturation<La16>(monochromeInput, source, Vector4.UnitW);
        AssertBoundedSaturation<La32>(monochromeInput, source, Vector4.UnitW);
    }

    /// <summary>
    /// Checks a destination's scalar storage and its generic bulk conversion against fixed saturation endpoints.
    /// </summary>
    /// <typeparam name="TPixel">The bounded destination pixel format.</typeparam>
    /// <param name="input">The input components.</param>
    /// <param name="source">The floating-point source pixels.</param>
    private static void AssertBoundedSaturation<TPixel>(Vector4 input, ReadOnlySpan<RgbaVector> source)
        where TPixel : unmanaged, IPixel<TPixel>
        => AssertBoundedSaturation<TPixel>(input, source, new Vector4(0F, 1F, 0F, 1F));

    /// <summary>
    /// Checks scalar packing and bulk vector and pixel conversion against fixed saturation endpoints.
    /// </summary>
    /// <typeparam name="TPixel">The bounded destination pixel format.</typeparam>
    /// <param name="input">The input components.</param>
    /// <param name="source">The floating-point source pixels.</param>
    /// <param name="expected">The expected scaled components.</param>
    private static void AssertBoundedSaturation<TPixel>(Vector4 input, ReadOnlySpan<RgbaVector> source, Vector4 expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Assert.Equal(expected, RoundTrip<TPixel>(input, PixelVectorRepresentation.UnassociatedNormalized));

        TPixel[] destination = new TPixel[source.Length];

        // Infinite endpoints have the same meaning in native and scaled units, including signed integer formats.
        Assert.Equal(expected, RoundTrip<TPixel>(input, PixelVectorRepresentation.Unassociated, PixelVectorRepresentation.UnassociatedNormalized));

        Vector4[] vectors = new Vector4[source.Length];
        Array.Fill(vectors, input);
        PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, vectors, destination, PixelVectorRepresentation.Unassociated);
        Assert.All(destination, pixel => Assert.Equal(
            expected,
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.UnassociatedNormalized)));

        // Destructive conversion can modify its input, so restore it before testing the scaled entry point.
        Array.Fill(vectors, input);
        PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, vectors, destination, PixelVectorRepresentation.UnassociatedNormalized);
        Assert.All(destination, pixel => Assert.Equal(
            expected,
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.UnassociatedNormalized)));

        PixelOperations<TPixel>.Instance.From(Configuration.Default, source, destination);
        Assert.All(destination, pixel => Assert.Equal(
            expected,
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.UnassociatedNormalized)));
    }

    /// <summary>
    /// Generic conversion normalizes bounded sources but keeps floating-point values until bounded storage.
    /// </summary>
    [Fact]
    public void SinglePixelConversionAppliesScaleAtEachPixelFormat()
    {
        Byte4[] byteSource = [TestPixel<Byte4>.FromNative(new Vector4(128F, 0F, 255F, 255F))];
        RgbaVector[] floatFromByte = new RgbaVector[1];
        HalfVector4[] halfSource = [TestPixel<HalfVector4>.FromNative(new Vector4(0F, 0F, 0F, 1F))];
        RgbaVector[] floatFromHalf = new RgbaVector[1];
        RgbaVector[] hdrSource = [new RgbaVector { R = 2.5F, G = .4F, B = 0F, A = 1F }];
        RgbaHalf[] halfFromFloat = new RgbaHalf[1];
        Rgba32[] boundedFromFloat = new Rgba32[1];

        PixelOperations<RgbaVector>.Instance.From(Configuration.Default, byteSource, floatFromByte);
        PixelOperations<RgbaVector>.Instance.From(Configuration.Default, halfSource, floatFromHalf);
        PixelOperations<RgbaHalf>.Instance.From(Configuration.Default, hdrSource, halfFromFloat);
        PixelOperations<Rgba32>.Instance.From(Configuration.Default, hdrSource, boundedFromFloat);

        Assert.Equal(
            128F / 255F,
            PixelOperations<RgbaVector>.Instance.ToVector4(Configuration.Default, floatFromByte[0], PixelVectorRepresentation.Normalized).X);

        Assert.Equal(0F, PixelOperations<RgbaVector>.Instance.ToVector4(Configuration.Default, floatFromHalf[0], PixelVectorRepresentation.Normalized).X);
        Assert.Equal(2.5F, PixelOperations<RgbaHalf>.Instance.ToVector4(Configuration.Default, halfFromFloat[0], PixelVectorRepresentation.Normalized).X);
        Assert.Equal(new Rgba32(255, 102, 0, 255), boundedFromFloat[0]);
    }

    /// <summary>
    /// Bulk conversion changes alpha representation once and preserves out-of-range color values.
    /// </summary>
    [Fact]
    public void BulkConversionChangesAlphaRepresentationOnce()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            AssertBulkConversionChangesAlphaRepresentationOnce,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Checks the association result and its inverse using distinct values in adjacent pixels.
    /// </summary>
    private static void AssertBulkConversionChangesAlphaRepresentationOnce()
    {
        Vector4[] inputs =
        [
            new(2F, -.5F, .25F, .5F),
            new(0F, 3F, -1F, .25F),
            new(-4F, 0F, .5F, 1F),
            new(1F, 2F, 3F, 1F),
            new(5F, -2F, 1F, .125F)
        ];

        Vector4[] expectedAssociated =
        [
            new(1F, -.25F, .125F, .5F),
            new(0F, .75F, -.25F, .25F),
            new(-4F, 0F, .5F, 1F),
            new(1F, 2F, 3F, 1F),
            new(.625F, -.25F, .125F, .125F)
        ];

        RgbaVector[] straight = new RgbaVector[17];
        RgbaHalfP[] associated = new RgbaHalfP[straight.Length];
        RgbaVector[] restored = new RgbaVector[straight.Length];

        for (int i = 0; i < straight.Length; i++)
        {
            straight[i] = PixelOperations<RgbaVector>.Instance.FromVector4(
                Configuration.Default,
                inputs[i % inputs.Length],
                PixelVectorRepresentation.UnassociatedNormalized);
        }

        PixelOperations<RgbaHalfP>.Instance.From(Configuration.Default, straight, associated);
        PixelOperations<RgbaVector>.Instance.From(Configuration.Default, associated, restored);

        for (int i = 0; i < straight.Length; i++)
        {
            Assert.Equal(
                expectedAssociated[i % expectedAssociated.Length],
                PixelOperations<RgbaHalfP>.Instance.ToVector4(Configuration.Default, associated[i], PixelVectorRepresentation.AssociatedNormalized));

            Assert.Equal(
                inputs[i % inputs.Length],
                PixelOperations<RgbaVector>.Instance.ToVector4(Configuration.Default, restored[i], PixelVectorRepresentation.UnassociatedNormalized));
        }
    }

    /// <summary>
    /// Matching associated representations keep stored color even when alpha is zero.
    /// Straight input is multiplied by zero when stored as associated color.
    /// </summary>
    [Fact]
    public void BulkConversionAtZeroAlphaFollowsSourceRepresentation()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            AssertBulkConversionAtZeroAlphaFollowsSourceRepresentation,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Checks both alpha-zero rules with different stored colors in adjacent pixels.
    /// </summary>
    private static void AssertBulkConversionAtZeroAlphaFollowsSourceRepresentation()
    {
        Vector4[] inputs =
        [
            new(2F, -1F, .5F, 0F),
            new(-3F, 4F, .25F, 0F),
            new(.125F, .375F, .75F, 0F),
            new(0F, 1F, 2F, 0F),
            new(1F, 0F, -.5F, 0F)
        ];

        RgbaHalfP[] associatedSource = new RgbaHalfP[17];
        HalfVector4P[] associatedDestination = new HalfVector4P[associatedSource.Length];
        RgbaVector[] straightSource = new RgbaVector[associatedSource.Length];
        RgbaHalfP[] multipliedDestination = new RgbaHalfP[associatedSource.Length];

        for (int i = 0; i < associatedSource.Length; i++)
        {
            Vector4 value = inputs[i % inputs.Length];
            associatedSource[i] = PixelOperations<RgbaHalfP>.Instance.FromVector4(Configuration.Default, value, PixelVectorRepresentation.AssociatedNormalized);
            straightSource[i] = PixelOperations<RgbaVector>.Instance.FromVector4(
                Configuration.Default,
                value,
                PixelVectorRepresentation.UnassociatedNormalized);
        }

        PixelOperations<HalfVector4P>.Instance.From(Configuration.Default, associatedSource, associatedDestination);
        PixelOperations<RgbaHalfP>.Instance.From(Configuration.Default, straightSource, multipliedDestination);

        for (int i = 0; i < associatedSource.Length; i++)
        {
            Assert.Equal(
                inputs[i % inputs.Length],
                PixelOperations<HalfVector4P>.Instance.ToVector4(
                    Configuration.Default,
                    associatedDestination[i],
                    PixelVectorRepresentation.AssociatedNormalized));

            Assert.Equal(
                Vector4.Zero,
                PixelOperations<RgbaHalfP>.Instance.ToVector4(Configuration.Default, multipliedDestination[i], PixelVectorRepresentation.AssociatedNormalized));
        }
    }

    /// <summary>
    /// Bounded storage applies its existing nonfinite rules to floating-point input.
    /// </summary>
    [Fact]
    public void FloatToBoundedSpanConversionHandlesNonfiniteComponents()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            AssertFloatToBoundedSpanConversionHandlesNonfiniteComponents,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Checks color and alpha saturation against fixed byte and word values at every SIMD width.
    /// </summary>
    private static void AssertFloatToBoundedSpanConversionHandlesNonfiniteComponents()
    {
        Vector4[] inputs =
        [
            new(float.NaN, float.PositiveInfinity, float.NegativeInfinity, float.PositiveInfinity),
            new(float.PositiveInfinity, float.NaN, float.NegativeInfinity, 1F),
            new(float.NegativeInfinity, float.PositiveInfinity, float.NaN, 0F),
            new(2F, -1F, .5F, 1F),
            new(.25F, .75F, 0F, .5F),
            new(.25F, .75F, 0F, float.NaN),
            new(.25F, .75F, 0F, float.NegativeInfinity)
        ];

        Rgba32[] expected32 =
        [
            new(0, 255, 0, 255),
            new(255, 0, 0, 255),
            new(0, 255, 0, 0),
            new(255, 0, 128, 255),
            new(64, 191, 0, 128),
            new(64, 191, 0, 0),
            new(64, 191, 0, 0)
        ];

        Rgba64[] expected64 =
        [
            new(0, 65535, 0, 65535),
            new(65535, 0, 0, 65535),
            new(0, 65535, 0, 0),
            new(65535, 0, 32768, 65535),
            new(16384, 49151, 0, 32768),
            new(16384, 49151, 0, 0),
            new(16384, 49151, 0, 0)
        ];
        RgbaVector[] source = new RgbaVector[17];
        Rgba32[] destination32 = new Rgba32[source.Length];
        Rgba64[] destination64 = new Rgba64[source.Length];

        for (int i = 0; i < source.Length; i++)
        {
            source[i] = PixelOperations<RgbaVector>.Instance.FromVector4(
                Configuration.Default,
                inputs[i % inputs.Length],
                PixelVectorRepresentation.UnassociatedNormalized);
        }

        PixelOperations<Rgba32>.Instance.From(Configuration.Default, source, destination32);
        PixelOperations<Rgba64>.Instance.From(Configuration.Default, source, destination64);

        for (int i = 0; i < source.Length; i++)
        {
            Assert.Equal(expected32[i % expected32.Length], destination32[i]);
            Assert.Equal(expected64[i % expected64.Length], destination64[i]);
        }
    }

    /// <summary>
    /// Float-to-float color conversion bounds nonfinite RGB and alpha while retaining finite HDR values and signed zero.
    /// </summary>
    [Fact]
    public void FloatToHalfBulkConversionBoundsColorComponents()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            AssertFloatToHalfBulkConversionBoundsColorComponents,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Checks special-value conversion at each supported instruction width.
    /// </summary>
    private static void AssertFloatToHalfBulkConversionBoundsColorComponents()
    {
        Vector4[] inputs =
        [
            new(-0F, float.PositiveInfinity, float.NegativeInfinity, float.NaN),
            new(2.5F, -1F, .5F, 1F),
            new(0F, 65504F, -65504F, 0F),
            new(.25F, .75F, 1.5F, 2F),
            new(float.PositiveInfinity, float.NegativeInfinity, float.NaN, -0F)
        ];

        RgbaVector[] source = new RgbaVector[17];
        HalfVector4[] destination = new HalfVector4[source.Length];

        for (int i = 0; i < source.Length; i++)
        {
            source[i] = PixelOperations<RgbaVector>.Instance.FromVector4(Configuration.Default, inputs[i % inputs.Length], PixelVectorRepresentation.Native);
        }

        PixelOperations<HalfVector4>.Instance.From(Configuration.Default, source, destination);

        // The source uses raw IEEE storage. Generic conversion must apply finite RGB bounds and alpha [0,1].
        Vector4[] expected =
        [
            new(-0F, 65504F, -65504F, 0F),
            new(2.5F, -1F, .5F, 1F),
            new(0F, 65504F, -65504F, 0F),
            new(.25F, .75F, 1.5F, 1F),
            new(65504F, -65504F, -65504F, -0F)
        ];

        for (int i = 0; i < destination.Length; i++)
        {
            Assert.Equal(
                expected[i % expected.Length],
                PixelOperations<HalfVector4>.Instance.ToVector4(Configuration.Default, destination[i], PixelVectorRepresentation.Native));
        }
    }

    /// <summary>
    /// Scalar and SIMD half-precision packing use nearest-even rounding, overflow to infinity, and signed zero.
    /// </summary>
    [Fact]
    public void HalfVector4BulkPackingMatchesBinary16BoundaryBits()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            AssertHalfVector4BulkPackingMatchesBinary16BoundaryBits,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Checks half-precision boundary bits at each supported instruction width.
    /// </summary>
    private static void AssertHalfVector4BulkPackingMatchesBinary16BoundaryBits()
    {
        // Binary16's smallest positive subnormal is 2^-24. Half that value rounds to zero with nearest-even rounding.
        const float minimumHalfSubnormal = 1F / (1 << 24);
        Vector4[] inputs =
        [
            new(1.00048828125F, 65504F, 65520F, -0F),
            new(-1.00048828125F, -65504F, -65520F, 0F),
            new(.5F, -.5F, 2F, -2F),
            new(0F, 1F, -1F, 4F),
            new(.25F, .75F, 1.5F, -4F),
            new(minimumHalfSubnormal, minimumHalfSubnormal / 2F, -minimumHalfSubnormal, -minimumHalfSubnormal / 2F)
        ];

        ulong[] expectedBits =
        [
            0x80007C007BFF3C00,
            0x0000FC00FBFFBC00,
            0xC0004000B8003800,
            0x4400BC003C000000,
            0xC4003E003A003400,
            0x8000800100000001
        ];

        Vector4[] source = new Vector4[17];
        HalfVector4[] actual = new HalfVector4[source.Length];

        for (int i = 0; i < source.Length; i++)
        {
            source[i] = inputs[i % inputs.Length];
        }

        PixelOperations<HalfVector4>.Instance.FromVector4(Configuration.Default, source, actual, PixelVectorRepresentation.Unassociated);

        for (int i = 0; i < actual.Length; i++)
        {
            Assert.Equal(expectedBits[i % expectedBits.Length], actual[i].PackedValue);
        }
    }

    /// <summary>
    /// HalfSingle applies finite color bounds identically in scalar and bulk conversions.
    /// </summary>
    [Fact]
    public void HalfSingle_ColorInputMatchesFiniteContract()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            () => AssertColorInputMatchesFiniteContract<HalfSingle>(),
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// HalfVector2 applies finite color bounds identically in scalar and bulk conversions.
    /// </summary>
    [Fact]
    public void HalfVector2_ColorInputMatchesFiniteContract()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            () => AssertColorInputMatchesFiniteContract<HalfVector2>(),
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// HalfVector4 applies finite color bounds identically in scalar and bulk conversions.
    /// </summary>
    [Fact]
    public void HalfVector4_ColorInputMatchesFiniteContract()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            () => AssertColorInputMatchesFiniteContract<HalfVector4>(),
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// HalfVector4P applies finite color bounds identically in scalar and bulk conversions.
    /// </summary>
    [Fact]
    public void HalfVector4P_ColorInputMatchesFiniteContract()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            () => AssertColorInputMatchesFiniteContract<HalfVector4P>(),
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// RgbaVector applies finite color bounds identically in scalar and bulk conversions.
    /// </summary>
    [Fact]
    public void RgbaVector_ColorInputMatchesFiniteContract()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            () => AssertColorInputMatchesFiniteContract<RgbaVector>(),
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// RgbaHalf applies finite color bounds identically in scalar and bulk conversions.
    /// </summary>
    [Fact]
    public void RgbaHalf_ColorInputMatchesFiniteContract()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            () => AssertColorInputMatchesFiniteContract<RgbaHalf>(),
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// RgbaHalfP applies finite color bounds identically in scalar and bulk conversions.
    /// </summary>
    [Fact]
    public void RgbaHalfP_ColorInputMatchesFiniteContract()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            () => AssertColorInputMatchesFiniteContract<RgbaHalfP>(),
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Associated binary32 pixels preserve unassociated scaled input in scalar and bulk conversions.
    /// </summary>
    [Fact]
    public void RgbaVectorP_ColorInputMatchesFiniteContract()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            () => AssertColorInputMatchesFiniteContract<RgbaVectorP>(),
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Raw storage preserves IEEE values; color output uses finite RGB and valid opacity.
    /// </summary>
    [Fact]
    public void FloatingPoint_ColorOutputBoundsNonfiniteValues()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            AssertColorOutputBoundsNonfiniteValues,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Associated half-vector conversion preserves the stored component values.
    /// </summary>
    [Fact]
    public void HalfVector4P_AssociatedColorInputMatchesFiniteContract()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            () => AssertAssociatedColorInputMatchesFiniteContract<HalfVector4P>(),
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Associated half-RGBA conversion preserves the stored component values.
    /// </summary>
    [Fact]
    public void RgbaHalfP_AssociatedColorInputMatchesFiniteContract()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            () => AssertAssociatedColorInputMatchesFiniteContract<RgbaHalfP>(),
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Associated binary32 color conversions apply finite RGB bounds and alpha [0,1].
    /// </summary>
    [Fact]
    public void RgbaVectorP_AssociatedColorInputMatchesFiniteContract()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            () => AssertAssociatedColorInputMatchesFiniteContract<RgbaVectorP>(),
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Checks native storage separately from finite color conversion and bounded alpha.
    /// </summary>
    /// <typeparam name="TPixel">The destination pixel format.</typeparam>
    private static void AssertColorInputMatchesFiniteContract<TPixel>()
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Vector4[] inputs =
        [
            new(2.5F, -2F, .5F, 1F),
            new(.25F, .5F, .75F, .5F),
            new(-3F, 4F, .25F, 0F),
            new(65504F, -65504F, 0F, 1F),
            new(65535F, -65535F, float.MaxValue, 1F),
            new(float.MinValue, 65535F, -65535F, .5F),
            new(float.NaN, float.PositiveInfinity, float.NegativeInfinity, 1F),
            new(-0F, 0F, -0F, 1F),
            new(2F, -1F, .5F, float.NaN),
            new(2F, -1F, .5F, float.PositiveInfinity),
            new(2F, -1F, .5F, float.NegativeInfinity),
            new(2F, -1F, .5F, -1F),
            new(2F, -1F, .5F, 2F),
            new(float.NaN, float.PositiveInfinity, float.NegativeInfinity, float.NaN)
        ];

        // Sixty-five pixels cover full SIMD blocks and a final pixel at every supported width.
        Vector4[] source = new Vector4[65];
        TPixel[] expected = new TPixel[source.Length];
        TPixel[] expectedColor = new TPixel[source.Length];
        TPixel[] actual = new TPixel[source.Length];
        Vector4[] expectedVectors = new Vector4[source.Length];
        Vector4[] actualVectors = new Vector4[source.Length];

        for (int i = 0; i < source.Length; i++)
        {
            int sample = i % inputs.Length;
            source[i] = inputs[sample];
            expected[i] = PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, source[i], PixelVectorRepresentation.Unassociated);
            expectedColor[i] = PixelOperations<TPixel>.Instance.FromVector4(
                Configuration.Default,
                GetExpectedColorInput(source[i]),
                PixelVectorRepresentation.Unassociated);

            Assert.Equal(
                expectedColor[i],
                PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, source[i], PixelVectorRepresentation.UnassociatedNormalized));

            expectedVectors[i] = PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, expectedColor[i], PixelVectorRepresentation.Unassociated);
        }

        PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, source.AsSpan().ToArray(), actual, PixelVectorRepresentation.Unassociated);
        Assert.Equal(expected, actual);

        PixelOperations<TPixel>.Instance.FromVector4(
            Configuration.Default,
            source.AsSpan().ToArray(),
            actual,
            PixelVectorRepresentation.UnassociatedNormalized);

        Assert.Equal(expectedColor, actual);

        PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, actual, actualVectors, PixelVectorRepresentation.Unassociated);
        Assert.Equal(expectedVectors, actualVectors);

        PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, actual, actualVectors, PixelVectorRepresentation.UnassociatedNormalized);
        Assert.Equal(expectedVectors, actualVectors);
    }

    /// <summary>
    /// Checks the bounded result through the generic bulk conversion entry points.
    /// </summary>
    /// <typeparam name="TPixel">The floating-point source pixel format.</typeparam>
    /// <param name="expected32">The expected eight-bit pixels for each input value.</param>
    /// <param name="expected64">The expected sixteen-bit pixels for each input value.</param>
    private static void AssertBoundedConversion<TPixel>(Rgba32[] expected32, Rgba64[] expected64)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Vector4[] inputs =
        [
            new(2F, -1F, .5F, 1F),
            new(-3F, 3F, .25F, 2F),
            new(0F, .75F, 1.5F, 1F),
            new(.5F, 0F, 1F, .5F),
            new(1F, 0F, .75F, .25F)
        ];

        TPixel[] source = new TPixel[17];
        Rgba32[] destination32 = new Rgba32[source.Length];
        Rgba64[] destination64 = new Rgba64[source.Length];

        for (int i = 0; i < source.Length; i++)
        {
            // Five samples shift between four-, eight-, and sixteen-pixel blocks.
            source[i] = PixelOperations<TPixel>.Instance.FromVector4(
                Configuration.Default,
                inputs[i % inputs.Length],
                PixelVectorRepresentation.UnassociatedNormalized);
        }

        PixelOperations<Rgba32>.Instance.From(Configuration.Default, source, destination32);
        PixelOperations<Rgba64>.Instance.From(Configuration.Default, source, destination64);

        for (int i = 0; i < source.Length; i++)
        {
            Assert.Equal(expected32[i % expected32.Length], destination32[i]);
            Assert.Equal(expected64[i % expected64.Length], destination64[i]);
        }
    }

    /// <summary>
    /// Checks raw associated storage separately from finite color conversion and bounded alpha.
    /// </summary>
    /// <typeparam name="TPixel">The associated destination pixel format.</typeparam>
    private static void AssertAssociatedColorInputMatchesFiniteContract<TPixel>()
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Vector4[] inputs =
        [
            new(2.5F, -2F, .5F, 1F),
            new(1F, .5F, 1.5F, 2F),
            new(.125F, .25F, .375F, .5F),
            new(-3F, 4F, .25F, 0F),
            new(65535F, -65535F, 65504F, .5F),
            new(float.MaxValue, float.MinValue, 0F, 1F),
            new(float.NaN, float.PositiveInfinity, float.NegativeInfinity, 1F),
            new(-0F, 0F, -0F, -0F),
            new(2F, -1F, .5F, float.NaN),
            new(2F, -1F, .5F, float.PositiveInfinity),
            new(2F, -1F, .5F, float.NegativeInfinity)
        ];

        Vector4[] source = new Vector4[65];
        TPixel[] expected = new TPixel[source.Length];
        TPixel[] expectedColor = new TPixel[source.Length];
        TPixel[] actual = new TPixel[source.Length];

        for (int i = 0; i < source.Length; i++)
        {
            int sample = i % inputs.Length;
            source[i] = inputs[sample];
            expected[i] = PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, source[i], PixelVectorRepresentation.Associated);
            Vector4 color = source[i];

            // Input and destination both use associated RGB. Only component bounds and storage rounding apply.
            expectedColor[i] = PixelOperations<TPixel>.Instance.FromVector4(
                Configuration.Default,
                GetExpectedColorInput(color),
                PixelVectorRepresentation.Associated);

            Assert.Equal(
                expectedColor[i],
                PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, source[i], PixelVectorRepresentation.AssociatedNormalized));
        }

        PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, source.AsSpan().ToArray(), actual, PixelVectorRepresentation.Associated);
        Assert.Equal(expected, actual);

        PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, source.AsSpan().ToArray(), actual, PixelVectorRepresentation.AssociatedNormalized);
        Assert.Equal(expectedColor, actual);

        // Matching alpha representation requires no arithmetic. Compare storage bytes to include signed zero and NaN payloads.
        Assert.Equal(MemoryMarshal.AsBytes(expectedColor.AsSpan()).ToArray(), MemoryMarshal.AsBytes(actual.AsSpan()).ToArray());

        Vector4[] expectedVectors = new Vector4[source.Length];
        Vector4[] actualVectors = new Vector4[source.Length];
        for (int i = 0; i < source.Length; i++)
        {
            expectedVectors[i] = PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, expectedColor[i], PixelVectorRepresentation.Associated);
        }

        PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, actual, actualVectors, PixelVectorRepresentation.Associated);
        Assert.Equal(expectedVectors, actualVectors);

        PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, actual, actualVectors, PixelVectorRepresentation.AssociatedNormalized);
        Assert.Equal(expectedVectors, actualVectors);
    }

    /// <summary>
    /// Applies the color-conversion contract independently of the pixel conversion implementation.
    /// </summary>
    /// <param name="input">The raw input components.</param>
    /// <returns>Finite RGB components and opacity in [0,1], ready for native packing.</returns>
    private static Vector4 GetExpectedColorInput(Vector4 input)
    {
        // Binary16 and binary32 color APIs share signed RGB bounds. Keep these literals independent of the implementation.
        for (int component = 0; component < 3; component++)
        {
            input[component] = float.IsNaN(input[component]) ? -65504F : Math.Clamp(input[component], -65504F, 65504F);
        }

        input.W = float.IsNaN(input.W) ? 0F : Math.Clamp(input.W, 0F, 1F);
        return input;
    }

    /// <summary>
    /// Checks native storage and scaled output independently of integer conversion semantics.
    /// </summary>
    private static void AssertColorOutputBoundsNonfiniteValues()
    {
        Vector4 native = new(float.PositiveInfinity, float.NegativeInfinity, float.NaN, 65504F);
        HalfVector4 pixel = PixelOperations<HalfVector4>.Instance.FromVector4(Configuration.Default, native, PixelVectorRepresentation.Native);
        Assert.True(float.IsPositiveInfinity(PixelOperations<HalfVector4>.Instance.ToVector4(
            Configuration.Default,
            pixel,
            PixelVectorRepresentation.Native).X));

        Assert.True(float.IsNegativeInfinity(PixelOperations<HalfVector4>.Instance.ToVector4(
            Configuration.Default,
            pixel,
            PixelVectorRepresentation.Native).Y));

        Assert.True(float.IsNaN(PixelOperations<HalfVector4>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Native).Z));

        Vector4 expected = PixelOperations<HalfVector4>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized);
        Assert.Equal(65504F, expected.X);
        Assert.Equal(-65504F, expected.Y);
        Assert.Equal(-65504F, expected.Z);
        Assert.Equal(1F, expected.W);

        Vector4 infinity = PixelOperations<HalfSingle>.Instance.ToVector4(
            Configuration.Default,
            TestPixel<HalfSingle>.FromNative(new Vector4(float.PositiveInfinity, 0F, 0F, 1F)),
            PixelVectorRepresentation.Normalized);

        Assert.Equal(65504F, infinity.X);

        Vector4 nan = PixelOperations<HalfSingle>.Instance.ToVector4(
            Configuration.Default,
            TestPixel<HalfSingle>.FromNative(new Vector4(float.NaN, 0F, 0F, 1F)),
            PixelVectorRepresentation.Normalized);

        Assert.Equal(-65504F, nan.X);

        Vector4 halfVector2
            = PixelOperations<HalfVector2>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<HalfVector2>.FromNative(new Vector4(new Vector2(float.PositiveInfinity, float.NaN), 0F, 1F)),
                PixelVectorRepresentation.Normalized);

        Assert.Equal(65504F, halfVector2.X);
        Assert.Equal(-65504F, halfVector2.Y);

        AssertBulkColorOutputBoundsNonfiniteValues<HalfSingle>();
        AssertBulkColorOutputBoundsNonfiniteValues<HalfVector2>();
        AssertBulkColorOutputBoundsNonfiniteValues<HalfVector4>();
        AssertBulkColorOutputBoundsNonfiniteValues<RgbaHalf>();
        AssertBulkColorOutputBoundsNonfiniteValues<RgbaVector>();
        AssertBulkColorOutputBoundsNonfiniteValues<HalfVector4P>();
        AssertBulkColorOutputBoundsNonfiniteValues<RgbaHalfP>();
        AssertBulkColorOutputBoundsNonfiniteValues<RgbaVectorP>();
    }

    /// <summary>
    /// Checks implicit and explicit bulk color output against the finite contract and single-pixel conversion.
    /// </summary>
    /// <typeparam name="TPixel">The floating-point pixel format.</typeparam>
    private static void AssertBulkColorOutputBoundsNonfiniteValues<TPixel>()
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // For associated pixels, divide the first input by its alpha of two before limiting alpha to one.
        ReadOnlySpan<Vector4> inputs =
        [
            new(1F, .5F, 0F, 2F),
            new(float.NaN, float.PositiveInfinity, float.NegativeInfinity, 2F),
            new(-2F, 4F, -0F, float.NaN),
            new(.25F, .5F, 1.5F, -1F),
            new(65535F, -65535F, float.MaxValue, 1F),
            new(32752F, -32752F, 65504F, .5F),
            new(-0F, 0F, -0F, .5F),
            new(float.MinValue, float.MaxValue, 0F, 0F)
        ];

        foreach (int length in new[] { 1, 17, 65 })
        {
            TPixel[] pixels = new TPixel[length];
            Vector4[] expected = new Vector4[length];
            Vector4[] expectedUnassociated = new Vector4[length];
            Vector4[] actual = new Vector4[length];
            for (int i = 0; i < pixels.Length; i++)
            {
                Vector4 input = inputs[i % inputs.Length];
                pixels[i] = PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, input, PixelVectorRepresentation.Native);

                // Native packing determines stored channels and half rounding. Color output then applies the shared bounds.
                Vector4 stored = PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixels[i], PixelVectorRepresentation.Native);
                Vector4 associated = stored;
                if (TPixel.GetPixelTypeInfo().AlphaRepresentation == PixelAlphaRepresentation.Associated)
                {
                    // Recover straight RGB before bounding it. Zero alpha retains stored RGB; positive infinity uses a finite divisor.
                    float alpha = float.IsNaN(stored.W) ? 0F : Math.Clamp(stored.W, 0F, float.MaxValue);
                    if (alpha != 0F)
                    {
                        stored.X /= alpha;
                        stored.Y /= alpha;
                        stored.Z /= alpha;
                    }
                }

                expected[i] = GetExpectedColorInput(associated);
                Assert.Equal(expected[i], PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixels[i], PixelVectorRepresentation.Normalized));
                expectedUnassociated[i] = GetExpectedColorInput(stored);
                Assert.Equal(
                    expectedUnassociated[i],
                    PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixels[i], PixelVectorRepresentation.UnassociatedNormalized));
            }

            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixels, actual, PixelVectorRepresentation.Normalized);
            Assert.Equal(expected, actual);
            Assert.Equal(MemoryMarshal.AsBytes(expected.AsSpan()).ToArray(), MemoryMarshal.AsBytes(actual.AsSpan()).ToArray());

            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixels, actual, PixelVectorRepresentation.UnassociatedNormalized);
            Assert.Equal(expectedUnassociated, actual);
            Assert.Equal(MemoryMarshal.AsBytes(expectedUnassociated.AsSpan()).ToArray(), MemoryMarshal.AsBytes(actual.AsSpan()).ToArray());
        }
    }

    /// <summary>
    /// Stores one vector and reads the pixel back using the requested representation.
    /// </summary>
    /// <typeparam name="TPixel">The storage format.</typeparam>
    /// <param name="source">The input components.</param>
    /// <param name="input">The input range and alpha representation.</param>
    /// <param name="output">The output representation. The default keeps the input representation.</param>
    /// <returns>The components read from the stored pixel.</returns>
    private static Vector4 RoundTrip<TPixel>(Vector4 source, PixelVectorRepresentation input, PixelVectorRepresentation? output = null)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;
        TPixel pixel = operations.FromVector4(Configuration.Default, source, input);
        return operations.ToVector4(Configuration.Default, pixel, output ?? input);
    }
}
