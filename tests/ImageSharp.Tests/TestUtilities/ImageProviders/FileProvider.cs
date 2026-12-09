// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Collections.Concurrent;
using System.Reflection;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;
using Xunit.Sdk;

namespace SixLabors.ImageSharp.Tests;

public abstract partial class TestImageProvider<TPixel> : IXunitSerializable
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <summary>
    /// Provides test images that are decoded from an input file.
    /// </summary>
    /// <remarks>
    /// With the default allocator, the synchronous calls keep each decoded image in a cache for the whole test run and
    /// return a clone of it. A decode with the same file, pixel type, decoder, options and configuration values runs once, unless
    /// two tests start the same decode at the same time. Then each test decodes, and the cache keeps one result.
    /// Tests that monitor allocations always decode.
    /// </remarks>
    internal class FileProvider : TestImageProvider<TPixel>, IXunitSerializable
    {
        /// <summary>
        /// Identifies a decode by the values that the decode reads.
        /// </summary>
        /// <remarks>
        /// Each provider has its own <see cref="ImageSharp.Configuration"/> instance, so the key compares the configuration values and not
        /// the configuration reference. Thus providers of different tests share a decode when their values are equal.
        /// </remarks>
        private sealed class Key : IEquatable<Key>
        {
            private readonly PixelTypes pixelType;

            private readonly string filePath;

            private readonly Type decoderType;

            private readonly Dictionary<string, object> values = [];

            private readonly HashSet<KeyValuePair<IImageFormat, IImageDecoder>> registeredDecoders;

            /// <summary>
            /// Initializes a new instance of the <see cref="Key"/> class.
            /// </summary>
            /// <param name="pixelType">The pixel type of the decoded image.</param>
            /// <param name="filePath">The input file path.</param>
            /// <param name="decoder">The decoder.</param>
            /// <param name="configuration">The provider configuration that the decode uses.</param>
            /// <param name="options">The general decoder options.</param>
            /// <param name="specialized">The specialized decoder options, or <see langword="null"/>.</param>
            public Key(
                PixelTypes pixelType,
                string filePath,
                IImageDecoder decoder,
                Configuration configuration,
                DecoderOptions options,
                ISpecializedDecoderOptions specialized)
            {
                this.pixelType = pixelType;
                this.filePath = filePath;
                this.decoderType = decoder.GetType();

                // Reference decoders such as MagickReferenceDecoder keep settings in fields, so two instances of one type can decode
                // differently.
                const BindingFlags fieldFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
                for (Type type = this.decoderType; type != typeof(object); type = type.BaseType)
                {
                    foreach (FieldInfo field in type.GetFields(fieldFlags))
                    {
                        this.values[$"{type.FullName}.{field.Name}"] = field.GetValue(decoder);
                    }
                }

                AddPropertyValues(this.values, options);
                if (specialized is not null)
                {
                    AddPropertyValues(this.values, specialized);
                }

                // The decode uses the provider configuration, not the configuration of the options.
                this.values[nameof(configuration.MaxDegreeOfParallelism)] = configuration.MaxDegreeOfParallelism;
                this.values[nameof(configuration.StreamProcessingBufferSize)] = configuration.StreamProcessingBufferSize;
                this.values[nameof(configuration.PreferContiguousImageBuffers)] = configuration.PreferContiguousImageBuffers;
                this.values[nameof(configuration.ReadOrigin)] = configuration.ReadOrigin;
                this.values[nameof(configuration.WorkingBufferSizeHintInBytes)] = configuration.WorkingBufferSizeHintInBytes;

                // The registered decoders give the format of the decoded metadata. The order of the registrations has no effect.
                this.registeredDecoders = [.. configuration.ImageFormatsManager.ImageDecoders];
            }

            /// <inheritdoc/>
            public bool Equals(Key other)
            {
                if (other is null)
                {
                    return false;
                }

                if (this.pixelType != other.pixelType
                    || this.filePath != other.filePath
                    || this.decoderType != other.decoderType
                    || this.values.Count != other.values.Count
                    || !this.registeredDecoders.SetEquals(other.registeredDecoders))
                {
                    return false;
                }

                foreach (KeyValuePair<string, object> value in this.values)
                {
                    if (!other.values.TryGetValue(value.Key, out object otherValue) || !Equals(value.Value, otherValue))
                    {
                        return false;
                    }
                }

                return true;
            }

            /// <inheritdoc/>
            public override bool Equals(object obj) => this.Equals(obj as Key);

            /// <inheritdoc/>
            public override int GetHashCode() => HashCode.Combine(this.pixelType, this.filePath, this.decoderType);

            /// <summary>
            /// Adds the value of each instance property of the options, except the configuration and the general options.
            /// </summary>
            /// <param name="values">The values of the key.</param>
            /// <param name="options">The decoder options.</param>
            private static void AddPropertyValues(Dictionary<string, object> values, object options)
            {
                const BindingFlags propertyFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;

                // The key adds the configuration values and the general options separately.
                for (Type type = options.GetType(); type != typeof(object); type = type.BaseType)
                {
                    foreach (PropertyInfo property in type.GetProperties(propertyFlags))
                    {
                        if (property.PropertyType != typeof(Configuration) && property.PropertyType != typeof(DecoderOptions))
                        {
                            values[$"{type.FullName}.{property.Name}"] = property.GetValue(options);
                        }
                    }
                }
            }
        }

        private static readonly ConcurrentDictionary<Key, Image<TPixel>> Cache = new();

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

            if (!this.UseCache())
            {
                return this.DecodeImage(decoder, options);
            }

            Key key = new(this.PixelType, this.FilePath, decoder, this.Configuration, options, null);
            if (!Cache.TryGetValue(key, out Image<TPixel> cachedImage))
            {
                cachedImage = AddToCache(key, this.DecodeImage(decoder, options));
            }

            return cachedImage.Clone(this.Configuration);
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

            if (!this.UseCache())
            {
                return this.DecodeImage(decoder, options);
            }

            Key key = new(this.PixelType, this.FilePath, decoder, this.Configuration, options.GeneralOptions, options);
            if (!Cache.TryGetValue(key, out Image<TPixel> cachedImage))
            {
                cachedImage = AddToCache(key, this.DecodeImage(decoder, options));
            }

            return cachedImage.Clone(this.Configuration);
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

        /// <summary>
        /// Adds a decoded image to the cache.
        /// </summary>
        /// <param name="key">The key of the decode.</param>
        /// <param name="image">The decoded image.</param>
        /// <returns>The cached image. This is <paramref name="image"/>, or the image of a test that added the same decode first.</returns>
        private static Image<TPixel> AddToCache(Key key, Image<TPixel> image)
        {
            Image<TPixel> cachedImage = Cache.GetOrAdd(key, image);

            // Two tests can decode the same key at the same time. The image that is not cached must release its buffers.
            if (!ReferenceEquals(cachedImage, image))
            {
                image.Dispose();
            }

            return cachedImage;
        }

        /// <summary>
        /// Gets a value indicating whether a decode can use the cache.
        /// </summary>
        /// <returns><see langword="true"/> if the decode can use the cache; otherwise, <see langword="false"/>.</returns>
        private bool UseCache()
        {
            // A test that sets its own allocator or monitors allocations must see the allocations of the decode.
            return this.Configuration.MemoryAllocator == MemoryAllocator.Default
                && !MemoryAllocatorValidator.MonitoringAllocations;
        }

        /// <summary>
        /// Decodes the file with the provider configuration.
        /// </summary>
        /// <param name="decoder">The decoder.</param>
        /// <param name="options">The general decoder options.</param>
        /// <returns>The decoded image.</returns>
        private Image<TPixel> DecodeImage(IImageDecoder decoder, DecoderOptions options)
        {
            options.SetConfiguration(this.Configuration);

            using MemoryStream stream = new(TestFile.Create(this.FilePath).Bytes, false);
            return decoder.Decode<TPixel>(options, stream);
        }

        /// <summary>
        /// Decodes the file with the provider configuration.
        /// </summary>
        /// <typeparam name="T">The type of the specialized decoder options.</typeparam>
        /// <param name="decoder">The decoder.</param>
        /// <param name="options">The specialized decoder options.</param>
        /// <returns>The decoded image.</returns>
        private Image<TPixel> DecodeImage<T>(ISpecializedImageDecoder<T> decoder, T options)
            where T : class, ISpecializedDecoderOptions
        {
            options.GeneralOptions.SetConfiguration(this.Configuration);

            using MemoryStream stream = new(TestFile.Create(this.FilePath).Bytes, false);
            return decoder.Decode<TPixel>(options, stream);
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
