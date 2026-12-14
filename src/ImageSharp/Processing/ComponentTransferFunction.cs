// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Processing;

/// <summary>
/// Represents a per-channel component transfer function applied to unassociated normalized color components.
/// </summary>
public abstract class ComponentTransferFunction
{
    /// <summary>
    /// Creates a linear transfer function: <c>slope * value + intercept</c>.
    /// </summary>
    /// <param name="slope">The multiplier applied to the channel value.</param>
    /// <param name="intercept">The constant offset added to the scaled value.</param>
    /// <returns>The created <see cref="LinearComponentTransferFunction"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slope"/> or <paramref name="intercept"/> is not finite.</exception>
    public static LinearComponentTransferFunction Linear(float slope, float intercept)
        => new(slope, intercept);

    /// <summary>
    /// Creates a gamma transfer function: <c>amplitude * sign(value) * pow(|value|, exponent) + offset</c>.
    /// </summary>
    /// <param name="amplitude">The multiplier applied to the exponentiated channel value.</param>
    /// <param name="exponent">The exponent applied to the channel value.</param>
    /// <param name="offset">The constant offset added after scaling.</param>
    /// <returns>The created <see cref="GammaComponentTransferFunction"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="amplitude"/>, <paramref name="exponent"/>, or <paramref name="offset"/> is not finite.
    /// </exception>
    public static GammaComponentTransferFunction Gamma(float amplitude, float exponent, float offset)
        => new(amplitude, exponent, offset);

    /// <summary>
    /// Creates a piecewise linear lookup-table transfer function backed directly by <paramref name="tableValues"/>.
    /// </summary>
    /// <param name="tableValues">The non-empty array of finite lookup values.</param>
    /// <returns>The created <see cref="TableComponentTransferFunction"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tableValues"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="tableValues"/> is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Any value in <paramref name="tableValues"/> is not finite.</exception>
    public static TableComponentTransferFunction Table(params float[] tableValues)
        => new(tableValues);

    /// <summary>
    /// Creates a piecewise linear lookup-table transfer function backed directly by <paramref name="tableValues"/>.
    /// </summary>
    /// <param name="tableValues">The non-empty sequence of finite lookup values.</param>
    /// <returns>The created <see cref="TableComponentTransferFunction"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="tableValues"/> is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Any value in <paramref name="tableValues"/> is not finite.</exception>
    public static TableComponentTransferFunction Table(ReadOnlyMemory<float> tableValues)
        => new(tableValues);

    /// <summary>
    /// Creates a discrete step lookup-table transfer function backed directly by <paramref name="tableValues"/>.
    /// </summary>
    /// <param name="tableValues">The non-empty array of finite step values.</param>
    /// <returns>The created <see cref="DiscreteComponentTransferFunction"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tableValues"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="tableValues"/> is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Any value in <paramref name="tableValues"/> is not finite.</exception>
    public static DiscreteComponentTransferFunction Discrete(params float[] tableValues)
        => new(tableValues);

    /// <summary>
    /// Creates a discrete step lookup-table transfer function backed directly by <paramref name="tableValues"/>.
    /// </summary>
    /// <param name="tableValues">The non-empty sequence of finite step values.</param>
    /// <returns>The created <see cref="DiscreteComponentTransferFunction"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="tableValues"/> is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Any value in <paramref name="tableValues"/> is not finite.</exception>
    public static DiscreteComponentTransferFunction Discrete(ReadOnlyMemory<float> tableValues)
        => new(tableValues);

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
    /// Validates that <paramref name="values"/> is non-null and wraps it as <see cref="ReadOnlyMemory{T}"/> without copying.
    /// </summary>
    /// <param name="values">The array to wrap.</param>
    /// <param name="paramName">The parameter name for exception reporting.</param>
    /// <returns>A <see cref="ReadOnlyMemory{T}"/> over <paramref name="values"/>.</returns>
    internal static ReadOnlyMemory<float> AsValidatedMemory(float[] values, string paramName)
    {
        Guard.NotNull(values, paramName);
        return values.AsMemory();
    }

    /// <summary>
    /// Validates that <paramref name="values"/> is non-empty and contains only finite numbers.
    /// </summary>
    /// <param name="values">The table entries to validate.</param>
    /// <param name="paramName">The parameter name for exception reporting.</param>
    internal static void ValidateTable(ReadOnlySpan<float> values, string paramName)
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
    /// <param name="typeHash">A seed distinguishing the concrete table transfer type.</param>
    /// <param name="values">The lookup table entries.</param>
    /// <returns>The computed hash code.</returns>
    internal static int ComputeTableHashCode(int typeHash, ReadOnlySpan<float> values)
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
