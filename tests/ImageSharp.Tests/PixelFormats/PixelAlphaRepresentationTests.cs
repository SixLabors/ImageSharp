// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.ColorProfiles.Companding;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

/// <summary>
/// Verifies scalar and bulk alpha-representation conversions for a pixel format.
/// </summary>
/// <typeparam name="TPixel">The pixel format.</typeparam>
[Trait("Category", "PixelFormats")]
public abstract class PixelAlphaRepresentationTests<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private static readonly Vector4[] UnassociatedScaledVectors =
    [
        new(.8F, .4F, .2F, .5F),
        new(.15F, .65F, .35F, .25F),
        new(.9F, .1F, .7F, 1F),
        Vector4.Zero
    ];

    private static readonly Vector4[] OutOfRangeUnassociatedScaledVectors =
    [
        new(-.25F, 1.25F, .5F, .75F),
        new(1.5F, -.5F, 2F, 1F)
    ];

    [Fact]
    public void ScalarScaledConversionsDescribeTheSameLogicalColors()
    {
        foreach (Vector4 unassociated in UnassociatedScaledVectors)
        {
            Vector4 associated = Associate(unassociated);
            TPixel fromUnassociated = PixelOperations<TPixel>.Instance.FromVector4(
                Configuration.Default,
                unassociated,
                PixelVectorRepresentation.UnassociatedNormalized);

            TPixel fromAssociated = PixelOperations<TPixel>.Instance.FromVector4(
                Configuration.Default,
                associated,
                PixelVectorRepresentation.AssociatedNormalized);

            Assert.Equal(fromUnassociated, fromAssociated);
        }
    }

    [Fact]
    public void ScalarAssociatedVectorsContainPremultipliedRgb()
    {
        foreach (Vector4 source in UnassociatedScaledVectors)
        {
            TPixel pixel = PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, source, PixelVectorRepresentation.UnassociatedNormalized);
            Vector4 unassociatedScaled = PixelOperations<TPixel>.Instance.ToVector4(
                Configuration.Default,
                pixel,
                PixelVectorRepresentation.UnassociatedNormalized);

            Vector4 expectedAssociatedScaled = Associate(unassociatedScaled);
            Vector4 actualAssociatedScaled = PixelOperations<TPixel>.Instance.ToVector4(
                Configuration.Default,
                pixel,
                PixelVectorRepresentation.AssociatedNormalized);

            if (typeof(TPixel) == typeof(NormalizedByte4P))
            {
                // Exhaustive valid-component coverage proves that signed-byte unassociation followed by reassociation can differ by at most two ULP.
                AlphaRepresentationTestAssertions.EqualWithinTwoUlps(expectedAssociatedScaled, actualAssociatedScaled);
            }
            else
            {
                // Reversing association can introduce one final float rounding step.
                // This bound still rejects an unassociated result by several orders of magnitude.
                AlphaRepresentationTestAssertions.EqualWithinOneUlp(expectedAssociatedScaled, actualAssociatedScaled);
            }

            Assert.Equal(BitConverter.SingleToInt32Bits(expectedAssociatedScaled.W), BitConverter.SingleToInt32Bits(actualAssociatedScaled.W));

            Vector4 unassociatedNative = PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Unassociated);

            if (unassociatedNative == unassociatedScaled)
            {
                // Native-equals-scaled formats use the same independent oracle; affine-native formats are verified by AffineNativeAlphaRepresentationTests.
                AlphaRepresentationTestAssertions.EqualWithinOneUlp(
                    expectedAssociatedScaled,
                    PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Associated));
            }
        }
    }

    /// <summary>
    /// High-alpha input follows the destination's alpha representation and component bounds.
    /// </summary>
    [Fact]
    public void ScaledConversionsClampHighAlphaConsistently()
    {
        Vector4 unassociated = new(.8F, .4F, .2F, 1.5F);
        Vector4[] inputs =
        [
            Associate(unassociated),
            new(float.MaxValue, float.MaxValue / 2F, 0F, float.MaxValue),
            new(float.MaxValue, float.MaxValue / 2F, 0F, float.PositiveInfinity)
        ];

        TPixel[] expected =
        [
            PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, unassociated, PixelVectorRepresentation.UnassociatedNormalized),
            PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, new Vector4(1F, .5F, 0F, 1F), PixelVectorRepresentation.UnassociatedNormalized),
            PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, new Vector4(1F, .5F, 0F, 1F), PixelVectorRepresentation.UnassociatedNormalized)
        ];

        PixelTypeInfo pixelInfo = TPixel.GetPixelTypeInfo();
        if (pixelInfo.ColorRange == PixelColorRange.Extended && pixelInfo.AlphaRepresentation == PixelAlphaRepresentation.Associated)
        {
            // Associated floating-point destinations bound each component without undoing association.
            // Native packing supplies only the destination's storage rounding for these explicit bounded values.
            expected[0] = PixelOperations<TPixel>.Instance.FromVector4(
                Configuration.Default,
                new Vector4(inputs[0].X, inputs[0].Y, inputs[0].Z, 1F),
                PixelVectorRepresentation.Associated);

            expected[1] = PixelOperations<TPixel>.Instance.FromVector4(
                Configuration.Default,
                new Vector4(65504F, 65504F, 0F, 1F),
                PixelVectorRepresentation.Associated);

            expected[2] = expected[1];
        }

        Vector4[] source = new Vector4[65];
        TPixel[] destination = new TPixel[source.Length];

        for (int i = 0; i < source.Length; i++)
        {
            source[i] = inputs[i % inputs.Length];
            Assert.Equal(
                expected[i % expected.Length],
                PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, source[i], PixelVectorRepresentation.AssociatedNormalized));
        }

        // Mixed SIMD groups and a scalar tail must follow the same destination rules as the single-pixel API.
        PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, source, destination, PixelVectorRepresentation.AssociatedNormalized);

        for (int i = 0; i < destination.Length; i++)
        {
            Assert.Equal(expected[i % expected.Length], destination[i]);
        }
    }

    [Fact]
    public void ScalarNativeConversionsRoundTripTheirDeclaredRepresentations()
    {
        foreach (Vector4 source in UnassociatedScaledVectors)
        {
            TPixel pixel = PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, source, PixelVectorRepresentation.UnassociatedNormalized);
            TPixel fromUnassociated = PixelOperations<TPixel>.Instance.FromVector4(
                Configuration.Default,
                PixelOperations<TPixel>.Instance.ToVector4(
                    Configuration.Default,
                    pixel,
                    PixelVectorRepresentation.Unassociated),
                PixelVectorRepresentation.Unassociated);

            TPixel fromAssociated = PixelOperations<TPixel>.Instance.FromVector4(
                Configuration.Default,
                PixelOperations<TPixel>.Instance.ToVector4(
                    Configuration.Default,
                    pixel,
                    PixelVectorRepresentation.Associated),
                PixelVectorRepresentation.Associated);

            Assert.Equal(pixel, fromUnassociated);

            if (PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.UnassociatedNormalized).W == 0F)
            {
                // Associated color cannot encode hidden RGB at zero alpha. The round trip must therefore produce the format's transparent black value.
                Assert.Equal(
                    PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, Vector4.Zero, PixelVectorRepresentation.UnassociatedNormalized),
                    fromAssociated);
            }
            else
            {
                Assert.Equal(pixel, fromAssociated);
            }
        }
    }

    [Fact]
    public void ParameterlessVectorConversionsUseTheDeclaredAlphaRepresentation()
    {
        PixelAlphaRepresentation alphaRepresentation = TPixel.GetPixelTypeInfo().AlphaRepresentation;

        foreach (Vector4 source in UnassociatedScaledVectors)
        {
            TPixel pixel = PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, source, PixelVectorRepresentation.UnassociatedNormalized);
            Vector4 expectedNative = alphaRepresentation == PixelAlphaRepresentation.Associated
                ? PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Associated)
                : PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Unassociated);

            Vector4 expectedScaled = alphaRepresentation == PixelAlphaRepresentation.Associated
                ? PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.AssociatedNormalized)
                : PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.UnassociatedNormalized);

            TPixel expectedFromNative = alphaRepresentation == PixelAlphaRepresentation.Associated
                ? PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, expectedNative, PixelVectorRepresentation.Associated)
                : PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, expectedNative, PixelVectorRepresentation.Unassociated);

            TPixel expectedFromScaled = alphaRepresentation == PixelAlphaRepresentation.Associated
                ? PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, expectedScaled, PixelVectorRepresentation.AssociatedNormalized)
                : PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, expectedScaled, PixelVectorRepresentation.UnassociatedNormalized);

            Assert.Equal(expectedNative, PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Native));
            Assert.Equal(expectedScaled, PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized));
            Assert.Equal(
                expectedFromNative,
                PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, expectedNative, PixelVectorRepresentation.Native));

            Assert.Equal(
                expectedFromScaled,
                PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, expectedScaled, PixelVectorRepresentation.Normalized));
        }
    }

    [Fact]
    public void BulkConversionsMatchScalarConversions()
    {
        const int length = 259;
        TPixel[] pixels = new TPixel[length];

        for (int i = 0; i < pixels.Length; i++)
        {
            Vector4 source = UnassociatedScaledVectors[i % UnassociatedScaledVectors.Length];
            pixels[i] = PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, source, PixelVectorRepresentation.UnassociatedNormalized);
        }

        AssertBulkToMatchesScalar(
            pixels,
            static pixel => PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Unassociated),
            static (
                operations,
                source,
                destination) => operations.ToVector4(Configuration.Default, source, destination, PixelVectorRepresentation.Unassociated));

        AssertBulkToMatchesScalar(
            pixels,
            static pixel => PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Associated),
            static (operations, source, destination) => operations.ToVector4(Configuration.Default, source, destination, PixelVectorRepresentation.Associated));

        AssertBulkToMatchesScalar(
            pixels,
            static pixel => PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.UnassociatedNormalized),
            static (
                operations,
                source,
                destination) => operations.ToVector4(Configuration.Default, source, destination, PixelVectorRepresentation.UnassociatedNormalized));

        AssertBulkToMatchesScalar(
            pixels,
            static pixel => PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.AssociatedNormalized),
            static (
                operations,
                source,
                destination) => operations.ToVector4(Configuration.Default, source, destination, PixelVectorRepresentation.AssociatedNormalized));

        AssertBulkFromMatchesScalar(
            pixels,
            static pixel => PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Unassociated),
            static vector => PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, vector, PixelVectorRepresentation.Unassociated),
            static (operations, source, destination) =>
                operations.FromVector4(Configuration.Default, source, destination, PixelVectorRepresentation.Unassociated));

        AssertBulkFromMatchesScalar(
            pixels,
            static pixel => PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Associated),
            static vector => PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, vector, PixelVectorRepresentation.Associated),
            static (operations, source, destination) =>
                operations.FromVector4(Configuration.Default, source, destination, PixelVectorRepresentation.Associated));

        AssertBulkFromMatchesScalar(
            pixels,
            static pixel => PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.UnassociatedNormalized),
            static vector => PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, vector, PixelVectorRepresentation.UnassociatedNormalized),
            static (operations, source, destination) =>
                operations.FromVector4(Configuration.Default, source, destination, PixelVectorRepresentation.UnassociatedNormalized));

        AssertBulkFromMatchesScalar(
            pixels,
            static pixel => PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.AssociatedNormalized),
            static vector => PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, vector, PixelVectorRepresentation.AssociatedNormalized),
            static (operations, source, destination) =>
                operations.FromVector4(Configuration.Default, source, destination, PixelVectorRepresentation.AssociatedNormalized));
    }

    [Fact]
    public void BulkScaledConversionsClampLikeScalarConversions()
    {
        Vector4[] associated = new Vector4[OutOfRangeUnassociatedScaledVectors.Length];

        for (int i = 0; i < associated.Length; i++)
        {
            associated[i] = Associate(OutOfRangeUnassociatedScaledVectors[i]);
        }

        AssertBulkFromMatchesScalar(
            OutOfRangeUnassociatedScaledVectors,
            static vector => PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, vector, PixelVectorRepresentation.UnassociatedNormalized),
            static (operations, source, destination) =>
                operations.FromVector4(Configuration.Default, source, destination, PixelVectorRepresentation.UnassociatedNormalized));

        AssertBulkFromMatchesScalar(
            associated,
            static vector => PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, vector, PixelVectorRepresentation.AssociatedNormalized),
            static (operations, source, destination) =>
                operations.FromVector4(Configuration.Default, source, destination, PixelVectorRepresentation.AssociatedNormalized));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void PixelRowProcessingCompandsStraightRgbAndPreservesRequestedRepresentation(bool scaled, bool associated)
    {
        // Exercise multiple vector blocks and a tail row span in the processing path.
        const int length = 259;
        TPixel[] pixels = new TPixel[length];

        for (int i = 0; i < pixels.Length; i++)
        {
            pixels[i] = PixelOperations<TPixel>.Instance.FromVector4(
                Configuration.Default, UnassociatedScaledVectors[i % UnassociatedScaledVectors.Length], PixelVectorRepresentation.UnassociatedNormalized);
        }

        // The row-processing API owns transfer-function conversion; these options describe its vector range and alpha contract.
        PixelConversionModifiers modifiers = PixelConversionModifiers.SRgbCompand |
            (scaled ? PixelConversionModifiers.Normalize : PixelConversionModifiers.None)
            | (associated ? PixelConversionModifiers.Premultiply : PixelConversionModifiers.UnPremultiply);

        using Image<TPixel> image = new(length, 1);
        for (int i = 0; i < pixels.Length; i++)
        {
            image[i, 0] = pixels[i];
        }

        image.Mutate(context => context.ProcessPixelRowsAsVector4(
            row =>
            {
                // Halving linear red makes transfer-function ordering observable in the final encoded pixel.
                for (int i = 0; i < row.Length; i++)
                {
                    row[i].X *= .5F;
                }
            },
            modifiers));

        // This test checks row-processing order and alpha handling. Scaled rows verify against the direct companding
        // formula; native-range rows verify against companded PixelOperations so sRGB companding runs in [0, 1] space
        // before native-range mapping.
        PixelTypeInfo pixelInfo = TPixel.GetPixelTypeInfo();
        Configuration companded = Configuration.Default.Clone();
        companded.SetGraphicsOptions(options => options.Compand = true);

        for (int i = 0; i < pixels.Length; i++)
        {
            TPixel expectedPixel;
            if (scaled)
            {
                Vector4 expected = PixelOperations<TPixel>.Instance.ToVector4(
                    Configuration.Default,
                    pixels[i],
                    PixelVectorRepresentation.UnassociatedNormalized);

                expected = SRgbCompanding.Expand(expected, pixelInfo.ColorRange);

                if (associated)
                {
                    expected = Numerics.Premultiply(expected.AsVector128()).AsVector4();
                }

                expected.X *= .5F;

                if (associated)
                {
                    expected = Numerics.UnPremultiply(expected.AsVector128()).AsVector4();
                }

                expected = SRgbCompanding.Compress(expected, pixelInfo.ColorRange);
                expectedPixel = PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, expected, PixelVectorRepresentation.UnassociatedNormalized);
            }
            else
            {
                Vector4 expected = associated
                    ? PixelOperations<TPixel>.Instance.ToVector4(companded, pixels[i], PixelVectorRepresentation.Associated)
                    : PixelOperations<TPixel>.Instance.ToVector4(companded, pixels[i], PixelVectorRepresentation.Unassociated);

                expected.X *= .5F;

                expectedPixel = associated
                    ? PixelOperations<TPixel>.Instance.FromVector4(companded, expected, PixelVectorRepresentation.Associated)
                    : PixelOperations<TPixel>.Instance.FromVector4(companded, expected, PixelVectorRepresentation.Unassociated);
            }

            Assert.Equal(expectedPixel, image[i, 0]);
        }
    }

    private static void AssertBulkToMatchesScalar(TPixel[] pixels, Func<TPixel, Vector4> scalar, BulkToVector4 bulk)
    {
        Vector4[] expected = new Vector4[pixels.Length];
        Vector4[] actual = new Vector4[pixels.Length + 3];
        Vector4 sentinel = new(.125F, .25F, .5F, .75F);

        for (int i = 0; i < pixels.Length; i++)
        {
            expected[i] = scalar(pixels[i]);
        }

        actual.AsSpan(pixels.Length).Fill(sentinel);
        bulk(PixelOperations<TPixel>.Instance, pixels, actual);

        // Bulk conversion is source-length driven and must leave excess destination capacity untouched.
        Assert.Equal(expected, actual[..pixels.Length]);
        Assert.All(actual[pixels.Length..], vector => Assert.Equal(sentinel, vector));
    }

    private static void AssertBulkFromMatchesScalar(TPixel[] pixels, Func<TPixel, Vector4> createSource, Func<Vector4, TPixel> scalar, BulkFromVector4 bulk)
    {
        Vector4[] source = new Vector4[pixels.Length];

        for (int i = 0; i < pixels.Length; i++)
        {
            source[i] = createSource(pixels[i]);
        }

        AssertBulkFromMatchesScalar(source, scalar, bulk);
    }

    private static void AssertBulkFromMatchesScalar(Vector4[] source, Func<Vector4, TPixel> scalar, BulkFromVector4 bulk)
    {
        TPixel[] expected = new TPixel[source.Length];
        TPixel[] actual = new TPixel[source.Length + 3];
        TPixel sentinel = PixelOperations<TPixel>.Instance.FromVector4(
            Configuration.Default,
            new Vector4(.125F, .25F, .5F, .75F),
            PixelVectorRepresentation.UnassociatedNormalized);

        for (int i = 0; i < source.Length; i++)
        {
            expected[i] = scalar(source[i]);
        }

        // From-vector bulk operations are destructive, so preserve the scalar source for diagnostics and future assertions.
        Vector4[] destructiveSource = [.. source];
        actual.AsSpan(source.Length).Fill(sentinel);
        bulk(PixelOperations<TPixel>.Instance, destructiveSource, actual);

        // A destination may expose spare capacity; the source span still defines how many pixels are written.
        Assert.Equal(expected, actual[..source.Length]);
        Assert.All(actual[source.Length..], pixel => Assert.Equal(sentinel, pixel));
    }

    private static Vector4 Associate(Vector4 vector)
    {
        vector.X *= vector.W;
        vector.Y *= vector.W;
        vector.Z *= vector.W;
        return vector;
    }

    private delegate void BulkToVector4(PixelOperations<TPixel> operations, ReadOnlySpan<TPixel> source, Span<Vector4> destination);

    private delegate void BulkFromVector4(PixelOperations<TPixel> operations, Span<Vector4> source, Span<TPixel> destination);
}

/// <summary>
/// Verifies the shared bulk vector conversion used by RGB byte formats.
/// </summary>
[Trait("Category", "PixelFormats")]
public class BytePixelOperationsTests
{
    [Fact]
    public void BulkConversionsMatchScalarAcrossHardwareWidths() =>
        FeatureTestRunner.RunWithHwIntrinsicsFeature(
            AssertBulkConversionsMatchScalar,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    private static void AssertBulkConversionsMatchScalar()
    {
        AssertBulkConversionsMatchScalarForPixel<Bgr24>();
        AssertBulkConversionsMatchScalarForPixel<Rgb24>();
    }

    /// <summary>
    /// Checks normalized RGB-byte conversion, alpha restoration and destination bounds around each bulk threshold.
    /// </summary>
    /// <typeparam name="TPixel">The RGB-byte pixel format.</typeparam>
    private static void AssertBulkConversionsMatchScalarForPixel<TPixel>()
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // The shared RGB-byte converter selects its bulk path at 128, 256 or 512 pixels.
        // Check either side of every threshold, including tails after the first optimized block.
        foreach (int length in new[] { 127, 128, 129, 255, 256, 257, 511, 512, 513 })
        {
            Vector4 sourceVector = new(.5F, .25F, .125F, 1F);
            TPixel expectedPixel = PixelOperations<TPixel>.Instance.FromVector4(
                Configuration.Default,
                sourceVector,
                PixelVectorRepresentation.UnassociatedNormalized);

            TPixel[] pixels = new TPixel[length];
            Array.Fill(pixels, expectedPixel);

            Vector4 expectedVector = PixelOperations<TPixel>.Instance.ToVector4(
                Configuration.Default,
                expectedPixel,
                PixelVectorRepresentation.UnassociatedNormalized);

            Vector4 vectorSentinel = new(.125F, .5F, .75F, 1F);
            Vector4[] vectors = new Vector4[length + 3];
            vectors.AsSpan(length).Fill(vectorSentinel);

            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixels, vectors, PixelVectorRepresentation.UnassociatedNormalized);

            Assert.All(vectors[..length], vector => Assert.Equal(expectedVector, vector));
            Assert.All(vectors[length..], vector => Assert.Equal(vectorSentinel, vector));

            Vector4[] source = new Vector4[length];
            source.AsSpan().Fill(sourceVector);

            TPixel pixelSentinel = PixelOperations<TPixel>.Instance.FromVector4(
                Configuration.Default,
                vectorSentinel,
                PixelVectorRepresentation.UnassociatedNormalized);

            TPixel[] destination = new TPixel[length + 3];
            destination.AsSpan(length).Fill(pixelSentinel);

            PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, source, destination, PixelVectorRepresentation.UnassociatedNormalized);

            Assert.All(destination[..length], pixel => Assert.Equal(expectedPixel, pixel));
            Assert.All(destination[length..], pixel => Assert.Equal(pixelSentinel, pixel));

            // Associated input must use a finite alpha divisor in both the short scalar path and the optimized byte path.
            // These inputs describe straight RGB (1, 0.5, 0), independently of the stored opacity limit.
            expectedPixel = PixelOperations<TPixel>.Instance.FromVector4(
                Configuration.Default,
                new Vector4(1F, .5F, 0F, 1F),
                PixelVectorRepresentation.UnassociatedNormalized);

            for (int i = 0; i < source.Length; i++)
            {
                source[i] = new Vector4(float.MaxValue, float.MaxValue / 2F, 0F, i % 2 == 0 ? float.PositiveInfinity : float.MaxValue);
                Assert.Equal(
                    expectedPixel,
                    PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, source[i], PixelVectorRepresentation.Associated));
            }

            PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, source, destination, PixelVectorRepresentation.Associated);

            Assert.All(destination[..length], pixel => Assert.Equal(expectedPixel, pixel));
            Assert.All(destination[length..], pixel => Assert.Equal(pixelSentinel, pixel));
        }
    }
}

/// <summary>
/// Verifies alpha conversion for formats with distinct native vector contracts.
/// </summary>
[Trait("Category", "PixelFormats")]
public class AffineNativeAlphaRepresentationTests
{
    private static readonly Vector4 UnassociatedScaled = new(.8F, .4F, .2F, .5F);

    [Fact]
    public void Byte4NativeConversionsUseScaledAlpha()
        => AssertNativeConversions<Byte4>(static vector => vector * byte.MaxValue);

    [Fact]
    public void Short4NativeConversionsUseScaledAlpha()
        => AssertNativeConversions<Short4>(static vector => Vector4.MultiplyAddEstimate(vector, new Vector4(ushort.MaxValue), new Vector4(-32768F)));

    [Fact]
    public void NormalizedByte4NativeConversionsUseScaledAlpha()
        => AssertSignedNormalizedNativeConversions<NormalizedByte4>(static vector => (vector * 2F) - Vector4.One);

    [Fact]
    public void NormalizedByte4PNativeConversionsUseScaledAlpha()
        => AssertSignedNormalizedNativeConversions<NormalizedByte4P>(static vector => (vector * 2F) - Vector4.One);

    [Fact]
    public void NormalizedShort4NativeConversionsUseScaledAlpha()
        => AssertSignedNormalizedNativeConversions<NormalizedShort4>(static vector => (vector * 2F) - Vector4.One);

    [Fact]
    public void HalfVector4NativeConversionsUseStoredAlpha()
        => AssertNativeConversions<HalfVector4>(static vector => vector);

    [Fact]
    public void HalfVector4PNativeConversionsUseStoredAlpha()
        => AssertNativeConversions<HalfVector4P>(static vector => vector);

    [Fact]
    public void HalfSingleFromAssociatedNativeVectorUsesStoredAlpha()
        => AssertAlphaLessNativeFrom<HalfSingle>(static vector => vector);

    [Fact]
    public void HalfVector2FromAssociatedNativeVectorUsesStoredAlpha()
        => AssertAlphaLessNativeFrom<HalfVector2>(static vector => vector);

    [Fact]
    public void NormalizedByte2FromAssociatedNativeVectorUsesScaledAlpha()
        => AssertAlphaLessNativeFrom<NormalizedByte2>(static vector => new Vector4((vector.X * 2F) - 1F, (vector.Y * 2F) - 1F, 0F, vector.W));

    [Fact]
    public void NormalizedShort2FromAssociatedNativeVectorUsesScaledAlpha()
        => AssertAlphaLessNativeFrom<NormalizedShort2>(static vector => new Vector4((vector.X * 2F) - 1F, (vector.Y * 2F) - 1F, 0F, vector.W));

    [Fact]
    public void Short2FromAssociatedNativeVectorUsesScaledAlpha()
        => AssertAlphaLessNativeFrom<Short2>(
            static vector => new Vector4((vector.X * ushort.MaxValue) - 32768F, (vector.Y * ushort.MaxValue) - 32768F, 0F, vector.W));

    private static void AssertNativeConversions<TPixel>(Func<Vector4, Vector4> encodeNative)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel pixel = PixelOperations<TPixel>.Instance.FromVector4(
            Configuration.Default,
            UnassociatedScaled,
            PixelVectorRepresentation.UnassociatedNormalized);

        Vector4 unassociatedScaled = PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.UnassociatedNormalized);
        Vector4 associatedScaled = Associate(unassociatedScaled);

        Vector4 native = PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Native);
        Vector4 associated = PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Associated);
        Vector4 unassociated = PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Unassociated);
        bool storedAssociated = TPixel.GetPixelTypeInfo().AlphaRepresentation == PixelAlphaRepresentation.Associated;
        Assert.Equal(native, storedAssociated ? associated : unassociated);

        // Association changes only RGB. Scaling a rounded alpha back to native units can lose the exact stored value near zero.
        Vector4 converted = storedAssociated ? unassociated : associated;
        Assert.Equal(native.W, converted.W);
        Vector4 expected = encodeNative(storedAssociated ? unassociatedScaled : associatedScaled);
        expected.W = native.W;
        AlphaRepresentationTestAssertions.EqualWithinOneUlp(expected, converted);

        Assert.Equal(
            pixel,
            PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, encodeNative(unassociatedScaled), PixelVectorRepresentation.Unassociated));

        Assert.Equal(
            pixel,
            PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, encodeNative(associatedScaled), PixelVectorRepresentation.Associated));
    }

    private static void AssertSignedNormalizedNativeConversions<TPixel>(Func<Vector4, Vector4> encodeNative)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel pixel = PixelOperations<TPixel>.Instance.FromVector4(
            Configuration.Default,
            UnassociatedScaled,
            PixelVectorRepresentation.UnassociatedNormalized);

        Vector4 unassociatedScaled = PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.UnassociatedNormalized);
        Vector4 associatedScaled = Associate(unassociatedScaled);

        // The 2*x-1 affine map is ill-conditioned around native zero, so a native-space ULP tolerance would not measure conversion accuracy.
        // Verify the stored native representation exactly, then verify both inverse paths using independently encoded scaled vectors.
        if (TPixel.GetPixelTypeInfo().AlphaRepresentation == PixelAlphaRepresentation.Associated)
        {
            Assert.Equal(
                PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Native),
                PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Associated));
        }
        else
        {
            Assert.Equal(
                PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Native),
                PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Unassociated));
        }

        Assert.Equal(
            pixel,
            PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, encodeNative(unassociatedScaled), PixelVectorRepresentation.Unassociated));

        Assert.Equal(
            pixel,
            PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, encodeNative(associatedScaled), PixelVectorRepresentation.Associated));
    }

    private static void AssertAlphaLessNativeFrom<TPixel>(Func<Vector4, Vector4> encodeNative)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel expected = PixelOperations<TPixel>.Instance.FromVector4(
            Configuration.Default,
            UnassociatedScaled,
            PixelVectorRepresentation.UnassociatedNormalized);

        Vector4 associatedScaled = Associate(UnassociatedScaled);

        // Formats with implicit alpha still need to unassociate an associated source before discarding its W component.
        Assert.Equal(
            expected,
            PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, encodeNative(associatedScaled), PixelVectorRepresentation.Associated));
    }

    private static Vector4 Associate(Vector4 vector)
    {
        vector.X *= vector.W;
        vector.Y *= vector.W;
        vector.Z *= vector.W;
        return vector;
    }
}

/// <summary>
/// Provides exact floating-point bounds for independently ordered alpha-association calculations.
/// </summary>
internal static class AlphaRepresentationTestAssertions
{
    /// <summary>
    /// Verifies that corresponding components differ by no more than one binary32 value.
    /// </summary>
    /// <param name="expected">The independently calculated expected vector.</param>
    /// <param name="actual">The vector produced by the pixel implementation.</param>
    internal static void EqualWithinOneUlp(Vector4 expected, Vector4 actual)
    {
        // One neighboring value is the strict bound for a single independently ordered, correctly rounded binary32 operation.
        Assert.InRange(actual.X, MathF.BitDecrement(expected.X), MathF.BitIncrement(expected.X));
        Assert.InRange(actual.Y, MathF.BitDecrement(expected.Y), MathF.BitIncrement(expected.Y));
        Assert.InRange(actual.Z, MathF.BitDecrement(expected.Z), MathF.BitIncrement(expected.Z));
        Assert.InRange(actual.W, MathF.BitDecrement(expected.W), MathF.BitIncrement(expected.W));
    }

    /// <summary>
    /// Verifies that corresponding components differ by no more than two binary32 values.
    /// </summary>
    /// <param name="expected">The independently calculated expected vector.</param>
    /// <param name="actual">The vector produced by the pixel implementation.</param>
    internal static void EqualWithinTwoUlps(Vector4 expected, Vector4 actual)
    {
        // Two neighboring values are the exhaustive bound for NormalizedByte4P unassociation followed by reassociation.
        // Bit increments express that exact bound without introducing a loose decimal tolerance.
        Assert.InRange(actual.X, MathF.BitDecrement(MathF.BitDecrement(expected.X)), MathF.BitIncrement(MathF.BitIncrement(expected.X)));
        Assert.InRange(actual.Y, MathF.BitDecrement(MathF.BitDecrement(expected.Y)), MathF.BitIncrement(MathF.BitIncrement(expected.Y)));
        Assert.InRange(actual.Z, MathF.BitDecrement(MathF.BitDecrement(expected.Z)), MathF.BitIncrement(MathF.BitIncrement(expected.Z)));
        Assert.InRange(actual.W, MathF.BitDecrement(MathF.BitDecrement(expected.W)), MathF.BitIncrement(MathF.BitIncrement(expected.W)));
    }
}

public class A8AlphaRepresentationTests : PixelAlphaRepresentationTests<A8>
{
}

public class Abgr32AlphaRepresentationTests : PixelAlphaRepresentationTests<Abgr32>
{
}

public class Abgr32PAlphaRepresentationTests : PixelAlphaRepresentationTests<Abgr32P>
{
}

public class Argb32AlphaRepresentationTests : PixelAlphaRepresentationTests<Argb32>
{
}

public class Argb32PAlphaRepresentationTests : PixelAlphaRepresentationTests<Argb32P>
{
}

public class Bgr24AlphaRepresentationTests : PixelAlphaRepresentationTests<Bgr24>
{
}

public class Bgr565AlphaRepresentationTests : PixelAlphaRepresentationTests<Bgr565>
{
}

public class Bgra32AlphaRepresentationTests : PixelAlphaRepresentationTests<Bgra32>
{
}

public class Bgra32PAlphaRepresentationTests : PixelAlphaRepresentationTests<Bgra32P>
{
}

public class Bgra4444AlphaRepresentationTests : PixelAlphaRepresentationTests<Bgra4444>
{
}

public class Bgra5551AlphaRepresentationTests : PixelAlphaRepresentationTests<Bgra5551>
{
}

public class Byte4AlphaRepresentationTests : PixelAlphaRepresentationTests<Byte4>
{
}

public class HalfSingleAlphaRepresentationTests : PixelAlphaRepresentationTests<HalfSingle>
{
}

public class HalfVector2AlphaRepresentationTests : PixelAlphaRepresentationTests<HalfVector2>
{
}

public class HalfVector4AlphaRepresentationTests : PixelAlphaRepresentationTests<HalfVector4>
{
}

public class HalfVector4PAlphaRepresentationTests : PixelAlphaRepresentationTests<HalfVector4P>
{
}

public class L16AlphaRepresentationTests : PixelAlphaRepresentationTests<L16>
{
}

public class L8AlphaRepresentationTests : PixelAlphaRepresentationTests<L8>
{
}

public class La16AlphaRepresentationTests : PixelAlphaRepresentationTests<La16>
{
}

public class La32AlphaRepresentationTests : PixelAlphaRepresentationTests<La32>
{
}

public class NormalizedByte2AlphaRepresentationTests : PixelAlphaRepresentationTests<NormalizedByte2>
{
}

public class NormalizedByte4AlphaRepresentationTests : PixelAlphaRepresentationTests<NormalizedByte4>
{
}

public class NormalizedByte4PAlphaRepresentationTests : PixelAlphaRepresentationTests<NormalizedByte4P>
{
}

public class NormalizedShort2AlphaRepresentationTests : PixelAlphaRepresentationTests<NormalizedShort2>
{
}

public class NormalizedShort4AlphaRepresentationTests : PixelAlphaRepresentationTests<NormalizedShort4>
{
}

public class Rg32AlphaRepresentationTests : PixelAlphaRepresentationTests<Rg32>
{
}

public class Rgb24AlphaRepresentationTests : PixelAlphaRepresentationTests<Rgb24>
{
}

public class Rgb48AlphaRepresentationTests : PixelAlphaRepresentationTests<Rgb48>
{
}

public class Rgb96AlphaRepresentationTests : PixelAlphaRepresentationTests<Rgb96>
{
}

public class Rgba1010102AlphaRepresentationTests : PixelAlphaRepresentationTests<Rgba1010102>
{
}

public class Rgba128AlphaRepresentationTests : PixelAlphaRepresentationTests<Rgba128>
{
}

public class Rgba32AlphaRepresentationTests : PixelAlphaRepresentationTests<Rgba32>
{
}

public class Rgba32PAlphaRepresentationTests : PixelAlphaRepresentationTests<Rgba32P>
{
}

public class RgbaHalfAlphaRepresentationTests : PixelAlphaRepresentationTests<RgbaHalf>
{
}

public class RgbaHalfPAlphaRepresentationTests : PixelAlphaRepresentationTests<RgbaHalfP>
{
}

public class Rgba64AlphaRepresentationTests : PixelAlphaRepresentationTests<Rgba64>
{
}

public class Rgba64PAlphaRepresentationTests : PixelAlphaRepresentationTests<Rgba64P>
{
}

public class RgbaVectorAlphaRepresentationTests : PixelAlphaRepresentationTests<RgbaVector>
{
}

public class Short2AlphaRepresentationTests : PixelAlphaRepresentationTests<Short2>
{
}

public class Short4AlphaRepresentationTests : PixelAlphaRepresentationTests<Short4>
{
}

public class RgbaDoubleAlphaRepresentationTests : PixelAlphaRepresentationTests<RgbaDouble>
{
}
