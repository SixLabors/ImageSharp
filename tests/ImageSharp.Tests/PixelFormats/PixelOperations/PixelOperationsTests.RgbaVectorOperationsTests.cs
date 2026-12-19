// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.PixelFormats.PixelOperations;

public partial class PixelOperationsTests
{
    /// <summary>
    /// Checks both row conversions against single pixels at each SIMD width and with intrinsics disabled.
    /// </summary>
    [Fact]
    public void RgbaVectorFromMethodsMatchSinglePixels() => FeatureTestRunner.RunWithHwIntrinsicsFeature(
        ValidateRgbaVectorFromMethods,
        HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Checks straight and associated inputs, including the largest straight color from an associated word.
    /// </summary>
    private static void ValidateRgbaVectorFromMethods()
    {
        AssertRgbaVectorFrom<A8>();
        AssertRgbaVectorFrom<Abgr32>();
        AssertRgbaVectorFrom<Abgr32P>();
        AssertRgbaVectorFrom<Argb32>();
        AssertRgbaVectorFrom<Argb32P>();
        AssertRgbaVectorFrom<Bgr24>();
        AssertRgbaVectorFrom<Bgr48>();
        AssertRgbaVectorFrom<Bgr565>();
        AssertRgbaVectorFrom<Bgra32>();
        AssertRgbaVectorFrom<Bgra32P>();
        AssertRgbaVectorFrom<Bgra4444>();
        AssertRgbaVectorFrom<Bgra5551>();
        AssertRgbaVectorFrom<Bgra64>();
        AssertRgbaVectorFrom<Bgra64P>();
        AssertRgbaVectorFrom<Byte4>();
        AssertRgbaVectorFrom<L16>();
        AssertRgbaVectorFrom<L8>();
        AssertRgbaVectorFrom<La16>();
        AssertRgbaVectorFrom<La32>();
        AssertRgbaVectorFrom<Rg32>();
        AssertRgbaVectorFrom<Rgb24>();
        AssertRgbaVectorFrom<Rgb48>();
        AssertRgbaVectorFrom<Rgb96>();
        AssertRgbaVectorFrom<Rgba1010102>();
        AssertRgbaVectorFrom<Rgba128>();
        AssertRgbaVectorFrom<Rgba32>();
        AssertRgbaVectorFrom<Rgba32P>();
        AssertRgbaVectorFrom<Rgba64>();
        AssertRgbaVectorFrom<Rgba64P>();

        // Dividing 65535 by 1 exceeds the normalized upper bound. Include a scalar tail.
        Rgba64P[] source = new Rgba64P[17];
        Array.Fill(source, new Rgba64P(ushort.MaxValue, 0, 0, 1));

        RgbaVector[] destination = new RgbaVector[source.Length];
        PixelOperations<RgbaVector>.Instance.From(Configuration.Default, source, destination);
        Assert.All(destination, pixel => Assert.Equal(65504F, pixel.R));
    }

    /// <summary>
    /// Compares the source and destination row APIs with the single-pixel result.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel format.</typeparam>
    private static void AssertRgbaVectorFrom<TPixel>()
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Include short rows, full SIMD groups and a final pixel after the last group.
        foreach (int count in new[] { 0, 1, 4, 8, 16, 17, 33, 65, 1025 })
        {
            // Use the full component range even when the native units are byte values.
            TPixel[] source = PixelOperationsTests<TPixel>.CreateScaledPixelTestData(count);
            RgbaVector[] expected = new RgbaVector[count];

            for (int i = 0; i < count; i++)
            {
                expected[i] = PixelOperations<RgbaVector>.Instance.From(Configuration.Default, source[i]);
            }

            PixelOperationsTests<RgbaVector>.TestOperation(
                source,
                expected,
                (s, d) => PixelOperations<TPixel>.Instance.To(Configuration.Default, s, d.GetSpan()));

            PixelOperationsTests<RgbaVector>.TestOperation(
                source,
                expected,
                (s, d) => PixelOperations<RgbaVector>.Instance.From(Configuration.Default, s, d.GetSpan()));
        }
    }
}
