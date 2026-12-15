// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Processing.Processors.Filters;

/// <summary>
/// Represents a remapping curve applied to one normalized color or alpha channel by <see cref="ComponentTransferProcessor"/>.
/// </summary>
/// <remarks>
/// <para>
/// Each input channel value typically lies in <c>[0, 1]</c> (0 for black or transparent, 1 for full intensity or opaque),
/// though floating-point HDR images can supply values outside that range.
/// </para>
/// <para>
/// Built-in functions include <see cref="LinearComponentTransferFunction"/> (brightness, contrast, and inversion),
/// <see cref="GammaComponentTransferFunction"/> (midtone power curves),
/// <see cref="TableComponentTransferFunction"/> (smooth custom lookup curves),
/// and <see cref="DiscreteComponentTransferFunction"/> (stepped posterization and thresholds).
/// Subclass this type to define custom per-channel math.
/// </para>
/// </remarks>
public abstract class ComponentTransferFunction
{
    /// <summary>
    /// Applies this transfer function to one unassociated normalized channel value.
    /// </summary>
    /// <param name="value">The input channel value.</param>
    /// <returns>The transferred channel value.</returns>
    public abstract float Apply(float value);

    /// <summary>
    /// Applies this transfer function in place across a span of unassociated normalized channel values.
    /// </summary>
    /// <param name="values">The contiguous channel values to transform in place.</param>
    public virtual void Apply(Span<float> values)
    {
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = this.Apply(values[i]);
        }
    }

    /// <summary>
    /// Validates that <paramref name="values"/> is not <see langword="null"/> and wraps the array as <see cref="ReadOnlyMemory{T}"/> with no copy.
    /// </summary>
    /// <param name="values">The array to wrap.</param>
    /// <param name="paramName">The parameter name for exception reporting.</param>
    /// <returns>A <see cref="ReadOnlyMemory{T}"/> over <paramref name="values"/>.</returns>
    private protected static ReadOnlyMemory<float> AsValidatedMemory(float[] values, string paramName)
    {
        Guard.NotNull(values, paramName);
        return values.AsMemory();
    }

    /// <summary>
    /// Validates that <paramref name="values"/> is non-empty and contains only finite numbers.
    /// </summary>
    /// <param name="values">The table entries to validate.</param>
    /// <param name="paramName">The parameter name for exception reporting.</param>
    private protected static void ValidateTable(ReadOnlySpan<float> values, string paramName)
    {
        if (values.IsEmpty)
        {
            throw new ArgumentException("Transfer table values cannot be empty.", paramName);
        }

        for (int i = 0; i < values.Length; i++)
        {
            if (!float.IsFinite(values[i]))
            {
                Guard.MustBeBetweenOrEqualTo(values[i], float.MinValue, float.MaxValue, paramName);
            }
        }
    }

    /// <summary>
    /// Computes a content hash code for a lookup-table transfer function.
    /// </summary>
    /// <param name="typeHash">A seed that identifies the concrete transfer type.</param>
    /// <param name="values">The lookup table entries.</param>
    /// <returns>The computed hash code.</returns>
    private protected static int ComputeTableHashCode(int typeHash, ReadOnlySpan<float> values)
    {
        HashCode hash = default;
        hash.Add(typeHash);
        hash.Add(values.Length);

        for (int i = 0; i < values.Length; i++)
        {
            hash.Add(values[i]);
        }

        return hash.ToHashCode();
    }
}
