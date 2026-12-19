// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

public abstract partial class PixelConverterTests
{
    /// <summary>
    /// The pixel count of the random sources. At each vector width, 1027 pixels fill the vector loop more than once
    /// and leave a scalar remainder.
    /// </summary>
    private const int RandomPixelCount = 1027;

    /// <summary>
    /// The runs at 512, 256 and 128 bits and without SIMD.
    /// </summary>
    private const HwIntrinsics AllWidths =
        HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX2 | HwIntrinsics.DisableHWIntrinsic;

    /// <summary>
    /// Converts packed pixel bytes.
    /// </summary>
    /// <param name="source">The source bytes.</param>
    /// <param name="destination">The destination bytes.</param>
    private delegate void ConvertBytes(ReadOnlySpan<byte> source, Span<byte> destination);

    /// <summary>
    /// Checks the converted pixels and the bytes on both sides of the destination.
    /// </summary>
    /// <typeparam name="TSource">The source pixel type.</typeparam>
    /// <typeparam name="TDestination">The destination pixel type.</typeparam>
    /// <param name="source">The source pixels.</param>
    /// <param name="convert">The kernel.</param>
    /// <param name="expected">The expected value of one pixel.</param>
    private static void AssertConversion<TSource, TDestination>(
        TSource[] source,
        ConvertBytes convert,
        Func<TSource, TDestination> expected)
        where TSource : unmanaged
        where TDestination : unmanaged, IEquatable<TDestination>
    {
        TDestination[] expectedPixels = [.. source.Select(expected)];

        // A store of four channels into a three-channel destination can overwrite the next pixel.
        TDestination[] actual = new TDestination[source.Length + 2];
        Span<byte> bytes = MemoryMarshal.AsBytes(actual.AsSpan());
        int size = Unsafe.SizeOf<TDestination>();
        bytes[..size].Fill(0xA5);
        bytes[^size..].Fill(0x5A);

        convert(MemoryMarshal.AsBytes(source.AsSpan()), bytes[size..^size]);

        Assert.Equal(-1, bytes[..size].IndexOfAnyExcept((byte)0xA5));
        Assert.Equal(-1, bytes[^size..].IndexOfAnyExcept((byte)0x5A));
        Assert.Equal(expectedPixels, actual.AsSpan(1, source.Length));
    }

    /// <summary>
    /// Creates pixels from random bytes. The seed is constant, so each run uses the same pixels.
    /// </summary>
    /// <typeparam name="TPixel">The pixel type.</typeparam>
    /// <returns>The pixels.</returns>
    private static TPixel[] CreateRandom<TPixel>()
        where TPixel : unmanaged
    {
        byte[] bytes = new byte[RandomPixelCount * Unsafe.SizeOf<TPixel>()];
        new Random(RandomPixelCount).NextBytes(bytes);
        return MemoryMarshal.Cast<byte, TPixel>(bytes).ToArray();
    }

    /// <summary>
    /// Creates one pixel for each of the 65536 values of a 16-bit pixel type.
    /// </summary>
    /// <typeparam name="TPixel">The 16-bit pixel type.</typeparam>
    /// <returns>The pixels.</returns>
    private static TPixel[] CreateAllValues<TPixel>()
        where TPixel : unmanaged
    {
        ushort[] values = new ushort[ushort.MaxValue + 1];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = (ushort)i;
        }

        return MemoryMarshal.Cast<ushort, TPixel>(values).ToArray();
    }

    /// <summary>
    /// Tests the SIMD kernels of the 16-bit layouts at each vector width. Each kernel must give the same pixels as the
    /// scalar conversion of the pixel type.
    /// </summary>
    public class Packed16 : PixelConverterTests
    {
        /// <summary>
        /// Each SIMD pack from a byte layout to a 16-bit layout gives the values of the scalar conversion of the pixel type.
        /// </summary>
        [Fact]
        public void PackFromByteLayouts()
        {
            static void RunTest()
            {
                PixelOperations<Bgr565> bgr565 = PixelOperations<Bgr565>.Instance;
                AssertConversion(CreateRandom<Rgba32>(), Convert<Rgba32, Bgr565>, s => bgr565.From(Configuration.Default, s));
                AssertConversion(CreateRandom<Argb32>(), Convert<Argb32, Bgr565>, s => bgr565.From(Configuration.Default, s));
                AssertConversion(CreateRandom<Bgra32>(), Convert<Bgra32, Bgr565>, s => bgr565.From(Configuration.Default, s));
                AssertConversion(CreateRandom<Abgr32>(), Convert<Abgr32, Bgr565>, s => bgr565.From(Configuration.Default, s));
                AssertConversion(CreateRandom<Rgb24>(), Convert<Rgb24, Bgr565>, s => bgr565.From(Configuration.Default, s));
                AssertConversion(CreateRandom<Bgr24>(), Convert<Bgr24, Bgr565>, s => bgr565.From(Configuration.Default, s));

                PixelOperations<Bgra5551> bgra5551 = PixelOperations<Bgra5551>.Instance;
                AssertConversion(
                    CreateRandom<Rgba32>(),
                    Convert<Rgba32, Bgra5551>,
                    s => bgra5551.From(Configuration.Default, s));

                AssertConversion(
                    CreateRandom<Argb32>(),
                    Convert<Argb32, Bgra5551>,
                    s => bgra5551.From(Configuration.Default, s));

                AssertConversion(
                    CreateRandom<Bgra32>(),
                    Convert<Bgra32, Bgra5551>,
                    s => bgra5551.From(Configuration.Default, s));

                AssertConversion(
                    CreateRandom<Abgr32>(),
                    Convert<Abgr32, Bgra5551>,
                    s => bgra5551.From(Configuration.Default, s));

                AssertConversion(
                    CreateRandom<Rgb24>(),
                    Convert<Rgb24, Bgra5551>,
                    s => bgra5551.From(Configuration.Default, s));

                AssertConversion(
                    CreateRandom<Bgr24>(),
                    Convert<Bgr24, Bgra5551>,
                    s => bgra5551.From(Configuration.Default, s));
            }

            FeatureTestRunner.RunWithHwIntrinsicsFeature(RunTest, AllWidths);
        }

        /// <summary>
        /// Each SIMD unpack from a 16-bit layout to a byte layout gives the values of the scalar conversion of the pixel type.
        /// </summary>
        [Fact]
        public void UnpackToByteLayouts()
        {
            static void RunTest()
            {
                Bgr565[] bgr565 = CreateAllValues<Bgr565>();
                AssertConversion(bgr565, Convert<Bgr565, Rgba32>, s
                    => PixelOperations<Rgba32>.Instance.From(Configuration.Default, s));
                AssertConversion(bgr565, Convert<Bgr565, Argb32>, s
                    => PixelOperations<Argb32>.Instance.From(Configuration.Default, s));
                AssertConversion(bgr565, Convert<Bgr565, Bgra32>, s
                    => PixelOperations<Bgra32>.Instance.From(Configuration.Default, s));
                AssertConversion(bgr565, Convert<Bgr565, Abgr32>, s
                    => PixelOperations<Abgr32>.Instance.From(Configuration.Default, s));
                AssertConversion(bgr565, Convert<Bgr565, Rgb24>, s
                    => PixelOperations<Rgb24>.Instance.From(Configuration.Default, s));
                AssertConversion(bgr565, Convert<Bgr565, Bgr24>, s
                    => PixelOperations<Bgr24>.Instance.From(Configuration.Default, s));

                Bgra5551[] bgra5551 = CreateAllValues<Bgra5551>();
                AssertConversion(bgra5551, Convert<Bgra5551, Rgba32>, s
                    => PixelOperations<Rgba32>.Instance.From(Configuration.Default, s));
                AssertConversion(bgra5551, Convert<Bgra5551, Argb32>, s
                    => PixelOperations<Argb32>.Instance.From(Configuration.Default, s));
                AssertConversion(bgra5551, Convert<Bgra5551, Bgra32>, s
                    => PixelOperations<Bgra32>.Instance.From(Configuration.Default, s));
                AssertConversion(bgra5551, Convert<Bgra5551, Abgr32>, s
                    => PixelOperations<Abgr32>.Instance.From(Configuration.Default, s));
                AssertConversion(bgra5551, Convert<Bgra5551, Rgb24>, s
                    => PixelOperations<Rgb24>.Instance.From(Configuration.Default, s));
                AssertConversion(bgra5551, Convert<Bgra5551, Bgr24>, s
                    => PixelOperations<Bgr24>.Instance.From(Configuration.Default, s));
            }

            FeatureTestRunner.RunWithHwIntrinsicsFeature(RunTest, AllWidths);
        }

        /// <summary>
        /// Each SIMD conversion between the two 16-bit layouts gives the values of the scalar conversion of the pixel type.
        /// </summary>
        [Fact]
        public void ConvertBetween16BitLayouts()
        {
            static void RunTest()
            {
                AssertConversion(
                    CreateAllValues<Bgra5551>(),
                    Convert<Bgra5551, Bgr565>,
                    s => PixelOperations<Bgr565>.Instance.From(Configuration.Default, s));

                AssertConversion(
                    CreateAllValues<Bgr565>(),
                    Convert<Bgr565, Bgra5551>,
                    s => PixelOperations<Bgra5551>.Instance.From(Configuration.Default, s));
            }

            FeatureTestRunner.RunWithHwIntrinsicsFeature(RunTest, AllWidths);
        }
    }
}
