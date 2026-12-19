// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Effects;

/// <summary>
/// Generates Perlin turbulence or fractal noise across the target rectangle of an image.
/// </summary>
/// <typeparam name="TPixel">The target pixel format.</typeparam>
internal sealed class TurbulenceProcessor<TPixel> : ImageProcessor<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private readonly TurbulenceProcessor definition;
    private readonly int effectiveOctaves;
    private readonly bool isConstant;

    private IMemoryOwner<byte>? latticeOwner;
    private IMemoryOwner<TurbulenceOperators.GradientPair>? gradientsOwner;
    private IMemoryOwner<TurbulenceOperators.ColumnSample>? columnsOwner;
    private int cachedColumnsX;
    private int cachedColumnsWidth;

    /// <summary>
    /// Initializes a new instance of the <see cref="TurbulenceProcessor{TPixel}"/> class.
    /// </summary>
    /// <param name="configuration">The configuration that sets library behavior.</param>
    /// <param name="definition">The <see cref="TurbulenceProcessor"/> that defines the noise parameters.</param>
    /// <param name="source">The target <see cref="Image{TPixel}"/> for this processor instance.</param>
    /// <param name="sourceRectangle">The target rectangle to fill with noise.</param>
    public TurbulenceProcessor(Configuration configuration, TurbulenceProcessor definition, Image<TPixel> source, Rectangle sourceRectangle)
        : base(configuration, source, sourceRectangle)
    {
        this.definition = definition;
        this.effectiveOctaves = Math.Min(definition.Octaves, TurbulenceOperators.MaxEffectiveOctaves);
        this.isConstant = this.effectiveOctaves == 0 || (definition.BaseFrequencyX == 0F && definition.BaseFrequencyY == 0F);
    }

    /// <inheritdoc/>
    protected override void OnFrameApply(ImageFrame<TPixel> source)
    {
        Rectangle interest = Rectangle.Intersect(this.SourceRectangle, source.Bounds);
        if (interest.Width == 0 || interest.Height == 0)
        {
            return;
        }

        if (this.isConstant)
        {
            // Zero octaves or zero frequencies on both axes yield sum = 0 everywhere:
            // transparent black for Turbulence, or unassociated 0.5 gray at 0.5 alpha for FractalNoise.
            Vector4 constantColor = this.definition.Type == TurbulenceType.FractalNoise ? new Vector4(0.5F) : Vector4.Zero;
            TPixel constantPixel = PixelOperations<TPixel>.Instance.FromVector4(
                this.Configuration,
                constantColor,
                PixelVectorRepresentation.UnassociatedNormalized);

            source.PixelBuffer.GetRegion(interest).Fill(constantPixel);
            return;
        }

        MemoryAllocator allocator = this.Configuration.MemoryAllocator;
        IMemoryOwner<byte> latticeOwner = this.latticeOwner ??= allocator.Allocate<byte>(TurbulenceOperators.LatticeSize * 2);
        if (this.gradientsOwner is null)
        {
            this.gradientsOwner = allocator.Allocate<TurbulenceOperators.GradientPair>(TurbulenceOperators.LatticeSize);
            TurbulenceOperators.InitializeTables(
                this.definition.Seed,
                latticeOwner.Memory.Span,
                this.gradientsOwner.Memory.Span);
        }

        IMemoryOwner<TurbulenceOperators.GradientPair> gradientsOwner = this.gradientsOwner;

        Rectangle tile = this.SourceRectangle;
        double offsetX = this.definition.Offset.X;
        double offsetY = this.definition.Offset.Y;
        TurbulenceOperators.StitchAxis axisX = TurbulenceOperators.StitchAxis.Create(
            this.definition.BaseFrequencyX,
            tile.X,
            tile.Width,
            offsetX,
            this.definition.StitchTiles);

        TurbulenceOperators.StitchAxis axisY = TurbulenceOperators.StitchAxis.Create(
            this.definition.BaseFrequencyY,
            tile.Y,
            tile.Height,
            offsetY,
            this.definition.StitchTiles);

        int width = interest.Width;
        if (this.columnsOwner is null || this.cachedColumnsX != interest.X || this.cachedColumnsWidth != width)
        {
            this.columnsOwner?.Dispose();
            this.columnsOwner = allocator.Allocate<TurbulenceOperators.ColumnSample>(this.effectiveOctaves * width);
            this.cachedColumnsX = interest.X;
            this.cachedColumnsWidth = width;

            // Precompute the row-invariant X lattice indices and fade weights once per column and octave
            // into one contiguous buffer shared read-only across worker threads and frames.
            TurbulenceOperators.PrecomputeColumnSamples(
                latticeOwner.Memory.Span,
                this.columnsOwner.Memory.Span,
                interest.X,
                width,
                this.effectiveOctaves,
                offsetX,
                axisX);
        }

        RowOperation operation = new(
            this.Configuration,
            source.PixelBuffer,
            latticeOwner.Memory,
            gradientsOwner.Memory,
            this.columnsOwner.Memory,
            interest.X,
            width,
            this.effectiveOctaves,
            this.definition.Type == TurbulenceType.FractalNoise,
            offsetY,
            axisY);

        ParallelRowIterator.IterateRows<RowOperation, Vector4>(this.Configuration, interest, in operation);
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            this.columnsOwner?.Dispose();
            this.columnsOwner = null;
            this.gradientsOwner?.Dispose();
            this.gradientsOwner = null;
            this.latticeOwner?.Dispose();
            this.latticeOwner = null;
        }

        base.Dispose(disposing);
    }

    /// <summary>
    /// Evaluates one target row of noise and packs the unassociated <see cref="Vector4"/> pixels into <typeparamref name="TPixel"/>.
    /// </summary>
    private readonly struct RowOperation : IRowOperation<Vector4>
    {
        private readonly Configuration configuration;
        private readonly Buffer2D<TPixel> destination;
        private readonly ReadOnlyMemory<byte> lattice;
        private readonly ReadOnlyMemory<TurbulenceOperators.GradientPair> gradients;
        private readonly ReadOnlyMemory<TurbulenceOperators.ColumnSample> columns;
        private readonly int minX;
        private readonly int width;
        private readonly int octaves;
        private readonly bool fractalNoise;
        private readonly double offsetY;
        private readonly TurbulenceOperators.StitchAxis axisY;

        /// <summary>
        /// Initializes a new instance of the <see cref="RowOperation"/> struct.
        /// </summary>
        /// <param name="configuration">The image configuration.</param>
        /// <param name="destination">The destination pixel buffer.</param>
        /// <param name="lattice">The 512-byte permutation table.</param>
        /// <param name="gradients">The 256-entry gradient table.</param>
        /// <param name="columns">The precomputed column samples for all octaves.</param>
        /// <param name="minX">The first target pixel X coordinate.</param>
        /// <param name="width">The target rectangle width.</param>
        /// <param name="octaves">The effective octave count.</param>
        /// <param name="fractalNoise">
        /// <see langword="true"/> to evaluate fractal noise, or <see langword="false"/> to evaluate turbulence.
        /// </param>
        /// <param name="offsetY">The vertical pixel-space offset.</param>
        /// <param name="axisY">The vertical frequency and tile stitching state for octave 0.</param>
        public RowOperation(
            Configuration configuration,
            Buffer2D<TPixel> destination,
            ReadOnlyMemory<byte> lattice,
            ReadOnlyMemory<TurbulenceOperators.GradientPair> gradients,
            ReadOnlyMemory<TurbulenceOperators.ColumnSample> columns,
            int minX,
            int width,
            int octaves,
            bool fractalNoise,
            double offsetY,
            TurbulenceOperators.StitchAxis axisY)
        {
            this.configuration = configuration;
            this.destination = destination;
            this.lattice = lattice;
            this.gradients = gradients;
            this.columns = columns;
            this.minX = minX;
            this.width = width;
            this.octaves = octaves;
            this.fractalNoise = fractalNoise;
            this.offsetY = offsetY;
            this.axisY = axisY;
        }

        /// <inheritdoc/>
        public int GetRequiredBufferLength(Rectangle bounds) => this.width;

        /// <inheritdoc/>
        public void Invoke(int y, Span<Vector4> span)
        {
            TurbulenceOperators.EvaluateRow(
                y,
                span,
                this.lattice.Span,
                this.gradients.Span,
                this.columns.Span,
                this.octaves,
                this.fractalNoise,
                this.offsetY,
                this.axisY);

            Span<TPixel> destinationRow = this.destination.DangerousGetRowSpan(y).Slice(this.minX, this.width);
            PixelOperations<TPixel>.Instance.FromVector4(this.configuration, span, destinationRow, PixelVectorRepresentation.UnassociatedNormalized);
        }
    }
}
