// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.PixelFormats.Operations.Signed;

/// <summary>
/// Converts signed 16-bit components with native values from -1 to 1. Codes -32768 and -32767 both represent -1.
/// A write of -1 stores -32767.
/// </summary>
/// <typeparam name="TPixel">The stored pixel format.</typeparam>
public class NormalizedInt16PixelOperations<TPixel> : Int16PixelOperations<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="NormalizedInt16PixelOperations{TPixel}"/> class.
    /// </summary>
    public NormalizedInt16PixelOperations()
        : base(normalized: true)
    {
    }
}
