// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.VarDct;

/// <summary>
/// Filters planes with symmetric 5x5 kernels. Samples outside a plane are mirrored about its edges (half-sample reflection).
/// </summary>
/// <remarks>
/// <see cref="FilterRow"/> applies a kernel with six distinct weights, as the libjxl Symmetric5 convolution. The adaptive
/// quantization mask blur and the inverse Gaborish filter use it. <see cref="Separable5"/> applies a kernel with three
/// weights on each axis, as the libjxl Separable5 convolution. The dot detector and the Butteraugli opsin blur use it.
/// Every width uses the libjxl operation order, so the vector and scalar paths give the same result.
/// </remarks>
internal static class JxlSymmetricConvolution
{
    /// <summary>
    /// The kernel radius. Each output sample reads two samples on each side in both directions.
    /// </summary>
    public const int Radius = 2;

    /// <summary>
    /// Mirrors a coordinate about the plane edges with half-sample reflection, as libjxl does for its convolutions.
    /// </summary>
    /// <param name="coordinate">The coordinate. It can be any distance outside the plane.</param>
    /// <param name="size">The positive plane size on the same axis.</param>
    /// <returns>The coordinate in [0, size).</returns>
    public static int Mirror(long coordinate, int size)
    {
        if ((ulong)coordinate < (uint)size)
        {
            return (int)coordinate;
        }

        // Half-sample reflection repeats with the period 2 * size: [0, size) maps to itself and [size, 2 * size) maps back
        // in reverse order. A small plane needs more than one reflection, which the remainder gives in one step.
        // The long period handles any int size without overflow.
        long period = 2L * size;
        long position = coordinate % period;
        if (position < 0)
        {
            position += period;
        }

        return (int)(position < size ? position : period - 1 - position);
    }

    /// <summary>
    /// Filters one row with a symmetric 5x5 kernel.
    /// </summary>
    /// <param name="top2">The source row two rows above, after mirroring.</param>
    /// <param name="top1">The source row one row above, after mirroring.</param>
    /// <param name="middle">The current source row.</param>
    /// <param name="bottom1">The source row one row below, after mirroring.</param>
    /// <param name="bottom2">The source row two rows below, after mirroring.</param>
    /// <param name="destination">The output row. It does not overlap the source rows.</param>
    /// <param name="weights">The kernel weights.</param>
    public static void FilterRow(
        ReadOnlySpan<float> top2,
        ReadOnlySpan<float> top1,
        ReadOnlySpan<float> middle,
        ReadOnlySpan<float> bottom1,
        ReadOnlySpan<float> bottom2,
        Span<float> destination,
        in Weights weights)
    {
        ref float t2 = ref MemoryMarshal.GetReference(top2);
        ref float t1 = ref MemoryMarshal.GetReference(top1);
        ref float m = ref MemoryMarshal.GetReference(middle);
        ref float b1 = ref MemoryMarshal.GetReference(bottom1);
        ref float b2 = ref MemoryMarshal.GetReference(bottom2);
        ref float output = ref MemoryMarshal.GetReference(destination);
        int width = destination.Length;
        int interiorEnd = Math.Max(width - Radius, Radius);
        int x = Radius;

        // Each lane computes one interior column. The batches stay in [2, width-2), so the loads at x-2 and x+2 stay inside
        // the row. Each lane uses the libjxl sum order: every kernel row gives w2*(x-2 + x+2) + (w1*(x-1 + x+1) + w0*x), then
        // sum0 = center + row(-2) + row(-1) and sum1 = row(+2) + row(+1), and the output is sum0 + sum1. The scalar path uses
        // the same order, so all widths give the same result. Multiplies and adds stay separate, as in libjxl.
        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<float> center = Vector512.Create(weights.Center);
            Vector512<float> axial1 = Vector512.Create(weights.Axial1);
            Vector512<float> axial2 = Vector512.Create(weights.Axial2);
            Vector512<float> diagonal1 = Vector512.Create(weights.Diagonal1);
            Vector512<float> diagonal2 = Vector512.Create(weights.Diagonal2);
            Vector512<float> knight = Vector512.Create(weights.Knight);
            nuint count = (interiorEnd - x).Vector512Count<float>();
            for (nuint block = 0; block < count; block++, x += Vector512<float>.Count)
            {
                nuint position = (nuint)x;
                Vector512<float> sum0 = WeightedSum(ref m, position, center, axial1, axial2);
                sum0 += WeightedSum(ref t2, position, axial2, knight, diagonal2);
                Vector512<float> sum1 = WeightedSum(ref b2, position, axial2, knight, diagonal2);
                sum0 += WeightedSum(ref t1, position, axial1, diagonal1, knight);
                sum1 += WeightedSum(ref b1, position, axial1, diagonal1, knight);
                (sum0 + sum1).StoreUnsafe(ref output, position);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<float> center = Vector256.Create(weights.Center);
            Vector256<float> axial1 = Vector256.Create(weights.Axial1);
            Vector256<float> axial2 = Vector256.Create(weights.Axial2);
            Vector256<float> diagonal1 = Vector256.Create(weights.Diagonal1);
            Vector256<float> diagonal2 = Vector256.Create(weights.Diagonal2);
            Vector256<float> knight = Vector256.Create(weights.Knight);
            nuint count = (interiorEnd - x).Vector256Count<float>();
            for (nuint block = 0; block < count; block++, x += Vector256<float>.Count)
            {
                nuint position = (nuint)x;
                Vector256<float> sum0 = WeightedSum(ref m, position, center, axial1, axial2);
                sum0 += WeightedSum(ref t2, position, axial2, knight, diagonal2);
                Vector256<float> sum1 = WeightedSum(ref b2, position, axial2, knight, diagonal2);
                sum0 += WeightedSum(ref t1, position, axial1, diagonal1, knight);
                sum1 += WeightedSum(ref b1, position, axial1, diagonal1, knight);
                (sum0 + sum1).StoreUnsafe(ref output, position);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<float> center = Vector128.Create(weights.Center);
            Vector128<float> axial1 = Vector128.Create(weights.Axial1);
            Vector128<float> axial2 = Vector128.Create(weights.Axial2);
            Vector128<float> diagonal1 = Vector128.Create(weights.Diagonal1);
            Vector128<float> diagonal2 = Vector128.Create(weights.Diagonal2);
            Vector128<float> knight = Vector128.Create(weights.Knight);
            nuint count = (interiorEnd - x).Vector128Count<float>();
            for (nuint block = 0; block < count; block++, x += Vector128<float>.Count)
            {
                nuint position = (nuint)x;
                Vector128<float> sum0 = WeightedSum(ref m, position, center, axial1, axial2);
                sum0 += WeightedSum(ref t2, position, axial2, knight, diagonal2);
                Vector128<float> sum1 = WeightedSum(ref b2, position, axial2, knight, diagonal2);
                sum0 += WeightedSum(ref t1, position, axial1, diagonal1, knight);
                sum1 += WeightedSum(ref b1, position, axial1, diagonal1, knight);
                (sum0 + sum1).StoreUnsafe(ref output, position);
            }
        }

        // The scalar remainder of the interior, then the two columns at each edge. The edge columns mirror their neighbors.
        // A row narrower than five samples has no vector interior; then every column goes through this loop.
        for (; x < interiorEnd; x++)
        {
            Unsafe.Add(ref output, (nuint)x) = FilterSample(top2, top1, middle, bottom1, bottom2, x, in weights);
        }

        for (int edge = 0; edge < Math.Min(width, Radius); edge++)
        {
            Unsafe.Add(ref output, (nuint)edge) = FilterSample(top2, top1, middle, bottom1, bottom2, edge, in weights);
        }

        for (int edge = Math.Max(width - Radius, Radius); edge < width; edge++)
        {
            Unsafe.Add(ref output, (nuint)edge) = FilterSample(top2, top1, middle, bottom1, bottom2, edge, in weights);
        }
    }

    /// <summary>
    /// Filters one sample with mirrored horizontal neighbors.
    /// </summary>
    /// <param name="top2">The source row two rows above.</param>
    /// <param name="top1">The source row one row above.</param>
    /// <param name="middle">The current source row.</param>
    /// <param name="bottom1">The source row one row below.</param>
    /// <param name="bottom2">The source row two rows below.</param>
    /// <param name="x">The output column.</param>
    /// <param name="weights">The kernel weights.</param>
    /// <returns>The filtered sample, with the same sum order as the vector lanes.</returns>
    private static float FilterSample(
        ReadOnlySpan<float> top2,
        ReadOnlySpan<float> top1,
        ReadOnlySpan<float> middle,
        ReadOnlySpan<float> bottom1,
        ReadOnlySpan<float> bottom2,
        int x,
        in Weights weights)
    {
        int width = middle.Length;
        int left2 = Mirror(x - 2, width);
        int left1 = Mirror(x - 1, width);
        int right1 = Mirror(x + 1, width);
        int right2 = Mirror(x + 2, width);

        float sum0 = WeightedSum(middle, x, left2, left1, right1, right2, weights.Center, weights.Axial1, weights.Axial2);
        sum0 += WeightedSum(top2, x, left2, left1, right1, right2, weights.Axial2, weights.Knight, weights.Diagonal2);
        float sum1 = WeightedSum(bottom2, x, left2, left1, right1, right2, weights.Axial2, weights.Knight, weights.Diagonal2);
        sum0 += WeightedSum(top1, x, left2, left1, right1, right2, weights.Axial1, weights.Diagonal1, weights.Knight);
        sum1 += WeightedSum(bottom1, x, left2, left1, right1, right2, weights.Axial1, weights.Diagonal1, weights.Knight);
        return sum0 + sum1;
    }

    /// <summary>
    /// Computes the weighted sum of five horizontal samples of one kernel row.
    /// </summary>
    /// <param name="row">The source row.</param>
    /// <param name="x">The center column.</param>
    /// <param name="left2">The mirrored column x-2.</param>
    /// <param name="left1">The mirrored column x-1.</param>
    /// <param name="right1">The mirrored column x+1.</param>
    /// <param name="right2">The mirrored column x+2.</param>
    /// <param name="weight0">The weight of the center column.</param>
    /// <param name="weight1">The weight of the columns at distance one.</param>
    /// <param name="weight2">The weight of the columns at distance two.</param>
    /// <returns>weight2*(x-2 + x+2) + (weight1*(x-1 + x+1) + weight0*x).</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float WeightedSum(
        ReadOnlySpan<float> row, int x, int left2, int left1, int right1, int right2, float weight0, float weight1, float weight2)
        => (weight2 * (row[left2] + row[right2])) + ((weight1 * (row[left1] + row[right1])) + (weight0 * row[x]));

    /// <summary>
    /// Computes the weighted sums of five horizontal samples of one kernel row for 16 adjacent columns.
    /// </summary>
    /// <param name="row">The start of the source row.</param>
    /// <param name="x">The first center column. Columns x-2 to x+17 are inside the row.</param>
    /// <param name="weight0">The weight of the center column.</param>
    /// <param name="weight1">The weight of the columns at distance one.</param>
    /// <param name="weight2">The weight of the columns at distance two.</param>
    /// <returns>Lane i holds the sum of column x+i, in the scalar sum order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> WeightedSum(ref float row, nuint x, Vector512<float> weight0, Vector512<float> weight1, Vector512<float> weight2)
    {
        Vector512<float> outer = Vector512.LoadUnsafe(ref row, x - 2) + Vector512.LoadUnsafe(ref row, x + 2);
        Vector512<float> inner = Vector512.LoadUnsafe(ref row, x - 1) + Vector512.LoadUnsafe(ref row, x + 1);
        return (weight2 * outer) + ((weight1 * inner) + (weight0 * Vector512.LoadUnsafe(ref row, x)));
    }

    /// <summary>
    /// Computes the weighted sums of five horizontal samples of one kernel row for 8 adjacent columns.
    /// </summary>
    /// <param name="row">The start of the source row.</param>
    /// <param name="x">The first center column. Columns x-2 to x+9 are inside the row.</param>
    /// <param name="weight0">The weight of the center column.</param>
    /// <param name="weight1">The weight of the columns at distance one.</param>
    /// <param name="weight2">The weight of the columns at distance two.</param>
    /// <returns>Lane i holds the sum of column x+i, in the scalar sum order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> WeightedSum(ref float row, nuint x, Vector256<float> weight0, Vector256<float> weight1, Vector256<float> weight2)
    {
        Vector256<float> outer = Vector256.LoadUnsafe(ref row, x - 2) + Vector256.LoadUnsafe(ref row, x + 2);
        Vector256<float> inner = Vector256.LoadUnsafe(ref row, x - 1) + Vector256.LoadUnsafe(ref row, x + 1);
        return (weight2 * outer) + ((weight1 * inner) + (weight0 * Vector256.LoadUnsafe(ref row, x)));
    }

    /// <summary>
    /// Computes the weighted sums of five horizontal samples of one kernel row for 4 adjacent columns.
    /// </summary>
    /// <param name="row">The start of the source row.</param>
    /// <param name="x">The first center column. Columns x-2 to x+5 are inside the row.</param>
    /// <param name="weight0">The weight of the center column.</param>
    /// <param name="weight1">The weight of the columns at distance one.</param>
    /// <param name="weight2">The weight of the columns at distance two.</param>
    /// <returns>Lane i holds the sum of column x+i, in the scalar sum order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> WeightedSum(ref float row, nuint x, Vector128<float> weight0, Vector128<float> weight1, Vector128<float> weight2)
    {
        Vector128<float> outer = Vector128.LoadUnsafe(ref row, x - 2) + Vector128.LoadUnsafe(ref row, x + 2);
        Vector128<float> inner = Vector128.LoadUnsafe(ref row, x - 1) + Vector128.LoadUnsafe(ref row, x + 1);
        return (weight2 * outer) + ((weight1 * inner) + (weight0 * Vector128.LoadUnsafe(ref row, x)));
    }

    /// <summary>
    /// Filters a plane with a separable symmetric 5x5 kernel.
    /// </summary>
    /// <param name="source">The source plane.</param>
    /// <param name="destination">The destination plane, distinct from the source.</param>
    /// <param name="horizontal">The scratch plane for the horizontal pass, with the size of the source.</param>
    /// <param name="weights">The center, distance-one and distance-two weights, used on both axes.</param>
    /// <param name="cancellationToken">The token checked between rows.</param>
    public static void Separable5(
        Buffer2D<float> source,
        Buffer2D<float> destination,
        Buffer2D<float> horizontal,
        Vector3 weights,
        CancellationToken cancellationToken)
    {
        // libjxl computes the horizontal sum of each of the five rows for each output, then the vertical sum. Both sums use
        // the same operation order, so the horizontal pass runs once per row here and the vertical pass reads its results.
        // The float values are the same as in libjxl, with one horizontal sum per sample instead of five.
        int width = source.Width;
        int height = source.Height;
        int interior = width - (2 * Radius);
        for (int y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadOnlySpan<float> row = source.DangerousGetRowSpan(y);
            Span<float> output = horizontal.DangerousGetRowSpan(y);

            // The interior columns [2, width - 2) read their four neighbors at fixed offsets. The two columns at each
            // edge mirror their neighbors.
            if (interior > 0)
            {
                ConvolveRow(row, row[1..], row[2..], row[3..], row[4..], output.Slice(Radius, interior), weights);
            }

            for (int x = 0; x < Math.Min(Radius, width); x++)
            {
                output[x] = ConvolveMirroredSample(row, x, weights);
            }

            for (int x = Math.Max(Radius, width - Radius); x < width; x++)
            {
                output[x] = ConvolveMirroredSample(row, x, weights);
            }
        }

        for (int y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // The vertical neighbors use the same mirror rule. The lanes run along x, one output sample each.
            ConvolveRow(
                horizontal.DangerousGetRowSpan(Mirror(y - 2, height)),
                horizontal.DangerousGetRowSpan(Mirror(y - 1, height)),
                horizontal.DangerousGetRowSpan(y),
                horizontal.DangerousGetRowSpan(Mirror(y + 1, height)),
                horizontal.DangerousGetRowSpan(Mirror(y + 2, height)),
                destination.DangerousGetRowSpan(y),
                weights);
        }
    }

    /// <summary>
    /// Computes one row of the symmetric five-tap filter.
    /// </summary>
    /// <param name="farFirst">The samples two steps before each output.</param>
    /// <param name="nearFirst">The samples one step before each output.</param>
    /// <param name="center">The samples at each output.</param>
    /// <param name="nearSecond">The samples one step after each output.</param>
    /// <param name="farSecond">The samples two steps after each output.</param>
    /// <param name="destination">The output row. Its length sets the sample count.</param>
    /// <param name="weights">The center, near and far weights.</param>
    private static void ConvolveRow(
        ReadOnlySpan<float> farFirst,
        ReadOnlySpan<float> nearFirst,
        ReadOnlySpan<float> center,
        ReadOnlySpan<float> nearSecond,
        ReadOnlySpan<float> farSecond,
        Span<float> destination,
        Vector3 weights)
    {
        ref float far0 = ref MemoryMarshal.GetReference(farFirst);
        ref float near0 = ref MemoryMarshal.GetReference(nearFirst);
        ref float middle = ref MemoryMarshal.GetReference(center);
        ref float near1 = ref MemoryMarshal.GetReference(nearSecond);
        ref float far1 = ref MemoryMarshal.GetReference(farSecond);
        ref float output = ref MemoryMarshal.GetReference(destination);
        int count = destination.Length;
        int i = 0;

        // Each lane computes one output sample from the same lane of the five shifted rows. The libjxl order is
        // MulAdd(far pair, w2, MulAdd(near pair, w1, center * w0)). The scalar tail uses the same order, so every lane
        // equals the scalar result.
        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<float> weight0 = Vector512.Create(weights.X);
            Vector512<float> weight1 = Vector512.Create(weights.Y);
            Vector512<float> weight2 = Vector512.Create(weights.Z);
            nuint vectorCount = (count - i).Vector512Count<float>();
            for (nuint block = 0; block < vectorCount; block++, i += Vector512<float>.Count)
            {
                Vector512<float> sum = Vector512.LoadUnsafe(ref middle, (nuint)i) * weight0;
                Vector512<float> near = Vector512.LoadUnsafe(ref near0, (nuint)i) + Vector512.LoadUnsafe(ref near1, (nuint)i);
                Vector512<float> far = Vector512.LoadUnsafe(ref far0, (nuint)i) + Vector512.LoadUnsafe(ref far1, (nuint)i);
                sum = Vector512.MultiplyAddEstimate(near, weight1, sum);
                Vector512.MultiplyAddEstimate(far, weight2, sum).StoreUnsafe(ref output, (nuint)i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<float> weight0 = Vector256.Create(weights.X);
            Vector256<float> weight1 = Vector256.Create(weights.Y);
            Vector256<float> weight2 = Vector256.Create(weights.Z);
            nuint vectorCount = (count - i).Vector256Count<float>();
            for (nuint block = 0; block < vectorCount; block++, i += Vector256<float>.Count)
            {
                Vector256<float> sum = Vector256.LoadUnsafe(ref middle, (nuint)i) * weight0;
                Vector256<float> near = Vector256.LoadUnsafe(ref near0, (nuint)i) + Vector256.LoadUnsafe(ref near1, (nuint)i);
                Vector256<float> far = Vector256.LoadUnsafe(ref far0, (nuint)i) + Vector256.LoadUnsafe(ref far1, (nuint)i);
                sum = Vector256.MultiplyAddEstimate(near, weight1, sum);
                Vector256.MultiplyAddEstimate(far, weight2, sum).StoreUnsafe(ref output, (nuint)i);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<float> weight0 = Vector128.Create(weights.X);
            Vector128<float> weight1 = Vector128.Create(weights.Y);
            Vector128<float> weight2 = Vector128.Create(weights.Z);
            nuint vectorCount = (count - i).Vector128Count<float>();
            for (nuint block = 0; block < vectorCount; block++, i += Vector128<float>.Count)
            {
                Vector128<float> sum = Vector128.LoadUnsafe(ref middle, (nuint)i) * weight0;
                Vector128<float> near = Vector128.LoadUnsafe(ref near0, (nuint)i) + Vector128.LoadUnsafe(ref near1, (nuint)i);
                Vector128<float> far = Vector128.LoadUnsafe(ref far0, (nuint)i) + Vector128.LoadUnsafe(ref far1, (nuint)i);
                sum = Vector128.MultiplyAddEstimate(near, weight1, sum);
                Vector128.MultiplyAddEstimate(far, weight2, sum).StoreUnsafe(ref output, (nuint)i);
            }
        }

        for (; i < count; i++)
        {
            float sum = Unsafe.Add(ref middle, (nuint)i) * weights.X;
            sum = float.MultiplyAddEstimate(Unsafe.Add(ref near0, (nuint)i) + Unsafe.Add(ref near1, (nuint)i), weights.Y, sum);
            Unsafe.Add(ref output, (nuint)i) = float.MultiplyAddEstimate(Unsafe.Add(ref far0, (nuint)i) + Unsafe.Add(ref far1, (nuint)i), weights.Z, sum);
        }
    }

    /// <summary>
    /// Computes one sample of the symmetric five-tap filter. Neighbors outside the row are mirrored.
    /// </summary>
    /// <param name="row">The source row.</param>
    /// <param name="x">The column of the sample.</param>
    /// <param name="weights">The center, near and far weights.</param>
    /// <returns>The filtered sample, with the operation order of <see cref="ConvolveRow"/>.</returns>
    private static float ConvolveMirroredSample(ReadOnlySpan<float> row, int x, Vector3 weights)
    {
        int width = row.Length;
        float sum = row[x] * weights.X;
        sum = float.MultiplyAddEstimate(row[Mirror(x - 1, width)] + row[Mirror(x + 1, width)], weights.Y, sum);
        return float.MultiplyAddEstimate(row[Mirror(x - 2, width)] + row[Mirror(x + 2, width)], weights.Z, sum);
    }

    /// <summary>
    /// Holds the six distinct weights of a symmetric 5x5 kernel.
    /// </summary>
    /// <remarks>
    /// The lower-right quadrant of the kernel is:
    /// <code>
    /// Center    Axial1     Axial2
    /// Axial1    Diagonal1  Knight
    /// Axial2    Knight     Diagonal2
    /// </code>
    /// </remarks>
    public readonly struct Weights
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="Weights"/> struct.
        /// </summary>
        /// <param name="center">The weight of the center sample.</param>
        /// <param name="axial1">The weight of the four axial samples at distance one.</param>
        /// <param name="axial2">The weight of the four axial samples at distance two.</param>
        /// <param name="diagonal1">The weight of the four diagonal samples at offset (1, 1).</param>
        /// <param name="diagonal2">The weight of the four diagonal samples at offset (2, 2).</param>
        /// <param name="knight">The weight of the eight samples at offsets (1, 2) and (2, 1).</param>
        public Weights(float center, float axial1, float axial2, float diagonal1, float diagonal2, float knight)
        {
            this.Center = center;
            this.Axial1 = axial1;
            this.Axial2 = axial2;
            this.Diagonal1 = diagonal1;
            this.Diagonal2 = diagonal2;
            this.Knight = knight;
        }

        /// <summary>
        /// Gets the weight of the center sample.
        /// </summary>
        public float Center { get; }

        /// <summary>
        /// Gets the weight of the four axial samples at distance one.
        /// </summary>
        public float Axial1 { get; }

        /// <summary>
        /// Gets the weight of the four axial samples at distance two.
        /// </summary>
        public float Axial2 { get; }

        /// <summary>
        /// Gets the weight of the four diagonal samples at offset (1, 1).
        /// </summary>
        public float Diagonal1 { get; }

        /// <summary>
        /// Gets the weight of the four diagonal samples at offset (2, 2).
        /// </summary>
        public float Diagonal2 { get; }

        /// <summary>
        /// Gets the weight of the eight samples at offsets (1, 2) and (2, 1).
        /// </summary>
        public float Knight { get; }
    }
}
