// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Benchmarks.Bulk;

/// <summary>
/// Concrete <see cref="PixelOperations{TPixel}"/> subclass that inherits all base bulk fallbacks for benchmarking
/// against format-specialized overrides.
/// </summary>
/// <typeparam name="TPixel">The pixel format.</typeparam>
internal sealed class BasePixelOperations<TPixel> : PixelOperations<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private static readonly Configuration DefaultConfiguration = Configuration.Default;

    /// <summary>
    /// Gets the shared instance for <typeparamref name="TPixel"/>.
    /// </summary>
    public static BasePixelOperations<TPixel> Shared { get; } = new();

    /// <inheritdoc />
    protected override Vector4 Unpack(TPixel source)
        => Instance.ToVector4WithoutCompanding(DefaultConfiguration, source, PixelVectorRepresentation.UnassociatedNormalized);

    /// <inheritdoc />
    protected override TPixel Pack(Vector4 source)
        => Instance.FromVector4WithoutCompanding(DefaultConfiguration, source, PixelVectorRepresentation.UnassociatedNormalized);

    /// <inheritdoc />
    protected internal override Vector4 ToVector4Core(Configuration configuration, TPixel source, PixelVectorRepresentation representation, bool compand)
        => Instance.ToVector4Core(configuration, source, representation, compand);

    /// <inheritdoc />
    protected internal override TPixel FromVector4Core(Configuration configuration, Vector4 source, PixelVectorRepresentation representation, bool compand)
        => Instance.FromVector4Core(configuration, source, representation, compand);
}
