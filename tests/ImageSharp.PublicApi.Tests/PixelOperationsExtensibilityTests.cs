// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.PixelFormats;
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
}
