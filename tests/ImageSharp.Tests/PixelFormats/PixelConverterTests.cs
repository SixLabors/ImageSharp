// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

[Trait("Category", "PixelFormats")]
public abstract partial class PixelConverterTests
{
    public static readonly TheoryData<byte, byte, byte, byte> RgbaData =
        new()
        {
            { 0, 0, 0, 0 },
            { 0, 0, 0, 255 },
            { 0, 0, 255, 0 },
            { 0, 255, 0, 0 },
            { 255, 0, 0, 0 },
            { 255, 255, 255, 255 },
            { 0, 0, 0, 1 },
            { 0, 0, 1, 0 },
            { 0, 1, 0, 0 },
            { 1, 0, 0, 0 },
            { 3, 5, 7, 11 },
            { 67, 71, 101, 109 }
        };

    /// <summary>
    /// Converts a full buffer of packed source pixels to the destination layout.
    /// </summary>
    /// <typeparam name="TSource">The source format.</typeparam>
    /// <typeparam name="TDestination">The destination format.</typeparam>
    /// <param name="source">The source bytes.</param>
    /// <param name="destination">The destination bytes.</param>
    private static void Convert<TSource, TDestination>(ReadOnlySpan<byte> source, Span<byte> destination)
        where TSource : unmanaged, IPixel<TSource>
        where TDestination : unmanaged, IPixel<TDestination>
        => PixelOperations<TSource>.Instance.To(
            Configuration.Default,
            MemoryMarshal.Cast<byte, TSource>(source),
            MemoryMarshal.Cast<byte, TDestination>(destination));

    public class FromRgba32 : PixelConverterTests
    {
        [Theory]
        [MemberData(nameof(RgbaData))]
        public void ToArgb32(byte r, byte g, byte b, byte a)
        {
            byte[] source = ReferenceImplementations.MakeRgba32ByteArray(r, g, b, a);
            byte[] actual = new byte[source.Length];

            Convert<Rgba32, Argb32>(source, actual);

            byte[] expected = ReferenceImplementations.MakeArgb32ByteArray(r, g, b, a);

            Assert.Equal(expected, actual);
        }

        [Theory]
        [MemberData(nameof(RgbaData))]
        public void ToBgra32(byte r, byte g, byte b, byte a)
        {
            byte[] source = ReferenceImplementations.MakeRgba32ByteArray(r, g, b, a);
            byte[] actual = new byte[source.Length];

            Convert<Rgba32, Bgra32>(source, actual);

            byte[] expected = ReferenceImplementations.MakeBgra32ByteArray(r, g, b, a);

            Assert.Equal(expected, actual);
        }

        [Theory]
        [MemberData(nameof(RgbaData))]
        public void ToAbgr32(byte r, byte g, byte b, byte a)
        {
            byte[] source = ReferenceImplementations.MakeRgba32ByteArray(r, g, b, a);
            byte[] actual = new byte[source.Length];

            Convert<Rgba32, Abgr32>(source, actual);

            byte[] expected = ReferenceImplementations.MakeAbgr32ByteArray(r, g, b, a);

            Assert.Equal(expected, actual);
        }
    }

    public class FromArgb32 : PixelConverterTests
    {
        [Theory]
        [MemberData(nameof(RgbaData))]
        public void ToRgba32(byte r, byte g, byte b, byte a)
        {
            byte[] source = ReferenceImplementations.MakeArgb32ByteArray(r, g, b, a);
            byte[] actual = new byte[source.Length];

            Convert<Argb32, Rgba32>(source, actual);

            byte[] expected = ReferenceImplementations.MakeRgba32ByteArray(r, g, b, a);

            Assert.Equal(expected, actual);
        }

        [Theory]
        [MemberData(nameof(RgbaData))]
        public void ToBgra32(byte r, byte g, byte b, byte a)
        {
            byte[] source = ReferenceImplementations.MakeArgb32ByteArray(r, g, b, a);
            byte[] actual = new byte[source.Length];

            Convert<Argb32, Bgra32>(source, actual);

            byte[] expected = ReferenceImplementations.MakeBgra32ByteArray(r, g, b, a);

            Assert.Equal(expected, actual);
        }
    }

    public class FromBgra32 : PixelConverterTests
    {
        [Theory]
        [MemberData(nameof(RgbaData))]
        public void ToArgb32(byte r, byte g, byte b, byte a)
        {
            byte[] source = ReferenceImplementations.MakeBgra32ByteArray(r, g, b, a);
            byte[] actual = new byte[source.Length];

            Convert<Bgra32, Argb32>(source, actual);

            byte[] expected = ReferenceImplementations.MakeArgb32ByteArray(r, g, b, a);

            Assert.Equal(expected, actual);
        }

        [Theory]
        [MemberData(nameof(RgbaData))]
        public void ToRgba32(byte r, byte g, byte b, byte a)
        {
            byte[] source = ReferenceImplementations.MakeBgra32ByteArray(r, g, b, a);
            byte[] actual = new byte[source.Length];

            Convert<Bgra32, Rgba32>(source, actual);

            byte[] expected = ReferenceImplementations.MakeRgba32ByteArray(r, g, b, a);

            Assert.Equal(expected, actual);
        }
    }

    public class FromAbgr32 : PixelConverterTests
    {
        [Theory]
        [MemberData(nameof(RgbaData))]
        public void ToArgb32(byte r, byte g, byte b, byte a)
        {
            byte[] source = ReferenceImplementations.MakeAbgr32ByteArray(r, g, b, a);
            byte[] actual = new byte[source.Length];

            Convert<Abgr32, Argb32>(source, actual);

            byte[] expected = ReferenceImplementations.MakeArgb32ByteArray(r, g, b, a);

            Assert.Equal(expected, actual);
        }

        [Theory]
        [MemberData(nameof(RgbaData))]
        public void ToRgba32(byte r, byte g, byte b, byte a)
        {
            byte[] source = ReferenceImplementations.MakeAbgr32ByteArray(r, g, b, a);
            byte[] actual = new byte[source.Length];

            Convert<Abgr32, Rgba32>(source, actual);

            byte[] expected = ReferenceImplementations.MakeRgba32ByteArray(r, g, b, a);

            Assert.Equal(expected, actual);
        }

        [Theory]
        [MemberData(nameof(RgbaData))]
        public void ToBgra32(byte r, byte g, byte b, byte a)
        {
            byte[] source = ReferenceImplementations.MakeAbgr32ByteArray(r, g, b, a);
            byte[] actual = new byte[source.Length];

            Convert<Abgr32, Bgra32>(source, actual);

            byte[] expected = ReferenceImplementations.MakeBgra32ByteArray(r, g, b, a);

            Assert.Equal(expected, actual);
        }
    }
}
