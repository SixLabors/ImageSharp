// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using Moq;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Ani;
using SixLabors.ImageSharp.Formats.Bmp;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.Formats.Heif;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Pbm;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Tga;
using SixLabors.ImageSharp.Formats.Tiff;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Tests.Formats;

public class ImageFormatManagerTests
{
    public ImageFormatManager FormatsManagerEmpty { get; }

    public ImageFormatManager DefaultFormatsManager { get; }

    public ImageFormatManagerTests()
    {
        this.DefaultFormatsManager = Configuration.CreateDefaultInstance().ImageFormatsManager;
        this.FormatsManagerEmpty = new ImageFormatManager();
    }

    [Fact]
    public void IfAutoLoadWellKnownFormatsIsTrueAllFormatsAreLoaded()
    {
        Assert.Single(this.DefaultFormatsManager.ImageEncoders.Select(item => item.Value).OfType<AniEncoder>());
        Assert.Single(this.DefaultFormatsManager.ImageEncoders.Select(item => item.Value).OfType<PbmEncoder>());
        Assert.Single(this.DefaultFormatsManager.ImageEncoders.Select(item => item.Value).OfType<PngEncoder>());
        Assert.Single(this.DefaultFormatsManager.ImageEncoders.Select(item => item.Value).OfType<BmpEncoder>());
        Assert.Single(this.DefaultFormatsManager.ImageEncoders.Select(item => item.Value).OfType<JpegEncoder>());
        Assert.Single(this.DefaultFormatsManager.ImageEncoders.Select(item => item.Value).OfType<GifEncoder>());
        Assert.Single(this.DefaultFormatsManager.ImageEncoders.Select(item => item.Value).OfType<HeifEncoder>());
        Assert.Single(this.DefaultFormatsManager.ImageEncoders.Select(item => item.Value).OfType<TgaEncoder>());
        Assert.Single(this.DefaultFormatsManager.ImageEncoders.Select(item => item.Value).OfType<TiffEncoder>());
        Assert.Single(this.DefaultFormatsManager.ImageEncoders.Select(item => item.Value).OfType<WebpEncoder>());

        Assert.Single(this.DefaultFormatsManager.ImageDecoders.Select(item => item.Value).OfType<AniDecoder>());
        Assert.Single(this.DefaultFormatsManager.ImageDecoders.Select(item => item.Value).OfType<PbmDecoder>());
        Assert.Single(this.DefaultFormatsManager.ImageDecoders.Select(item => item.Value).OfType<PngDecoder>());
        Assert.Single(this.DefaultFormatsManager.ImageDecoders.Select(item => item.Value).OfType<BmpDecoder>());
        Assert.Single(this.DefaultFormatsManager.ImageDecoders.Select(item => item.Value).OfType<JpegDecoder>());
        Assert.Single(this.DefaultFormatsManager.ImageDecoders.Select(item => item.Value).OfType<GifDecoder>());
        Assert.Single(this.DefaultFormatsManager.ImageDecoders.Select(item => item.Value).OfType<HeifDecoder>());
        Assert.Single(this.DefaultFormatsManager.ImageDecoders.Select(item => item.Value).OfType<TgaDecoder>());
        Assert.Single(this.DefaultFormatsManager.ImageDecoders.Select(item => item.Value).OfType<TiffDecoder>());
        Assert.Single(this.DefaultFormatsManager.ImageDecoders.Select(item => item.Value).OfType<WebpDecoder>());
    }

    [Fact]
    public void AddImageFormatDetectorNullThrows()
        => Assert.Throws<ArgumentNullException>(() => this.DefaultFormatsManager.AddImageFormatDetector(null));

    [Fact]
    public void RegisterNullMimeTypeEncoder()
    {
        Assert.Throws<ArgumentNullException>(() => this.DefaultFormatsManager.SetEncoder(null, new Mock<IImageEncoder>().Object));
        Assert.Throws<ArgumentNullException>(() => this.DefaultFormatsManager.SetEncoder(BmpFormat.Instance, null));
        Assert.Throws<ArgumentNullException>(() => this.DefaultFormatsManager.SetEncoder(null, null));
    }

    [Fact]
    public void RegisterNullSetDecoder()
    {
        Assert.Throws<ArgumentNullException>(() => this.DefaultFormatsManager.SetDecoder(null, new Mock<IImageDecoder>().Object));
        Assert.Throws<ArgumentNullException>(() => this.DefaultFormatsManager.SetDecoder(BmpFormat.Instance, null));
        Assert.Throws<ArgumentNullException>(() => this.DefaultFormatsManager.SetDecoder(null, null));
    }

    [Fact]
    public void RegisterMimeTypeEncoderReplacesLast()
    {
        IImageEncoder encoder1 = new Mock<IImageEncoder>().Object;
        this.FormatsManagerEmpty.SetEncoder(TestFormat.GlobalTestFormat, encoder1);
        IImageEncoder found = this.FormatsManagerEmpty.GetEncoder(TestFormat.GlobalTestFormat);
        Assert.Equal(encoder1, found);

        IImageEncoder encoder2 = new Mock<IImageEncoder>().Object;
        this.FormatsManagerEmpty.SetEncoder(TestFormat.GlobalTestFormat, encoder2);
        IImageEncoder found2 = this.FormatsManagerEmpty.GetEncoder(TestFormat.GlobalTestFormat);
        Assert.Equal(encoder2, found2);
        Assert.NotEqual(found, found2);
    }

    [Fact]
    public void RegisterMimeTypeDecoderReplacesLast()
    {
        IImageDecoder decoder1 = new Mock<IImageDecoder>().Object;
        this.FormatsManagerEmpty.SetDecoder(TestFormat.GlobalTestFormat, decoder1);
        IImageDecoder found = this.FormatsManagerEmpty.GetDecoder(TestFormat.GlobalTestFormat);
        Assert.Equal(decoder1, found);

        IImageDecoder decoder2 = new Mock<IImageDecoder>().Object;
        this.FormatsManagerEmpty.SetDecoder(TestFormat.GlobalTestFormat, decoder2);
        IImageDecoder found2 = this.FormatsManagerEmpty.GetDecoder(TestFormat.GlobalTestFormat);
        Assert.Equal(decoder2, found2);
        Assert.NotEqual(found, found2);
    }

    [Fact]
    public void AddFormatCallsConfig()
    {
        Mock<IImageFormatConfigurationModule> provider = new();
        Configuration config = new();
        config.Configure(provider.Object);

        provider.Verify(x => x.Configure(config));
    }

    [Fact]
    public void DetectFormatAllocatesCleanBuffer()
    {
        byte[] jpegImage;
        using (MemoryStream buffer = new())
        {
            using Image<Rgba32> image = new(100, 100);
            image.SaveAsJpeg(buffer);
            jpegImage = buffer.ToArray();
        }

        IImageFormat format = Image.DetectFormat(jpegImage);
        Assert.IsType<JpegFormat>(format);

        byte[] invalidImage = [1, 2, 3];
        Assert.Throws<UnknownImageFormatException>(() => Image.DetectFormat(invalidImage));
    }
}
