// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.Intrinsics.X86;
using Microsoft.DotNet.RemoteExecutor;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Tga;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;
using SixLabors.ImageSharp.Tests.TestUtilities.ImageComparison;
using static SixLabors.ImageSharp.Tests.TestImages.Tga;

// ReSharper disable InconsistentNaming
namespace SixLabors.ImageSharp.Tests.Formats.Tga;

[Trait("Format", "Tga")]
[ValidateDisposedMemoryAllocations]
public class TgaDecoderTests
{
    [Theory]
    [WithFile(Gray8BitTopLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_Gray_WithTopLeftOrigin_8Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Gray8BitBottomLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_Gray_WithBottomLeftOrigin_8Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Gray8BitTopRight, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_Gray_WithTopRightOrigin_8Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Gray8BitBottomRight, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_Gray_WithBottomRightOrigin_8Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Gray8BitRleTopLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_RunLengthEncoded_Gray_WithTopLeftOrigin_8Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Gray8BitRleTopRight, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_RunLengthEncoded_Gray_WithTopRightOrigin_8Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Gray8BitRleBottomLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_RunLengthEncoded_Gray_WithBottomLeftOrigin_8Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Gray8BitRleBottomRight, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_RunLengthEncoded_Gray_WithBottomRightOrigin_8Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Gray16BitTopLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_Gray_16Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);

            // Using here the reference output instead of the the reference decoder,
            // because the reference decoder output seems not to be correct for 16bit gray images.
            image.CompareToReferenceOutput(ImageComparer.Exact, provider);
        }
    }

    [Theory]
    [WithFile(Gray16BitBottomLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_Gray_WithBottomLeftOrigin_16Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);

            // Using here the reference output instead of the the reference decoder,
            // because the reference decoder output seems not to be correct for 16bit gray images.
            image.CompareToReferenceOutput(ImageComparer.Exact, provider);
        }
    }

    [Theory]
    [WithFile(Gray16BitBottomRight, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_Gray_WithBottomRightOrigin_16Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);

            // Using here the reference output instead of the the reference decoder,
            // because the reference decoder output seems not to be correct for 16bit gray images.
            image.CompareToReferenceOutput(ImageComparer.Exact, provider);
        }
    }

    [Theory]
    [WithFile(Gray16BitTopRight, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_Gray_WithTopRightOrigin_16Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);

            // Using here the reference output instead of the the reference decoder,
            // because the reference decoder output seems not to be correct for 16bit gray images.
            image.CompareToReferenceOutput(ImageComparer.Exact, provider);
        }
    }

    [Theory]
    [WithFile(Gray16BitRleTopLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_RunLengthEncoded_Gray_16Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);

            // Using here the reference output instead of the the reference decoder,
            // because the reference decoder output seems not to be correct for 16bit gray images.
            image.CompareToReferenceOutput(ImageComparer.Exact, provider);
        }
    }

    [Theory]
    [WithFile(Gray16BitRleBottomLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_RunLengthEncoded_Gray_WithBottomLeftOrigin_16Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);

            // Using here the reference output instead of the the reference decoder,
            // because the reference decoder output seems not to be correct for 16bit gray images.
            image.CompareToReferenceOutput(ImageComparer.Exact, provider);
        }
    }

    [Theory]
    [WithFile(Gray16BitRleBottomRight, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_RunLengthEncoded_Gray_WithBottomRightOrigin_16Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);

            // Using here the reference output instead of the the reference decoder,
            // because the reference decoder output seems not to be correct for 16bit gray images.
            image.CompareToReferenceOutput(ImageComparer.Exact, provider);
        }
    }

    [Theory]
    [WithFile(Gray16BitRleTopRight, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_RunLengthEncoded_Gray_WithTopRightOrigin_16Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);

            // Using here the reference output instead of the the reference decoder,
            // because the reference decoder output seems not to be correct for 16bit gray images.
            image.CompareToReferenceOutput(ImageComparer.Exact, provider);
        }
    }

    [Theory]
    [WithFile(Bit15, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_15Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit15Rle, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_RunLengthEncoded_15Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit16BottomLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_WithBottomLeftOrigin_16Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit16PalRle, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_RunLengthEncoded_WithPalette_16Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit24TopLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_WithTopLeftOrigin_24Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit24BottomLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_WithBottomLeftOrigin_24Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit24TopRight, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_WithTopRightOrigin_24Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit24BottomRight, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_WithBottomRightOrigin_24Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit24RleTopLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_RunLengthEncoded_WithTopLeftOrigin_24Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit24RleTopRight, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_RunLengthEncoded_WithTopRightOrigin_24Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit24RleBottomRight, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_RunLengthEncoded_WithBottomRightOrigin_24Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit24TopLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_Palette_WithTopLeftOrigin_24Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit32TopLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_WithTopLeftOrigin_32Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit32TopRight, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_WithTopRightOrigin_32Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit32BottomLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_WithBottomLeftOrigin_32Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit32BottomRight, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_WithBottomRightOrigin_32Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit16RleBottomLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_RunLengthEncoded_WithBottomLeftOrigin_16Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit24RleBottomLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_RunLengthEncoded_WithBottomLeftOrigin_24Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit32RleTopLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_RunLengthEncoded_WithTopLeftOrigin_32Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit32RleBottomLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_RunLengthEncoded_WithBottomLeftOrigin_32Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit32RleTopRight, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_RunLengthEncoded_WithTopRightOrigin_32Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit32RleBottomRight, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_RunLengthEncoded_WithBottomRightOrigin_32Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit32PalRleTopLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_RLE_Paletted_WithTopLeftOrigin_32Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit32PalRleBottomLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_RLE_Paletted_WithBottomLeftOrigin_32Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit32PalRleTopRight, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_RLE_WithTopRightOrigin_32Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit32PalRleBottomRight, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_RLE_Paletted_WithBottomRightOrigin_32Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit16PalBottomLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_WithPaletteBottomLeftOrigin_16Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit24PalTopLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_WithPaletteTopLeftOrigin_24Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit24PalTopRight, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_WithPaletteTopRightOrigin_24Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit24PalBottomLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_WithPaletteBottomLeftOrigin_24Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit24PalBottomRight, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_WithPaletteBottomRightOrigin_24Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit24PalRleTopLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_RLE_WithPaletteTopLeftOrigin_24Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit24PalRleTopRight, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_RLE_WithPaletteTopRightOrigin_24Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit24PalRleBottomLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_RLE_WithPaletteBottomLeftOrigin_24Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit24PalRleBottomRight, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_RLE_WithPaletteBottomRightOrigin_24Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit32PalTopLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_WithPalette_32Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit32PalBottomLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_WithPalette_WithBottomLeftOrigin_32Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit32PalBottomRight, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_WithPalette_WithBottomRightOrigin_32Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit32PalTopRight, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_WithPalette_WithTopRightOrigin_32Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(NoAlphaBits16Bit, PixelTypes.Rgba32)]
    [WithFile(NoAlphaBits16BitRle, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_WhenAlphaBitsNotSet_16Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(NoAlphaBits32Bit, PixelTypes.Rgba32)]
    [WithFile(NoAlphaBits32BitRle, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_WhenAlphaBitsNotSet<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    // Test case for legacy format, when RLE crosses multiple lines:
    // https://github.com/SixLabors/ImageSharp/pull/2172
    [Theory]
    [WithFile(Github_RLE_legacy, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_LegacyFormat<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit32RleTopLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_Decode_Resize<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        DecoderOptions options = new()
        {
            TargetSize = new Size { Width = 150, Height = 150 }
        };

        using Image<TPixel> image = provider.GetImage(TgaDecoder.Instance, options);

        FormattableString details = $"{options.TargetSize.Value.Width}_{options.TargetSize.Value.Height}";

        image.DebugSave(provider, testOutputDetails: details, appendPixelTypeToFileName: false);

        // Floating point differences in FMA used in the ResizeKernel result in minor pixel differences.
        // Output have been manually verified.
        // For more details see discussion: https://github.com/SixLabors/ImageSharp/pull/1513#issuecomment-763643594
        image.CompareToReferenceOutput(
            ImageComparer.TolerantPercentage(Fma.IsSupported ? 0.0001F : 0.0016F),
            provider,
            testOutputDetails: details,
            appendPixelTypeToFileName: false);
    }

    // https://github.com/SixLabors/ImageSharp/issues/2629
    [Theory]
    [WithFile(Issue2629, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_Issue2629<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (Image<TPixel> image = provider.GetImage(TgaDecoder.Instance))
        {
            image.DebugSave(provider);
            ImageComparingUtils.CompareWithReferenceDecoder(provider, image);
        }
    }

    [Theory]
    [WithFile(Bit16BottomLeft, PixelTypes.Rgba32)]
    [WithFile(Bit24BottomLeft, PixelTypes.Rgba32)]
    [WithFile(Bit32BottomLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_DegenerateMemoryRequest_ShouldTranslateTo_ImageFormatException<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        provider.LimitAllocatorBufferCapacity().InPixelsSqrt(10);
        InvalidImageContentException ex = Assert.Throws<InvalidImageContentException>(() => provider.GetImage(TgaDecoder.Instance));
        Assert.IsType<InvalidMemoryOperationException>(ex.InnerException);
    }

    [Theory]
    [WithFile(Bit24BottomLeft, PixelTypes.Rgba32)]
    [WithFile(Bit32BottomLeft, PixelTypes.Rgba32)]
    public void TgaDecoder_CanDecode_WithLimitedAllocatorBufferCapacity(TestImageProvider<Rgba32> provider)
    {
        static void RunTest(string providerDump, string nonContiguousBuffersStr)
        {
            TestImageProvider<Rgba32> provider = BasicSerializer.Deserialize<TestImageProvider<Rgba32>>(providerDump);

            provider.LimitAllocatorBufferCapacity().InPixelsSqrt(100);

            using Image<Rgba32> image = provider.GetImage(TgaDecoder.Instance);
            image.DebugSave(provider, testOutputDetails: nonContiguousBuffersStr);

            if (TestEnvironment.IsWindows)
            {
                image.CompareToOriginal(provider);
            }
        }

        string providerDump = BasicSerializer.Serialize(provider);
        RemoteExecutor.Invoke(
                RunTest,
                providerDump,
                "Disco")
            .Dispose();
    }

    /// <summary>
    /// A file that is shorter than the 18-byte header is a structural error. Identify and Decode throw.
    /// </summary>
    [Fact]
    public void TgaDecoder_TruncatedHeader_Throws()
    {
        // A valid 1x1 24-bit header without its last byte, the image descriptor.
        byte[] data = { 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 1, 0, 24 };

        using MemoryStream identifyStream = new(data, false);
        Assert.Throws<InvalidImageContentException>(() => TgaDecoder.Instance.Identify(DecoderOptions.Default, identifyStream));

        using MemoryStream decodeStream = new(data, false);
        Assert.Throws<InvalidImageContentException>(() => TgaDecoder.Instance.Decode<Rgba32>(DecoderOptions.Default, decodeStream));
    }

    /// <summary>
    /// Image type 0 has no image data, and type 15 is not defined. Both are structural errors. See TGA 2.0, field 3, page 6.
    /// </summary>
    /// <param name="imageType">The image type at header byte 2.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    public void TgaDecoder_NoImageDataOrUnknownImageType_Throws(byte imageType)
    {
        // A 1x1 24-bit image with top-left origin and one stored pixel.
        byte[] data = { 0, 0, imageType, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 1, 0, 24, 0x20, 0, 0, 255 };

        using MemoryStream identifyStream = new(data, false);
        Assert.Throws<InvalidImageContentException>(() => TgaDecoder.Instance.Identify(DecoderOptions.Default, identifyStream));

        using MemoryStream decodeStream = new(data, false);
        Assert.Throws<InvalidImageContentException>(() => TgaDecoder.Instance.Decode<Rgba32>(DecoderOptions.Default, decodeStream));
    }

    /// <summary>
    /// A color mapped image type without a color map is a structural error. See TGA 2.0, field 2, page 6.
    /// </summary>
    /// <param name="imageType">The image type at header byte 2.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(9)]
    public void TgaDecoder_ColorMappedWithoutColorMap_Throws(byte imageType)
    {
        // A 1x1 8-bit image with color map type 0 and top-left origin. The pixel data is valid for both types: one raw RLE packet with one index,
        // or two uncompressed indices.
        byte[] data = { 0, 0, imageType, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 1, 0, 8, 0x20, 0, 0 };

        Assert.Throws<InvalidImageContentException>(() => Image.Identify(data));
        Assert.Throws<InvalidImageContentException>(() =>
        {
            using Image<Rgba32> image = Image.Load<Rgba32>(data);
        });
    }

    /// <summary>
    /// A true-color image with a color map decodes 16-bit and 24-bit pixels as true color and skips the color map. See TGA 2.0, field 2, page 6. An 8-bit
    /// pixel is a color map index, so the colors of the color map stay in the image.
    /// </summary>
    /// <param name="pixelDepth">The pixel depth at header byte 16.</param>
    /// <param name="pixel">The stored pixel.</param>
    /// <param name="red">The expected red component.</param>
    /// <param name="blue">The expected blue component.</param>
    [Theory]
    [InlineData(24, new byte[] { 0, 0, 255 }, 255, 0)]
    [InlineData(16, new byte[] { 0x00, 0x7C }, 255, 0)]
    [InlineData(8, new byte[] { 0 }, 0, 255)]
    public void TgaDecoder_TrueColorWithColorMap_UsesColorMapOnlyFor8Bit(byte pixelDepth, byte[] pixel, byte red, byte blue)
    {
        // A 1x1 true-color image with one 24-bit color map entry (blue), then one stored pixel. The 16-bit and 24-bit pixels are red.
        byte[] header = { 0, 1, 2, 0, 0, 1, 0, 24, 0, 0, 0, 0, 1, 0, 1, 0, pixelDepth, 0x20, 255, 0, 0 };
        byte[] data = new byte[header.Length + pixel.Length];
        header.CopyTo(data, 0);
        pixel.CopyTo(data, header.Length);

        using Image<Rgba32> image = Image.Load<Rgba32>(data);
        Assert.Equal(new Rgba32(red, 0, blue, 255), image[0, 0]);
    }

    /// <summary>
    /// The width and the height are unsigned 16-bit values. See TGA 2.0, fields 5.3 and 5.4.
    /// </summary>
    [Fact]
    public void TgaDecoder_WidthAbove32767_Decodes()
    {
        // A 40000x1 8-bit black and white image with top-left origin. Each pixel has the gray value 0x80.
        const int width = 40000;
        byte[] data = new byte[18 + width];
        byte[] header = { 0, 0, 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x40, 0x9C, 1, 0, 8, 0x20 };
        header.CopyTo(data, 0);
        data.AsSpan(18).Fill(0x80);

        ImageInfo info = Image.Identify(data);
        Assert.Equal(width, info.Width);

        using Image<L8> image = Image.Load<L8>(data);
        Assert.Equal(width, image.Width);
        Assert.Equal(0x80, image[0, 0].PackedValue);
        Assert.Equal(0x80, image[width - 1, 0].PackedValue);
    }

    /// <summary>
    /// An RLE image decodes one row at a time. Thus it does not need one buffer for the stored pixels of the whole image, and a packet can continue in the
    /// next row. See TGA 2.0, section "Run-Length Encoding of Images".
    /// </summary>
    [Fact]
    public void TgaDecoder_RunLengthEncoded_DoesNotNeedWholeImageBuffer()
    {
        // A 1000x512 24-bit RLE image with top-left origin. The stored pixels need 1.5 MB, which is more than the 1 MB single buffer limit. The pixel
        // buffer of the image is a memory group, which the single buffer limit does not apply to. Each run packet has 128 pixels, and the colors of the
        // packets alternate between red and blue. A row has 1000 pixels, so the packets continue in the next row.
        const int width = 1000;
        const int height = 512;
        const int packetCount = width * height / 128;
        byte[] data = new byte[18 + (packetCount * 4)];
        byte[] header = { 0, 0, 10, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xE8, 0x03, 0x00, 0x02, 24, 0x20 };
        header.CopyTo(data, 0);

        int offset = 18;
        for (int i = 0; i < packetCount; i++)
        {
            // Each run packet stores one pixel as B, G, R.
            data[offset++] = 0xFF;
            data[offset++] = (byte)(i % 2 == 0 ? 0 : 255);
            data[offset++] = 0;
            data[offset++] = (byte)(i % 2 == 0 ? 255 : 0);
        }

        Configuration configuration = Configuration.Default.Clone();
        configuration.MemoryAllocator = MemoryAllocator.Create(new MemoryAllocatorOptions { SingleBufferAllocationLimitMegabytes = 1 });
        DecoderOptions options = new() { Configuration = configuration };

        using Image<Rgba32> image = Image.Load<Rgba32>(options, data);

        Rgba32 red = new(255, 0, 0, 255);
        Rgba32 blue = new(0, 0, 255, 255);
        Rgba32[] expectedPixels = new Rgba32[width * height];
        for (int i = 0; i < expectedPixels.Length; i++)
        {
            expectedPixels[i] = (i / 128) % 2 == 0 ? red : blue;
        }

        using Image<Rgba32> expected = Image.LoadPixelData<Rgba32>(expectedPixels, width, height);
        ImageComparer.Exact.VerifySimilarity(expected, image);
    }

    /// <summary>
    /// A run length packet that writes past the last pixel of the image is damaged image content.
    /// </summary>
    [Fact]
    public void TgaDecoder_RunLengthPacketPastImageEnd_ThrowsInvalidImageContentException()
    {
        // A 2x1 24-bit RLE image with one run packet that repeats a red BGR pixel 3 times.
        byte[] data = { 0, 0, 10, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 1, 0, 24, 0x20, 0x82, 0, 0, 255 };

        Assert.Throws<InvalidImageContentException>(() =>
        {
            using Image<Rgba32> image = Image.Load<Rgba32>(data);
        });
    }

    /// <summary>
    /// A 16-bit black and white image with 0 alpha bits decodes as opaque. Without alpha bits, the second byte of a pixel is not alpha. See TGA 2.0,
    /// field 5.6, page 8.
    /// </summary>
    /// <param name="imageType">The image type at header byte 2.</param>
    /// <param name="imageDescriptor">The image descriptor at header byte 17. It has 0 alpha bits and sets the origin.</param>
    /// <param name="pixelData">The stored pixel data.</param>
    [Theory]
    [InlineData(3, 0x20, new byte[] { 0x40, 0x00 })]
    [InlineData(3, 0x30, new byte[] { 0x40, 0x00 })]
    [InlineData(11, 0x20, new byte[] { 0x80, 0x40, 0x00 })]
    public void TgaDecoder_BlackAndWhite16BitWithoutAlphaBits_DecodesOpaque(byte imageType, byte imageDescriptor, byte[] pixelData)
    {
        // A 1x1 black and white image with 16 bits per pixel. The pixel has the gray value 0x40, and its second byte is 0.
        byte[] header = { 0, 0, imageType, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 1, 0, 16, imageDescriptor };
        byte[] data = new byte[header.Length + pixelData.Length];
        header.CopyTo(data, 0);
        pixelData.CopyTo(data, header.Length);

        using Image<Rgba32> image = Image.Load<Rgba32>(data);
        Assert.Equal(new Rgba32(0x40, 0x40, 0x40, 255), image[0, 0]);
    }

    /// <summary>
    /// Gets color mapped images and their expected pixels. Each image has the image descriptor 0x20 (top-left origin, 0 alpha bits) and 8-bit indices.
    /// </summary>
    public static TheoryData<byte, ushort, byte, byte[], byte[], Rgba32[]> ColorMapLayouts
    {
        get
        {
            Rgba32 red = new(255, 0, 0, 255);
            Rgba32 blue = new(0, 0, 255, 255);

            // 32768 24-bit entries. Entry 0 is blue and entry 1 is red. The length is more than 32767, so it needs the unsigned 16-bit read.
            byte[] longColorMap = new byte[32768 * 3];
            longColorMap[0] = 255;
            longColorMap[5] = 255;

            return new TheoryData<byte, ushort, byte, byte[], byte[], Rgba32[]>
            {
                // The stored entries start at index 2: index 2 is red, index 3 is blue (B, G, R order).
                { 1, 2, 24, new byte[] { 0, 0, 255, 255, 0, 0 }, new byte[] { 3, 2 }, new[] { blue, red } },

                // The same color map with RLE data: one raw packet with two indices.
                { 9, 2, 24, new byte[] { 0, 0, 255, 255, 0, 0 }, new byte[] { 1, 3, 2 }, new[] { blue, red } },

                // A color map with 32768 entries.
                { 1, 0, 24, longColorMap, new byte[] { 1, 0 }, new[] { red, blue } },

                // 8-bit entries are gray values.
                { 1, 0, 8, new byte[] { 0x10, 0x80 }, new byte[] { 1, 0 }, new[] { new Rgba32(0x80, 0x80, 0x80, 255), new Rgba32(0x10, 0x10, 0x10, 255) } },

                // A 15-bit entry uses two bytes, and its 16th bit is not alpha. 0x7C00 is red and 0x001F is blue.
                { 1, 0, 15, new byte[] { 0x00, 0x7C, 0x1F, 0x00 }, new byte[] { 1, 0 }, new[] { blue, red } },
            };
        }
    }

    /// <summary>
    /// The color map stores the entries from index CMapStart on, and CMapLength is an unsigned 16-bit value. See TGA 2.0, fields 4.1 to 4.3, page 7.
    /// </summary>
    /// <param name="imageType">The image type at header byte 2.</param>
    /// <param name="colorMapStart">The color map index of the first stored entry.</param>
    /// <param name="colorMapDepth">The bits of one color map entry.</param>
    /// <param name="colorMap">The stored color map entries.</param>
    /// <param name="pixelData">The stored pixel data of a 2x1 image.</param>
    /// <param name="expectedPixels">The expected pixels.</param>
    [Theory]
    [MemberData(nameof(ColorMapLayouts))]
    public void TgaDecoder_ColorMap_DecodesStoredEntries(
        byte imageType,
        ushort colorMapStart,
        byte colorMapDepth,
        byte[] colorMap,
        byte[] pixelData,
        Rgba32[] expectedPixels)
    {
        int entrySize = (colorMapDepth + 7) / 8;
        int colorMapLength = colorMap.Length / entrySize;
        byte[] header =
        {
            0, 1, imageType, (byte)colorMapStart, (byte)(colorMapStart >> 8), (byte)colorMapLength, (byte)(colorMapLength >> 8), colorMapDepth,
            0, 0, 0, 0, 2, 0, 1, 0, 8, 0x20
        };

        byte[] data = new byte[header.Length + colorMap.Length + pixelData.Length];
        header.CopyTo(data, 0);
        colorMap.CopyTo(data, header.Length);
        pixelData.CopyTo(data, header.Length + colorMap.Length);

        using Image<Rgba32> expected = Image.LoadPixelData<Rgba32>(expectedPixels, 2, 1);
        using Image<Rgba32> image = Image.Load<Rgba32>(data);
        ImageComparer.Exact.VerifySimilarity(expected, image);
    }

    /// <summary>
    /// A color map index outside the stored entries is invalid image content. The stored entries start at index 2 and end at index 3. See TGA 2.0,
    /// field 4.1, page 7.
    /// </summary>
    /// <param name="imageType">The image type at header byte 2.</param>
    /// <param name="index">The color map index of the one pixel.</param>
    [Theory]
    [InlineData(1, 4)]
    [InlineData(1, 1)]
    [InlineData(9, 4)]
    [InlineData(9, 1)]
    public void TgaDecoder_IndexOutsideColorMap_ThrowsInvalidImageContentException(byte imageType, byte index)
    {
        // A 1x1 image with top-left origin, 8-bit indices and two 24-bit color map entries from index 2. The RLE data is one raw packet with one index.
        byte[] headerAndColorMap = { 0, 1, imageType, 2, 0, 2, 0, 24, 0, 0, 0, 0, 1, 0, 1, 0, 8, 0x20, 0, 0, 255, 255, 0, 0 };
        byte[] pixelData = imageType == 9 ? new byte[] { 0, index } : new byte[] { index };
        byte[] data = new byte[headerAndColorMap.Length + pixelData.Length];
        headerAndColorMap.CopyTo(data, 0);
        pixelData.CopyTo(data, headerAndColorMap.Length);

        Assert.Throws<InvalidImageContentException>(() =>
        {
            using Image<Rgba32> image = Image.Load<Rgba32>(data);
        });
    }

    /// <summary>
    /// Identify and Decode both reject a zero width or height.
    /// </summary>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    public void TgaDecoder_ZeroSize_Throws(byte width, byte height)
    {
        // A 24-bit image with top-left origin and one stored pixel.
        byte[] data = { 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, width, 0, height, 0, 24, 0x20, 0, 0, 255 };

        using MemoryStream identifyStream = new(data, false);
        Assert.Throws<InvalidImageContentException>(() => TgaDecoder.Instance.Identify(DecoderOptions.Default, identifyStream));

        using MemoryStream decodeStream = new(data, false);
        Assert.Throws<InvalidImageContentException>(() => TgaDecoder.Instance.Decode<Rgba32>(DecoderOptions.Default, decodeStream));
    }
}
