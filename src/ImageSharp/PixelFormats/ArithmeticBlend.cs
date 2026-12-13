// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Globalization;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Defines the coefficients for arithmetic pixel composition:
/// <c>k1 * source * background + k2 * source + k3 * background + k4</c>.
/// </summary>
public readonly struct ArithmeticBlend : IEquatable<ArithmeticBlend>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ArithmeticBlend"/> struct.
    /// </summary>
    /// <param name="k1">The coefficient multiplying the product of source and background channels.</param>
    /// <param name="k2">The coefficient multiplying source channels.</param>
    /// <param name="k3">The coefficient multiplying background channels.</param>
    /// <param name="k4">The constant offset added to each channel.</param>
    /// <exception cref="ArgumentOutOfRangeException">Any coefficient is not finite.</exception>
    public ArithmeticBlend(float k1, float k2, float k3, float k4)
    {
        Guard.MustBeBetweenOrEqualTo(k1, float.MinValue, float.MaxValue, nameof(k1));
        Guard.MustBeBetweenOrEqualTo(k2, float.MinValue, float.MaxValue, nameof(k2));
        Guard.MustBeBetweenOrEqualTo(k3, float.MinValue, float.MaxValue, nameof(k3));
        Guard.MustBeBetweenOrEqualTo(k4, float.MinValue, float.MaxValue, nameof(k4));

        // Normalize -0F to +0F so equal values carry identical bit patterns and formatting.
        this.K1 = k1 + 0F;
        this.K2 = k2 + 0F;
        this.K3 = k3 + 0F;
        this.K4 = k4 + 0F;
    }

    /// <summary>
    /// Gets the coefficient multiplying the product of source and background channels.
    /// </summary>
    public float K1 { get; }

    /// <summary>
    /// Gets the coefficient multiplying source channels.
    /// </summary>
    public float K2 { get; }

    /// <summary>
    /// Gets the coefficient multiplying background channels.
    /// </summary>
    public float K3 { get; }

    /// <summary>
    /// Gets the constant offset added to each channel.
    /// </summary>
    public float K4 { get; }

    /// <summary>
    /// Compares two <see cref="ArithmeticBlend"/> values for equality.
    /// </summary>
    /// <param name="left">The first value to compare.</param>
    /// <param name="right">The second value to compare.</param>
    /// <returns><see langword="true"/> if both values have equal coefficients; otherwise, <see langword="false"/>.</returns>
    public static bool operator ==(ArithmeticBlend left, ArithmeticBlend right)
        => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="ArithmeticBlend"/> values for inequality.
    /// </summary>
    /// <param name="left">The first value to compare.</param>
    /// <param name="right">The second value to compare.</param>
    /// <returns><see langword="true"/> if the values differ; otherwise, <see langword="false"/>.</returns>
    public static bool operator !=(ArithmeticBlend left, ArithmeticBlend right)
        => !left.Equals(right);

    /// <inheritdoc />
    public bool Equals(ArithmeticBlend other)
        => this.K1.Equals(other.K1) &&
           this.K2.Equals(other.K2) &&
           this.K3.Equals(other.K3) &&
           this.K4.Equals(other.K4);

    /// <inheritdoc />
    public override bool Equals(object? obj)
        => obj is ArithmeticBlend other && this.Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
        => HashCode.Combine(this.K1, this.K2, this.K3, this.K4);

    /// <inheritdoc />
    public override string ToString()
        => string.Create(CultureInfo.InvariantCulture, $"ArithmeticBlend({this.K1}, {this.K2}, {this.K3}, {this.K4})");
}
