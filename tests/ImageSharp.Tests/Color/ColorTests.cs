// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Tests;

public partial class ColorTests
{
    [Fact]
    public void WithAlpha()
    {
        Color c1 = Color.FromPixel(new Rgba32(111, 222, 55, 255));
        Color c2 = c1.WithAlpha(0.5f);

        Rgba32 expected = new(111, 222, 55, 128);

        Assert.Equal(expected, c2.ToPixel<Rgba32>());
        Assert.Equal(Color.White, Color.White.WithAlpha(1F));
        Color half = Color.FromNormalizedVector(new Vector4(0F, 0F, 0F, 0.5F));
        Assert.Equal(half, half.WithAlpha(0.5F));

        // Opacity changes must not clamp native RGB to the normalized range.
        RgbaVector wide = new() { R = 70000F, A = 1F };
        Color edited = Color.FromPixel(wide).WithAlpha(0.25F);
        Assert.Equal(70000F, edited.ToPixel<RgbaVector>().R);
        Assert.Equal(65504F, edited.ToNormalizedVector4().X);
    }

    /// <summary>
    /// A byte repeats four times when widened to 32 bits. A word repeats twice.
    /// The replacement alpha must retain its own precision.
    /// </summary>
    [Fact]
    public void ToPixelPreservesUnsignedComponents()
    {
        Color first = Color.FromPixel(new Rgba32(1, 2, 3, 4));
        Color second = Color.FromPixel(new Rgba64(1, 2, 3, 4));
        Color[] colors = [first, second, first.WithAlpha(0.5F)];
        Rgba128[] actual = new Rgba128[colors.Length];
        Color.ToPixel(colors, actual);

        Assert.Equal(new Rgba128(0x01010101, 0x02020202, 0x03030303, 0x04040404), actual[0]);
        Assert.Equal(new Rgba128(0x00010001, 0x00020002, 0x00030003, 0x00040004), actual[1]);
        Assert.Equal(new Rgba128(0x01010101, 0x02020202, 0x03030303, 0x80000000), actual[2]);
        Assert.Equal(actual[0], first.ToPixel<Rgba128>());
        Assert.Equal(actual[1], second.ToPixel<Rgba128>());

        // The float approximation to 1/255 rounds to the next 32-bit code.
        Color approximate = Color.FromNormalizedVector(first.ToNormalizedVector4());
        Assert.Equal(0x01010102U, approximate.ToPixel<Rgba128>().R);
        Assert.NotEqual(first, approximate);
        Assert.Equal(Color.White, Color.FromNormalizedVector(Vector4.One));

        Color nibble = Color.FromPixel(new Bgra4444(0xF100));
        Assert.Equal(0x11111111U, nibble.ToPixel<Rgba128>().R);
        Assert.Equal(Color.FromPixel(new Rgba32(17, 0, 0, 255)), nibble);

        // Red is 1/31. Green is 1/63. Round each fraction once at the final precision.
        Color fields = Color.FromPixel(new Bgr565(0x0820));
        Rgba128 wide = new(138547332, 68174084, 0, uint.MaxValue);
        Assert.Equal(wide, fields.ToPixel<Rgba128>());
        Assert.Equal(0x80000000U, fields.WithAlpha(0.5F).ToPixel<Rgba128>().A);

        // The exact word value is above the midpoint of the two nearest 10-bit codes.
        Color rg = Color.FromPixel(new Rg32(19763));
        Assert.Equal(0xC0000000U | 309U, rg.ToPixel<Rgba1010102>().PackedValue);

        // The same fraction occurs when a new alpha reduces the associated red range to 1023.
        Color associated = Color.FromPixel(new Rgba64P(19763, 0, 0, ushort.MaxValue));
        Assert.Equal(new Rgba64P(309, 0, 0, 1023), associated.WithAlpha(1023F / ushort.MaxValue).ToPixel<Rgba64P>());

        // The nearest even alpha at half opacity is zero for one bit and two for two bits.
        Color half = rg.WithAlpha(0.5F);
        Assert.Equal(0, half.ToPixel<Bgra5551>().PackedValue >> 15);
        Assert.Equal(0x80000000U | 309U, half.ToPixel<Rgba1010102>().PackedValue);

        Color wideHalf = Color.FromPixel(new Rgba128(0, 0, 0, 0)).WithAlpha(0.5F);
        Assert.Equal(0, wideHalf.ToPixel<Bgra5551>().PackedValue >> 15);
        Assert.NotEqual(Color.FromPixel(new Rgba128(0, 0, 0, 0x80000000)), wideHalf);
        Color replaced = Color.FromPixel(new Rgba128(0, 0, 0, uint.MaxValue)).WithAlpha(0.5F);
        Assert.Equal(wideHalf, replaced);
        Assert.Equal(wideHalf.GetHashCode(), replaced.GetHashCode());

        // Widening the source before computing luminance can change the rounded result.
        Rgb48 red = new(62627, 0, 0);
        L16 direct = PixelOperations<Rgb48>.Instance.To<L16>(Configuration.Default, red);
        Assert.Equal(direct, Color.FromPixel(red).ToPixel<L16>());

        Color[] palette = [rg, half, wideHalf];
        Bgra5551[] oneBit = new Bgra5551[palette.Length];
        Rgba1010102[] twoBits = new Rgba1010102[palette.Length];
        Color.ToPixel(palette, oneBit);
        Color.ToPixel(palette, twoBits);
        Assert.Equal(0, oneBit[1].PackedValue >> 15);
        Assert.Equal(0, oneBit[2].PackedValue >> 15);
        Assert.Equal(0x80000000U | 309U, twoBits[1].PackedValue);
    }

    /// <summary>
    /// Every 16-bit code must widen exactly through a color palette.
    /// </summary>
    [Fact]
    public void ToPixelWidensEveryWordExactly()
    {
        // An odd row length exercises complete vector groups and a remainder.
        Rgba64[] pixels = new Rgba64[257];
        Color[] colors = new Color[pixels.Length];
        Rgba128[] result = new Rgba128[pixels.Length];
        for (int start = 0; start <= ushort.MaxValue; start += pixels.Length)
        {
            int count = Math.Min(pixels.Length, ushort.MaxValue + 1 - start);
            for (int i = 0; i < count; i++)
            {
                ushort code = (ushort)(start + i);
                pixels[i] = new Rgba64(code, 0, ushort.MaxValue, code);
            }

            Color.FromPixel(pixels.AsSpan(0, count), colors);
            Color.ToPixel(colors.AsSpan(0, count), result);

            for (int i = 0; i < count; i++)
            {
                uint code = (uint)(start + i);
                uint repeated = (code << 16) | code;
                Rgba128 expected = new(repeated, 0, uint.MaxValue, repeated);
                Assert.Equal(expected, result[i]);
                Assert.Equal(expected, colors[i].ToPixel<Rgba128>());
            }
        }
    }

    [Fact]
    public void WithAlphaPreservesAssociatedRepresentation()
    {
        Color color = Color.FromPixel(new Rgba32P(64, 32, 16, 128));

        // Act:
        Color actual = color.WithAlpha(64F / 255F);

        // Assert:
        Assert.Equal(PixelAlphaRepresentation.Associated, actual.AlphaRepresentation);
        Assert.Equal(new Rgba32P(32, 16, 8, 64), actual.ToPixel<Rgba32P>());
        Assert.Equal(new Rgba32(128, 64, 32, 64), actual.ToPixel<Rgba32>());

        // A custom format can retain the original pixel and use the default alpha conversion.
        Color custom = Color.FromPixel(new ScaledRgbaVectorP(new Vector4(0.25F, 0.125F, 0F, 0.5F)));
        Color transparent = custom.WithAlpha(0F);
        Assert.Equal(PixelAlphaRepresentation.Associated, transparent.AlphaRepresentation);
        Assert.Equal(new Vector4(0.5F, 0.25F, 0F, 0F), transparent.ToNormalizedVector4(PixelAlphaRepresentation.Unassociated));
        Assert.NotEqual(color.WithAlpha(0F), Color.FromPixel(new Rgba32P(0, 0, 0, 128)).WithAlpha(0F));
    }

    [Fact]
    public void ToHexConvertsAssociatedRepresentation()
    {
        Color color = Color.FromPixel(new Rgba32P(64, 32, 16, 128));

        Assert.Equal("80402080", color.ToHex());
    }

    [Fact]
    public void ToNormalizedVector4ConvertsUnassociatedToAssociated()
    {
        Color color = Color.FromNormalizedVector(new Vector4(1F, 0.5F, 0.25F, 0.5F));

        Vector4 actual = color.ToNormalizedVector4(PixelAlphaRepresentation.Associated);

        Assert.Equal(new Vector4(0.5F, 0.25F, 0.125F, 0.5F), actual);
    }

    [Fact]
    public void ToNormalizedVector4ConvertsAssociatedToUnassociated()
    {
        Color color = Color.FromNormalizedVector(new Vector4(0.5F, 0.25F, 0.125F, 0.5F), PixelAlphaRepresentation.Associated);

        Vector4 actual = color.ToNormalizedVector4(PixelAlphaRepresentation.Unassociated);

        Assert.Equal(new Vector4(1F, 0.5F, 0.25F, 0.5F), actual);
    }

    /// <summary>
    /// Floating-point pixel conversion retains HDR RGB while bounding opacity to [0,1].
    /// </summary>
    [Fact]
    public void FloatColorsPreserveValuesOutsideUnitInterval()
    {
        Vector4 input = new(2F, -1F, 0.5F, 2F);
        Vector4 expected = new(2F, -1F, 0.5F, 1F);

        // RGB uses the floating-point storage range; opacity remains bounded even when RGB exceeds one.
        Color scalar = Color.FromNormalizedVector(input);
        Assert.Equal(
            expected,
            PixelOperations<RgbaVector>.Instance.ToVector4(
                Configuration.Default,
                scalar.ToPixel<RgbaVector>(),
                PixelVectorRepresentation.UnassociatedNormalized));

        Vector4[] sources = [input];
        Color[] colors = new Color[sources.Length];
        RgbaVector[] pixels = new RgbaVector[sources.Length];

        Color.FromNormalizedVector(sources.AsSpan(), colors.AsSpan());
        Color.ToPixel(colors.AsSpan(), pixels.AsSpan());

        Assert.Equal(
            expected,
            PixelOperations<RgbaVector>.Instance.ToVector4(Configuration.Default, pixels[0], PixelVectorRepresentation.UnassociatedNormalized));
    }

    /// <summary>
    /// Checks that the source format controls conversion when two values have the same float representation.
    /// </summary>
    [Fact]
    public void FromPixel_PreservesCustomPixelPrecision()
    {
        RgbaDouble[] pixels = [new(0.5, 0.25, 2), new(double.BitIncrement(0.5), 0.25, 2)];
        Color[] colors = new Color[pixels.Length];
        RgbaDouble[] result = new RgbaDouble[pixels.Length];

        Color.FromPixel(pixels, colors);
        Color.ToPixel(colors, result);

        Assert.Equal(pixels, result);
        Assert.NotEqual(colors[0], colors[1]);
        Assert.Equal(new RgbaDouble(pixels[1].R, 0.25, 2, 0.5), colors[1].WithAlpha(0.5F).ToPixel<RgbaDouble>());
        Assert.NotEqual(colors[0].WithAlpha(0.5F), colors[1].WithAlpha(0.5F));

        // One double fits in the inline storage. Its least significant bit must still affect equality.
        Color first = Color.FromPixel(new LuminanceDouble(0.5));
        Color second = Color.FromPixel(new LuminanceDouble(double.BitIncrement(0.5)));
        Assert.NotEqual(first, second);
        Assert.Equal(new LuminanceDouble(double.BitIncrement(0.5)), second.ToPixel<LuminanceDouble>());

        // Both doubles round to the same float. They cannot both equal the same palette key.
        Color rounded = Color.FromNormalizedVector(colors[0].ToNormalizedVector4());
        Assert.NotEqual(colors[0], rounded);
        Assert.NotEqual(colors[1], rounded);
    }

    [Fact]
    public void EqualityDoesNotDependOnInternalAssociationStorage()
    {
        Color fromPixel = Color.FromPixel(new Rgba32P(64, 32, 16, 128));
        Color fromVector = Color.FromNormalizedVector(fromPixel.ToNormalizedVector4(), PixelAlphaRepresentation.Associated);

        Assert.Equal(fromPixel, fromVector);
        Assert.Equal(fromPixel.GetHashCode(), fromVector.GetHashCode());

        // Normalized alpha is one for both float inputs. The pixel copy still preserves the stored value.
        Color opaque = Color.FromPixel(new RgbaVector { A = 1F });
        Color extended = Color.FromPixel(new RgbaVector { A = 2F });
        Assert.Equal(Color.Black, opaque);
        Assert.Equal(Color.Black, extended);
        Assert.Equal(opaque, extended);
        Assert.Equal(opaque.GetHashCode(), extended.GetHashCode());
        Assert.Equal(2F, extended.ToPixel<RgbaVector>().A);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Equality_WhenTrue(bool highPrecision)
    {
        Color c1 = Color.FromPixel(new Rgba64(100, 2000, 3000, 40000));
        Color c2 = Color.FromPixel(new Rgba64(100, 2000, 3000, 40000));

        if (highPrecision)
        {
            c1 = Color.FromPixel(c1.ToPixel<RgbaDouble>());
            c2 = Color.FromPixel(c2.ToPixel<RgbaDouble>());
        }

        Assert.True(c1.Equals(c2));
        Assert.True(c1 == c2);
        Assert.False(c1 != c2);
        Assert.Equal(c1.GetHashCode(), c2.GetHashCode());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Equality_WhenFalse(bool highPrecision)
    {
        Color c1 = Color.FromPixel(new Rgba64(100, 2000, 3000, 40000));
        Color c2 = Color.FromPixel(new Rgba64(101, 2000, 3000, 40000));
        Color c3 = Color.FromPixel(new Rgba64(100, 2000, 3000, 40001));

        if (highPrecision)
        {
            c1 = Color.FromPixel(c1.ToPixel<RgbaDouble>());
            c2 = Color.FromPixel(c2.ToPixel<RgbaDouble>());
            c3 = Color.FromPixel(c3.ToPixel<RgbaDouble>());
        }

        Assert.False(c1.Equals(c2));
        Assert.False(c2.Equals(c3));
        Assert.False(c3.Equals(c1));

        Assert.False(c1 == c2);
        Assert.True(c1 != c2);

        Assert.False(c1.Equals(null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ToHexRgba(bool highPrecision)
    {
        const string expected = "AABBCCDD";
        Color color = Color.ParseHex(expected);

        if (highPrecision)
        {
            color = Color.FromPixel(color.ToPixel<RgbaDouble>());
        }

        string actual = color.ToHex();
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ToHexArgb(bool highPrecision)
    {
        const string expected = "AABBCCDD";
        Color color = Color.ParseHex(expected, ColorHexFormat.Argb);

        if (highPrecision)
        {
            color = Color.FromPixel(color.ToPixel<RgbaDouble>());
        }

        string actual = color.ToHex(ColorHexFormat.Argb);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void WebSafePalette_IsCorrect()
    {
        Rgba32[] actualPalette = [.. Color.WebSafePalette.ToArray().Select(c => c.ToPixel<Rgba32>())];

        for (int i = 0; i < ReferencePalette.WebSafeColors.Length; i++)
        {
            Assert.Equal(ReferencePalette.WebSafeColors[i].ToPixel<Rgba32>(), actualPalette[i]);
        }
    }

    [Fact]
    public void WernerPalette_IsCorrect()
    {
        Rgba32[] actualPalette = [.. Color.WernerPalette.ToArray().Select(c => c.ToPixel<Rgba32>())];

        for (int i = 0; i < ReferencePalette.WernerColors.Length; i++)
        {
            Assert.Equal(ReferencePalette.WernerColors[i].ToPixel<Rgba32>(), actualPalette[i]);
        }
    }

    public class FromHexRgba
    {
        [Fact]
        public void ShortHex()
        {
            Assert.Equal(new Rgb24(255, 255, 255), Color.ParseHex("#fff").ToPixel<Rgb24>());
            Assert.Equal(new Rgb24(255, 255, 255), Color.ParseHex("fff").ToPixel<Rgb24>());
            Assert.Equal(new Rgba32(0, 0, 0, 255), Color.ParseHex("000f").ToPixel<Rgba32>());
        }

        [Fact]
        public void TryShortHex()
        {
            Assert.True(Color.TryParseHex("#fff", out Color actual));
            Assert.Equal(new Rgb24(255, 255, 255), actual.ToPixel<Rgb24>());

            Assert.True(Color.TryParseHex("fff", out actual));
            Assert.Equal(new Rgb24(255, 255, 255), actual.ToPixel<Rgb24>());

            Assert.True(Color.TryParseHex("000f", out actual));
            Assert.Equal(new Rgba32(0, 0, 0, 255), actual.ToPixel<Rgba32>());
        }

        [Fact]
        public void LongHex()
        {
            Assert.Equal(new Rgba32(255, 255, 255, 0), Color.ParseHex("#FFFFFF00").ToPixel<Rgba32>());
            Assert.Equal(new Rgba32(255, 255, 255, 128), Color.ParseHex("#FFFFFF80").ToPixel<Rgba32>());
        }

        [Fact]
        public void TryLongHex()
        {
            Assert.True(Color.TryParseHex("#FFFFFF00", out Color actual));
            Assert.Equal(new Rgba32(255, 255, 255, 0), actual.ToPixel<Rgba32>());

            Assert.True(Color.TryParseHex("#FFFFFF80", out actual));
            Assert.Equal(new Rgba32(255, 255, 255, 128), actual.ToPixel<Rgba32>());
        }

        [Fact]
        public void LeadingPoundIsOptional()
        {
            Assert.Equal(new Rgb24(0, 128, 128), Color.ParseHex("#008080").ToPixel<Rgb24>());
            Assert.Equal(new Rgb24(0, 128, 128), Color.ParseHex("008080").ToPixel<Rgb24>());
        }

        [Fact]
        public void ThrowsOnEmpty() => Assert.Throws<ArgumentException>(() => Color.ParseHex(string.Empty));

        [Fact]
        public void ThrowsOnInvalid() => Assert.Throws<ArgumentException>(() => Color.ParseHex("!"));

        [Fact]
        public void ThrowsOnNull() => Assert.Throws<ArgumentNullException>(() => Color.ParseHex(null));

        [Fact]
        public void FalseOnEmpty() => Assert.False(Color.TryParseHex(string.Empty, out Color _));

        [Fact]
        public void FalseOnInvalid() => Assert.False(Color.TryParseHex("!", out Color _));

        [Fact]
        public void FalseOnNull() => Assert.False(Color.TryParseHex(null, out Color _));
    }

    public class FromHexArgb
    {
        [Fact]
        public void ShortHex()
        {
            Assert.Equal(new Rgb24(255, 255, 255), Color.ParseHex("#fff", ColorHexFormat.Argb).ToPixel<Rgb24>());
            Assert.Equal(new Rgb24(255, 255, 255), Color.ParseHex("fff", ColorHexFormat.Argb).ToPixel<Rgb24>());
            Assert.Equal(new Argb32(0, 0, 255, 0), Color.ParseHex("000f", ColorHexFormat.Argb).ToPixel<Argb32>());
        }

        [Fact]
        public void TryShortHex()
        {
            Assert.True(Color.TryParseHex("#fff", out Color actual, ColorHexFormat.Argb));
            Assert.Equal(new Rgb24(255, 255, 255), actual.ToPixel<Rgb24>());

            Assert.True(Color.TryParseHex("fff", out actual, ColorHexFormat.Argb));
            Assert.Equal(new Rgb24(255, 255, 255), actual.ToPixel<Rgb24>());

            Assert.True(Color.TryParseHex("000f", out actual, ColorHexFormat.Argb));
            Assert.Equal(new Argb32(0, 0, 255, 0), actual.ToPixel<Argb32>());
        }

        [Fact]
        public void LongHex()
        {
            Assert.Equal(new Argb32(255, 255, 255, 0), Color.ParseHex("#00FFFFFF", ColorHexFormat.Argb).ToPixel<Argb32>());
            Assert.Equal(new Argb32(255, 255, 255, 128), Color.ParseHex("#80FFFFFF", ColorHexFormat.Argb).ToPixel<Argb32>());
        }

        [Fact]
        public void TryLongHex()
        {
            Assert.True(Color.TryParseHex("#00FFFFFF", out Color actual, ColorHexFormat.Argb));
            Assert.Equal(new Argb32(255, 255, 255, 0), actual.ToPixel<Argb32>());

            Assert.True(Color.TryParseHex("#80FFFFFF", out actual, ColorHexFormat.Argb));
            Assert.Equal(new Argb32(255, 255, 255, 128), actual.ToPixel<Argb32>());
        }

        [Fact]
        public void LeadingPoundIsOptional()
        {
            Assert.Equal(new Rgb24(0, 128, 128), Color.ParseHex("#008080", ColorHexFormat.Argb).ToPixel<Rgb24>());
            Assert.Equal(new Rgb24(0, 128, 128), Color.ParseHex("008080", ColorHexFormat.Argb).ToPixel<Rgb24>());
        }

        [Fact]
        public void ThrowsOnEmpty() => Assert.Throws<ArgumentException>(() => Color.ParseHex(string.Empty, ColorHexFormat.Argb));

        [Fact]
        public void ThrowsOnInvalid() => Assert.Throws<ArgumentException>(() => Color.ParseHex("!", ColorHexFormat.Argb));

        [Fact]
        public void ThrowsOnNull() => Assert.Throws<ArgumentNullException>(() => Color.ParseHex(null, ColorHexFormat.Argb));

        [Fact]
        public void FalseOnEmpty() => Assert.False(Color.TryParseHex(string.Empty, out Color _, ColorHexFormat.Argb));

        [Fact]
        public void FalseOnInvalid() => Assert.False(Color.TryParseHex("!", out Color _, ColorHexFormat.Argb));

        [Fact]
        public void FalseOnNull() => Assert.False(Color.TryParseHex(null, out Color _, ColorHexFormat.Argb));
    }

    public class FromString
    {
        [Fact]
        public void ColorNames()
        {
            foreach (string name in ReferencePalette.ColorNames.Keys)
            {
                Rgba32 expected = ReferencePalette.ColorNames[name].ToPixel<Rgba32>();
                Assert.Equal(expected, Color.Parse(name).ToPixel<Rgba32>());
                Assert.Equal(expected, Color.Parse(name.ToLowerInvariant()).ToPixel<Rgba32>());
                Assert.Equal(expected, Color.Parse(ReferencePalette.ColorNames[name].ToHex()).ToPixel<Rgba32>());
            }
        }

        [Fact]
        public void TryColorNames()
        {
            foreach (string name in ReferencePalette.ColorNames.Keys)
            {
                Rgba32 expected = ReferencePalette.ColorNames[name].ToPixel<Rgba32>();

                Assert.True(Color.TryParse(name, out Color actual));
                Assert.Equal(expected, actual.ToPixel<Rgba32>());

                Assert.True(Color.TryParse(name.ToLowerInvariant(), out actual));
                Assert.Equal(expected, actual.ToPixel<Rgba32>());

                Assert.True(Color.TryParse(ReferencePalette.ColorNames[name].ToHex(), out actual));
                Assert.Equal(expected, actual.ToPixel<Rgba32>());
            }
        }

        [Fact]
        public void ThrowsOnEmpty() => Assert.Throws<ArgumentException>(() => Color.Parse(string.Empty));

        [Fact]
        public void ThrowsOnInvalid() => Assert.Throws<ArgumentException>(() => Color.Parse("!"));

        [Fact]
        public void ThrowsOnNull() => Assert.Throws<ArgumentNullException>(() => Color.Parse(null));

        [Fact]
        public void FalseOnEmpty() => Assert.False(Color.TryParse(string.Empty, out Color _));

        [Fact]
        public void FalseOnInvalid() => Assert.False(Color.TryParse("!", out Color _));

        [Fact]
        public void FalseOnNull() => Assert.False(Color.TryParse(null, out Color _));
    }

    /// <summary>
    /// Stores a single component with more precision than a normalized float.
    /// </summary>
    /// <param name="value">The original luminance.</param>
    private readonly struct LuminanceDouble(double value) : IPixel<LuminanceDouble>
    {
        private readonly double luminance = value;

        /// <inheritdoc />
        public static PixelTypeInfo GetPixelTypeInfo()
            => PixelTypeInfo.Create<LuminanceDouble>(
                PixelComponentInfo.Create<LuminanceDouble>((PixelColorType.Luminance, 64)),
                PixelColorType.Luminance,
                PixelColorRange.Sdr,
                PixelAlphaRepresentation.None);

        /// <inheritdoc />
        public static PixelOperations<LuminanceDouble> CreatePixelOperations() => new Operations();

        /// <inheritdoc />
        public bool Equals(LuminanceDouble other) => this.luminance.Equals(other.luminance);

        /// <inheritdoc />
        public override bool Equals(object obj) => obj is LuminanceDouble other && this.Equals(other);

        /// <inheritdoc />
        public override int GetHashCode() => this.luminance.GetHashCode();

        /// <summary>
        /// Converts the stored luminance to and from gray pixels.
        /// </summary>
        private sealed class Operations : PixelOperations<LuminanceDouble>
        {
            /// <inheritdoc />
            protected override Vector4 Unpack(LuminanceDouble source) => new(new Vector3((float)source.luminance), 1F);

            /// <inheritdoc />
            protected override LuminanceDouble Pack(Vector4 source) => new(source.X);
        }
    }
}
