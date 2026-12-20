// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing.Processors.Quantization;

namespace SixLabors.ImageSharp.Processing.Processors.Dithering;

/// <summary>
/// An ordered dithering matrix with equal sides of arbitrary length
/// </summary>
public readonly partial struct OrderedDither : IDither, IEquatable<OrderedDither>, IEquatable<IDither>
{
    private readonly DenseMatrix<float> thresholdMatrix;
    private readonly int modulusX;
    private readonly int modulusY;

    /// <summary>
    /// Initializes a new instance of the <see cref="OrderedDither"/> struct.
    /// </summary>
    /// <param name="length">The side length of the matrix, from 1 to 4,096.</param>
    /// <exception cref="ArgumentOutOfRangeException">The side length is outside the supported range.</exception>
    [MethodImpl(InliningOptions.ShortMethod)]
    public OrderedDither(uint length)
    {
        // A float represents every integer rank through 2^24. Larger matrices lose distinct thresholds.
        Guard.MustBeBetweenOrEqualTo(length, 1U, 4096U, nameof(length));

        DenseMatrix<uint> ditherMatrix = OrderedDitherFactory.CreateDitherMatrix(length);

        // Create a new matrix to run against, that pre-thresholds the values.
        // We don't want to adjust the original matrix generation code as that
        // creates known, easy to test values.
        // https://en.wikipedia.org/wiki/Ordered_dithering#Algorithm
        DenseMatrix<float> thresholdMatrix = new((int)length);
        float m2 = length * length;
        for (int y = 0; y < length; y++)
        {
            for (int x = 0; x < length; x++)
            {
                thresholdMatrix[y, x] = ((ditherMatrix[y, x] + 1) / m2) - .5F;
            }
        }

        this.modulusX = ditherMatrix.Columns;
        this.modulusY = ditherMatrix.Rows;
        this.thresholdMatrix = thresholdMatrix;
    }

    /// <summary>
    /// Compares the two <see cref="OrderedDither"/> instances to determine whether they are equal.
    /// </summary>
    /// <param name="left">The first source instance.</param>
    /// <param name="right">The second source instance.</param>
    /// <returns>The <see cref="bool"/>.</returns>
    public static bool operator ==(IDither left, OrderedDither right)
        => right == left;

    /// <summary>
    /// Compares the two <see cref="OrderedDither"/> instances to determine whether they are unequal.
    /// </summary>
    /// <param name="left">The first source instance.</param>
    /// <param name="right">The second source instance.</param>
    /// <returns>The <see cref="bool"/>.</returns>
    public static bool operator !=(IDither left, OrderedDither right)
        => !(right == left);

    /// <summary>
    /// Compares the two <see cref="OrderedDither"/> instances to determine whether they are equal.
    /// </summary>
    /// <param name="left">The first source instance.</param>
    /// <param name="right">The second source instance.</param>
    /// <returns>The <see cref="bool"/>.</returns>
    public static bool operator ==(OrderedDither left, IDither right)
        => left.Equals(right);

    /// <summary>
    /// Compares the two <see cref="OrderedDither"/> instances to determine whether they are unequal.
    /// </summary>
    /// <param name="left">The first source instance.</param>
    /// <param name="right">The second source instance.</param>
    /// <returns>The <see cref="bool"/>.</returns>
    public static bool operator !=(OrderedDither left, IDither right)
        => !(left == right);

    /// <summary>
    /// Compares the two <see cref="OrderedDither"/> instances to determine whether they are equal.
    /// </summary>
    /// <param name="left">The first source instance.</param>
    /// <param name="right">The second source instance.</param>
    /// <returns>The <see cref="bool"/>.</returns>
    public static bool operator ==(OrderedDither left, OrderedDither right)
        => left.Equals(right);

    /// <summary>
    /// Compares the two <see cref="OrderedDither"/> instances to determine whether they are unequal.
    /// </summary>
    /// <param name="left">The first source instance.</param>
    /// <param name="right">The second source instance.</param>
    /// <returns>The <see cref="bool"/>.</returns>
    public static bool operator !=(OrderedDither left, OrderedDither right)
        => !(left == right);

    /// <inheritdoc/>
    [MethodImpl(InliningOptions.ShortMethod)]
    public void ApplyQuantizationDither<TFrameQuantizer, TPixel>(
        ref TFrameQuantizer quantizer,
        ImageFrame<TPixel> source,
        IndexedImageFrame<TPixel> destination,
        Rectangle bounds)
        where TFrameQuantizer : struct, IQuantizer<TPixel>
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (this == default)
        {
            ThrowDefaultInstance();
        }

        int spread = CalculatePaletteSpread(destination.Palette.Length);
        float scale = quantizer.Options.DitherScale;
        Configuration configuration = quantizer.Configuration;
        Buffer2D<TPixel> sourceBuffer = source.PixelBuffer;

        for (int y = bounds.Top; y < bounds.Bottom; y++)
        {
            ReadOnlySpan<TPixel> sourceRow = sourceBuffer.DangerousGetRowSpan(y).Slice(bounds.X, bounds.Width);
            Span<byte> destRow = destination.GetWritablePixelRowSpanUnsafe(y - bounds.Y)[..sourceRow.Length];

            for (int x = 0; x < sourceRow.Length; x++)
            {
                TPixel dithered = this.Dither(configuration, sourceRow[x], x, y, spread, scale);
                destRow[x] = quantizer.GetQuantizedColor(dithered, out TPixel _);
            }
        }
    }

    /// <inheritdoc/>
    [MethodImpl(InliningOptions.ShortMethod)]
    public void ApplyPaletteDither<TPaletteDitherImageProcessor, TPixel>(
        in TPaletteDitherImageProcessor processor,
        ImageFrame<TPixel> source,
        Rectangle bounds)
        where TPaletteDitherImageProcessor : struct, IPaletteDitherImageProcessor<TPixel>
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (this == default)
        {
            ThrowDefaultInstance();
        }

        int spread = CalculatePaletteSpread(processor.Palette.Length);
        float scale = processor.DitherScale;
        Configuration configuration = processor.Configuration;
        Buffer2D<TPixel> sourceBuffer = source.PixelBuffer;

        for (int y = bounds.Top; y < bounds.Bottom; y++)
        {
            Span<TPixel> row = sourceBuffer.DangerousGetRowSpan(y).Slice(bounds.X, bounds.Width);

            for (int x = 0; x < row.Length; x++)
            {
                ref TPixel sourcePixel = ref row[x];
                TPixel dithered = this.Dither(configuration, sourcePixel, x, y, spread, scale);
                sourcePixel = processor.GetPaletteColor(dithered);
            }
        }
    }

    // Spread assumes an even colorspace distribution and precision.
    // TODO: Cubed root is currently used to represent 3 color channels
    // but we should introduce something to PixelTypeInfo.
    // https://bisqwit.iki.fi/story/howto/dither/jy/
    // https://en.wikipedia.org/wiki/Ordered_dithering#Algorithm
    internal static int CalculatePaletteSpread(int colors)
        => (int)(255 / MathF.Max(1F, Numerics.Cbrt(colors) - 1F));

    /// <summary>
    /// Applies the threshold matrix to a pixel before palette selection.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="configuration">The configuration of the quantizer or palette processor.</param>
    /// <param name="source">The source color.</param>
    /// <param name="x">The horizontal position.</param>
    /// <param name="y">The vertical position.</param>
    /// <param name="spread">The estimated distance between palette colors in byte values.</param>
    /// <param name="scale">The strength of the dither.</param>
    /// <returns>The color to match against the palette.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    internal TPixel Dither<TPixel>(
        Configuration configuration,
        TPixel source,
        int x,
        int y,
        int spread,
        float scale)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // The threshold and palette spread use byte units. The adjustment applies to all four stored channels.
        PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;
        Rgba32 rgba = operations.To<Rgba32>(configuration, source);

        // If the byte alpha is zero, pass the original pixel to the palette lookup.
        // This prevents the threshold from increasing its opacity.
        if (rgba.A == 0)
        {
            return source;
        }

        Unsafe.SkipInit(out Rgba32 attempt);

        float factor = spread * this.thresholdMatrix[y % this.modulusY, x % this.modulusX] * scale;

        attempt.R = (byte)ColorNumerics.ClampToFinite(rgba.R + factor, byte.MinValue, byte.MaxValue);
        attempt.G = (byte)ColorNumerics.ClampToFinite(rgba.G + factor, byte.MinValue, byte.MaxValue);
        attempt.B = (byte)ColorNumerics.ClampToFinite(rgba.B + factor, byte.MinValue, byte.MaxValue);
        attempt.A = (byte)ColorNumerics.ClampToFinite(rgba.A + factor, byte.MinValue, byte.MaxValue);

        return operations.From(configuration, attempt);
    }

    /// <inheritdoc/>
    public override bool Equals(object? obj)
        => obj is OrderedDither dither && this.Equals(dither);

    /// <inheritdoc/>
    [MethodImpl(InliningOptions.ShortMethod)]
    public bool Equals(OrderedDither other)
        => this.thresholdMatrix.Equals(other.thresholdMatrix) && this.modulusX == other.modulusX && this.modulusY == other.modulusY;

    /// <inheritdoc/>
    public bool Equals(IDither? other)
        => this.Equals((object?)other);

    /// <inheritdoc/>
    [MethodImpl(InliningOptions.ShortMethod)]
    public override int GetHashCode()
        => HashCode.Combine(this.thresholdMatrix, this.modulusX, this.modulusY);

    [MethodImpl(InliningOptions.ColdPath)]
    private static void ThrowDefaultInstance()
        => throw new ImageProcessingException("Cannot use the default value type instance to dither.");
}
