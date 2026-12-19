// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing.Processors.Quantization;

namespace SixLabors.ImageSharp.Processing.Processors.Dithering;

/// <summary>
/// An error diffusion dithering implementation.
/// <see href="http://www.efg2.com/Lab/Library/ImageProcessing/DHALF.TXT"/>
/// </summary>
public readonly partial struct ErrorDither : IDither, IEquatable<ErrorDither>, IEquatable<IDither>
{
    private readonly int offset;
    private readonly DenseMatrix<float> matrix;

    /// <summary>
    /// Initializes a new instance of the <see cref="ErrorDither"/> struct.
    /// </summary>
    /// <param name="matrix">The diffusion matrix.</param>
    /// <param name="offset">The starting offset within the matrix.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public ErrorDither(in DenseMatrix<float> matrix, int offset)
    {
        Guard.MustBeGreaterThan(offset, 0, nameof(offset));

        this.matrix = matrix;
        this.offset = offset;
    }

    /// <summary>
    /// Compares the two <see cref="ErrorDither"/> instances to determine whether they are equal.
    /// </summary>
    /// <param name="left">The first source instance.</param>
    /// <param name="right">The second source instance.</param>
    /// <returns>The <see cref="bool"/>.</returns>
    public static bool operator ==(IDither left, ErrorDither right)
        => right == left;

    /// <summary>
    /// Compares the two <see cref="ErrorDither"/> instances to determine whether they are unequal.
    /// </summary>
    /// <param name="left">The first source instance.</param>
    /// <param name="right">The second source instance.</param>
    /// <returns>The <see cref="bool"/>.</returns>
    public static bool operator !=(IDither left, ErrorDither right)
        => !(right == left);

    /// <summary>
    /// Compares the two <see cref="ErrorDither"/> instances to determine whether they are equal.
    /// </summary>
    /// <param name="left">The first source instance.</param>
    /// <param name="right">The second source instance.</param>
    /// <returns>The <see cref="bool"/>.</returns>
    public static bool operator ==(ErrorDither left, IDither right)
        => left.Equals(right);

    /// <summary>
    /// Compares the two <see cref="ErrorDither"/> instances to determine whether they are unequal.
    /// </summary>
    /// <param name="left">The first source instance.</param>
    /// <param name="right">The second source instance.</param>
    /// <returns>The <see cref="bool"/>.</returns>
    public static bool operator !=(ErrorDither left, IDither right)
        => !(left == right);

    /// <summary>
    /// Compares the two <see cref="ErrorDither"/> instances to determine whether they are equal.
    /// </summary>
    /// <param name="left">The first source instance.</param>
    /// <param name="right">The second source instance.</param>
    /// <returns>The <see cref="bool"/>.</returns>
    public static bool operator ==(ErrorDither left, ErrorDither right)
        => left.Equals(right);

    /// <summary>
    /// Compares the two <see cref="ErrorDither"/> instances to determine whether they are unequal.
    /// </summary>
    /// <param name="left">The first source instance.</param>
    /// <param name="right">The second source instance.</param>
    /// <returns>The <see cref="bool"/>.</returns>
    public static bool operator !=(ErrorDither left, ErrorDither right)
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

        int offsetY = bounds.Top;
        int offsetX = bounds.Left;
        float scale = quantizer.Options.DitherScale;
        Configuration configuration = quantizer.Configuration;
        bool compand = configuration.Compand;
        Buffer2D<TPixel> sourceBuffer = source.PixelBuffer;

        for (int y = 0; y < destination.Height; y++)
        {
            ReadOnlySpan<TPixel> sourceRow = sourceBuffer.DangerousGetRowSpan(y + offsetY);
            Span<byte> destinationRow = destination.GetWritablePixelRowSpanUnsafe(y);

            for (int x = 0; x < destinationRow.Length; x++)
            {
                TPixel sourcePixel = sourceRow[x + offsetX];
                destinationRow[x] = quantizer.GetQuantizedColor(sourcePixel, out TPixel transformed);

                // The index buffer starts at (0, 0). The diffusion matrix and its bounds use frame coordinates.
                // Add both offsets so that a cropped region distributes the error to its own neighbors.
                this.Dither(configuration, compand, source, bounds, sourcePixel, transformed, x + offsetX, y + offsetY, scale);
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

        Buffer2D<TPixel> sourceBuffer = source.PixelBuffer;
        float scale = processor.DitherScale;
        Configuration configuration = processor.Configuration;
        bool compand = configuration.Compand;

        for (int y = bounds.Top; y < bounds.Bottom; y++)
        {
            ref TPixel sourceRowRef = ref MemoryMarshal.GetReference(sourceBuffer.DangerousGetRowSpan(y));
            for (int x = bounds.Left; x < bounds.Right; x++)
            {
                ref TPixel sourcePixel = ref Unsafe.Add(ref sourceRowRef, (uint)x);
                TPixel transformed = Unsafe.AsRef(in processor).GetPaletteColor(sourcePixel);
                this.Dither(configuration, compand, source, bounds, sourcePixel, transformed, x, y, scale);
                sourcePixel = transformed;
            }
        }
    }

    /// <summary>
    /// Distributes the color error to neighboring pixels in the working color space of the caller.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="configuration">The configuration of the quantizer or palette processor.</param>
    /// <param name="compand">Whether to diffuse the error in linear RGB.</param>
    /// <param name="image">The frame that receives the error.</param>
    /// <param name="bounds">The region to dither.</param>
    /// <param name="source">The source color.</param>
    /// <param name="transformed">The selected palette color.</param>
    /// <param name="x">The source column in frame coordinates.</param>
    /// <param name="y">The source row in frame coordinates.</param>
    /// <param name="scale">The fraction of the error to distribute.</param>
    /// <returns>The unchanged value of <paramref name="transformed"/>.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    internal TPixel Dither<TPixel>(
        Configuration configuration,
        bool compand,
        ImageFrame<TPixel> image,
        Rectangle bounds,
        TPixel source,
        TPixel transformed,
        int x,
        int y,
        float scale)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // An exact match contributes no error to the next pixels.
        if (source.Equals(transformed))
        {
            return transformed;
        }

        // Both colors need the same RGB space. Straight RGB keeps the color difference independent of opacity.
        // The error vector carries the alpha difference in its fourth component.
        PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;
        Vector4 sourceVector = operations.ToVector4Core(configuration, source, PixelVectorRepresentation.UnassociatedNormalized, compand);
        Vector4 transformedVector = operations.ToVector4Core(configuration, transformed, PixelVectorRepresentation.UnassociatedNormalized, compand);
        Vector4 error = (sourceVector - transformedVector) * scale;

        int offset = this.offset;
        DenseMatrix<float> matrix = this.matrix;
        Buffer2D<TPixel> imageBuffer = image.PixelBuffer;

        // The matrix starts on the current row. The bounds exclude neighbors outside the source region.
        for (int row = 0, targetY = y; row < matrix.Rows; row++, targetY++)
        {
            if (targetY >= bounds.Bottom)
            {
                continue;
            }

            Span<TPixel> rowSpan = imageBuffer.DangerousGetRowSpan(targetY);

            for (int col = 0; col < matrix.Columns; col++)
            {
                int targetX = x + (col - offset);
                if (targetX < bounds.Left || targetX >= bounds.Right)
                {
                    continue;
                }

                float coefficient = matrix[row, col];
                if (coefficient == 0)
                {
                    continue;
                }

                ref TPixel pixel = ref rowSpan[targetX];
                Vector4 result = operations.ToVector4Core(configuration, pixel, PixelVectorRepresentation.UnassociatedNormalized, compand);

                // A change to a transparent pixel can make it match an opaque palette entry.
                // Keep the exact transparent color for the next palette lookup.
                if (result.W <= 0)
                {
                    continue;
                }

                result += error * coefficient;
                pixel = operations.FromVector4Core(configuration, result, PixelVectorRepresentation.UnassociatedNormalized, compand);
            }
        }

        return transformed;
    }

    /// <inheritdoc/>
    public override bool Equals(object? obj)
        => obj is ErrorDither dither && this.Equals(dither);

    /// <inheritdoc/>
    public bool Equals(ErrorDither other)
        => this.offset == other.offset && this.matrix.Equals(other.matrix);

    /// <inheritdoc/>
    public bool Equals(IDither? other)
        => this.Equals((object?)other);

    /// <inheritdoc/>
    public override int GetHashCode()
        => HashCode.Combine(this.offset, this.matrix);

    [MethodImpl(InliningOptions.ColdPath)]
    private static void ThrowDefaultInstance()
        => throw new ImageProcessingException("Cannot use the default value type instance to dither.");
}
