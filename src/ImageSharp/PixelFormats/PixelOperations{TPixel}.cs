// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.ColorProfiles.Companding;
using SixLabors.ImageSharp.PixelFormats.Operations;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Provides bulk and single-pixel conversion operations for pixels of type <typeparamref name="TPixel"/>.
/// </summary>
/// <remarks>
/// <para>
/// Use <see cref="From{TSource}(Configuration, TSource)"/> or <see cref="To{TDestination}(Configuration, TPixel)"/>
/// to convert between pixel formats. These methods preserve the RGB encoding.
/// The destination format determines the range, precision and alpha representation.
/// </para>
/// <para>
/// Use <see cref="Instance"/> to copy pixels of the same format without changing any bits.
/// Only this copy supports overlapping spans. For all other conversions, use separate source and destination spans.
/// A conversion through normalized vectors can lose precision in wide integer components.
/// </para>
/// <para>
/// For vector conversions, <see cref="PixelVectorRepresentation"/> selects the units and the alpha representation.
/// If <see cref="Configuration.Compand"/> is true, reads expand straight RGB to linear RGB.
/// Writes compress straight RGB. The methods with the suffix <c>WithoutCompanding</c> omit these steps.
/// They still convert the units and the alpha representation.
/// </para>
/// <para>
/// Integer conversions limit components to the destination range. They map NaN to the lower limit.
/// Normalized floating-point conversions limit RGB to [-65504, 65504] and alpha to [0, 1].
/// If the alpha representation and transfer function stay the same, a native floating-point copy preserves signed zero and IEEE special values.
/// </para>
/// <para>
/// For a custom encoding, derive directly from this class. The default row methods call the single-pixel methods.
/// Pixel families can supply separate row methods. If you change the units in a derived family,
/// override both the single-pixel and row methods for each affected conversion.
/// </para>
/// </remarks>
/// <typeparam name="TPixel">The pixel format.</typeparam>
public abstract class PixelOperations<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <summary>
    /// The storage range, component precision and alpha representation for this pixel format.
    /// </summary>
    internal static readonly PixelTypeInfo PixelInfo = TPixel.GetPixelTypeInfo();

    /// <summary>
    /// Gets the shared <see cref="PixelOperations{TPixel}"/> instance for the pixel type <typeparamref name="TPixel"/>.
    /// </summary>
    /// <exception cref="TypeInitializationException">The pixel factory failed to create the shared instance.</exception>
#pragma warning disable CA1000 // Do not declare static members on generic types
    public static PixelOperations<TPixel> Instance => InstanceHolder.Value;
#pragma warning restore CA1000 // Do not declare static members on generic types

    /// <summary>
    /// Gets a value indicating whether stored color components include alpha.
    /// </summary>
    internal static bool IsAssociated { get; } = PixelInfo.AlphaRepresentation == PixelAlphaRepresentation.Associated;

    /// <summary>
    /// Gets the numeric encoding for a direct component shuffle. The pixel metadata supplies the width and order.
    /// </summary>
    internal virtual ComponentEncoding Encoding => ComponentEncoding.Other;

    /// <summary>
    /// Gets the operations that preserve unsigned component codes.
    /// </summary>
    internal virtual UnsignedPixelOperations<TPixel>? Unsigned => null;

    /// <summary>
    /// Converts a stored pixel without changing its RGB encoding.
    /// </summary>
    /// <typeparam name="TSource">The source format.</typeparam>
    /// <param name="configuration">The conversion configuration.</param>
    /// <param name="source">The source pixel.</param>
    /// <returns>The converted pixel.</returns>
    public TPixel From<TSource>(Configuration configuration, TSource source)
        where TSource : unmanaged, IPixel<TSource>
    {
        Guard.NotNull(configuration, nameof(configuration));
        return ConvertPixels(configuration, source, PixelOperations<TSource>.Instance, this);
    }

    /// <summary>
    /// Converts stored pixels without changing their RGB encoding.
    /// </summary>
    /// <typeparam name="TSource">The source format.</typeparam>
    /// <param name="configuration">The conversion configuration.</param>
    /// <param name="source">The source pixels.</param>
    /// <param name="destination">The output span. Supply at least one pixel per source pixel. Extra pixels stay unchanged.</param>
    public void From<TSource>(Configuration configuration, ReadOnlySpan<TSource> source, Span<TPixel> destination)
        where TSource : unmanaged, IPixel<TSource>
    {
        Guard.NotNull(configuration, nameof(configuration));
        Guard.DestinationShouldNotBeTooShort(source, destination, nameof(destination));
        ConvertPixels(configuration, source, destination[..source.Length], PixelOperations<TSource>.Instance, this);
    }

    /// <summary>
    /// Converts a stored pixel without changing its RGB encoding.
    /// </summary>
    /// <typeparam name="TDestination">The destination format.</typeparam>
    /// <param name="configuration">The conversion configuration.</param>
    /// <param name="source">The source pixel.</param>
    /// <returns>The converted pixel.</returns>
    public TDestination To<TDestination>(Configuration configuration, TPixel source)
        where TDestination : unmanaged, IPixel<TDestination>
    {
        Guard.NotNull(configuration, nameof(configuration));
        return ConvertPixels(configuration, source, this, PixelOperations<TDestination>.Instance);
    }

    /// <summary>
    /// Converts stored pixels without changing their RGB encoding.
    /// </summary>
    /// <typeparam name="TDestination">The destination format.</typeparam>
    /// <param name="configuration">The conversion configuration.</param>
    /// <param name="source">The source pixels.</param>
    /// <param name="destination">The output span. Supply at least one pixel per source pixel. Extra pixels stay unchanged.</param>
    public void To<TDestination>(Configuration configuration, ReadOnlySpan<TPixel> source, Span<TDestination> destination)
        where TDestination : unmanaged, IPixel<TDestination>
    {
        Guard.NotNull(configuration, nameof(configuration));
        Guard.DestinationShouldNotBeTooShort(source, destination, nameof(destination));
        ConvertPixels(configuration, source, destination[..source.Length], this, PixelOperations<TDestination>.Instance);
    }

    /// <summary>
    /// Reads a pixel in the configured working color space.
    /// </summary>
    /// <param name="configuration">The configuration that selects the transfer curve.</param>
    /// <param name="source">The source pixel.</param>
    /// <param name="representation">The range and alpha representation of the result.</param>
    /// <returns>The converted vector.</returns>
    public Vector4 ToVector4(Configuration configuration, TPixel source, PixelVectorRepresentation representation)
    {
        Guard.NotNull(configuration, nameof(configuration));

        // Resolve the default alpha representation at the public boundary. The core method
        // receives an explicit choice even if the caller specifies only the units.
        representation = ResolveRepresentation<TPixel>(representation);
        return this.ToVector4Core(configuration, source, representation, configuration.Compand);
    }

    /// <summary>
    /// Reads a row in the configured working color space.
    /// </summary>
    /// <param name="configuration">The configuration that selects the transfer curve.</param>
    /// <param name="source">The source pixels.</param>
    /// <param name="destination">The output vectors. Supply at least one vector per pixel.</param>
    /// <param name="representation">The range and alpha representation of the result.</param>
    public void ToVector4(Configuration configuration, ReadOnlySpan<TPixel> source, Span<Vector4> destination, PixelVectorRepresentation representation)
    {
        Guard.NotNull(configuration, nameof(configuration));
        representation = ResolveRepresentation<TPixel>(representation);
        Guard.DestinationShouldNotBeTooShort(source, destination, nameof(destination));

        // Pass equal lengths to the row method. An optimized implementation can use either
        // span to count complete SIMD groups without writing past the last source pixel.
        this.ToVector4Core(configuration, source, destination[..source.Length], representation, configuration.Compand);
    }

    /// <summary>
    /// Packs a vector from the configured working color space.
    /// </summary>
    /// <param name="configuration">The configuration that selects the transfer curve.</param>
    /// <param name="source">The source vector.</param>
    /// <param name="representation">The range and alpha representation of the input.</param>
    /// <returns>The stored pixel.</returns>
    public TPixel FromVector4(Configuration configuration, Vector4 source, PixelVectorRepresentation representation)
    {
        Guard.NotNull(configuration, nameof(configuration));
        representation = ResolveRepresentation<TPixel>(representation);
        return this.FromVector4Core(configuration, source, representation, configuration.Compand);
    }

    /// <summary>
    /// Packs a row from the configured working color space.
    /// </summary>
    /// <param name="configuration">The configuration that selects the transfer curve.</param>
    /// <param name="source">The source vectors.</param>
    /// <param name="destination">The output pixels. Supply at least one pixel per vector.</param>
    /// <param name="representation">The range and alpha representation of the input.</param>
    public void FromVector4(Configuration configuration, ReadOnlySpan<Vector4> source, Span<TPixel> destination, PixelVectorRepresentation representation)
    {
        Guard.NotNull(configuration, nameof(configuration));
        representation = ResolveRepresentation<TPixel>(representation);
        Guard.DestinationShouldNotBeTooShort(source, destination, nameof(destination));
        this.FromVector4Core(configuration, source, destination[..source.Length], representation, configuration.Compand);
    }

    /// <summary>
    /// Reads a stored pixel without applying the configured transfer curve.
    /// </summary>
    /// <param name="configuration">The conversion configuration.</param>
    /// <param name="source">The source pixel.</param>
    /// <param name="representation">The range and alpha representation of the result.</param>
    /// <returns>The converted vector.</returns>
    public Vector4 ToVector4WithoutCompanding(Configuration configuration, TPixel source, PixelVectorRepresentation representation)
    {
        Guard.NotNull(configuration, nameof(configuration));
        representation = ResolveRepresentation<TPixel>(representation);
        return this.ToVector4Core(configuration, source, representation, false);
    }

    /// <summary>
    /// Reads stored pixels without applying the configured transfer curve.
    /// </summary>
    /// <param name="configuration">The conversion configuration.</param>
    /// <param name="source">The source pixels.</param>
    /// <param name="destination">The output vectors. Supply at least one vector per pixel.</param>
    /// <param name="representation">The range and alpha representation of the result.</param>
    public void ToVector4WithoutCompanding(
        Configuration configuration,
        ReadOnlySpan<TPixel> source,
        Span<Vector4> destination,
        PixelVectorRepresentation representation)
    {
        Guard.NotNull(configuration, nameof(configuration));
        representation = ResolveRepresentation<TPixel>(representation);
        Guard.DestinationShouldNotBeTooShort(source, destination, nameof(destination));
        this.ToVector4Core(configuration, source, destination[..source.Length], representation, false);
    }

    /// <summary>
    /// Packs a vector without applying the configured transfer curve.
    /// </summary>
    /// <param name="configuration">The conversion configuration.</param>
    /// <param name="source">The source vector.</param>
    /// <param name="representation">The range and alpha representation of the input.</param>
    /// <returns>The stored pixel.</returns>
    public TPixel FromVector4WithoutCompanding(Configuration configuration, Vector4 source, PixelVectorRepresentation representation)
    {
        Guard.NotNull(configuration, nameof(configuration));
        representation = ResolveRepresentation<TPixel>(representation);
        return this.FromVector4Core(configuration, source, representation, false);
    }

    /// <summary>
    /// Packs vectors without applying the configured transfer curve.
    /// </summary>
    /// <param name="configuration">The conversion configuration.</param>
    /// <param name="source">The source vectors.</param>
    /// <param name="destination">The output pixels. Supply at least one pixel per vector.</param>
    /// <param name="representation">The range and alpha representation of the input.</param>
    public void FromVector4WithoutCompanding(
        Configuration configuration,
        ReadOnlySpan<Vector4> source,
        Span<TPixel> destination,
        PixelVectorRepresentation representation)
    {
        Guard.NotNull(configuration, nameof(configuration));
        representation = ResolveRepresentation<TPixel>(representation);
        Guard.DestinationShouldNotBeTooShort(source, destination, nameof(destination));
        this.FromVector4Core(configuration, source, destination[..source.Length], representation, false);
    }

    /// <summary>
    /// Reads straight components in normalized units without applying a transfer curve.
    /// The default conversion applies the extended range limits when the caller requests normalized values.
    /// </summary>
    /// <param name="source">The stored pixel.</param>
    /// <returns>The straight components in RGBA order.</returns>
    protected abstract Vector4 Unpack(TPixel source);

    /// <summary>
    /// Stores straight components in normalized units without applying a transfer curve.
    /// A native floating-point copy must preserve the original component values.
    /// </summary>
    /// <param name="source">The straight components in RGBA order.</param>
    /// <returns>The pixel at the precision of the destination format.</returns>
    protected abstract TPixel Pack(Vector4 source);

    /// <summary>
    /// Reads one pixel. Override this method for native units or direct access to associated storage.
    /// </summary>
    /// <param name="configuration">The caller's configuration.</param>
    /// <param name="source">The source pixel.</param>
    /// <param name="representation">
    /// The requested representation. The caller has resolved Native and Normalized to explicit alpha representations.
    /// </param>
    /// <param name="compand">Whether to expand straight RGB to linear light. Use this value even when it differs from the configuration.</param>
    /// <returns>The converted vector.</returns>
    protected internal virtual Vector4 ToVector4Core(Configuration configuration, TPixel source, PixelVectorRepresentation representation, bool compand)
    {
        Vector4 value = this.Unpack(source);
        bool associated = representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized;
        if (PixelInfo.ColorRange == PixelColorRange.Extended)
        {
            // Unpack supplies straight RGB, even when the format stores associated components.
            // Use the same limits and native copy rules as the built-in floating-point formats.
            bool normalized = representation is PixelVectorRepresentation.UnassociatedNormalized or PixelVectorRepresentation.AssociatedNormalized;
            return ReadFloatingPoint(value, normalized, associated, compand);
        }

        if (compand)
        {
            value = SRgbCompanding.Expand(value, PixelColorRange.Sdr);
        }

        // An opaque pixel already has an alpha of one. Its colors are the same in both representations.
        return associated && PixelInfo.AlphaRepresentation != PixelAlphaRepresentation.None
            ? Apply<AssociatedAlphaOperator>(value)
            : value;
    }

    /// <summary>
    /// Reads a row. Override this method to process groups of pixels.
    /// </summary>
    /// <param name="configuration">The caller's configuration.</param>
    /// <param name="source">The source pixels.</param>
    /// <param name="destination">The output vectors. Both spans have the same length.</param>
    /// <param name="representation">
    /// The requested representation. The caller has resolved Native and Normalized to explicit alpha representations.
    /// </param>
    /// <param name="compand">Whether to expand straight RGB to linear light. Use this value even when it differs from the configuration.</param>
    protected internal virtual void ToVector4Core(
        Configuration configuration,
        ReadOnlySpan<TPixel> source,
        Span<Vector4> destination,
        PixelVectorRepresentation representation,
        bool compand)
    {
        for (int i = 0; i < source.Length; i++)
        {
            destination[i] = this.ToVector4Core(configuration, source[i], representation, compand);
        }
    }

    /// <summary>
    /// Writes one pixel. Override this method for native units or direct access to associated storage.
    /// </summary>
    /// <param name="configuration">The caller's configuration.</param>
    /// <param name="source">The source vector.</param>
    /// <param name="representation">
    /// The input representation. The caller has resolved Native and Normalized to explicit alpha representations.
    /// </param>
    /// <param name="compand">Whether to compress linear RGB to sRGB. Use this value even when it differs from the configuration.</param>
    /// <returns>The stored pixel.</returns>
    protected internal virtual TPixel FromVector4Core(Configuration configuration, Vector4 source, PixelVectorRepresentation representation, bool compand)
    {
        bool associated = representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized;
        if (PixelInfo.ColorRange == PixelColorRange.Extended)
        {
            // Pack takes straight RGB. The floating-point conversion recovers it before applying the range limits.
            bool normalized = representation is PixelVectorRepresentation.UnassociatedNormalized or PixelVectorRepresentation.AssociatedNormalized;
            Vector4 value = WriteFloatingPoint(source, normalized, associated, compand);

            return this.Pack(value);
        }

        // Recover straight RGB before the curve, even when the destination discards alpha.
        if (associated)
        {
            source = Apply<UnassociatedAlphaOperator>(source);
        }

        if (compand)
        {
            source = SRgbCompanding.Compress(source, PixelColorRange.Sdr);
        }

        return this.Pack(source);
    }

    /// <summary>
    /// Writes a row. Override this method to process groups of vectors.
    /// </summary>
    /// <param name="configuration">The caller's configuration.</param>
    /// <param name="source">The source vectors.</param>
    /// <param name="destination">The output pixels. Both spans have the same length.</param>
    /// <param name="representation">
    /// The input representation. The caller has resolved Native and Normalized to explicit alpha representations.
    /// </param>
    /// <param name="compand">Whether to compress linear RGB to sRGB. Use this value even when it differs from the configuration.</param>
    protected internal virtual void FromVector4Core(
        Configuration configuration,
        ReadOnlySpan<Vector4> source,
        Span<TPixel> destination,
        PixelVectorRepresentation representation,
        bool compand)
    {
        for (int i = 0; i < source.Length; i++)
        {
            destination[i] = this.FromVector4Core(configuration, source[i], representation, compand);
        }
    }

    /// <summary>
    /// Replaces the opacity of a straight pixel in the destination format.
    /// </summary>
    /// <remarks>
    /// Override this method if a normalized vector cannot preserve all RGB bits.
    /// </remarks>
    /// <param name="configuration">The conversion configuration.</param>
    /// <param name="source">The pixel with its final RGB components.</param>
    /// <param name="alpha">The new opacity in [0,1].</param>
    /// <returns>The pixel with the replacement opacity.</returns>
    protected internal virtual TPixel WithAlpha(Configuration configuration, TPixel source, float alpha)
    {
        // Keep RGB independent of the old opacity. The pack operation applies the new alpha
        // in the representation of the destination format.
        Vector4 vector = this.ToVector4Core(configuration, source, PixelVectorRepresentation.UnassociatedNormalized, false);
        vector.W = alpha;
        return this.FromVector4Core(configuration, vector, PixelVectorRepresentation.UnassociatedNormalized, false);
    }

    /// <summary>
    /// Creates and retains the bulk operations instance when <see cref="Instance"/> is first accessed.
    /// </summary>
    /// <remarks>
    /// The runtime runs the static constructor once per pixel type. Concurrent callers share the result.
    /// If the factory fails, later calls throw <see cref="TypeInitializationException"/> without a retry.
    /// For the Mono AOT restriction on delegates, see
    /// <see href="https://github.com/dotnet/runtime/pull/131880">dotnet/runtime#131880</see>.
    /// </remarks>
    private static class InstanceHolder
    {
        /// <summary>
        /// The bulk operations instance returned by this pixel type's factory.
        /// </summary>
        public static readonly PixelOperations<TPixel> Value;

        /// <summary>
        /// Initializes static members of the <see cref="InstanceHolder"/> class.
        /// </summary>
        static InstanceHolder() =>

            // Call the factory directly. Mono AOT can fail to compile a delegate to this static interface member.
            Value = TPixel.CreatePixelOperations();
    }
}
