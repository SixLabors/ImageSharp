// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.PixelFormats.Operations.Converters;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

public abstract partial class PixelConverterTests
{
    /// <summary>
    /// Tests the SIMD kernels to the layouts with 16-bit channels at each vector width. Each kernel must give the same
    /// pixels as the scalar conversion of the destination pixel type.
    /// </summary>
    public class UInt16Components : PixelConverterTests
    {
        /// <summary>
        /// Checks the channel values and order for conversions between 16-bit layouts.
        /// </summary>
        [Fact]
        public void Convert16BitLayouts()
        {
            static void RunTest()
            {
                L16[] l16 = CreateAllValues<L16>();
                AssertConversion(
                    l16,
                    Convert<L16, Rgba64>,
                    s => PixelOperations<Rgba64>.Instance.From(Configuration.Default, s));

                AssertConversion(
                    l16,
                    Convert<L16, Rgb48>,
                    s => PixelOperations<Rgb48>.Instance.From(Configuration.Default, s));

                La32[] la32 = CreateRandom<La32>();
                AssertConversion(
                    la32,
                    Convert<La32, Rgba64>,
                    s => PixelOperations<Rgba64>.Instance.From(Configuration.Default, s));

                AssertConversion(
                    la32,
                    Convert<La32, Rgb48>,
                    s => PixelOperations<Rgb48>.Instance.From(Configuration.Default, s));

                Rgb48[] rgb48 = CreateRandom<Rgb48>();
                AssertConversion(
                    rgb48,
                    Convert<Rgb48, Rgba64>,
                    s => PixelOperations<Rgba64>.Instance.From(Configuration.Default, s));

                Rgba64[] rgba64 = CreateRandom<Rgba64>();
                AssertConversion(
                    rgba64,
                    Convert<Rgba64, Rgb48>,
                    s => PixelOperations<Rgb48>.Instance.From(Configuration.Default, s));

                // Different high and low bytes expose a byte swap in a word shuffle.
                rgba64[0] = rgba64[^1] = new Rgba64(0x1234, 0x5678, 0x9ABC, 0xDEF0);

                // End on a full SIMD group, then repeat with a scalar remainder.
                AssertConversion(rgba64[..1024], Convert<Rgba64, Bgr48>, s => new Bgr48(s.R, s.G, s.B));
                AssertConversion(rgba64, Convert<Rgba64, Bgr48>, s => new Bgr48(s.R, s.G, s.B));
                AssertConversion(rgba64[..1024], Convert<Rgba64, Bgra64>, s => new Bgra64(s.R, s.G, s.B, s.A));
                AssertConversion(rgba64, Convert<Rgba64, Bgra64>, s => new Bgra64(s.R, s.G, s.B, s.A));
                AssertConversion(CreateRandom<Bgr48>(), Convert<Bgr48, Rgba64>, s => new Rgba64(s.R, s.G, s.B, ushort.MaxValue));
                AssertConversion(CreateRandom<Bgra64>(), Convert<Bgra64, Rgb48>, s => new Rgb48(s.R, s.G, s.B));

                // Pad before swapping red and blue on read. On write, select the two
                // stored components before dropping the other words.
                AssertConversion(
                    CreateRandom<Rg32>(),
                    Convert<Rg32, Bgra64>,
                    s => new Bgra64((ushort)s.PackedValue, (ushort)(s.PackedValue >> 16), 0, ushort.MaxValue));

                AssertConversion(CreateRandom<Bgra64>(), Convert<Bgra64, Rg32>, s => new Rg32(s.R | ((uint)s.G << 16)));

                // A change of storage order must preserve the stored RGB words even at zero alpha.
                Rgba64P[] associated = CreateRandom<Rgba64P>();
                associated[0] = associated[^1] = new Rgba64P(0x1234, 0x5678, 0x9ABC, 0);
                AssertConversion(associated, Convert<Rgba64P, Bgra64P>, s => new Bgra64P(s.R, s.G, s.B, s.A));
            }

            FeatureTestRunner.RunWithHwIntrinsicsFeature(RunTest, AllWidths);
        }

        /// <summary>
        /// The 8-bit to 16-bit scale gives the value of <see cref="ColorNumerics.From8BitTo16Bit(byte)"/> for each byte,
        /// also when the source is the last half of the destination storage, as the bulk conversions use it.
        /// </summary>
        [Fact]
        public void ScaleUnorm8To16()
        {
            static void RunTest()
            {
                byte[] source = new byte[RandomPixelCount];
                new Random(RandomPixelCount).NextBytes(source);
                ushort[] expected = [.. source.Select(ColorNumerics.From8BitTo16Bit)];

                ushort[] separate = new ushort[source.Length];
                PixelConverter.ScaleUnorm8To16(source, separate);
                Assert.Equal(expected, separate);

                // The source bytes occupy the last half of the destination storage, and the scale writes all of it.
                ushort[] shared = new ushort[source.Length];
                Span<byte> storage = MemoryMarshal.AsBytes(shared.AsSpan());
                Span<byte> staged = storage[source.Length..];
                source.CopyTo(staged);
                PixelConverter.ScaleUnorm8To16(staged, shared);
                Assert.Equal(expected, shared);
            }

            FeatureTestRunner.RunWithHwIntrinsicsFeature(RunTest, AllWidths);
        }
    }
}
