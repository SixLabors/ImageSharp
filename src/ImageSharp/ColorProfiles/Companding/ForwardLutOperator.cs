// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp.ColorProfiles.Companding;

/// <summary>
/// Interpolates a forward sampled curve over a contiguous <see cref="ReadOnlySpan{T}"/> across scalar and SIMD lanes.
/// </summary>
/// <remarks>
/// The operator is its own state and holds the backing table span directly so loops never re-extract a span per block.
/// </remarks>
internal readonly ref struct ForwardLutOperator : TensorPrimitives_.IUnaryOperator<ForwardLutOperator>
{
    private readonly ReadOnlySpan<float> table;
    private readonly int scale;
    private readonly bool identity;

    /// <summary>
    /// Initializes a new instance of the <see cref="ForwardLutOperator"/> struct.
    /// </summary>
    /// <param name="table">The sampled curve with at least two entries.</param>
    public ForwardLutOperator(ReadOnlySpan<float> table)
        : this(table, table.Length)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ForwardLutOperator"/> struct with a logical forward sample count.
    /// </summary>
    /// <param name="table">The sampled curve, including any padding after its final logical sample.</param>
    /// <param name="sampleCount">The forward sample count, from two through <paramref name="table"/>.Length, covering inputs zero through one.</param>
    public ForwardLutOperator(ReadOnlySpan<float> table, int sampleCount)
        : this(table, sampleCount - 1, table.Length == 2 && table[0] == 0F && table[1] == 1F)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ForwardLutOperator"/> struct from precomputed forward lookup settings.
    /// </summary>
    /// <param name="table">The sampled curve, including any padding after its final logical sample.</param>
    /// <param name="scale">The final logical sample index (<c>sampleCount - 1</c>).</param>
    /// <param name="identity">Whether the table is the two-point bounded identity <c>[0, 1]</c>.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ForwardLutOperator(ReadOnlySpan<float> table, int scale, bool identity)
    {
        this.table = table;
        this.scale = scale;
        this.identity = identity;
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Invoke(float value, in ForwardLutOperator state)
    {
        if (state.identity)
        {
            // Adding zero retains the table interpolation's positive zero for an input of negative zero.
            return 0F + ColorNumerics.ClampToFinite(value, 0F, 1F);
        }

        float bounded = ColorNumerics.ClampToFinite(value, 0F, 1F);

        if (bounded == 1F)
        {
            // Input one selects the final logical sample, not any padding that follows it.
            // Return its integer-indexed value directly because large indices can round when converted to float.
            // Adding zero retains interpolation's positive-zero result for a negative-zero sample.
            return 0F + state.table[state.scale];
        }

        float position = bounded * state.scale;
        int index = Math.Min((int)position, state.table.Length - 1);
        float lower = state.table[index];
        float upper = index < state.table.Length - 1 ? state.table[index + 1] : lower;
        float fraction = position - index;

        // Weighted-sum interpolation avoids (upper - lower) overflow on wide finite tables.
        // Adding zero retains positive zero when interpolating negative-zero endpoints.
        return 0F + (((1F - fraction) * lower) + (fraction * upper));
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Invoke(Vector128<float> value, in ForwardLutOperator state)
    {
        // Map NaN to zero and bound lookup coordinates to [0, 1].
        Vector128<float> bounded = ColorNumerics.ClampToFinite(value, Vector128<float>.Zero, Vector128<float>.One);
        if (state.identity)
        {
            // Adding zero clears negative zero, matching the interpolated path.
            return Vector128<float>.Zero + bounded;
        }

        Vector128<float> scaleVector = Vector128.Create((float)state.scale);
        Vector128<int> last = Vector128.Create(state.table.Length - 1);
        Vector128<float> position = bounded * scaleVector;

        // Clamping above leaves finite positions inside the table, so integer conversion needs no NaN or overflow saturation.
        // A last index above 2^24 may round when converted to float: 16,777,217 becomes 16,777,216.
        Vector128<int> index = Vector128.Min(Vector128.ConvertToInt32Native(position), last);

        // Input one selects the final logical sample, not any padding that follows it.
        // Its integer index can differ from the rounded float position. Select the exact endpoint per lane.
        // Converting that endpoint back to float gives the same position, so its interpolation fraction is zero.
        index = Vector128.ConditionalSelect(Vector128.Equals(bounded, Vector128<float>.One).AsInt32(), Vector128.Create(state.scale), index);

        // Gather integer words via managed ref and reinterpret their float bits; no numeric integer conversion occurs.
        // Limit the second read to the final physical sample, and use weighted-sum interpolation to prevent overflow.
        // Adding zero retains positive zero when interpolating negative-zero endpoints.
        ref int tableRef = ref Unsafe.As<float, int>(ref MemoryMarshal.GetReference(state.table));
        Vector128<float> lower = Vector128_.Gather(ref tableRef, index).AsSingle();
        Vector128<float> upper = Vector128_.Gather(ref tableRef, Vector128.Min(index + Vector128<int>.One, last)).AsSingle();
        Vector128<float> fraction = position - Vector128.ConvertToSingle(index);
        return Vector128<float>.Zero + (((Vector128<float>.One - fraction) * lower) + (fraction * upper));
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> Invoke(Vector256<float> value, in ForwardLutOperator state)
    {
        // Map NaN to zero and bound lookup coordinates to [0, 1].
        Vector256<float> bounded = ColorNumerics.ClampToFinite(value, Vector256<float>.Zero, Vector256<float>.One);
        if (state.identity)
        {
            // Adding zero clears negative zero, matching the interpolated path.
            return Vector256<float>.Zero + bounded;
        }

        Vector256<float> scaleVector = Vector256.Create((float)state.scale);
        Vector256<int> last = Vector256.Create(state.table.Length - 1);
        Vector256<float> position = bounded * scaleVector;

        // Clamping above leaves finite positions inside the table, so integer conversion needs no NaN or overflow saturation.
        // A last index above 2^24 may round when converted to float: 16,777,217 becomes 16,777,216.
        Vector256<int> index = Vector256.Min(Vector256.ConvertToInt32Native(position), last);

        // Input one selects the final logical sample, not any padding that follows it.
        // Its integer index can differ from the rounded float position. Select the exact endpoint per lane.
        // Converting that endpoint back to float gives the same position, so its interpolation fraction is zero.
        index = Vector256.ConditionalSelect(Vector256.Equals(bounded, Vector256<float>.One).AsInt32(), Vector256.Create(state.scale), index);

        // Gather integer words via managed ref and reinterpret their float bits; no numeric integer conversion occurs.
        // Limit the second read to the final physical sample, and use weighted-sum interpolation to prevent overflow.
        // Adding zero retains positive zero when interpolating negative-zero endpoints.
        ref int tableRef = ref Unsafe.As<float, int>(ref MemoryMarshal.GetReference(state.table));
        Vector256<float> lower = Vector256_.Gather(ref tableRef, index).AsSingle();
        Vector256<float> upper = Vector256_.Gather(ref tableRef, Vector256.Min(index + Vector256<int>.One, last)).AsSingle();
        Vector256<float> fraction = position - Vector256.ConvertToSingle(index);
        return Vector256<float>.Zero + (((Vector256<float>.One - fraction) * lower) + (fraction * upper));
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> Invoke(Vector512<float> value, in ForwardLutOperator state)
    {
        // Map NaN to zero and bound lookup coordinates to [0, 1].
        Vector512<float> bounded = ColorNumerics.ClampToFinite(value, Vector512<float>.Zero, Vector512<float>.One);
        if (state.identity)
        {
            // Adding zero clears negative zero, matching the interpolated path.
            return Vector512<float>.Zero + bounded;
        }

        Vector512<float> scaleVector = Vector512.Create((float)state.scale);
        Vector512<int> last = Vector512.Create(state.table.Length - 1);
        Vector512<float> position = bounded * scaleVector;

        // Clamping above leaves finite positions inside the table, so integer conversion needs no NaN or overflow saturation.
        // A last index above 2^24 may round when converted to float: 16,777,217 becomes 16,777,216.
        Vector512<int> index = Vector512.Min(Vector512.ConvertToInt32Native(position), last);

        // Input one selects the final logical sample, not any padding that follows it.
        // Its integer index can differ from the rounded float position. Select the exact endpoint per lane.
        // Converting that endpoint back to float gives the same position, so its interpolation fraction is zero.
        index = Vector512.ConditionalSelect(Vector512.Equals(bounded, Vector512<float>.One).AsInt32(), Vector512.Create(state.scale), index);

        // Gather integer words via managed ref and reinterpret their float bits; no numeric integer conversion occurs.
        // Limit the second read to the final physical sample, and use weighted-sum interpolation to prevent overflow.
        // Adding zero retains positive zero when interpolating negative-zero endpoints.
        ref int tableRef = ref Unsafe.As<float, int>(ref MemoryMarshal.GetReference(state.table));
        Vector512<float> lower = Vector512_.Gather(ref tableRef, index).AsSingle();
        Vector512<float> upper = Vector512_.Gather(ref tableRef, Vector512.Min(index + Vector512<int>.One, last)).AsSingle();
        Vector512<float> fraction = position - Vector512.ConvertToSingle(index);
        return Vector512<float>.Zero + (((Vector512<float>.One - fraction) * lower) + (fraction * upper));
    }
}
