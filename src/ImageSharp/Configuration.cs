// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Ani;
using SixLabors.ImageSharp.Formats.Bmp;
using SixLabors.ImageSharp.Formats.Cur;
using SixLabors.ImageSharp.Formats.Exr;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.Formats.Heif;
using SixLabors.ImageSharp.Formats.Ico;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Jxl;
using SixLabors.ImageSharp.Formats.Pbm;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Qoi;
using SixLabors.ImageSharp.Formats.Tga;
using SixLabors.ImageSharp.Formats.Tiff;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.IO;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.Processing;

namespace SixLabors.ImageSharp;

/// <summary>
/// Provides configuration which allows altering default behaviour or extending the library.
/// </summary>
public sealed class Configuration
{
    /// <summary>
    /// A lazily initialized configuration default instance.
    /// </summary>
    private static readonly Lazy<Configuration> Lazy = new(CreateDefaultInstance);
    private const int DefaultStreamProcessingBufferSize = 8096;
    private ConcurrentDictionary<object, object>? properties;

    /// <summary>
    /// Initializes a new instance of the <see cref="Configuration" /> class.
    /// </summary>
    public Configuration()
    {
        this.MaxDegreeOfParallelism = Environment.ProcessorCount;
        this.StreamProcessingBufferSize = DefaultStreamProcessingBufferSize;
        this.MemoryAllocator = MemoryAllocator.Default;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Configuration" /> class.
    /// </summary>
    /// <param name="configurationModules">A collection of configuration modules to register.</param>
    public Configuration(params IImageFormatConfigurationModule[] configurationModules)
        : this()
    {
        if (configurationModules != null)
        {
            foreach (IImageFormatConfigurationModule p in configurationModules)
            {
                p.Configure(this);
            }
        }
    }

    /// <summary>
    /// Gets the default <see cref="Configuration"/> instance.
    /// </summary>
    public static Configuration Default { get; } = Lazy.Value;

    /// <summary>
    /// Gets or sets the maximum number of concurrent tasks enabled in ImageSharp algorithms
    /// configured with this <see cref="Configuration"/> instance.
    /// A positive value limits the number of concurrent operations to the set value.
    /// If set to <c>-1</c>, there is no limit on the number of concurrently running operations.
    /// Defaults to <see cref="Environment.ProcessorCount"/>.
    /// </summary>
    public int MaxDegreeOfParallelism
    {
        get;
        set
        {
            if (value is 0 or < -1)
            {
                throw new ArgumentOutOfRangeException(nameof(this.MaxDegreeOfParallelism));
            }

            field = value;
        }
    }

    /// <summary>
    /// Gets or sets the size of the buffer to use when working with streams.
    /// Initialized with <see cref="DefaultStreamProcessingBufferSize"/> by default.
    /// </summary>
    public int StreamProcessingBufferSize
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);

            field = value;
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether to force image buffers to be contiguous whenever possible.
    /// </summary>
    /// <remarks>
    /// Contiguous allocations are not possible, if the image needs a buffer larger than <see cref="int.MaxValue"/>.
    /// </remarks>
    public bool PreferContiguousImageBuffers { get; set; }

    /// <summary>
    /// Gets a set of properties for the Configuration.
    /// </summary>
    /// <remarks>This can be used for storing global settings and defaults to be accessible to processors.</remarks>
    public IDictionary<object, object> Properties => this.PropertyStore;

    /// <summary>
    /// Gets the currently registered <see cref="IImageFormat"/>s.
    /// </summary>
    public IEnumerable<IImageFormat> ImageFormats => this.ImageFormatsManager.ImageFormats;

    /// <summary>
    /// Gets or sets the position in a stream to use for reading when using a seekable stream as an image data source.
    /// </summary>
    public ReadOrigin ReadOrigin { get; set; } = ReadOrigin.Current;

    /// <summary>
    /// Gets or the <see cref="ImageFormatManager"/> that is currently in use.
    /// </summary>
    public ImageFormatManager ImageFormatsManager { get; private set; } = new();

    /// <summary>
    /// Gets or sets the <see cref="Memory.MemoryAllocator"/> that is currently in use.
    /// Defaults to <see cref="MemoryAllocator.Default"/>.
    /// <para />
    /// Allocators are expensive, so it is strongly recommended to use only one busy instance per process.
    /// In case you need to customize it, you can ensure this by changing
    /// </summary>
    /// <remarks>
    /// It's possible to reduce allocator footprint by assigning a custom instance created with
    /// <see cref="MemoryAllocator.Create(MemoryAllocatorOptions)"/>, but note that since the default pooling
    /// allocators are expensive, it is strictly recommended to use a single process-wide allocator.
    /// You can ensure this by altering the allocator of <see cref="Default"/>, or by implementing custom application logic that
    /// manages allocator lifetime.
    /// <para />
    /// If an allocator has to be dropped for some reason, <see cref="MemoryAllocator.ReleaseRetainedResources"/>
    /// shall be invoked after disposing all associated <see cref="Image"/> instances.
    /// </remarks>
    public MemoryAllocator MemoryAllocator
    {
        get;
        set
        {
            Guard.NotNull(value, nameof(this.MemoryAllocator));
            field = value;
        }
    }

    /// <summary>
    /// Gets a value indicating whether <see cref="PixelFormats.PixelOperations{TPixel}"/> vector conversions
    /// expand sRGB to linear light on read and compress linear light to sRGB on write.
    /// </summary>
    public bool Compand => Volatile.Read(ref this.properties) is { } values && FindGraphicsOptions(values)?.Compand == true;

    /// <summary>
    /// Gets the maximum header size of all the formats.
    /// </summary>
    internal int MaxHeaderSize => this.ImageFormatsManager.MaxHeaderSize;

    /// <summary>
    /// Gets or sets the filesystem helper for accessing the local file system.
    /// </summary>
    internal IFileSystem FileSystem { get; set; } = new LocalFileSystem();

    /// <summary>
    /// Gets or sets the working buffer size hint for image processors.
    /// The default value is 1 MiB.
    /// </summary>
    /// <remarks>
    /// Processors use this hint to choose how much data to process at a time.
    /// The memory allocator enforces the allocation limits.
    /// </remarks>
    internal int WorkingBufferSizeHintInBytes { get; set; } = 1 * 1024 * 1024;

    /// <summary>
    /// Gets or sets the image operations provider factory.
    /// </summary>
    internal IImageProcessingContextFactory ImageOperationsProvider { get; set; } = new DefaultImageOperationsProviderFactory();

    /// <summary>
    /// Gets the shared property store. Pixel conversions can read the default companding mode without allocating it.
    /// </summary>
    private ConcurrentDictionary<object, object> PropertyStore => LazyInitializer.EnsureInitialized(ref this.properties);

    /// <summary>
    /// Registers a new format provider.
    /// </summary>
    /// <param name="configuration">The configuration provider to call configure on.</param>
    public void Configure(IImageFormatConfigurationModule configuration)
    {
        Guard.NotNull(configuration, nameof(configuration));
        configuration.Configure(this);
    }

    /// <summary>
    /// Copies this configuration and its property dictionary.
    /// </summary>
    /// <remarks>
    /// The copy has independent graphics options. It shares the allocator, format registrations and
    /// custom property values with the original. Replacing a property only affects its own dictionary.
    /// </remarks>
    /// <returns>A new configuration instance.</returns>
    public Configuration Clone()
    {
        Configuration clone = (Configuration)this.MemberwiseClone();

        // MemberwiseClone copies the dictionary reference. Detach it before adding
        // entries so a change to the copy cannot replace a property on the original.
        clone.properties = null;
        if (Volatile.Read(ref this.properties) is { } values)
        {
            foreach (KeyValuePair<object, object> property in values)
            {
                // A processor can override graphics options without changing the caller's defaults.
                clone.Properties[property.Key] = ReferenceEquals(property.Key, typeof(GraphicsOptions)) && property.Value is GraphicsOptions options
                    ? options.DeepClone()
                    : property.Value;
            }
        }

        return clone;
    }

    /// <summary>
    /// Gets the current graphics options or installs defaults if the property is missing or has the wrong type.
    /// </summary>
    /// <remarks>
    /// If another caller installs options after the first read, the update keeps that instance.
    /// </remarks>
    /// <returns>The graphics options stored in this configuration.</returns>
    internal GraphicsOptions GetOrCreateGraphicsOptions()
    {
        ConcurrentDictionary<object, object> values = this.PropertyStore;

        // Another caller can install valid options after the first lookup. Keep that
        // instance in the update callback so both callers use the same options.
        return FindGraphicsOptions(values) ?? (GraphicsOptions)values.AddOrUpdate(
            typeof(GraphicsOptions),
            static _ => new GraphicsOptions(),
            static (_, value) => value as GraphicsOptions ?? new GraphicsOptions());
    }

    /// <summary>
    /// Applies an explicit processing option. A null option inherits the current setting.
    /// </summary>
    /// <param name="compand">The requested sRGB companding mode.</param>
    /// <returns>The current configuration if the mode is unchanged. Otherwise, a copy with the requested mode.</returns>
    internal Configuration GetCompandingConfiguration(bool? compand)
    {
        // A missing override inherits the current value. Only a change needs a private
        // copy of the graphics options for this operation.
        if (compand is not bool enabled || this.Compand == enabled)
        {
            return this;
        }

        Configuration clone = this.Clone();
        clone.GetGraphicsOptions().Compand = enabled;
        return clone;
    }

    /// <summary>
    /// Creates the default instance with the following <see cref="IImageFormatConfigurationModule"/>s preregistered:
    /// <see cref="PngConfigurationModule"/>
    /// <see cref="JpegConfigurationModule"/>
    /// <see cref="GifConfigurationModule"/>
    /// <see cref="BmpConfigurationModule"/>.
    /// <see cref="PbmConfigurationModule"/>.
    /// <see cref="TgaConfigurationModule"/>.
    /// <see cref="TiffConfigurationModule"/>.
    /// <see cref="WebpConfigurationModule"/>.
    /// <see cref="ExrConfigurationModule"/>.
    /// <see cref="QoiConfigurationModule"/>.
    /// <see cref="HeifConfigurationModule"/>.
    /// <see cref="JxlConfigurationModule"/>.
    /// <see cref="AniConfigurationModule"/>.
    /// </summary>
    /// <returns>The default configuration of <see cref="Configuration"/>.</returns>
    internal static Configuration CreateDefaultInstance() => new(
            new PngConfigurationModule(),
            new JpegConfigurationModule(),
            new GifConfigurationModule(),
            new BmpConfigurationModule(),
            new PbmConfigurationModule(),
            new TgaConfigurationModule(),
            new TiffConfigurationModule(),
            new WebpConfigurationModule(),
            new ExrConfigurationModule(),
            new QoiConfigurationModule(),
            new HeifConfigurationModule(),
            new JxlConfigurationModule(),
            new IcoConfigurationModule(),
            new CurConfigurationModule(),
            new AniConfigurationModule());

    /// <summary>
    /// Reads the current entry because callers can replace or remove it through Properties.
    /// </summary>
    /// <param name="values">The property store for this configuration.</param>
    /// <returns>The stored graphics options, or null if the entry is missing or has another type.</returns>
    // Keep the dictionary lookup and its output variable out of the pixel loop when no store exists.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static GraphicsOptions? FindGraphicsOptions(ConcurrentDictionary<object, object> values)
        => values.TryGetValue(typeof(GraphicsOptions), out object? value) ? value as GraphicsOptions : null;
}
