// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

public abstract partial class PixelConverterTests
{
    /// <summary>
    /// Tests the SIMD kernels from the luminance and 16-bit layouts to the layouts with 8-bit channels at each vector
    /// width. Each kernel must give the same pixels as the scalar conversion of the destination pixel type.
    /// </summary>
    public class ByteComponents : PixelConverterTests
    {
        /// <summary>
        /// Each conversion from a luminance layout gives the values of the scalar conversion of the pixel type. The 16-bit
        /// layout uses each of the 65536 values, so each value of the 16-bit to 8-bit scale is checked.
        /// </summary>
        [Fact]
        public void ConvertLuminanceLayouts()
        {
            static void RunTest()
            {
                AssertToByteLayouts(CreateRandom<L8>());
                AssertToByteLayouts(CreateAllValues<La16>());
                AssertToByteLayouts(CreateAllValues<L16>());
                AssertToByteLayouts(CreateRandom<La32>());
            }

            FeatureTestRunner.RunWithHwIntrinsicsFeature(RunTest, AllWidths);
        }

        /// <summary>
        /// Each conversion from a 16-bit color layout gives the values of the scalar conversion of the pixel type.
        /// </summary>
        [Fact]
        public void Convert16BitColorLayouts()
        {
            static void RunTest()
            {
                AssertToByteLayouts(CreateRandom<Rg32>());
                AssertToByteLayouts(CreateRandom<Rgb48>());
                AssertToByteLayouts(CreateRandom<Rgba64>());
            }

            FeatureTestRunner.RunWithHwIntrinsicsFeature(RunTest, AllWidths);
        }

        /// <summary>
        /// Compares each byte layout with its scalar conversion.
        /// </summary>
        /// <typeparam name="TSource">The source pixel type.</typeparam>
        /// <param name="source">The source pixels.</param>
        private static void AssertToByteLayouts<TSource>(TSource[] source)
            where TSource : unmanaged, IPixel<TSource>
        {
            AssertConversion(source, Convert<TSource, Rgba32>, s => PixelOperations<Rgba32>.Instance.From(Configuration.Default, s));
            AssertConversion(source, Convert<TSource, Argb32>, s => PixelOperations<Argb32>.Instance.From(Configuration.Default, s));
            AssertConversion(source, Convert<TSource, Bgra32>, s => PixelOperations<Bgra32>.Instance.From(Configuration.Default, s));
            AssertConversion(source, Convert<TSource, Abgr32>, s => PixelOperations<Abgr32>.Instance.From(Configuration.Default, s));
            AssertConversion(source, Convert<TSource, Rgb24>, s => PixelOperations<Rgb24>.Instance.From(Configuration.Default, s));
            AssertConversion(source, Convert<TSource, Bgr24>, s => PixelOperations<Bgr24>.Instance.From(Configuration.Default, s));
        }
    }
}
