// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing.Processors.Convolution;
using SixLabors.ImageSharp.Processing.Processors.Transforms;

namespace SixLabors.ImageSharp.Processing.Processors.Effects;

/// <summary>
/// Applies per-pixel displacement sampling to an image using unassociated component values from a map image
/// and a configurable <see cref="IResampler"/>.
/// </summary>
/// <remarks>
/// Each pixel <c>(x, y)</c> covers the half-open square <c>[x, x + 1) x [y, y + 1)</c> with center <c>(x + 0.5, y + 0.5)</c>.
/// The processor evaluates <c>edgeX = (x + 0.5) + ((cx - 0.5) * scaleX)</c> and
/// <c>edgeY = (y + 0.5) + ((cy - 0.5) * scaleY)</c> in single-precision SIMD lanes.
/// <see cref="NearestNeighborResampler"/> copies raw source pixels through
/// <see cref="TransformUtilities.TryGetNearestNeighborIndices"/> without quantization, preserving exact HDR and 16-bit bits.
/// All weighted resamplers sample through <see cref="TransformSampling"/> in associated RGBA space
/// with SIMD weight evaluation for <see cref="IVectorizedResampler"/> implementations.
/// </remarks>
/// <typeparam name="TPixelSource">The source image pixel format.</typeparam>
/// <typeparam name="TPixelMap">The displacement map pixel format.</typeparam>
internal sealed class DisplacementMapProcessor<TPixelSource, TPixelMap>
    : ImageProcessor<TPixelSource>,
      IResamplingTransformImageProcessor<TPixelSource>
    where TPixelSource : unmanaged, IPixel<TPixelSource>
    where TPixelMap : unmanaged, IPixel<TPixelMap>
{
    private const int BlockSize = 128;

    // Lane-index offsets added to (startColumn + 0.5F) to produce consecutive pixel-center X coordinates in SIMD registers.
    private static readonly Vector128<float> Ramp128 = Vector128.Create(0F, 1F, 2F, 3F);
    private static readonly Vector256<float> Ramp256 = Vector256.Create(0F, 1F, 2F, 3F, 4F, 5F, 6F, 7F);
    private static readonly Vector512<float> Ramp512 = Vector512.Create(0F, 1F, 2F, 3F, 4F, 5F, 6F, 7F, 8F, 9F, 10F, 11F, 12F, 13F, 14F, 15F);

    private readonly Image<TPixelMap> map;
    private readonly float scaleX;
    private readonly float scaleY;
    private readonly PixelComponent xComponent;
    private readonly PixelComponent yComponent;
    private readonly Point mapLocation;
    private readonly bool compandMap;
    private readonly IResampler sampler;
    private readonly BorderWrappingMode borderWrapModeX;
    private readonly BorderWrappingMode borderWrapModeY;

    private Buffer2D<TPixelMap>? mapSnapshot;
    private Buffer2D<TPixelSource>? activeSource;
    private Buffer2D<TPixelSource>? activeTarget;
    private Rectangle activeInterest;

    /// <summary>
    /// Initializes a new instance of the <see cref="DisplacementMapProcessor{TPixelSource, TPixelMap}"/> class.
    /// </summary>
    /// <param name="configuration">The configuration which allows altering default behaviour or extending the library.</param>
    /// <param name="definition">The <see cref="DisplacementMapProcessor"/> defining the displacement parameters.</param>
    /// <param name="source">The source <see cref="Image{TPixelSource}"/> for the current processor instance.</param>
    /// <param name="map">The strongly typed displacement map image.</param>
    /// <param name="sourceRectangle">The source area to process for the current processor instance.</param>
    public DisplacementMapProcessor(
        Configuration configuration,
        DisplacementMapProcessor definition,
        Image<TPixelSource> source,
        Image<TPixelMap> map,
        Rectangle sourceRectangle)
        : base(configuration, source, sourceRectangle)
    {
        this.map = map;
        this.scaleX = definition.ScaleX;
        this.scaleY = definition.ScaleY;
        this.xComponent = definition.XComponent;
        this.yComponent = definition.YComponent;
        this.mapLocation = definition.MapLocation;

        // Alpha is already linear. A map that uses only alpha needs no RGB conversion.
        this.compandMap = definition.CompandMap && (this.xComponent != PixelComponent.Alpha || this.yComponent != PixelComponent.Alpha);

        this.sampler = definition.Sampler;
        this.borderWrapModeX = definition.BorderWrapModeX;
        this.borderWrapModeY = definition.BorderWrapModeY;
    }

    /// <inheritdoc />
    public void ApplyTransform<TResampler>(in TResampler sampler)
        where TResampler : struct, IResampler
        => this.ApplyFiltered<TResampler, TransformSampling.ScalarWeightOperator<TResampler>>(in sampler);

    /// <inheritdoc />
    public void ApplyVectorizedTransform<TResampler>(in TResampler sampler)
        where TResampler : struct, IVectorizedResampler
        => this.ApplyFiltered<TResampler, TransformSampling.SimdWeightOperator<TResampler>>(in sampler);

    /// <inheritdoc />
    protected override void BeforeImageApply()
    {
        base.BeforeImageApply();

        if ((this.scaleX == 0F && this.scaleY == 0F) || Rectangle.Intersect(this.SourceRectangle, this.Source.Bounds).IsEmpty)
        {
            return;
        }

        // When self-displacing a multi-frame image (map == source), frame 0 mutates before frame 1+ runs.
        // Snapshot the root map frame once so every frame samples the original unmodified map.
        if (ReferenceEquals(this.map, this.Source) && this.Source.Frames.Count > 1)
        {
            this.mapSnapshot?.Dispose();
            Buffer2D<TPixelMap> rootMap = this.map.Frames.RootFrame.PixelBuffer;
            this.mapSnapshot = this.Configuration.MemoryAllocator.Allocate2D<TPixelMap>(rootMap.Size);
            rootMap.CopyTo(this.mapSnapshot);
        }
    }

    /// <inheritdoc />
    protected override void OnFrameApply(ImageFrame<TPixelSource> source)
    {
        Rectangle interest = Rectangle.Intersect(this.SourceRectangle, source.Bounds);
        if (interest.IsEmpty || (this.scaleX == 0F && this.scaleY == 0F))
        {
            return;
        }

        // Write displaced rows into a separate target buffer so reading arbitrary source coordinates never observes
        // already-mutated pixels (including self-displacement where map == source). When processing the full frame,
        // SwapOrCopyContent swaps the backing buffers without copying pixel data.
        using Buffer2D<TPixelSource> target = this.Configuration.MemoryAllocator.Allocate2D<TPixelSource>(interest.Size);

        if (this.sampler is NearestNeighborResampler)
        {
            this.ApplyNearestNeighbor(source.PixelBuffer, target, interest);
        }
        else
        {
            this.activeSource = source.PixelBuffer;
            this.activeTarget = target;
            this.activeInterest = interest;

            try
            {
                this.sampler.ApplyTransform(this);
            }
            finally
            {
                this.activeSource = null;
                this.activeTarget = null;
            }
        }

        if (interest == source.Bounds)
        {
            _ = Buffer2D<TPixelSource>.SwapOrCopyContent(source.PixelBuffer, target);
        }
        else
        {
            target.GetRegion().CopyTo(source.PixelBuffer.GetRegion(interest));
        }
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            this.mapSnapshot?.Dispose();
            this.mapSnapshot = null;
        }

        base.Dispose(disposing);
    }

    /// <summary>
    /// Runs nearest-neighbor displacement using raw source pixel copies.
    /// </summary>
    /// <param name="source">The source pixel buffer.</param>
    /// <param name="target">The destination pixel buffer sized to <paramref name="interest"/>.</param>
    /// <param name="interest">The clamped processing rectangle.</param>
    private void ApplyNearestNeighbor(Buffer2D<TPixelSource> source, Buffer2D<TPixelSource> target, Rectangle interest)
    {
        Buffer2D<TPixelMap> mapBuffer = this.mapSnapshot ?? this.map.Frames.RootFrame.PixelBuffer;

        NearestNeighborRowOperation operation = new(
            this.Configuration,
            source,
            target,
            mapBuffer,
            interest,
            this.mapLocation,
            this.compandMap,
            this.scaleX,
            this.scaleY,
            this.xComponent,
            this.yComponent,
            this.borderWrapModeX,
            this.borderWrapModeY);

        ParallelRowIterator.IterateRows<NearestNeighborRowOperation, Vector4>(
            this.Configuration,
            interest,
            in operation);
    }

    /// <summary>
    /// Runs weighted resampling displacement through <see cref="TransformSampling"/>.
    /// </summary>
    /// <typeparam name="TResampler">The concrete resampler struct type.</typeparam>
    /// <typeparam name="TWeights">The SIMD or scalar weight operator type.</typeparam>
    /// <param name="sampler">The resampler instance.</param>
    private void ApplyFiltered<TResampler, TWeights>(in TResampler sampler)
        where TResampler : struct, IResampler
        where TWeights : struct, TransformSampling.IWeightOperator<TResampler>
    {
        if (this.activeSource is null || this.activeTarget is null)
        {
            return;
        }

        Buffer2D<TPixelMap> mapBuffer = this.mapSnapshot ?? this.map.Frames.RootFrame.PixelBuffer;

        FilteredRowOperation<TResampler, TWeights> operation = new(
            this.Configuration,
            this.activeSource,
            this.activeTarget,
            mapBuffer,
            this.activeInterest,
            this.mapLocation,
            this.compandMap,
            this.scaleX,
            this.scaleY,
            this.xComponent,
            this.yComponent,
            in sampler,
            this.borderWrapModeX,
            this.borderWrapModeY);

        ParallelRowIterator.IterateRows<FilteredRowOperation<TResampler, TWeights>, Vector4>(
            this.Configuration,
            this.activeInterest,
            in operation);
    }

    /// <summary>
    /// Computes the horizontal overlap between <paramref name="interest"/> and <paramref name="map"/> on source row <paramref name="y"/>.
    /// </summary>
    /// <param name="y">The source row index.</param>
    /// <param name="interest">The clamped processing rectangle.</param>
    /// <param name="map">The displacement map buffer.</param>
    /// <param name="mapLocation">The map origin in source coordinates.</param>
    /// <param name="mapY">Receives the row index inside <paramref name="map"/>.</param>
    /// <param name="overlapLeft">Receives the inclusive left column of overlap in source coordinates.</param>
    /// <param name="overlapRight">Receives the exclusive right column of overlap in source coordinates.</param>
    /// <returns><see langword="true"/> when row <paramref name="y"/> overlaps <paramref name="map"/>; otherwise <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryGetMapRowOverlap(
        int y,
        Rectangle interest,
        Buffer2D<TPixelMap> map,
        Point mapLocation,
        out int mapY,
        out int overlapLeft,
        out int overlapRight)
    {
        mapY = y - mapLocation.Y;
        if ((uint)mapY < (uint)map.Height)
        {
            // Use 64-bit arithmetic for mapRegionRight so extreme positive mapLocation.X cannot overflow int.
            int mapRegionLeft = mapLocation.X;
            long mapRegionRight = (long)mapRegionLeft + map.Width;
            overlapLeft = Math.Max(interest.Left, mapRegionLeft);
            overlapRight = (int)Math.Min(interest.Right, mapRegionRight);

            if (overlapLeft < overlapRight)
            {
                return true;
            }
        }

        overlapLeft = 0;
        overlapRight = 0;
        return false;
    }

    /// <summary>
    /// Loads one L1-hot block of unassociated map components and computes its displaced source edge coordinates.
    /// </summary>
    /// <param name="configuration">The configuration used for bulk pixel conversions.</param>
    /// <param name="mapRow">The active map row span, or empty when the row does not overlap the map.</param>
    /// <param name="compandMap">Whether the map coordinates use linear RGB.</param>
    /// <param name="mapRegionLeft">The map left X coordinate in source space.</param>
    /// <param name="overlapLeft">The inclusive left X coordinate of row overlap in source space.</param>
    /// <param name="overlapRight">The exclusive right X coordinate of row overlap in source space.</param>
    /// <param name="startColumn">The first source-space X coordinate of the current block.</param>
    /// <param name="rowCenter">The source-space Y center coordinate (<c>y + 0.5F</c>).</param>
    /// <param name="scaleX">The horizontal displacement scale, in pixels.</param>
    /// <param name="scaleY">The vertical displacement scale, in pixels.</param>
    /// <param name="xComponent">The map component controlling horizontal displacement.</param>
    /// <param name="yComponent">The map component controlling vertical displacement.</param>
    /// <param name="mapBlock">Scratch span for unassociated map vectors in this block.</param>
    /// <param name="redPlane">Scratch span for the red component plane.</param>
    /// <param name="greenPlane">Scratch span for the green component plane, or empty when unused.</param>
    /// <param name="bluePlane">Scratch span for the blue component plane, or empty when unused.</param>
    /// <param name="alphaPlane">Scratch span for the alpha component plane, or empty when unused.</param>
    /// <param name="zeroPlane">Pre-zeroed scratch span used when the block falls outside the map.</param>
    /// <param name="edgeX">Receives the horizontal source edge coordinates.</param>
    /// <param name="edgeY">Receives the vertical source edge coordinates.</param>
    private static void ComputeBlockEdgeCoordinates(
        Configuration configuration,
        ReadOnlySpan<TPixelMap> mapRow,
        bool compandMap,
        int mapRegionLeft,
        int overlapLeft,
        int overlapRight,
        int startColumn,
        float rowCenter,
        float scaleX,
        float scaleY,
        PixelComponent xComponent,
        PixelComponent yComponent,
        Span<Vector4> mapBlock,
        Span<float> redPlane,
        Span<float> greenPlane,
        Span<float> bluePlane,
        Span<float> alphaPlane,
        ReadOnlySpan<float> zeroPlane,
        Span<float> edgeX,
        Span<float> edgeY)
    {
        int count = edgeX.Length;
        int blockOverlapLeft = Math.Max(startColumn, overlapLeft);
        int blockOverlapRight = Math.Min(startColumn + count, overlapRight);

        if (mapRow.IsEmpty || blockOverlapLeft >= blockOverlapRight)
        {
            // Every pixel in this block lies outside the map image and supplies (0, 0, 0, 0).
            ReadOnlySpan<float> zeros = zeroPlane[..count];
            ComputeEdgeCoordinates(startColumn, rowCenter, scaleX, scaleY, zeros, zeros, edgeX, edgeY);
            return;
        }

        int leadingCount = blockOverlapLeft - startColumn;
        int overlapCount = blockOverlapRight - blockOverlapLeft;
        int trailingStart = leadingCount + overlapCount;

        if (leadingCount > 0)
        {
            mapBlock[..leadingCount].Clear();
        }

        ReadOnlySpan<TPixelMap> mapSlice = mapRow.Slice(blockOverlapLeft - mapRegionLeft, overlapCount);

        // Read coordinate data as stored. For a map made from color, expand RGB
        // during the read so no intermediate pixel rounds the displacement.
        PixelOperations<TPixelMap>.Instance.ToVector4Core(
            configuration,
            mapSlice,
            mapBlock.Slice(leadingCount, overlapCount),
            PixelVectorRepresentation.UnassociatedNormalized,
            compandMap);

        if (trailingStart < count)
        {
            mapBlock[trailingStart..count].Clear();
        }

        Span<float> r = redPlane[..count];
        Span<float> g = greenPlane.IsEmpty ? [] : greenPlane[..count];
        Span<float> b = bluePlane.IsEmpty ? [] : bluePlane[..count];
        Span<float> a = alphaPlane.IsEmpty ? [] : alphaPlane[..count];

        SimdUtils.DeinterleaveFloatPlanes(mapBlock[..count], r, g, b, a);

        ReadOnlySpan<float> cx = SelectPlane(xComponent, r, g, b, a);
        ReadOnlySpan<float> cy = SelectPlane(yComponent, r, g, b, a);

        ComputeEdgeCoordinates(startColumn, rowCenter, scaleX, scaleY, cx, cy, edgeX, edgeY);
    }

    /// <summary>
    /// Computes displaced source edge coordinates across one block using Vector512, Vector256, Vector128, and a scalar tail.
    /// </summary>
    /// <param name="startColumn">The first source-space X coordinate in the block.</param>
    /// <param name="rowCenter">The source-space Y center coordinate (<c>y + 0.5F</c>).</param>
    /// <param name="scaleX">The horizontal displacement scale, in pixels.</param>
    /// <param name="scaleY">The vertical displacement scale, in pixels.</param>
    /// <param name="cx">The unassociated X-component map values.</param>
    /// <param name="cy">The unassociated Y-component map values.</param>
    /// <param name="edgeX">The destination horizontal source edge coordinates.</param>
    /// <param name="edgeY">The destination vertical source edge coordinates.</param>
    private static void ComputeEdgeCoordinates(
        int startColumn,
        float rowCenter,
        float scaleX,
        float scaleY,
        ReadOnlySpan<float> cx,
        ReadOnlySpan<float> cy,
        Span<float> edgeX,
        Span<float> edgeY)
    {
        ref float cxRef = ref MemoryMarshal.GetReference(cx);
        ref float cyRef = ref MemoryMarshal.GetReference(cy);
        ref float outXRef = ref MemoryMarshal.GetReference(edgeX);
        ref float outYRef = ref MemoryMarshal.GetReference(edgeY);
        int count = edgeX.Length;
        int i = 0;

        // Descending SIMD loops (Vector512 -> Vector256 -> Vector128 -> scalar) use Numerics' count extensions
        // so each width runs a counted loop over complete vectors, leaving only remainders for narrower widths.
        // Every lane evaluates center + ((component - 0.5F) * scale) in the exact same float mul/add order
        // so AVX-512, AVX2, SSE, NEON, and scalar paths produce bit-identical edge coordinates.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint vectorCount = (count - i).Vector512Count<float>();
            if (vectorCount > 0)
            {
                Vector512<float> half = Vector512.Create(0.5F);
                Vector512<float> scaleXVec = Vector512.Create(scaleX);
                Vector512<float> scaleYVec = Vector512.Create(scaleY);
                Vector512<float> rowCenterVec = Vector512.Create(rowCenter);

                // Lanes 0..15 hold consecutive pixel centers [startColumn + i + 0.5 .. startColumn + i + 15.5].
                Vector512<float> colCenter = Vector512.Create(startColumn + 0.5F) + Ramp512;
                Vector512<float> colStep = Vector512.Create((float)Vector512<float>.Count);

                for (nuint block = 0; block < vectorCount; block++, i += Vector512<float>.Count, colCenter += colStep)
                {
                    (colCenter + ((Vector512.LoadUnsafe(ref cxRef, (uint)i) - half) * scaleXVec)).StoreUnsafe(ref outXRef, (uint)i);
                    (rowCenterVec + ((Vector512.LoadUnsafe(ref cyRef, (uint)i) - half) * scaleYVec)).StoreUnsafe(ref outYRef, (uint)i);
                }
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint vectorCount = (count - i).Vector256Count<float>();
            if (vectorCount > 0)
            {
                Vector256<float> half = Vector256.Create(0.5F);
                Vector256<float> scaleXVec = Vector256.Create(scaleX);
                Vector256<float> scaleYVec = Vector256.Create(scaleY);
                Vector256<float> rowCenterVec = Vector256.Create(rowCenter);

                // Lanes 0..7 hold consecutive pixel centers [startColumn + i + 0.5 .. startColumn + i + 7.5].
                Vector256<float> colCenter = Vector256.Create(startColumn + i + 0.5F) + Ramp256;
                Vector256<float> colStep = Vector256.Create((float)Vector256<float>.Count);

                for (nuint block = 0; block < vectorCount; block++, i += Vector256<float>.Count, colCenter += colStep)
                {
                    (colCenter + ((Vector256.LoadUnsafe(ref cxRef, (uint)i) - half) * scaleXVec)).StoreUnsafe(ref outXRef, (uint)i);
                    (rowCenterVec + ((Vector256.LoadUnsafe(ref cyRef, (uint)i) - half) * scaleYVec)).StoreUnsafe(ref outYRef, (uint)i);
                }
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint vectorCount = (count - i).Vector128Count<float>();
            if (vectorCount > 0)
            {
                Vector128<float> half = Vector128.Create(0.5F);
                Vector128<float> scaleXVec = Vector128.Create(scaleX);
                Vector128<float> scaleYVec = Vector128.Create(scaleY);
                Vector128<float> rowCenterVec = Vector128.Create(rowCenter);

                // Lanes 0..3 hold consecutive pixel centers [startColumn + i + 0.5 .. startColumn + i + 3.5].
                Vector128<float> colCenter = Vector128.Create(startColumn + i + 0.5F) + Ramp128;
                Vector128<float> colStep = Vector128.Create((float)Vector128<float>.Count);

                for (nuint block = 0; block < vectorCount; block++, i += Vector128<float>.Count, colCenter += colStep)
                {
                    (colCenter + ((Vector128.LoadUnsafe(ref cxRef, (uint)i) - half) * scaleXVec)).StoreUnsafe(ref outXRef, (uint)i);
                    (rowCenterVec + ((Vector128.LoadUnsafe(ref cyRef, (uint)i) - half) * scaleYVec)).StoreUnsafe(ref outYRef, (uint)i);
                }
            }
        }

        // Scalar tail handles remaining 1..3 columns and non-SIMD fallback with matching arithmetic.
        for (; i < count; i++)
        {
            edgeX[i] = (startColumn + i + 0.5F) + ((cx[i] - 0.5F) * scaleX);
            edgeY[i] = rowCenter + ((cy[i] - 0.5F) * scaleY);
        }
    }

    /// <summary>
    /// Selects one deinterleaved component plane matching <paramref name="component"/>.
    /// </summary>
    /// <param name="component">The component selector.</param>
    /// <param name="red">The red component plane.</param>
    /// <param name="green">The green component plane.</param>
    /// <param name="blue">The blue component plane.</param>
    /// <param name="alpha">The alpha component plane.</param>
    /// <returns>The selected component span.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ReadOnlySpan<float> SelectPlane(
        PixelComponent component,
        ReadOnlySpan<float> red,
        ReadOnlySpan<float> green,
        ReadOnlySpan<float> blue,
        ReadOnlySpan<float> alpha)
        => component switch
        {
            PixelComponent.Red => red,
            PixelComponent.Green => green,
            PixelComponent.Blue => blue,
            _ => alpha,
        };

    /// <summary>
    /// Displaces one row using nearest-neighbor raw pixel copies through
    /// <see cref="TransformUtilities.TryGetNearestNeighborIndices"/>.
    /// </summary>
    private readonly struct NearestNeighborRowOperation : IRowOperation<Vector4>
    {
        private readonly Configuration configuration;
        private readonly Buffer2D<TPixelSource> source;
        private readonly Buffer2D<TPixelSource> target;
        private readonly Buffer2D<TPixelMap> map;
        private readonly Rectangle interest;
        private readonly TransformBounds bounds;
        private readonly Point mapLocation;
        private readonly bool compandMap;
        private readonly float scaleX;
        private readonly float scaleY;
        private readonly PixelComponent xComponent;
        private readonly PixelComponent yComponent;
        private readonly BorderWrappingMode borderWrapModeX;
        private readonly BorderWrappingMode borderWrapModeY;

        /// <summary>
        /// Initializes a new instance of the <see cref="NearestNeighborRowOperation"/> struct.
        /// </summary>
        /// <param name="configuration">The configuration used for bulk pixel conversions.</param>
        /// <param name="source">The source pixel buffer.</param>
        /// <param name="target">The destination pixel buffer sized to <paramref name="interest"/>.</param>
        /// <param name="map">The displacement map pixel buffer.</param>
        /// <param name="interest">The clamped processing rectangle within <paramref name="source"/>.</param>
        /// <param name="mapLocation">The map origin in source coordinates.</param>
        /// <param name="compandMap">Whether the map coordinates use linear RGB.</param>
        /// <param name="scaleX">The horizontal displacement scale, in pixels.</param>
        /// <param name="scaleY">The vertical displacement scale, in pixels.</param>
        /// <param name="xComponent">The map component controlling horizontal displacement.</param>
        /// <param name="yComponent">The map component controlling vertical displacement.</param>
        /// <param name="borderWrapModeX">The horizontal border wrapping mode.</param>
        /// <param name="borderWrapModeY">The vertical border wrapping mode.</param>
        public NearestNeighborRowOperation(
            Configuration configuration,
            Buffer2D<TPixelSource> source,
            Buffer2D<TPixelSource> target,
            Buffer2D<TPixelMap> map,
            Rectangle interest,
            Point mapLocation,
            bool compandMap,
            float scaleX,
            float scaleY,
            PixelComponent xComponent,
            PixelComponent yComponent,
            BorderWrappingMode borderWrapModeX,
            BorderWrappingMode borderWrapModeY)
        {
            this.configuration = configuration;
            this.source = source;
            this.target = target;
            this.map = map;
            this.interest = interest;
            this.bounds = new TransformBounds(interest, source.Bounds);
            this.mapLocation = mapLocation;
            this.compandMap = compandMap;
            this.scaleX = scaleX;
            this.scaleY = scaleY;
            this.xComponent = xComponent;
            this.yComponent = yComponent;
            this.borderWrapModeX = borderWrapModeX;
            this.borderWrapModeY = borderWrapModeY;
        }

        /// <inheritdoc />
        [MethodImpl(InliningOptions.ShortMethod)]
        public int GetRequiredBufferLength(Rectangle bounds)
        {
            // Constant-size L1-hot per-worker Vector4 buffer (zero stackalloc, independent of image width):
            //   [0 .. blockSize)                    : unassociated map block vectors (2 KB max).
            //   [blockSize .. 2 * blockSize)        : up to 4 planar float spans (2 KB max).
            //   [2 * blockSize .. 2.5 * blockSize)  : edgeX and edgeY coordinate spans (1 KB max).
            //   [2.5 * blockSize .. end)            : pre-zeroed plane for out-of-map blocks (512 B max).
            int blockSize = Math.Min(BlockSize, bounds.Width);
            return (blockSize * 2) + ((blockSize + 1) >> 1) + ((blockSize + 3) >> 2);
        }

        /// <inheritdoc />
        public void Invoke(int y, Span<Vector4> span)
        {
            int width = this.interest.Width;
            int blockSize = Math.Min(BlockSize, width);
            int coordVectors = (blockSize + 1) >> 1;
            int zeroVectors = (blockSize + 3) >> 2;

            Span<Vector4> mapBlock = span[..blockSize];
            Span<float> planes = MemoryMarshal.Cast<Vector4, float>(span.Slice(blockSize, blockSize));
            Span<float> coordScratch = MemoryMarshal.Cast<Vector4, float>(span.Slice(blockSize * 2, coordVectors));
            Span<float> edgeXBuffer = coordScratch[..blockSize];
            Span<float> edgeYBuffer = coordScratch.Slice(blockSize, blockSize);
            Span<float> zeroPlane = MemoryMarshal.Cast<Vector4, float>(span.Slice((blockSize * 2) + coordVectors, zeroVectors))[..blockSize];
            Span<TPixelSource> destinationRow = this.target.DangerousGetRowSpan(y - this.interest.Top);

            bool hasMapRow = TryGetMapRowOverlap(y, this.interest, this.map, this.mapLocation, out int mapY, out int overlapLeft, out int overlapRight);
            float rowCenter = y + 0.5F;

            if (!hasMapRow)
            {
                // Entire row lies outside the map image, so every map pixel supplies (0, 0, 0, 0).
                // When the constant vertical displacement lands outside interest under BorderWrappingMode.None,
                // clear the destination row in one memset without per-pixel coordinate work.
                float constantEdgeY = rowCenter + (-0.5F * this.scaleY);
                if (this.borderWrapModeY == BorderWrappingMode.None
                    && !(constantEdgeY >= this.interest.Top && constantEdgeY < this.interest.Bottom))
                {
                    destinationRow.Clear();
                    return;
                }
            }

            if (!hasMapRow || overlapLeft > this.interest.Left || overlapRight < this.interest.Right)
            {
                zeroPlane.Clear();
            }

            ReadOnlySpan<TPixelMap> mapRow = hasMapRow ? this.map.DangerousGetRowSpan(mapY) : [];

            // Deinterleave only the required map planes per L1-hot block. SimdUtils.DeinterleaveFloatPlanes always
            // writes component0 (Red) and skips storing any empty optional plane (Green, Blue, Alpha).
            Span<float> redPlane = planes[..blockSize];

            Span<float> greenPlane = (this.xComponent == PixelComponent.Green || this.yComponent == PixelComponent.Green)
                ? planes.Slice(blockSize, blockSize)
                : [];

            Span<float> bluePlane = (this.xComponent == PixelComponent.Blue || this.yComponent == PixelComponent.Blue)
                ? planes.Slice(blockSize * 2, blockSize)
                : [];

            Span<float> alphaPlane = (this.xComponent == PixelComponent.Alpha || this.yComponent == PixelComponent.Alpha)
                ? planes.Slice(blockSize * 3, blockSize)
                : [];

            ref readonly TransformBounds bounds = ref this.bounds;
            BorderWrappingMode wrapX = this.borderWrapModeX;
            BorderWrappingMode wrapY = this.borderWrapModeY;

            for (int offset = 0; offset < width; offset += blockSize)
            {
                int count = Math.Min(blockSize, width - offset);
                Span<float> edgeX = edgeXBuffer[..count];
                Span<float> edgeY = edgeYBuffer[..count];

                ComputeBlockEdgeCoordinates(
                    this.configuration,
                    mapRow,
                    this.compandMap,
                    this.mapLocation.X,
                    overlapLeft,
                    overlapRight,
                    this.interest.Left + offset,
                    rowCenter,
                    this.scaleX,
                    this.scaleY,
                    this.xComponent,
                    this.yComponent,
                    mapBlock,
                    redPlane,
                    greenPlane,
                    bluePlane,
                    alphaPlane,
                    zeroPlane,
                    edgeX,
                    edgeY);

                Span<TPixelSource> destinationBlock = destinationRow.Slice(offset, count);

                // All three spans share length destinationBlock.Length, so the JIT eliminates loop bounds checks.
                // TryGetNearestNeighborIndices guarantees (sx, sy) lies inside bounds, which is clamped to source.Bounds.
                for (int i = 0; i < destinationBlock.Length; i++)
                {
                    destinationBlock[i] = TransformUtilities.TryGetNearestNeighborIndices(edgeX[i], edgeY[i], bounds, wrapX, wrapY, out int sx, out int sy)
                        ? this.source.GetElementUnsafe(sx, sy)
                        : default;
                }
            }
        }
    }

    /// <summary>
    /// Displaces one row using weighted resampling through <see cref="TransformSampling"/>.
    /// </summary>
    /// <typeparam name="TResampler">The concrete resampler struct type.</typeparam>
    /// <typeparam name="TWeights">The SIMD or scalar weight operator type.</typeparam>
    private readonly struct FilteredRowOperation<TResampler, TWeights> : IRowOperation<Vector4>
        where TResampler : struct, IResampler
        where TWeights : struct, TransformSampling.IWeightOperator<TResampler>
    {
        private readonly Configuration configuration;
        private readonly bool compand;
        private readonly Buffer2D<TPixelSource> source;
        private readonly Buffer2D<TPixelSource> target;
        private readonly Buffer2D<TPixelMap> map;
        private readonly Rectangle interest;
        private readonly TransformBounds bounds;
        private readonly Point mapLocation;
        private readonly bool compandMap;
        private readonly float scaleX;
        private readonly float scaleY;
        private readonly PixelComponent xComponent;
        private readonly PixelComponent yComponent;
        private readonly TResampler sampler;
        private readonly TransformSampling.SamplingFilter filter;
        private readonly int weightBufferLength;
        private readonly BorderWrappingMode borderWrapModeX;
        private readonly BorderWrappingMode borderWrapModeY;

        /// <summary>
        /// Initializes a new instance of the <see cref="FilteredRowOperation{TResampler, TWeights}"/> struct.
        /// </summary>
        /// <param name="configuration">The configuration used for bulk pixel conversions.</param>
        /// <param name="source">The source pixel buffer.</param>
        /// <param name="target">The destination pixel buffer sized to <paramref name="interest"/>.</param>
        /// <param name="map">The displacement map pixel buffer.</param>
        /// <param name="interest">The clamped processing rectangle within <paramref name="source"/>.</param>
        /// <param name="mapLocation">The map origin in source coordinates.</param>
        /// <param name="compandMap">Whether the map coordinates use linear RGB.</param>
        /// <param name="scaleX">The horizontal displacement scale, in pixels.</param>
        /// <param name="scaleY">The vertical displacement scale, in pixels.</param>
        /// <param name="xComponent">The map component controlling horizontal displacement.</param>
        /// <param name="yComponent">The map component controlling vertical displacement.</param>
        /// <param name="sampler">The resampler instance.</param>
        /// <param name="borderWrapModeX">The horizontal border wrapping mode.</param>
        /// <param name="borderWrapModeY">The vertical border wrapping mode.</param>
        public FilteredRowOperation(
            Configuration configuration,
            Buffer2D<TPixelSource> source,
            Buffer2D<TPixelSource> target,
            Buffer2D<TPixelMap> map,
            Rectangle interest,
            Point mapLocation,
            bool compandMap,
            float scaleX,
            float scaleY,
            PixelComponent xComponent,
            PixelComponent yComponent,
            in TResampler sampler,
            BorderWrappingMode borderWrapModeX,
            BorderWrappingMode borderWrapModeY)
        {
            this.configuration = configuration;
            this.compand = configuration.Compand;
            this.source = source;
            this.target = target;
            this.map = map;
            this.interest = interest;
            this.bounds = new TransformBounds(interest, source.Bounds);
            this.mapLocation = mapLocation;
            this.compandMap = compandMap;
            this.scaleX = scaleX;
            this.scaleY = scaleY;
            this.xComponent = xComponent;
            this.yComponent = yComponent;
            this.sampler = sampler;
            this.filter = new(Vector2.One, sampler.Radius);

            int blockSize = Math.Min(BlockSize, interest.Width);
            int fixedVectors = (blockSize * 3) + ((blockSize + 1) >> 1) + ((blockSize + 3) >> 2);
            int maxWeightVectors = Math.Max(0, TransformSampling.GetWorkingBufferLength(configuration) - fixedVectors);
            int requestedWeightVectors = this.filter.GetWeightBufferLength(interest, borderWrapModeX, borderWrapModeY);
            this.weightBufferLength = Math.Clamp(requestedWeightVectors, 0, maxWeightVectors);

            this.borderWrapModeX = borderWrapModeX;
            this.borderWrapModeY = borderWrapModeY;
        }

        /// <inheritdoc />
        [MethodImpl(InliningOptions.ShortMethod)]
        public int GetRequiredBufferLength(Rectangle bounds)
        {
            // Constant-size L1-hot per-worker Vector4 buffer (zero stackalloc, independent of image width):
            //   [0 .. blockSize)                      : unassociated map block vectors (2 KB max).
            //   [blockSize .. 2 * blockSize)          : up to 4 planar float spans (2 KB max).
            //   [2 * blockSize .. 2.5 * blockSize)    : edgeX and edgeY coordinate spans (1 KB max).
            //   [2.5 * blockSize .. 2.75 * blockSize) : pre-zeroed plane for out-of-map blocks (512 B max).
            //   [2.75 * blockSize .. 3.75 * blockSize): associated sampled output vectors (2 KB max).
            //   [3.75 * blockSize .. end)             : filter weight scratch for TransformSampling.SampleDirect.
            int blockSize = Math.Min(BlockSize, bounds.Width);
            return (blockSize * 3) + ((blockSize + 1) >> 1) + ((blockSize + 3) >> 2) + this.weightBufferLength;
        }

        /// <inheritdoc />
        public void Invoke(int y, Span<Vector4> span)
        {
            int width = this.interest.Width;
            int blockSize = Math.Min(BlockSize, width);
            int coordVectors = (blockSize + 1) >> 1;
            int zeroVectors = (blockSize + 3) >> 2;
            int outputStart = (blockSize * 2) + coordVectors + zeroVectors;

            Span<Vector4> mapBlock = span[..blockSize];
            Span<float> planes = MemoryMarshal.Cast<Vector4, float>(span.Slice(blockSize, blockSize));
            Span<float> coordScratch = MemoryMarshal.Cast<Vector4, float>(span.Slice(blockSize * 2, coordVectors));
            Span<float> edgeXBuffer = coordScratch[..blockSize];
            Span<float> edgeYBuffer = coordScratch.Slice(blockSize, blockSize);
            Span<float> zeroPlane = MemoryMarshal.Cast<Vector4, float>(span.Slice((blockSize * 2) + coordVectors, zeroVectors))[..blockSize];
            Span<Vector4> outputBuffer = span.Slice(outputStart, blockSize);
            Span<float> weights = MemoryMarshal.Cast<Vector4, float>(span.Slice(outputStart + blockSize, this.weightBufferLength));
            TransformSampling.DirectBuffer buffer = new(weights);
            Span<TPixelSource> destinationRow = this.target.DangerousGetRowSpan(y - this.interest.Top);

            bool hasMapRow = TryGetMapRowOverlap(y, this.interest, this.map, this.mapLocation, out int mapY, out int overlapLeft, out int overlapRight);
            float rowCenter = y + 0.5F;

            if (!hasMapRow)
            {
                // Entire row lies outside the map image, so every map pixel supplies (0, 0, 0, 0).
                // Under BorderWrappingMode.None, clear the row in one memset only when the constant Y sample
                // lies completely beyond the resampler's vertical support radius.
                float constantEdgeY = rowCenter + (-0.5F * this.scaleY);
                float verticalMargin = this.filter.RoundedRadius.Y;
                if (this.borderWrapModeY == BorderWrappingMode.None
                    && !(constantEdgeY >= this.interest.Top - verticalMargin && constantEdgeY < this.interest.Bottom + verticalMargin))
                {
                    destinationRow.Fill(PixelOperations<TPixelSource>.Instance.FromVector4Core(
                        this.configuration,
                        Vector4.Zero,
                        PixelVectorRepresentation.AssociatedNormalized,
                        this.compand));

                    return;
                }
            }

            if (!hasMapRow || overlapLeft > this.interest.Left || overlapRight < this.interest.Right)
            {
                zeroPlane.Clear();
            }

            ReadOnlySpan<TPixelMap> mapRow = hasMapRow ? this.map.DangerousGetRowSpan(mapY) : [];

            Span<float> redPlane = planes[..blockSize];

            Span<float> greenPlane = (this.xComponent == PixelComponent.Green || this.yComponent == PixelComponent.Green)
                ? planes.Slice(blockSize, blockSize)
                : [];

            Span<float> bluePlane = (this.xComponent == PixelComponent.Blue || this.yComponent == PixelComponent.Blue)
                ? planes.Slice(blockSize * 2, blockSize)
                : [];

            Span<float> alphaPlane = (this.xComponent == PixelComponent.Alpha || this.yComponent == PixelComponent.Alpha)
                ? planes.Slice(blockSize * 3, blockSize)
                : [];

            ref readonly TransformBounds bounds = ref this.bounds;
            BorderWrappingMode wrapX = this.borderWrapModeX;
            BorderWrappingMode wrapY = this.borderWrapModeY;
            TResampler sampler = this.sampler;
            PixelOperations<TPixelSource> pixelOperations = PixelOperations<TPixelSource>.Instance;

            for (int offset = 0; offset < width; offset += blockSize)
            {
                int count = Math.Min(blockSize, width - offset);
                Span<float> edgeX = edgeXBuffer[..count];
                Span<float> edgeY = edgeYBuffer[..count];

                ComputeBlockEdgeCoordinates(
                    this.configuration,
                    mapRow,
                    this.compandMap,
                    this.mapLocation.X,
                    overlapLeft,
                    overlapRight,
                    this.interest.Left + offset,
                    rowCenter,
                    this.scaleX,
                    this.scaleY,
                    this.xComponent,
                    this.yComponent,
                    mapBlock,
                    redPlane,
                    greenPlane,
                    bluePlane,
                    alphaPlane,
                    zeroPlane,
                    edgeX,
                    edgeY);

                Span<Vector4> outputBlock = outputBuffer[..count];

                for (int i = 0; i < outputBlock.Length; i++)
                {
                    outputBlock[i] = TransformSampling.SampleDirect<TPixelSource, TResampler, TWeights>(
                        this.source,
                        bounds,
                        in sampler,
                        edgeX[i],
                        edgeY[i],
                        in this.filter,
                        wrapX,
                        wrapY,
                        this.configuration,
                        this.compand,
                        ref buffer);
                }

                // TransformSampling returns associated RGBA colors; pack the full block back to TPixelSource in bulk.
                pixelOperations.FromVector4Core(
                    this.configuration,
                    outputBlock,
                    destinationRow.Slice(offset, count),
                    PixelVectorRepresentation.AssociatedNormalized,
                    this.compand);
            }
        }
    }
}
