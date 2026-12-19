// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Convolution;

/// <summary>
/// Applies bokeh blur processing to the image.
/// </summary>
/// <remarks>The processor limits the radius to 1,596 pixels.</remarks>
public sealed class BokehBlurProcessor : IImageProcessor
{
    /// <summary>
    /// The default radius used by the parameterless constructor.
    /// </summary>
    public const int DefaultRadius = 32;

    /// <summary>
    /// The default component count used by the parameterless constructor.
    /// </summary>
    public const int DefaultComponents = 2;

    /// <summary>
    /// The default gamma used by the parameterless constructor.
    /// </summary>
    public const float DefaultGamma = 3F;

    /// <summary>
    /// Initializes a new instance of the <see cref="BokehBlurProcessor"/> class.
    /// </summary>
    public BokehBlurProcessor()
        : this(DefaultRadius, DefaultComponents, DefaultGamma, BorderWrappingMode.Repeat, BorderWrappingMode.Repeat)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="BokehBlurProcessor"/> class.
    /// </summary>
    /// <param name="radius">The radius value representing the size of the area to sample.</param>
    /// <param name="components">The number of components to use to approximate the original 2D bokeh blur convolution kernel.</param>
    /// <param name="gamma">The gamma highlight factor. Must be finite and at least 1.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="radius"/>, <paramref name="components"/>, or <paramref name="gamma"/> is outside its valid range.
    /// </exception>
    public BokehBlurProcessor(int radius, int components, float gamma)
        : this(radius, components, gamma, BorderWrappingMode.Repeat, BorderWrappingMode.Repeat)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="BokehBlurProcessor"/> class.
    /// </summary>
    /// <param name="radius">The radius value representing the size of the area to sample.</param>
    /// <param name="components">The number of components to use to approximate the original 2D bokeh blur convolution kernel.</param>
    /// <param name="gamma">The gamma highlight factor. Must be finite and at least 1.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="radius"/>, <paramref name="components"/>, or <paramref name="gamma"/> is outside its valid range.
    /// </exception>
    public BokehBlurProcessor(
        int radius,
        int components,
        float gamma,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
    {
        Guard.MustBeGreaterThan(radius, 0, nameof(radius));
        Guard.MustBeBetweenOrEqualTo(components, 1, 6, nameof(components));
        Guard.MustBeBetweenOrEqualTo(gamma, 1F, float.MaxValue, nameof(gamma));

        this.Radius = Math.Min(radius, ConvolutionProcessorHelpers.MaximumRadius);
        this.Components = components;
        this.Gamma = gamma;
        this.BorderWrapModeX = borderWrapModeX;
        this.BorderWrapModeY = borderWrapModeY;
    }

    /// <summary>
    /// Gets the radius.
    /// </summary>
    public int Radius { get; }

    /// <summary>
    /// Gets the number of components.
    /// </summary>
    public int Components { get; }

    /// <summary>
    /// Gets the gamma highlight factor.
    /// </summary>
    public float Gamma { get; }

    /// <summary>
    /// Gets the <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.
    /// </summary>
    public BorderWrappingMode BorderWrapModeX { get; }

    /// <summary>
    /// Gets the <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.
    /// </summary>
    public BorderWrappingMode BorderWrapModeY { get; }

    /// <inheritdoc />
    public IImageProcessor<TPixel> CreatePixelSpecificProcessor<TPixel>(Configuration configuration, Image<TPixel> source, Rectangle sourceRectangle)
        where TPixel : unmanaged, IPixel<TPixel>
        => new BokehBlurProcessor<TPixel>(configuration, this, source, sourceRectangle);

    /// <summary>
    /// Applies one real horizontal 1D convolution over the compact exposed float plane using shared SIMD operators.
    /// Kept on this non-generic type so JIT and NativeAOT compile it once across all pixel formats.
    /// </summary>
    internal readonly struct HorizontalPassOperation : IRowIntervalOperation<Vector4>
    {
        private readonly Buffer2D<Vector4> sourceValues;
        private readonly Buffer2D<Vector4> targetValues;
        private readonly int width;
        private readonly ReadOnlyMemory<float> kernel;
        private readonly int radius;
        private readonly BorderWrappingMode borderWrapModeX;

        /// <summary>
        /// Initializes a new instance of the <see cref="HorizontalPassOperation"/> struct.
        /// </summary>
        /// <param name="sourceValues">The compact gamma-expanded source float plane.</param>
        /// <param name="targetValues">The compact float destination buffer overwritten by each horizontal pass.</param>
        /// <param name="width">The logical pixel width of each row.</param>
        /// <param name="kernel">The real or imaginary 1D kernel weights.</param>
        /// <param name="radius">The blur radius.</param>
        /// <param name="borderWrapModeX">The horizontal border wrapping mode.</param>
        [MethodImpl(InliningOptions.ShortMethod)]
        public HorizontalPassOperation(
            Buffer2D<Vector4> sourceValues,
            Buffer2D<Vector4> targetValues,
            int width,
            ReadOnlyMemory<float> kernel,
            int radius,
            BorderWrappingMode borderWrapModeX)
        {
            this.sourceValues = sourceValues;
            this.targetValues = targetValues;
            this.width = width;
            this.kernel = kernel;
            this.radius = radius;
            this.borderWrapModeX = borderWrapModeX;
        }

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.ShortMethod)]
        public int GetRequiredBufferLength(Rectangle bounds)
            => bounds.Width + (this.radius * 2);

        /// <inheritdoc/>
        public void Invoke(in RowInterval rows, Span<Vector4> buffer)
        {
            int width = this.width;
            int radius = this.radius;
            Span<Vector4> paddedRow = buffer[..(width + (radius * 2))];
            Span<Vector4> interior = paddedRow.Slice(radius, width);
            ReadOnlySpan<float> kernel = this.kernel.Span;

            for (int y = rows.Min; y < rows.Max; y++)
            {
                this.sourceValues.DangerousGetRowSpan(y)[..width].CopyTo(interior);
                ConvolutionBorder.FillHorizontalPadding(paddedRow, width, radius, radius, this.borderWrapModeX);
                ConvolutionOperators.ConvolveHorizontal(paddedRow, this.targetValues.DangerousGetRowSpan(y)[..width], kernel);
            }
        }
    }

    /// <summary>
    /// Applies one real vertical 1D convolution and accumulates its contribution into the compact float output plane.
    /// </summary>
    internal readonly struct VerticalAccumulateOperation : IRowIntervalOperation
    {
        private readonly MemoryAllocator allocator;
        private readonly Buffer2D<Vector4> sourceValues;
        private readonly Buffer2D<Vector4> targetValues;
        private readonly int width;
        private readonly ReadOnlyMemory<float> kernel;
        private readonly int radius;
        private readonly BorderWrappingMode borderWrapModeY;
        private readonly bool useFourRows;

        /// <summary>
        /// Initializes a new instance of the <see cref="VerticalAccumulateOperation"/> struct.
        /// </summary>
        /// <param name="allocator">The memory allocator used for fallback scratch buffers on large kernels.</param>
        /// <param name="sourceValues">The compact horizontal-pass float plane.</param>
        /// <param name="targetValues">The compact output float plane accumulating weighted component contributions.</param>
        /// <param name="width">The logical pixel width of each row.</param>
        /// <param name="kernel">The combined scalar vertical kernel weights.</param>
        /// <param name="radius">The blur radius.</param>
        /// <param name="borderWrapModeY">The vertical border wrapping mode.</param>
        [MethodImpl(InliningOptions.ShortMethod)]
        public VerticalAccumulateOperation(
            MemoryAllocator allocator,
            Buffer2D<Vector4> sourceValues,
            Buffer2D<Vector4> targetValues,
            int width,
            ReadOnlyMemory<float> kernel,
            int radius,
            BorderWrappingMode borderWrapModeY)
        {
            this.allocator = allocator;
            this.sourceValues = sourceValues;
            this.targetValues = targetValues;
            this.width = width;
            this.kernel = kernel;
            this.radius = radius;
            this.borderWrapModeY = borderWrapModeY;

            // Check once per pass so TryConvolveVertical4 never scans the kernel per 4-row group
            // and vertical kernels containing zero weights take ConvolveVertical for exact HDR parity.
            this.useFourRows = kernel.Length >= 4 && !kernel.Span.Contains(0F);
        }

        /// <inheritdoc/>
        public void Invoke(in RowInterval rows)
        {
            int width = this.width;
            int height = this.sourceValues.Height;
            ReadOnlySpan<float> kernel = this.kernel.Span;
            int kernelHeight = kernel.Length;

            // Hoist per-worker tap scratch buffers outside the row loop so ConvolveVertical runs without per-row allocations.
            // Size index scratch to kernelHeight + 3 for 4-row vertical batching.
            int indexStride = kernelHeight + 3;
            using IMemoryOwner<int>? rentedIndices = kernelHeight > 256
                ? this.allocator.Allocate<int>(indexStride)
                : null;

            using IMemoryOwner<nuint>? rentedOffsets = kernelHeight > 256
                ? this.allocator.Allocate<nuint>(indexStride)
                : null;

            using IMemoryOwner<float>? rentedWeights = kernelHeight > 256
                ? this.allocator.Allocate<float>(kernelHeight)
                : null;

            Span<int> mappedRows4 = rentedIndices is not null
                ? rentedIndices.Memory.Span
                : stackalloc int[indexStride];

            Span<int> mappedRows = mappedRows4[..kernelHeight];

            Span<nuint> tapOffsets4 = rentedOffsets is not null
                ? rentedOffsets.Memory.Span
                : stackalloc nuint[indexStride];

            Span<nuint> tapOffsets = tapOffsets4[..kernelHeight];

            Span<float> tapWeights = rentedWeights is not null
                ? rentedWeights.Memory.Span
                : stackalloc float[kernelHeight];

            bool useFourRows = this.useFourRows;
            int y = rows.Min;

            while (y < rows.Max)
            {
                if (useFourRows && y + 4 <= rows.Max)
                {
                    ConvolutionBorder.ResolveVerticalIndices(y, height, indexStride, this.radius, this.borderWrapModeY, mappedRows4);

                    // Accumulate (true) into 4 target rows at once, loading each shared source row once across all 4 rows.
                    if (ConvolutionOperators.TryConvolveVertical4(
                        this.sourceValues,
                        mappedRows4,
                        kernel,
                        tapOffsets4,
                        this.targetValues.DangerousGetRowSpan(y)[..width],
                        this.targetValues.DangerousGetRowSpan(y + 1)[..width],
                        this.targetValues.DangerousGetRowSpan(y + 2)[..width],
                        this.targetValues.DangerousGetRowSpan(y + 3)[..width],
                        true))
                    {
                        y += 4;
                        continue;
                    }

                    // Fallback reuses mappedRows4[..kernelHeight] already resolved above for row y.
                }
                else
                {
                    ConvolutionBorder.ResolveVerticalIndices(y, height, kernelHeight, this.radius, this.borderWrapModeY, mappedRows);
                }

                // Accumulate (true) into targetValues so each complex component adds its weighted contribution in place.
                ConvolutionOperators.ConvolveVertical(
                    this.sourceValues,
                    mappedRows,
                    kernel,
                    tapOffsets,
                    tapWeights,
                    this.targetValues.DangerousGetRowSpan(y)[..width],
                    true);

                y++;
            }
        }
    }
}
