// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Packed pixel type containing associated red, green, blue, and alpha components as 16-bit unsigned normalized values.
/// Components are stored in red, green, blue, and alpha order from least to most significant word.
/// </summary>
/// <remarks>
/// Component fields expose storage values in <c>[0, 65535]</c>. The native component, packed, and vector representations
/// use associated alpha.
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
public partial struct Rgba64P : IPixel<Rgba64P>, IPackedVector<ulong>
{
    /// <summary>
    /// Gets or sets the associated red component.
    /// </summary>
    public ushort R;

    /// <summary>
    /// Gets or sets the associated green component.
    /// </summary>
    public ushort G;

    /// <summary>
    /// Gets or sets the associated blue component.
    /// </summary>
    public ushort B;

    /// <summary>
    /// Gets or sets the alpha component.
    /// </summary>
    public ushort A;

    /// <summary>
    /// Initializes a new instance of the <see cref="Rgba64P"/> struct from associated components.
    /// </summary>
    /// <param name="r">The associated red component.</param>
    /// <param name="g">The associated green component.</param>
    /// <param name="b">The associated blue component.</param>
    public Rgba64P(ushort r, ushort g, ushort b)
        : this(r, g, b, ushort.MaxValue)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Rgba64P"/> struct from associated components.
    /// </summary>
    /// <param name="r">The associated red component.</param>
    /// <param name="g">The associated green component.</param>
    /// <param name="b">The associated blue component.</param>
    /// <param name="a">The alpha component.</param>
    public Rgba64P(ushort r, ushort g, ushort b, ushort a)
    {
        this.R = r;
        this.G = g;
        this.B = b;
        this.A = a;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Rgba64P"/> struct from associated components.
    /// </summary>
    /// <param name="r">The associated red component.</param>
    /// <param name="g">The associated green component.</param>
    /// <param name="b">The associated blue component.</param>
    public Rgba64P(float r, float g, float b)
        : this(new Vector4(r, g, b, 1F))
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Rgba64P"/> struct from associated components.
    /// </summary>
    /// <param name="r">The associated red component.</param>
    /// <param name="g">The associated green component.</param>
    /// <param name="b">The associated blue component.</param>
    /// <param name="a">The alpha component.</param>
    public Rgba64P(float r, float g, float b, float a)
        : this(new Vector4(r, g, b, a))
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Rgba64P"/> struct from an associated vector.
    /// </summary>
    /// <param name="vector">The associated vector.</param>
    public Rgba64P(Vector3 vector)
        : this(new Vector4(vector, 1F))
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Rgba64P"/> struct from an associated vector.
    /// </summary>
    /// <param name="vector">The associated vector.</param>
    public Rgba64P(Vector4 vector)
        : this() => this = FromScaledVector4(vector);

    /// <summary>
    /// Initializes a new instance of the <see cref="Rgba64P"/> struct from a packed associated value.
    /// </summary>
    /// <remarks>
    /// The 16-bit words use R, G, B, A memory order. Integer interpretation follows the platform byte order.
    /// This constructor copies the stored bits without numeric conversion, rounding, or clamping.
    /// </remarks>
    /// <param name="packed">The packed associated value.</param>
    public Rgba64P(ulong packed)
        : this() => this.PackedValue = packed;

    /// <inheritdoc />
    public ulong PackedValue
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly get => Unsafe.As<Rgba64P, ulong>(ref Unsafe.AsRef(in this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => Unsafe.As<Rgba64P, ulong>(ref this) = value;
    }

    /// <summary>
    /// Compares two <see cref="Rgba64P"/> values for equality.
    /// </summary>
    /// <param name="left">The left value.</param>
    /// <param name="right">The right value.</param>
    /// <returns><see langword="true"/> when the values are equal.</returns>
    public static bool operator ==(Rgba64P left, Rgba64P right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="Rgba64P"/> values for inequality.
    /// </summary>
    /// <param name="left">The left value.</param>
    /// <param name="right">The right value.</param>
    /// <returns><see langword="true"/> when the values are not equal.</returns>
    public static bool operator !=(Rgba64P left, Rgba64P right) => !left.Equals(right);

    /// <inheritdoc />
    public static Rgba64P FromAbgr32P(Abgr32P source) => FromAssociatedScaledVector4(source.ToAssociatedScaledVector4());

    /// <inheritdoc />
    public static Rgba64P FromArgb32P(Argb32P source) => FromAssociatedScaledVector4(source.ToAssociatedScaledVector4());

    /// <inheritdoc />
    public static Rgba64P FromBgra32P(Bgra32P source) => FromAssociatedScaledVector4(source.ToAssociatedScaledVector4());

    /// <inheritdoc />
    public static Rgba64P FromRgba32P(Rgba32P source) => FromAssociatedScaledVector4(source.ToAssociatedScaledVector4());

    /// <inheritdoc />
    public readonly Rgba32P ToRgba32P() => Rgba32P.FromAssociatedScaledVector4(this.ToScaledVector4());

    /// <inheritdoc />
    public readonly Rgba32 ToRgba32() => Rgba32.FromScaledVector4(this.ToUnassociatedScaledVector4());

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly Vector4 ToScaledVector4() => new Vector4(this.R, this.G, this.B, this.A) / ushort.MaxValue;

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly Vector4 ToUnassociatedScaledVector4()
    {
        // Divide the stored words by the alpha word in one division, as Rgba32P does for bytes. Each lane rounds once, not twice
        // as a normalization before the division would. Alpha, and RGB at zero alpha, divide by the maximum.
        // Invalid data with RGB above alpha can give up to 65535, so bound RGB to the pixel range of unassociated vectors.
        // Words are not negative, and alpha is at most one, so the upper bound is the only bound that can apply.
        Vector128<float> straight = Numerics.UnPremultiply(Vector128.Create(this.R, this.G, this.B, (float)this.A), ushort.MaxValue);
        return Vector128.Min(straight, Vector128.Create(ColorNumerics.MaxColorValue)).AsVector4();
    }

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly Vector4 ToAssociatedScaledVector4() => this.ToScaledVector4();

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly Vector4 ToVector4() => this.ToScaledVector4();

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly Vector4 ToUnassociatedVector4() => this.ToUnassociatedScaledVector4();

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly Vector4 ToAssociatedVector4() => this.ToScaledVector4();

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<Rgba64P>(
            PixelComponentInfo.Create<Rgba64P>(4, 16, 16, 16, 16),
            PixelColorType.RGB | PixelColorType.Alpha,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.Associated);

    /// <inheritdoc />
    public static PixelOperations<Rgba64P> CreatePixelOperations() => new PixelOperations();

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Rgba64P FromScaledVector4(Vector4 source) => FromAssociatedScaledVector4(source);

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Rgba64P FromVector4(Vector4 source) => FromAssociatedScaledVector4(source);

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Rgba64P FromUnassociatedVector4(Vector4 source) => FromUnassociatedScaledVector4(source);

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Rgba64P FromAssociatedVector4(Vector4 source) => FromAssociatedScaledVector4(source);

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Rgba64P FromUnassociatedScaledVector4(Vector4 source)
    {
        // Associate RGB with the alpha word that is stored, so the stored channels stay valid for that alpha.
        return FromWordMagnitudes(PixelFormats.PixelOperations.AssociateToUnormOperator<ushort>.Apply(source.AsVector128()));
    }

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Rgba64P FromAssociatedScaledVector4(Vector4 source)
    {
        // Rescale associated RGB when alpha rounds to a different word, so the stored channels stay associated with the stored alpha.
        return FromWordMagnitudes(PixelFormats.PixelOperations.ReassociateToUnormOperator<ushort>.Apply(source.AsVector128()));
    }

    /// <inheritdoc />
    public static Rgba64P FromAbgr32(Abgr32 source) => FromUnassociatedScaledVector4(source.ToScaledVector4());

    /// <inheritdoc />
    public static Rgba64P FromArgb32(Argb32 source) => FromUnassociatedScaledVector4(source.ToScaledVector4());

    /// <inheritdoc />
    public static Rgba64P FromBgra5551(Bgra5551 source) => FromUnassociatedScaledVector4(source.ToScaledVector4());

    /// <inheritdoc />
    public static Rgba64P FromBgr565(Bgr565 source) => FromUnassociatedScaledVector4(source.ToScaledVector4());

    /// <inheritdoc />
    public static Rgba64P FromBgr24(Bgr24 source) => FromUnassociatedScaledVector4(source.ToScaledVector4());

    /// <inheritdoc />
    public static Rgba64P FromBgra32(Bgra32 source) => FromUnassociatedScaledVector4(source.ToScaledVector4());

    /// <inheritdoc />
    public static Rgba64P FromL8(L8 source) => FromUnassociatedScaledVector4(source.ToScaledVector4());

    /// <inheritdoc />
    public static Rgba64P FromL16(L16 source) => FromUnassociatedScaledVector4(source.ToScaledVector4());

    /// <inheritdoc />
    public static Rgba64P FromLa16(La16 source) => FromUnassociatedScaledVector4(source.ToScaledVector4());

    /// <inheritdoc />
    public static Rgba64P FromLa32(La32 source) => FromUnassociatedScaledVector4(source.ToScaledVector4());

    /// <inheritdoc />
    public static Rgba64P FromRgb24(Rgb24 source) => FromUnassociatedScaledVector4(source.ToScaledVector4());

    /// <inheritdoc />
    public static Rgba64P FromRgba32(Rgba32 source) => FromUnassociatedScaledVector4(source.ToScaledVector4());

    /// <inheritdoc />
    public static Rgba64P FromRgb48(Rgb48 source) => FromUnassociatedScaledVector4(source.ToScaledVector4());

    /// <inheritdoc />
    public static Rgba64P FromRgba64(Rgba64 source) => FromUnassociatedScaledVector4(source.ToScaledVector4());

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is Rgba64P other && this.Equals(other);

    /// <inheritdoc />
    public readonly bool Equals(Rgba64P other) => this.PackedValue.Equals(other.PackedValue);

    /// <inheritdoc />
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();

    /// <inheritdoc />
    public override readonly string ToString() => $"Rgba64P({this.R}, {this.G}, {this.B}, {this.A})";

    /// <summary>
    /// Rounds associated word magnitudes to the stored components.
    /// </summary>
    /// <param name="magnitudes">
    /// The associated RGBA magnitudes from an association operator. They are already bounded to <c>[0, 65535]</c>.
    /// </param>
    /// <returns>The pixel.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Rgba64P FromWordMagnitudes(Vector128<float> magnitudes)
    {
        // MathF.Round rounds midpoints to even, as the bulk packer does.
        return new(
            (ushort)MathF.Round(magnitudes.GetElement(0)),
            (ushort)MathF.Round(magnitudes.GetElement(1)),
            (ushort)MathF.Round(magnitudes.GetElement(2)),
            (ushort)MathF.Round(magnitudes.GetElement(3)));
    }
}
