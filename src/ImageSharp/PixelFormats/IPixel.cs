// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats.Operations.FloatingPoint;
using SixLabors.ImageSharp.PixelFormats.Operations.Unsigned;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Describes a pixel format and supplies its conversion operations.
/// </summary>
/// <remarks>
/// In <see cref="IPixel.GetPixelTypeInfo"/>, list the components in storage order.
/// For separate fields, start at the lowest address. For a packed integer, start at the least significant bit.
/// For example, <see cref="Abgr32"/> stores alpha, blue, green and red. A vector uses red, green, blue and alpha.
/// <para>
/// Use the family that matches the stored values. For example, use <see cref="BytePixelOperations{TPixel}"/>
/// for unsigned bytes, <see cref="UInt16PixelOperations{TPixel}"/> for unsigned words or
/// <see cref="HalfPixelOperations{TPixel}"/> for half-precision values. The family handles the declared component order.
/// If the stored RGB values include alpha, select the associated version of the family.
/// </para>
/// <para>
/// For a custom encoding, derive from <see cref="PixelOperations{TPixel}"/> and implement Pack and Unpack.
/// Override the row conversions to process several pixels at a time.
/// </para>
/// </remarks>
/// <typeparam name="TSelf">The pixel struct implementing this interface.</typeparam>
public interface IPixel<TSelf> : IPixel, IEquatable<TSelf>
    where TSelf : unmanaged, IPixel<TSelf>
{
    /// <summary>
    /// Creates a <see cref="PixelOperations{TPixel}"/> instance for this pixel type.
    /// Do not call this method directly. Use <see cref="PixelOperations{TPixel}.Instance"/> instead.
    /// </summary>
    /// <returns>The <see cref="PixelOperations{TPixel}"/> instance.</returns>
    public static abstract PixelOperations<TSelf> CreatePixelOperations();
}

/// <summary>
/// Represents the base metadata contract for all pixel types.
/// </summary>
public interface IPixel
{
    /// <summary>
    /// Gets the pixel type information.
    /// </summary>
    /// <returns>The <see cref="PixelTypeInfo"/>.</returns>
    public static abstract PixelTypeInfo GetPixelTypeInfo();
}
