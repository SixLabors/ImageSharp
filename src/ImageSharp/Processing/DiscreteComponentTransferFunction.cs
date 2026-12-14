// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp.Processing;

/// <summary>
/// Applies a discrete step lookup-table component transfer function over the normalized <c>[0, 1]</c> domain,
/// preserving the range of the step values.
/// </summary>
public sealed class DiscreteComponentTransferFunction : ComponentTransferFunction, IEquatable<DiscreteComponentTransferFunction>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DiscreteComponentTransferFunction"/> class backed directly by <paramref name="tableValues"/>.
    /// </summary>
    /// <param name="tableValues">The non-empty array of finite step values.</param>
    /// <exception cref="ArgumentNullException"><paramref name="tableValues"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="tableValues"/> is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Any value in <paramref name="tableValues"/> is not finite.</exception>
    public DiscreteComponentTransferFunction(params float[] tableValues)
        : this(AsValidatedMemory(tableValues, nameof(tableValues)))
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DiscreteComponentTransferFunction"/> class backed directly by <paramref name="tableValues"/>.
    /// </summary>
    /// <param name="tableValues">The non-empty sequence of finite step values.</param>
    /// <exception cref="ArgumentException"><paramref name="tableValues"/> is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Any value in <paramref name="tableValues"/> is not finite.</exception>
    public DiscreteComponentTransferFunction(ReadOnlyMemory<float> tableValues)
    {
        ValidateTable(tableValues.Span, nameof(tableValues));
        this.TableValues = tableValues;
    }

    /// <summary>
    /// Gets the discrete step values.
    /// </summary>
    public ReadOnlyMemory<float> TableValues { get; }

    /// <inheritdoc />
    public override float Apply(float value)
    {
        ReadOnlySpan<float> steps = this.TableValues.Span;
        if (steps.Length == 1)
        {
            return steps[0];
        }

        DiscreteOperator op = new(steps);
        return DiscreteOperator.Invoke(value, in op);
    }

    /// <inheritdoc />
    public override void Apply(Span<float> values)
    {
        ReadOnlySpan<float> steps = this.TableValues.Span;
        if (steps.Length == 1)
        {
            values.Fill(steps[0]);
            return;
        }

        DiscreteOperator op = new(steps);
        TensorPrimitives_.Invoke<DiscreteOperator, DiscreteOperator>(values, values, in op);
    }

    /// <inheritdoc />
    public bool Equals(DiscreteComponentTransferFunction? other)
        => other is not null && this.TableValues.Span.SequenceEqual(other.TableValues.Span);

    /// <inheritdoc />
    public override bool Equals(object? obj)
        => obj is DiscreteComponentTransferFunction other && this.Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
        => ComputeTableHashCode(2, this.TableValues.Span);

    /// <inheritdoc />
    public override string ToString()
        => FormattableString.Invariant($"DiscreteComponentTransferFunction(Length={this.TableValues.Length})");

    /// <summary>
    /// Gathers discrete step entries across scalar and SIMD lanes using exact step boundaries (<c>k / n &lt;= c &lt; (k + 1) / n</c>).
    /// </summary>
    private readonly ref struct DiscreteOperator : TensorPrimitives_.IUnaryOperator<DiscreteOperator>
    {
        private readonly ReadOnlySpan<float> steps;

        /// <summary>
        /// Initializes a new instance of the <see cref="DiscreteOperator"/> struct.
        /// </summary>
        /// <param name="steps">The validated discrete step table with at least two entries.</param>
        public DiscreteOperator(ReadOnlySpan<float> steps)
            => this.steps = steps;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Invoke(float value, in DiscreteOperator state)
        {
            float bounded = ColorNumerics.ClampToFinite(value, 0F, 1F);
            int last = state.steps.Length - 1;
            int index = bounded == 1F ? last : Math.Min((int)(bounded * state.steps.Length), last);
            return state.steps[index];
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Invoke(Vector128<float> value, in DiscreteOperator state)
        {
            // Clamp lookup coordinates to [0, 1] (mapping NaN to 0) so scaled indices are finite and in range;
            // ConvertToInt32Native then needs no NaN or overflow saturation. Raw step values are preserved for HDR.
            Vector128<float> bounded = ColorNumerics.ClampToFinite(value, Vector128<float>.Zero, Vector128<float>.One);
            Vector128<int> last = Vector128.Create(state.steps.Length - 1);
            Vector128<int> index = Vector128.Min(Vector128.ConvertToInt32Native(bounded * Vector128.Create((float)state.steps.Length)), last);

            // Force exact endpoint selection for input 1F; tables larger than 2^24 round (float)Length so floor(1F * (float)n) can miss last.
            index = Vector128.ConditionalSelect(Vector128.Equals(bounded, Vector128<float>.One).AsInt32(), last, index);

            // Gather raw 32-bit float words through a managed int ref and reinterpret back to float without numeric conversion.
            ref int tableRef = ref Unsafe.As<float, int>(ref MemoryMarshal.GetReference(state.steps));
            return Vector128_.Gather(ref tableRef, index).AsSingle();
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Invoke(Vector256<float> value, in DiscreteOperator state)
        {
            // Clamp lookup coordinates to [0, 1] (mapping NaN to 0) so scaled indices are finite and in range;
            // ConvertToInt32Native then needs no NaN or overflow saturation. Raw step values are preserved for HDR.
            Vector256<float> bounded = ColorNumerics.ClampToFinite(value, Vector256<float>.Zero, Vector256<float>.One);
            Vector256<int> last = Vector256.Create(state.steps.Length - 1);
            Vector256<int> index = Vector256.Min(Vector256.ConvertToInt32Native(bounded * Vector256.Create((float)state.steps.Length)), last);

            // Force exact endpoint selection for input 1F; tables larger than 2^24 round (float)Length so floor(1F * (float)n) can miss last.
            index = Vector256.ConditionalSelect(Vector256.Equals(bounded, Vector256<float>.One).AsInt32(), last, index);

            // Gather raw 32-bit float words through a managed int ref and reinterpret back to float without numeric conversion.
            ref int tableRef = ref Unsafe.As<float, int>(ref MemoryMarshal.GetReference(state.steps));
            return Vector256_.Gather(ref tableRef, index).AsSingle();
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Invoke(Vector512<float> value, in DiscreteOperator state)
        {
            // Clamp lookup coordinates to [0, 1] (mapping NaN to 0) so scaled indices are finite and in range;
            // ConvertToInt32Native then needs no NaN or overflow saturation. Raw step values are preserved for HDR.
            Vector512<float> bounded = ColorNumerics.ClampToFinite(value, Vector512<float>.Zero, Vector512<float>.One);
            Vector512<int> last = Vector512.Create(state.steps.Length - 1);
            Vector512<int> index = Vector512.Min(Vector512.ConvertToInt32Native(bounded * Vector512.Create((float)state.steps.Length)), last);

            // Force exact endpoint selection for input 1F; tables larger than 2^24 round (float)Length so floor(1F * (float)n) can miss last.
            index = Vector512.ConditionalSelect(Vector512.Equals(bounded, Vector512<float>.One).AsInt32(), last, index);

            // Gather raw 32-bit float words through a managed int ref and reinterpret back to float without numeric conversion.
            ref int tableRef = ref Unsafe.As<float, int>(ref MemoryMarshal.GetReference(state.steps));
            return Vector512_.Gather(ref tableRef, index).AsSingle();
        }
    }
}
