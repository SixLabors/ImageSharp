// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing.Processors.Dithering;
using SixLabors.ImageSharp.Processing.Processors.Quantization;

namespace SixLabors.ImageSharp.Tests;

public class QuantizedImageTests
{
    private static Configuration Configuration => Configuration.Default;

    [Fact]
    public void QuantizeFrame_DiffusesErrorWithinOffsetBounds()
    {
        using Image<Rgba32> image = new(6, 4, new Rgba32(112, 112, 112, 255));
        PaletteQuantizer quantizer = new(new[] { Color.Black, Color.White }, new QuantizerOptions { Dither = ErrorDither.FloydSteinberg });
        using IQuantizer<Rgba32> frameQuantizer = quantizer.CreatePixelSpecificQuantizer<Rgba32>(image.Configuration);
        using IndexedImageFrame<Rgba32> result = frameQuantizer.QuantizeFrame(image.Frames.RootFrame, new Rectangle(3, 2, 2, 1));

        // The first pixel maps to black. Its right neighbor receives 112 * 7/16 = 49,
        // so its value rises to 161 and maps to white.
        ReadOnlySpan<byte> row = result.DangerousGetRowSpan(0);
        Assert.Equal(0, row[0]);
        Assert.Equal(1, row[1]);
    }

    [Fact]
    public void QuantizersDitherByDefault()
    {
        WernerPaletteQuantizer werner = new();
        WebSafePaletteQuantizer webSafe = new();
        HexadecatreeQuantizer hexadecatree = new();
        WuQuantizer wu = new();

        Assert.NotNull(werner.Options.Dither);
        Assert.NotNull(webSafe.Options.Dither);
        Assert.NotNull(hexadecatree.Options.Dither);
        Assert.NotNull(wu.Options.Dither);

        using (IQuantizer<Rgba32> quantizer = werner.CreatePixelSpecificQuantizer<Rgba32>(Configuration))
        {
            Assert.NotNull(quantizer.Options.Dither);
        }

        using (IQuantizer<Rgba32> quantizer = webSafe.CreatePixelSpecificQuantizer<Rgba32>(Configuration))
        {
            Assert.NotNull(quantizer.Options.Dither);
        }

        using (IQuantizer<Rgba32> quantizer = hexadecatree.CreatePixelSpecificQuantizer<Rgba32>(Configuration))
        {
            Assert.NotNull(quantizer.Options.Dither);
        }

        using (IQuantizer<Rgba32> quantizer = wu.CreatePixelSpecificQuantizer<Rgba32>(Configuration))
        {
            Assert.NotNull(quantizer.Options.Dither);
        }
    }

    [Theory]
    [WithFile(TestImages.Gif.Giphy, PixelTypes.Rgba32, true)]
    [WithFile(TestImages.Gif.Giphy, PixelTypes.Rgba32, false)]
    public void HexadecatreeQuantizerYieldsCorrectTransparentPixel<TPixel>(
        TestImageProvider<TPixel> provider,
        bool dither)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();

        QuantizerOptions options = new();
        if (!dither)
        {
            options.Dither = null;
        }

        HexadecatreeQuantizer quantizer = new(options);

        foreach (ImageFrame<TPixel> frame in image.Frames)
        {
            using IQuantizer<TPixel> frameQuantizer = quantizer.CreatePixelSpecificQuantizer<TPixel>(Configuration);
            using IndexedImageFrame<TPixel> quantized = frameQuantizer.BuildPaletteAndQuantizeFrame(frame, frame.Bounds);
            int index = this.GetTransparentIndex(quantized);
            Assert.Equal(index, quantized.DangerousGetRowSpan(0)[0]);
        }
    }

    [Theory]
    [WithFile(TestImages.Gif.Giphy, PixelTypes.Rgba32, true)]
    [WithFile(TestImages.Gif.Giphy, PixelTypes.Rgba32, false)]
    public void WuQuantizerYieldsCorrectTransparentPixel<TPixel>(TestImageProvider<TPixel> provider, bool dither)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();

        QuantizerOptions options = new();
        if (!dither)
        {
            options.Dither = null;
        }

        WuQuantizer quantizer = new(options);

        foreach (ImageFrame<TPixel> frame in image.Frames)
        {
            using IQuantizer<TPixel> frameQuantizer = quantizer.CreatePixelSpecificQuantizer<TPixel>(Configuration);
            using IndexedImageFrame<TPixel> quantized = frameQuantizer.BuildPaletteAndQuantizeFrame(frame, frame.Bounds);
            int index = this.GetTransparentIndex(quantized);
            Assert.Equal(index, quantized.DangerousGetRowSpan(0)[0]);
        }
    }

    // Test case for issue: https://github.com/SixLabors/ImageSharp/issues/1505
    [Theory]
    [WithFile(TestImages.Gif.Issues.Issue1505, PixelTypes.Rgba32)]
    public void Issue1505<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        HexadecatreeQuantizer hexadecatreeQuantizer = new();
        IQuantizer<TPixel> quantizer = hexadecatreeQuantizer.CreatePixelSpecificQuantizer<TPixel>(
            Configuration.Default,
            new QuantizerOptions { MaxColors = 128 });

        ImageFrame<TPixel> frame = image.Frames[0];
        quantizer.BuildPaletteAndQuantizeFrame(frame, frame.Bounds);
    }

    private int GetTransparentIndex<TPixel>(IndexedImageFrame<TPixel> quantized)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Transparent pixels are much more likely to be found at the end of a palette
        int index = -1;
        ReadOnlySpan<TPixel> paletteSpan = quantized.Palette.Span;
        Span<Rgba32> colorSpan = stackalloc Rgba32[QuantizerConstants.MaxColors].Slice(0, paletteSpan.Length);

        PixelOperations<TPixel>.Instance.To(quantized.Configuration, paletteSpan, colorSpan);
        for (int i = colorSpan.Length - 1; i >= 0; i--)
        {
            if (colorSpan[i].Equals(default))
            {
                index = i;
            }
        }

        return index;
    }
}
