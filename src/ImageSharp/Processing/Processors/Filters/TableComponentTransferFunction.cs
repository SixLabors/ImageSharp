// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.ColorProfiles.Companding;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp.Processing.Processors.Filters;

/// <summary>
/// Remaps a channel smoothly through an evenly spaced lookup table over <c>[0, 1]</c>.
/// </summary>
/// <remarks>
/// <para>
/// Use a table transfer for custom tone curves, gradients, or duotone tinting.
/// The function divides <c>[0, 1]</c> into equal segments between entries in <see cref="TableValues"/>
/// and interpolates linearly between the two nearest entries.
/// A single-entry table outputs that constant value for every pixel.
/// Lookup entries can lie outside <c>[0, 1]</c> to preserve HDR output ranges.
/// </para>
/// <para>
/// Matches the <c>table</c> transfer type in W3C Filter Effects Module Level 1:
/// <see href="https://www.w3.org/TR/filter-effects/"/>.
/// </para>
/// </remarks>
public sealed class TableComponentTransferFunction : ComponentTransferFunction, IEquatable<TableComponentTransferFunction>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="TableComponentTransferFunction"/> class backed directly by <paramref name="tableValues"/>.
    /// </summary>
    /// <param name="tableValues">The non-empty array of finite lookup values.</param>
    /// <exception cref="ArgumentNullException"><paramref name="tableValues"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="tableValues"/> is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Any value in <paramref name="tableValues"/> is not finite.</exception>
    public TableComponentTransferFunction(params float[] tableValues)
        : this(AsValidatedMemory(tableValues, nameof(tableValues)))
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TableComponentTransferFunction"/> class backed directly by <paramref name="tableValues"/>.
    /// </summary>
    /// <param name="tableValues">The non-empty sequence of finite lookup values.</param>
    /// <exception cref="ArgumentException"><paramref name="tableValues"/> is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Any value in <paramref name="tableValues"/> is not finite.</exception>
    public TableComponentTransferFunction(ReadOnlyMemory<float> tableValues)
    {
        ValidateTable(tableValues.Span, nameof(tableValues));
        this.TableValues = tableValues;
    }

    /// <summary>
    /// Gets the lookup table values.
    /// </summary>
    public ReadOnlyMemory<float> TableValues { get; }

    /// <inheritdoc />
    public override float Apply(float value)
    {
        ReadOnlySpan<float> table = this.TableValues.Span;
        return table.Length == 1
            ? table[0]
            : ForwardLutOperator.Invoke(value, new(table));
    }

    /// <inheritdoc />
    public override void Apply(Span<float> values)
    {
        ReadOnlySpan<float> table = this.TableValues.Span;
        if (table.Length == 1)
        {
            values.Fill(table[0]);
            return;
        }

        ForwardLutOperator op = new(table);
        TensorPrimitives_.Invoke<ForwardLutOperator, ForwardLutOperator>(values, values, in op);
    }

    /// <inheritdoc />
    public bool Equals(TableComponentTransferFunction? other)
        => other is not null && this.TableValues.Span.SequenceEqual(other.TableValues.Span);

    /// <inheritdoc />
    public override bool Equals(object? obj)
        => obj is TableComponentTransferFunction other && this.Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
        => ComputeTableHashCode(1, this.TableValues.Span);

    /// <inheritdoc />
    public override string ToString()
        => FormattableString.Invariant($"TableComponentTransferFunction(Length={this.TableValues.Length})");
}
