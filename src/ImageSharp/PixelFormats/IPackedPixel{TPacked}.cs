// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Represents a pixel whose components occupy one packed value.
/// </summary>
/// <typeparam name="TPacked">The type that stores the component bits.</typeparam>
public interface IPackedPixel<TPacked> : IPixel
    where TPacked : struct, IEquatable<TPacked>
{
    /// <summary>
    /// Gets or sets the component bits as one value. This property uses the storage order of the pixel.
    /// A change to the packed value replaces all components without a numeric conversion.
    /// </summary>
    public TPacked PackedValue { get; set; }
}
