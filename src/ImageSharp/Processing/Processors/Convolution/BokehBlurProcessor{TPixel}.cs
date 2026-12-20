// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.ColorProfiles.Companding;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing.Processors.Convolution.Parameters;

namespace SixLabors.ImageSharp.Processing.Processors.Convolution;

/// <summary>
/// Applies bokeh blur processing to the image.
/// </summary>
/// <typeparam name="TPixel">The pixel format.</typeparam>
/// <remarks>
/// This processor is based on the code from Mike Pound, see <a href="https://github.com/mikepound/convolve">github.com/mikepound/convolve</a>.
/// </remarks>
internal class BokehBlurProcessor<TPixel> : ImageProcessor<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private readonly float gamma;
    private readonly PixelColorRange colorRange;
    private readonly int radius;
    private readonly int kernelSize;
    private readonly BorderWrappingMode borderWrapModeX;
    private readonly BorderWrappingMode borderWrapModeY;
    private readonly Vector4[] kernelParameters;
    private readonly Complex64[][] kernels;

    /// <summary>
    /// Initializes a new instance of the <see cref="BokehBlurProcessor{TPixel}"/> class.
    /// </summary>
    /// <param name="configuration">The configuration which allows altering default behaviour or extending the library.</param>
    /// <param name="definition">The <see cref="BokehBlurProcessor"/> defining the processor parameters.</param>
    /// <param name="source">The source <see cref="Image{TPixel}"/> for the current processor instance.</param>
    /// <param name="sourceRectangle">The source area to process for the current processor instance.</param>
    public BokehBlurProcessor(Configuration configuration, BokehBlurProcessor definition, Image<TPixel> source, Rectangle sourceRectangle)
        : base(configuration, source, sourceRectangle)
    {
        this.gamma = definition.Gamma;
        this.radius = definition.Radius;
        this.kernelSize = (definition.Radius * 2) + 1;
        this.borderWrapModeX = definition.BorderWrapModeX;
        this.borderWrapModeY = definition.BorderWrapModeY;

        PixelTypeInfo pixelInfo = TPixel.GetPixelTypeInfo();
        this.colorRange = pixelInfo.ColorRange;

        BokehBlurKernelData data = BokehBlurKernelDataProvider.GetBokehBlurKernelData(
            definition.Radius,
            this.kernelSize,
            definition.Components);

        this.kernelParameters = data.Parameters;
        this.kernels = data.Kernels;
    }

    /// <summary>
    /// Gets the complex kernels to use to apply the blur for the current instance.
    /// </summary>
    public IReadOnlyList<Complex64[]> Kernels => this.kernels;

    /// <summary>
    /// Gets the kernel parameters used to compute the pixel values from each complex pixel.
    /// </summary>
    public IReadOnlyList<Vector4> KernelParameters => this.kernelParameters;

    /// <inheritdoc/>
    protected override void OnFrameApply(ImageFrame<TPixel> source)
    {
        Rectangle interest = Rectangle.Intersect(this.SourceRectangle, source.Bounds);
        if (interest.Width == 0 || interest.Height == 0)
        {
            return;
        }

        // Size all three float planes compactly to interest.Size so every row starts at column zero and
        // sub-rectangle processing does not allocate memory for untouched pixels.
        using Buffer2D<Vector4> exposedValues = this.Configuration.MemoryAllocator.Allocate2D<Vector4>(interest.Size);
        using Buffer2D<Vector4> outputValues = this.Configuration.MemoryAllocator.Allocate2D<Vector4>(interest.Size);
        using Buffer2D<Vector4> horizontalValues = this.Configuration.MemoryAllocator.Allocate2D<Vector4>(interest.Size);

        ApplyGammaExposureRowOperation exposure = new(
            this.Configuration,
            interest,
            source.PixelBuffer,
            exposedValues,
            outputValues,
            this.gamma,
            this.colorRange);

        ParallelRowIterator.IterateRows(this.Configuration, interest, in exposure);

        this.OnFrameApplyCore(exposedValues, horizontalValues, outputValues);

        ApplyInverseGammaExposureRowOperation inverse = new(
            this.Configuration,
            interest,
            source.PixelBuffer,
            outputValues,
            this.gamma,
            this.colorRange);

        ParallelRowIterator.IterateRows(this.Configuration, interest, in inverse);
    }

    /// <summary>
    /// Evaluates each complex kernel as two real separable convolutions and accumulates their weighted contributions.
    /// </summary>
    /// <param name="exposedValues">The compact gamma-expanded source float plane.</param>
    /// <param name="horizontalValues">The scratch float plane overwritten by each horizontal pass.</param>
    /// <param name="outputValues">The output float plane accumulating weighted component contributions.</param>
    private void OnFrameApplyCore(
        Buffer2D<Vector4> exposedValues,
        Buffer2D<Vector4> horizontalValues,
        Buffer2D<Vector4> outputValues)
    {
        Rectangle localBounds = new(0, 0, exposedValues.Width, exposedValues.Height);
        int width = exposedValues.Width;

        using IMemoryOwner<float> kernelBuffer = this.Configuration.MemoryAllocator.Allocate<float>(this.kernelSize * 2);
        Memory<float> horizontalKernelMemory = kernelBuffer.Memory[..this.kernelSize];
        Memory<float> verticalKernelMemory = kernelBuffer.Memory.Slice(this.kernelSize, this.kernelSize);
        Span<float> horizontalKernel = horizontalKernelMemory.Span;
        Span<float> verticalKernel = verticalKernelMemory.Span;

        ref Complex64[] baseRef = ref MemoryMarshal.GetReference(this.kernels.AsSpan());
        ref Vector4 paramsRef = ref MemoryMarshal.GetReference(this.kernelParameters.AsSpan());

        for (int i = 0; i < this.kernels.Length; i++)
        {
            Complex64[] kernel = Unsafe.Add(ref baseRef, (uint)i);
            Vector4 parameters = Unsafe.Add(ref paramsRef, (uint)i);

            // Let a and b be the real and imaginary kernel coefficients, and Ha and Hb their horizontal sums.
            // The weighted complex result is z*Re + w*Im:
            //   z*(a*Ha - b*Hb) + w*(a*Hb + b*Ha) = (z*a + w*b)*Ha + (w*a - z*b)*Hb.
            // Precompute the two scalar 1D kernels outside the pixel loops and reuse ConvolutionOperators directly.
            for (int kernelOffset = 0; kernelOffset < 2; kernelOffset++)
            {
                float realWeight = kernelOffset == 0 ? parameters.Z : parameters.W;
                float imaginaryWeight = kernelOffset == 0 ? parameters.W : -parameters.Z;

                for (int t = 0; t < this.kernelSize; t++)
                {
                    Complex64 c = kernel[t];
                    horizontalKernel[t] = kernelOffset == 0 ? c.Real : c.Imaginary;
                    verticalKernel[t] = (realWeight * c.Real) + (imaginaryWeight * c.Imaginary);
                }

                BokehBlurProcessor.HorizontalPassOperation horizontalOperation = new(
                    exposedValues,
                    horizontalValues,
                    width,
                    horizontalKernelMemory,
                    this.radius,
                    this.borderWrapModeX);

                ParallelRowIterator.IterateRowIntervals<BokehBlurProcessor.HorizontalPassOperation, Vector4>(
                    this.Configuration,
                    localBounds,
                    in horizontalOperation);

                BokehBlurProcessor.VerticalAccumulateOperation verticalOperation = new(
                    this.Configuration.MemoryAllocator,
                    horizontalValues,
                    outputValues,
                    width,
                    verticalKernelMemory,
                    this.radius,
                    this.borderWrapModeY);

                ParallelRowIterator.IterateRowIntervals(
                    this.Configuration,
                    localBounds,
                    in verticalOperation);
            }
        }
    }

    /// <summary>
    /// Converts source pixels to associated float colors, applies gamma once, and clears the compact output plane.
    /// </summary>
    private readonly struct ApplyGammaExposureRowOperation : IRowOperation
    {
        private readonly Configuration configuration;
        private readonly Rectangle bounds;
        private readonly Buffer2D<TPixel> sourcePixels;
        private readonly Buffer2D<Vector4> exposedValues;
        private readonly Buffer2D<Vector4> outputValues;
        private readonly float gamma;
        private readonly PixelColorRange colorRange;

        /// <summary>
        /// Initializes a new instance of the <see cref="ApplyGammaExposureRowOperation"/> struct.
        /// </summary>
        /// <param name="configuration">The pixel-conversion configuration.</param>
        /// <param name="bounds">The processing rectangle in frame coordinates.</param>
        /// <param name="sourcePixels">The unmodified source pixel buffer.</param>
        /// <param name="exposedValues">The compact destination plane for associated gamma-expanded vectors.</param>
        /// <param name="outputValues">The compact output plane cleared before accumulating components.</param>
        /// <param name="gamma">The gamma highlight factor.</param>
        /// <param name="colorRange">The normalized pixel color range.</param>
        [MethodImpl(InliningOptions.ShortMethod)]
        public ApplyGammaExposureRowOperation(
            Configuration configuration,
            Rectangle bounds,
            Buffer2D<TPixel> sourcePixels,
            Buffer2D<Vector4> exposedValues,
            Buffer2D<Vector4> outputValues,
            float gamma,
            PixelColorRange colorRange)
        {
            this.configuration = configuration;
            this.bounds = bounds;
            this.sourcePixels = sourcePixels;
            this.exposedValues = exposedValues;
            this.outputValues = outputValues;
            this.gamma = gamma;
            this.colorRange = colorRange;
        }

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.ShortMethod)]
        public void Invoke(int y)
        {
            int localY = y - this.bounds.Y;
            ReadOnlySpan<TPixel> sourceRow = this.sourcePixels.DangerousGetRowSpan(y).Slice(this.bounds.X, this.bounds.Width);
            Span<Vector4> targetRow = this.exposedValues.DangerousGetRowSpan(localY);

            PixelOperations<TPixel>.Instance.ToVector4(this.configuration, sourceRow, targetRow, PixelVectorRepresentation.AssociatedNormalized);
            GammaCompanding.Expand(targetRow, this.gamma, this.colorRange);
            this.outputValues.DangerousGetRowSpan(localY).Clear();
        }
    }

    /// <summary>
    /// Applies inverse gamma to the accumulated float output and packs back into <c>targetPixels</c>.
    /// </summary>
    private readonly struct ApplyInverseGammaExposureRowOperation : IRowOperation
    {
        private readonly Configuration configuration;
        private readonly Rectangle bounds;
        private readonly Buffer2D<TPixel> targetPixels;
        private readonly Buffer2D<Vector4> sourceValues;
        private readonly float gamma;
        private readonly PixelColorRange colorRange;

        /// <summary>
        /// Initializes a new instance of the <see cref="ApplyInverseGammaExposureRowOperation"/> struct.
        /// </summary>
        /// <param name="configuration">The pixel-conversion configuration.</param>
        /// <param name="bounds">The processing rectangle in frame coordinates.</param>
        /// <param name="targetPixels">The destination frame pixel buffer.</param>
        /// <param name="sourceValues">The compact accumulated float output plane.</param>
        /// <param name="gamma">The gamma highlight factor.</param>
        /// <param name="colorRange">The normalized pixel color range.</param>
        [MethodImpl(InliningOptions.ShortMethod)]
        public ApplyInverseGammaExposureRowOperation(
            Configuration configuration,
            Rectangle bounds,
            Buffer2D<TPixel> targetPixels,
            Buffer2D<Vector4> sourceValues,
            float gamma,
            PixelColorRange colorRange)
        {
            this.configuration = configuration;
            this.bounds = bounds;
            this.targetPixels = targetPixels;
            this.sourceValues = sourceValues;
            this.gamma = gamma;
            this.colorRange = colorRange;
        }

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.ShortMethod)]
        public void Invoke(int y)
        {
            Span<TPixel> targetRow = this.targetPixels.DangerousGetRowSpan(y).Slice(this.bounds.X, this.bounds.Width);
            Span<Vector4> sourceRow = this.sourceValues.DangerousGetRowSpan(y - this.bounds.Y);

            GammaCompanding.Compress(sourceRow, this.gamma, this.colorRange);
            PixelOperations<TPixel>.Instance.FromVector4(this.configuration, sourceRow, targetRow, PixelVectorRepresentation.AssociatedNormalized);
        }
    }
}
