// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Effects;

/// <summary>
/// Shades the target rectangle of an image as a 3D height map with a <see cref="LightSource"/>
/// and a <see cref="LightingModel"/>.
/// </summary>
/// <typeparam name="TPixel">The target pixel format.</typeparam>
internal sealed class LightingProcessor<TPixel> : ImageProcessor<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    // Processes rows in 128-pixel chunks so per-thread intermediate buffers (7 KB) stay inside L1 cache.
    private const int BlockSize = 128;

    private readonly LightingProcessor definition;
    private readonly LightingModel model;

    /// <summary>
    /// Initializes a new instance of the <see cref="LightingProcessor{TPixel}"/> class.
    /// </summary>
    /// <param name="configuration">The configuration that sets library behavior.</param>
    /// <param name="definition">The <see cref="LightingProcessor"/> that defines the lighting parameters.</param>
    /// <param name="source">The target <see cref="Image{TPixel}"/> for this processor instance.</param>
    /// <param name="sourceRectangle">The target rectangle to light.</param>
    public LightingProcessor(Configuration configuration, LightingProcessor definition, Image<TPixel> source, Rectangle sourceRectangle)
        : base(configuration, source, sourceRectangle)
    {
        this.definition = definition;

        // The model and the output conversion must use the same RGB space.
        // Resolve the light color once. All frames and row workers share the model.
        this.model = configuration.Compand ? definition.Model.ToLinearRgb() : definition.Model;
    }

    /// <inheritdoc />
    protected override void OnFrameApply(ImageFrame<TPixel> source)
    {
        Rectangle interest = Rectangle.Intersect(this.SourceRectangle, source.Bounds);
        if (interest.Width == 0 || interest.Height == 0)
        {
            return;
        }

        // Extracts the selected height component once into a contiguous float buffer.
        // The Sobel shading pass then overwrites source.PixelBuffer in place across parallel rows with no read or write races.
        using Buffer2D<float> heightMap = this.Configuration.MemoryAllocator.Allocate2D<float>(interest.Size);
        ExtractHeightRowOperation extractOp = new(
            this.Configuration,
            source.PixelBuffer,
            heightMap,
            interest,
            this.definition.HeightComponent);

        ParallelRowIterator.IterateRows<ExtractHeightRowOperation, Vector4>(this.Configuration, interest, in extractOp);

        ShadeRowOperation shadeOp = new(
            this.Configuration,
            heightMap,
            source.PixelBuffer,
            interest,
            this.definition.Light,
            this.model,
            this.definition.SurfaceScale);

        ParallelRowIterator.IterateRows<ShadeRowOperation, float>(this.Configuration, interest, in shadeOp);
    }

    /// <summary>
    /// Extracts one normalized component from each source pixel into the height map.
    /// </summary>
    private readonly struct ExtractHeightRowOperation : IRowOperation<Vector4>
    {
        private readonly Configuration configuration;
        private readonly Buffer2D<TPixel> source;
        private readonly Buffer2D<float> heightMap;
        private readonly Rectangle interest;
        private readonly PixelComponent component;

        /// <summary>
        /// Initializes a new instance of the <see cref="ExtractHeightRowOperation"/> struct.
        /// </summary>
        /// <param name="configuration">The image configuration.</param>
        /// <param name="source">The source pixel buffer.</param>
        /// <param name="heightMap">The destination float height-map buffer.</param>
        /// <param name="interest">The clipped target rectangle.</param>
        /// <param name="component">The pixel component to extract.</param>
        public ExtractHeightRowOperation(
            Configuration configuration,
            Buffer2D<TPixel> source,
            Buffer2D<float> heightMap,
            Rectangle interest,
            PixelComponent component)
        {
            this.configuration = configuration;
            this.source = source;
            this.heightMap = heightMap;
            this.interest = interest;
            this.component = component;
        }

        /// <inheritdoc />
        public int GetRequiredBufferLength(Rectangle bounds) => Math.Min(BlockSize, bounds.Width);

        /// <inheritdoc />
        public void Invoke(int y, Span<Vector4> span)
        {
            ReadOnlySpan<TPixel> sourceRow = this.source.DangerousGetRowSpan(y).Slice(this.interest.X, this.interest.Width);
            Span<float> heightRow = this.heightMap.DangerousGetRowSpan(y - this.interest.Top);

            for (int offset = 0; offset < sourceRow.Length; offset += span.Length)
            {
                int chunkLength = Math.Min(span.Length, sourceRow.Length - offset);
                Span<Vector4> chunkVectors = span[..chunkLength];

                // A color component supplies height independently of opacity. The alpha component can also supply height.
                PixelOperations<TPixel>.Instance.ToVector4(
                    this.configuration,
                    sourceRow.Slice(offset, chunkLength),
                    chunkVectors,
                    PixelVectorRepresentation.UnassociatedNormalized);

                LightingOperators.ExtractHeightComponent(chunkVectors, this.component, heightRow.Slice(offset, chunkLength));
            }
        }
    }

    /// <summary>
    /// Computes Sobel surface normals, evaluates the light source and shading model, and packs shaded pixels for one row.
    /// </summary>
    private readonly struct ShadeRowOperation : IRowOperation<float>
    {
        private readonly Configuration configuration;
        private readonly Buffer2D<float> heightMap;
        private readonly Buffer2D<TPixel> destination;
        private readonly Rectangle interest;
        private readonly LightSource light;
        private readonly LightingModel model;
        private readonly float surfaceScale;

        /// <summary>
        /// Initializes a new instance of the <see cref="ShadeRowOperation"/> struct.
        /// </summary>
        /// <param name="configuration">The image configuration.</param>
        /// <param name="heightMap">The extracted height-map buffer.</param>
        /// <param name="destination">The destination pixel buffer.</param>
        /// <param name="interest">The clipped target rectangle.</param>
        /// <param name="light">The 3D light source.</param>
        /// <param name="model">The surface shading model.</param>
        /// <param name="surfaceScale">
        /// The height of the 3D surface in pixels when the height component is 1.
        /// Larger positive values increase relief depth, 0 flattens the surface, and negative values invert bumps into cavities.
        /// </param>
        public ShadeRowOperation(
            Configuration configuration,
            Buffer2D<float> heightMap,
            Buffer2D<TPixel> destination,
            Rectangle interest,
            LightSource light,
            LightingModel model,
            float surfaceScale)
        {
            this.configuration = configuration;
            this.heightMap = heightMap;
            this.destination = destination;
            this.interest = interest;
            this.light = light;
            this.model = model;
            this.surfaceScale = surfaceScale;
        }

        /// <inheritdoc />
        public int GetRequiredBufferLength(Rectangle bounds) => Math.Min(BlockSize, bounds.Width) * 14;

        /// <inheritdoc />
        public void Invoke(int y, Span<float> span)
        {
            int width = this.interest.Width;
            int height = this.interest.Height;
            int localY = y - this.interest.Top;
            int top = Math.Max(localY - 1, 0);
            int bottom = Math.Min(localY + 1, height - 1);
            bool hasAbove = top < localY;
            bool hasBelow = bottom > localY;
            int rowSpan = bottom - top;
            float surfaceY = y + 0.5F;

            ReadOnlySpan<float> above = this.heightMap.DangerousGetRowSpan(top);
            ReadOnlySpan<float> center = this.heightMap.DangerousGetRowSpan(localY);
            ReadOnlySpan<float> below = this.heightMap.DangerousGetRowSpan(bottom);
            Span<TPixel> destinationRow = this.destination.DangerousGetRowSpan(y).Slice(this.interest.X, width);
            int maxChunk = span.Length / 14;

            for (int offset = 0; offset < width; offset += maxChunk)
            {
                int chunkLength = Math.Min(maxChunk, width - offset);

                // Slices one pooled scratch buffer per thread into normals (3), positions (3), lights (4), and shaded RGBA (4).
                Span<Vector3> normals = MemoryMarshal.Cast<float, Vector3>(span[..(chunkLength * 3)]);
                Span<Vector3> surfacePositions = MemoryMarshal.Cast<float, Vector3>(span.Slice(chunkLength * 3, chunkLength * 3));
                Span<Vector4> lights = MemoryMarshal.Cast<float, Vector4>(span.Slice(chunkLength * 6, chunkLength * 4));
                Span<Vector4> shaded = MemoryMarshal.Cast<float, Vector4>(span.Slice(chunkLength * 10, chunkLength * 4));

                LightingOperators.ComputeNormalsAndPositions(
                    above,
                    center,
                    below,
                    offset,
                    chunkLength,
                    hasAbove,
                    hasBelow,
                    rowSpan,
                    this.interest.X,
                    surfaceY,
                    this.surfaceScale,
                    normals,
                    surfacePositions);

                this.light.GetLight(surfacePositions, lights);
                this.model.Shade(normals, lights, shaded);

                // The lighting model supplies associated RGB. The destination conversion accounts for the stored alpha representation.
                PixelOperations<TPixel>.Instance.FromVector4(
                    this.configuration,
                    shaded,
                    destinationRow.Slice(offset, chunkLength),
                    PixelVectorRepresentation.AssociatedNormalized);
            }
        }
    }
}
