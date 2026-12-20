// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Tests.PixelFormats.PixelOperations;

[Trait("Category", "PixelFormats")]
public class PixelConversionModifiersExtensionsTests
{
    [Theory]
    [InlineData(PixelConversionModifiers.None, PixelConversionModifiers.None, true)]
    [InlineData(PixelConversionModifiers.None, PixelConversionModifiers.Premultiply, false)]
    [InlineData(PixelConversionModifiers.SRgbCompand, PixelConversionModifiers.Premultiply, false)]
    [InlineData(
        PixelConversionModifiers.Premultiply | PixelConversionModifiers.Normalize,
        PixelConversionModifiers.Premultiply,
        true)]
    [InlineData(
        PixelConversionModifiers.Premultiply | PixelConversionModifiers.Normalize,
        PixelConversionModifiers.Premultiply | PixelConversionModifiers.Normalize,
        true)]
    [InlineData(
        PixelConversionModifiers.Premultiply | PixelConversionModifiers.Normalize,
        PixelConversionModifiers.Normalize,
        true)]
    internal void IsDefined(
        PixelConversionModifiers baselineModifiers,
        PixelConversionModifiers checkModifiers,
        bool expected)
        => Assert.Equal(expected, baselineModifiers.IsDefined(checkModifiers));
}
