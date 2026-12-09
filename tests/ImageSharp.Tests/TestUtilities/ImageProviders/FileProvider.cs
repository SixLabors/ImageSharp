// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.PixelFormats;
using Xunit.Sdk;

namespace SixLabors.ImageSharp.Tests;

public abstract partial class TestImageProvider<TPixel> : IXunitSerializable
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <summary>
    /// Provides test images that are decoded from an input file.
    /// </summary>
    internal class FileProvider : TestImageProvider<TPixel>, IXunitSerializable
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="FileProvider"/> class for deserialization.
        /// </summary>
        public FileProvider()
        {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="FileProvider"/> class.
        /// </summary>
        /// <param name="filePath">The file path relative to the input images folder.</param>
        public FileProvider(string filePath) => this.FilePath = filePath;

        /// <summary>
        /// Gets the file path relative to the input images folder.
        /// </summary>
        public string FilePath { get; private set; }

        /// <inheritdoc/>
        public override string SourceFileOrDescription => this.FilePath;

        /// <inheritdoc/>
        public override Image<TPixel> GetImage()
        {
            IImageDecoder decoder = TestEnvironment.GetReferenceDecoder(this.FilePath);
            return this.GetImage(decoder);
        }

        /// <inheritdoc/>
        public override Image<TPixel> GetImage(IImageDecoder decoder, DecoderOptions options)
        {
            Guard.NotNull(decoder, nameof(decoder));
            Guard.NotNull(options, nameof(options));

            options.SetConfiguration(this.Configuration);

            using MemoryStream stream = new(TestFile.Create(this.FilePath).Bytes, false);
            return decoder.Decode<TPixel>(options, stream);
        }

        /// <inheritdoc/>
        public override async Task<Image<TPixel>> GetImageAsync(IImageDecoder decoder, DecoderOptions options)
        {
            Guard.NotNull(decoder, nameof(decoder));
            Guard.NotNull(options, nameof(options));

            options.SetConfiguration(this.Configuration);

            await using FileStream stream = System.IO.File.OpenRead(TestFile.GetInputFileFullPath(this.FilePath));
            return await decoder.DecodeAsync<TPixel>(options, stream);
        }

        /// <inheritdoc/>
        public override Image<TPixel> GetImage<T>(ISpecializedImageDecoder<T> decoder, T options)
        {
            Guard.NotNull(decoder, nameof(decoder));
            Guard.NotNull(options, nameof(options));

            options.GeneralOptions.SetConfiguration(this.Configuration);

            using MemoryStream stream = new(TestFile.Create(this.FilePath).Bytes, false);
            return decoder.Decode<TPixel>(options, stream);
        }

        /// <inheritdoc/>
        public override async Task<Image<TPixel>> GetImageAsync<T>(ISpecializedImageDecoder<T> decoder, T options)
        {
            Guard.NotNull(decoder, nameof(decoder));
            Guard.NotNull(options, nameof(options));

            options.GeneralOptions.SetConfiguration(this.Configuration);

            await using FileStream stream = System.IO.File.OpenRead(TestFile.GetInputFileFullPath(this.FilePath));
            return await decoder.DecodeAsync<TPixel>(options, stream);
        }

        /// <inheritdoc/>
        public override void Deserialize(IXunitSerializationInfo info)
        {
            this.FilePath = info.GetValue<string>("path");

            // The base class initializes Utility from SourceFileOrDescription, so FilePath must be set first.
            base.Deserialize(info);
        }

        /// <inheritdoc/>
        public override void Serialize(IXunitSerializationInfo info)
        {
            base.Serialize(info);
            info.AddValue("path", this.FilePath);
        }
    }

    /// <summary>
    /// Gets the file path of a file provider.
    /// </summary>
    /// <param name="provider">The provider.</param>
    /// <returns>The file path, or <see langword="null"/> if the provider is not a file provider.</returns>
    public static string GetFilePathOrNull(ITestImageProvider provider)
    {
        FileProvider fileProvider = provider as FileProvider;
        return fileProvider?.FilePath;
    }
}
