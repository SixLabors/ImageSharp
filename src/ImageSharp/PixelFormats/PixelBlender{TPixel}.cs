// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using static SixLabors.ImageSharp.PixelFormats.PixelBlenders.PixelBlenders;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Defines operations that blend pixels and pixel rows.
/// </summary>
/// <remarks>
/// The blend mode and the alpha composition mode determine the result.
/// The amount controls the source contribution to that calculation.
/// Coverage controls how much of the result replaces the background.
/// Zero coverage gives the background full weight. Full coverage gives the blend result full weight.
/// At zero alpha, a conversion through associated RGB can discard the original RGB values.
/// <para>
/// The destination length sets the number of pixels to blend. Each input row must contain at least that many values.
/// If you supply a working buffer, keep it separate from the input and output rows.
/// </para>
/// </remarks>
/// <typeparam name="TPixel">The destination pixel format.</typeparam>
public abstract class PixelBlender<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    // The operator specifies straight or associated RGB for its inputs and result.
    // Both inputs must use that representation even if they store alpha differently.
    // PixelOperations converts each row and packs the result in the destination format.

    /// <summary>
    /// Gets a value indicating whether the input and output vectors contain RGB multiplied by alpha.
    /// The default is <see langword="false"/>.
    /// </summary>
    protected virtual bool IsAssociatedAlpha => false;

    /// <summary>
    /// Gets the normalized representation for both inputs and the result.
    /// </summary>
    private protected PixelVectorRepresentation BlendRepresentation => this.IsAssociatedAlpha
        ? PixelVectorRepresentation.AssociatedNormalized
        : PixelVectorRepresentation.UnassociatedNormalized;

    /// <summary>
    /// Blends two pixels using <see cref="Configuration.Default"/>.
    /// </summary>
    /// <param name="background">The background color.</param>
    /// <param name="source">The source color.</param>
    /// <param name="amount">The source weight from 0 to 1.</param>
    /// <returns>The blended pixel.</returns>
    public TPixel Blend(TPixel background, TPixel source, float amount)
        => this.Blend(Configuration.Default, background, source, amount);

    /// <summary>
    /// Blends two pixels using the same companding rules as a row of pixels.
    /// </summary>
    /// <param name="configuration">The configuration that selects the working color space.</param>
    /// <param name="background">The background color.</param>
    /// <param name="source">The source color.</param>
    /// <param name="amount">The source weight from 0 to 1.</param>
    /// <returns>The blended pixel.</returns>
    public abstract TPixel Blend(Configuration configuration, TPixel background, TPixel source, float amount);

    /// <summary>
    /// Blends two rows.
    /// </summary>
    /// <typeparam name="TPixelSource">The source pixel format.</typeparam>
    /// <param name="configuration">The configuration that selects the working color space.</param>
    /// <param name="destination">The output row.</param>
    /// <param name="background">The background row.</param>
    /// <param name="source">The source row.</param>
    /// <param name="amount">The source weight from 0 to 1.</param>
    public void Blend<TPixelSource>(
        Configuration configuration,
        Span<TPixel> destination,
        ReadOnlySpan<TPixel> background,
        ReadOnlySpan<TPixelSource> source,
        float amount)
        where TPixelSource : unmanaged, IPixel<TPixelSource>
    {
        int maxLength = destination.Length;
        Guard.MustBeGreaterThanOrEqualTo(background.Length, maxLength, nameof(background.Length));
        Guard.MustBeGreaterThanOrEqualTo(source.Length, maxLength, nameof(source.Length));
        Guard.MustBeBetweenOrEqualTo(amount, 0, 1, nameof(amount));

        using IMemoryOwner<Vector4> buffer = configuration.MemoryAllocator.Allocate<Vector4>(maxLength * 3);
        this.Blend(
            configuration,
            destination,
            background,
            source,
            amount,
            buffer.Memory.Span[..(maxLength * 3)]);
    }

    /// <summary>
    /// Blends two rows with a reusable buffer.
    /// </summary>
    /// <typeparam name="TPixelSource">The source pixel format.</typeparam>
    /// <param name="configuration">The configuration that selects the working color space.</param>
    /// <param name="destination">The output row.</param>
    /// <param name="background">The background row.</param>
    /// <param name="source">The source row.</param>
    /// <param name="amount">The source weight from 0 to 1.</param>
    /// <param name="workingBuffer">Temporary storage for at least three vectors per destination pixel.</param>
    public void Blend<TPixelSource>(
        Configuration configuration,
        Span<TPixel> destination,
        ReadOnlySpan<TPixel> background,
        ReadOnlySpan<TPixelSource> source,
        float amount,
        Span<Vector4> workingBuffer)
        where TPixelSource : unmanaged, IPixel<TPixelSource>
        => this.BlendCore(configuration, destination, background, source, amount, workingBuffer, configuration.Compand);

    /// <summary>
    /// Blends one row with the transfer curve selected for the whole operation.
    /// </summary>
    /// <typeparam name="TPixelSource">The foreground pixel format.</typeparam>
    /// <param name="configuration">The processing configuration.</param>
    /// <param name="destination">The output row.</param>
    /// <param name="background">The background pixels.</param>
    /// <param name="source">The foreground pixels.</param>
    /// <param name="amount">The foreground opacity.</param>
    /// <param name="workingBuffer">The three vector rows used for blending.</param>
    /// <param name="compand">Whether to blend in linear RGB.</param>
    internal void BlendCore<TPixelSource>(
        Configuration configuration,
        Span<TPixel> destination,
        ReadOnlySpan<TPixel> background,
        ReadOnlySpan<TPixelSource> source,
        float amount,
        Span<Vector4> workingBuffer,
        bool compand)
        where TPixelSource : unmanaged, IPixel<TPixelSource>
    {
        int maxLength = destination.Length;
        Guard.MustBeGreaterThanOrEqualTo(background.Length, maxLength, nameof(background.Length));
        Guard.MustBeGreaterThanOrEqualTo(source.Length, maxLength, nameof(source.Length));
        Guard.MustBeBetweenOrEqualTo(amount, 0, 1, nameof(amount));
        Guard.MustBeGreaterThanOrEqualTo(workingBuffer.Length, maxLength * 3, nameof(workingBuffer.Length));

        // Each row has the destination length. Read both inputs before writing the output.
        // This also preserves the original background if the caller blends in place.
        Span<Vector4> destinationVectors = workingBuffer[..maxLength];
        Span<Vector4> backgroundVectors = workingBuffer.Slice(maxLength, maxLength);
        Span<Vector4> sourceVectors = workingBuffer.Slice(maxLength * 2, maxLength);

        PixelVectorRepresentation representation = this.BlendRepresentation;
        PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;
        operations.ToVector4Core(configuration, background[..maxLength], backgroundVectors, representation, compand);
        PixelOperations<TPixelSource>.Instance.ToVector4Core(configuration, source[..maxLength], sourceVectors, representation, compand);

        this.BlendFunction(destinationVectors, backgroundVectors, sourceVectors, amount);

        operations.FromVector4Core(configuration, destinationVectors, destination, representation, compand);
    }

    /// <summary>
    /// Blends a row against a constant source color.
    /// </summary>
    /// <param name="configuration">The configuration that selects the working color space.</param>
    /// <param name="destination">The output row.</param>
    /// <param name="background">The background row.</param>
    /// <param name="source">The source color for all pixels.</param>
    /// <param name="amount">The source weight from 0 to 1.</param>
    public void Blend(
        Configuration configuration,
        Span<TPixel> destination,
        ReadOnlySpan<TPixel> background,
        TPixel source,
        float amount)
    {
        int maxLength = destination.Length;
        Guard.MustBeGreaterThanOrEqualTo(background.Length, maxLength, nameof(background.Length));
        Guard.MustBeBetweenOrEqualTo(amount, 0, 1, nameof(amount));

        using IMemoryOwner<Vector4> buffer = configuration.MemoryAllocator.Allocate<Vector4>(maxLength * 2);
        this.Blend(
            configuration,
            destination,
            background,
            source,
            amount,
            buffer.Memory.Span[..(maxLength * 2)]);
    }

    /// <summary>
    /// Blends a row against a constant source color with a reusable buffer.
    /// </summary>
    /// <param name="configuration">The configuration that selects the working color space.</param>
    /// <param name="destination">The output row.</param>
    /// <param name="background">The background row.</param>
    /// <param name="source">The source color for all pixels.</param>
    /// <param name="amount">The source weight from 0 to 1.</param>
    /// <param name="workingBuffer">Temporary storage for at least two vectors per destination pixel.</param>
    public void Blend(
        Configuration configuration,
        Span<TPixel> destination,
        ReadOnlySpan<TPixel> background,
        TPixel source,
        float amount,
        Span<Vector4> workingBuffer)
    {
        int maxLength = destination.Length;
        Guard.MustBeGreaterThanOrEqualTo(background.Length, maxLength, nameof(background.Length));
        Guard.MustBeBetweenOrEqualTo(amount, 0, 1, nameof(amount));
        Guard.MustBeGreaterThanOrEqualTo(workingBuffer.Length, maxLength * 2, nameof(workingBuffer.Length));

        Span<Vector4> destinationVectors = workingBuffer[..maxLength];
        Span<Vector4> backgroundVectors = workingBuffer.Slice(maxLength, maxLength);

        bool compand = configuration.Compand;
        PixelVectorRepresentation representation = this.BlendRepresentation;
        PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;
        operations.ToVector4Core(configuration, background[..maxLength], backgroundVectors, representation, compand);

        // A constant color needs only one conversion. The equation reuses it for each pixel.
        Vector4 sourceVector = operations.ToVector4Core(configuration, source, representation, compand);

        this.BlendFunction(destinationVectors, backgroundVectors, sourceVector, amount);

        operations.FromVector4Core(configuration, destinationVectors, destination, representation, compand);
    }

    /// <summary>
    /// Blends two rows with per-pixel coverage.
    /// </summary>
    /// <typeparam name="TPixelSource">The source pixel format.</typeparam>
    /// <param name="configuration">The configuration that selects the working color space.</param>
    /// <param name="destination">The output row.</param>
    /// <param name="background">The background row.</param>
    /// <param name="source">The source row.</param>
    /// <param name="amount">The source weight from 0 to 1.</param>
    /// <param name="coverage">One coverage value from 0 to 1 per destination pixel.</param>
    public void BlendWithCoverage<TPixelSource>(
        Configuration configuration,
        Span<TPixel> destination,
        ReadOnlySpan<TPixel> background,
        ReadOnlySpan<TPixelSource> source,
        float amount,
        ReadOnlySpan<float> coverage)
        where TPixelSource : unmanaged, IPixel<TPixelSource>
    {
        int maxLength = destination.Length;
        Guard.MustBeGreaterThanOrEqualTo(background.Length, maxLength, nameof(background.Length));
        Guard.MustBeGreaterThanOrEqualTo(source.Length, maxLength, nameof(source.Length));
        Guard.MustBeBetweenOrEqualTo(amount, 0, 1, nameof(amount));
        Guard.MustBeGreaterThanOrEqualTo(coverage.Length, maxLength, nameof(coverage.Length));

        using IMemoryOwner<Vector4> buffer = configuration.MemoryAllocator.Allocate<Vector4>(maxLength * 3);
        this.BlendWithCoverage(
            configuration,
            destination,
            background,
            source,
            amount,
            coverage,
            buffer.Memory.Span[..(maxLength * 3)]);
    }

    /// <summary>
    /// Blends two rows with per-pixel coverage and a reusable buffer.
    /// </summary>
    /// <typeparam name="TPixelSource">The source pixel format.</typeparam>
    /// <param name="configuration">The configuration that selects the working color space.</param>
    /// <param name="destination">The output row.</param>
    /// <param name="background">The background row.</param>
    /// <param name="source">The source row.</param>
    /// <param name="amount">The source weight from 0 to 1.</param>
    /// <param name="coverage">One coverage value from 0 to 1 per destination pixel.</param>
    /// <param name="workingBuffer">Temporary storage for at least three vectors per destination pixel.</param>
    public void BlendWithCoverage<TPixelSource>(
        Configuration configuration,
        Span<TPixel> destination,
        ReadOnlySpan<TPixel> background,
        ReadOnlySpan<TPixelSource> source,
        float amount,
        ReadOnlySpan<float> coverage,
        Span<Vector4> workingBuffer)
        where TPixelSource : unmanaged, IPixel<TPixelSource>
    {
        int maxLength = destination.Length;
        Guard.MustBeGreaterThanOrEqualTo(background.Length, maxLength, nameof(background.Length));
        Guard.MustBeGreaterThanOrEqualTo(source.Length, maxLength, nameof(source.Length));
        Guard.MustBeBetweenOrEqualTo(amount, 0, 1, nameof(amount));
        Guard.MustBeGreaterThanOrEqualTo(coverage.Length, maxLength, nameof(coverage.Length));
        Guard.MustBeGreaterThanOrEqualTo(workingBuffer.Length, maxLength * 3, nameof(workingBuffer.Length));

        Span<Vector4> destinationVectors = workingBuffer[..maxLength];
        Span<Vector4> backgroundVectors = workingBuffer.Slice(maxLength, maxLength);
        Span<Vector4> sourceVectors = workingBuffer.Slice(maxLength * 2, maxLength);

        bool compand = configuration.Compand;
        PixelVectorRepresentation representation = this.BlendRepresentation;
        PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;
        operations.ToVector4Core(configuration, background[..maxLength], backgroundVectors, representation, compand);
        PixelOperations<TPixelSource>.Instance.ToVector4Core(configuration, source[..maxLength], sourceVectors, representation, compand);

        this.BlendWithCoverageFunction(destinationVectors, backgroundVectors, sourceVectors, amount, coverage[..maxLength]);

        operations.FromVector4Core(configuration, destinationVectors, destination, representation, compand);
    }

    /// <summary>
    /// Blends a row against a constant source color with per-pixel coverage.
    /// </summary>
    /// <param name="configuration">The configuration that selects the working color space.</param>
    /// <param name="destination">The output row.</param>
    /// <param name="background">The background row.</param>
    /// <param name="source">The source color for all pixels.</param>
    /// <param name="amount">The source weight from 0 to 1.</param>
    /// <param name="coverage">One coverage value from 0 to 1 per destination pixel.</param>
    public void BlendWithCoverage(
        Configuration configuration,
        Span<TPixel> destination,
        ReadOnlySpan<TPixel> background,
        TPixel source,
        float amount,
        ReadOnlySpan<float> coverage)
    {
        int maxLength = destination.Length;
        Guard.MustBeGreaterThanOrEqualTo(background.Length, maxLength, nameof(background.Length));
        Guard.MustBeBetweenOrEqualTo(amount, 0, 1, nameof(amount));
        Guard.MustBeGreaterThanOrEqualTo(coverage.Length, maxLength, nameof(coverage.Length));

        using IMemoryOwner<Vector4> buffer = configuration.MemoryAllocator.Allocate<Vector4>(maxLength * 2);
        this.BlendWithCoverage(
            configuration,
            destination,
            background,
            source,
            amount,
            coverage,
            buffer.Memory.Span[..(maxLength * 2)]);
    }

    /// <summary>
    /// Blends a row against a constant source color with per-pixel coverage and a reusable buffer.
    /// </summary>
    /// <param name="configuration">The configuration that selects the working color space.</param>
    /// <param name="destination">The output row.</param>
    /// <param name="background">The background row.</param>
    /// <param name="source">The source color for all pixels.</param>
    /// <param name="amount">The source weight from 0 to 1.</param>
    /// <param name="coverage">One coverage value from 0 to 1 per destination pixel.</param>
    /// <param name="workingBuffer">Temporary storage for at least two vectors per destination pixel.</param>
    public void BlendWithCoverage(
        Configuration configuration,
        Span<TPixel> destination,
        ReadOnlySpan<TPixel> background,
        TPixel source,
        float amount,
        ReadOnlySpan<float> coverage,
        Span<Vector4> workingBuffer)
    {
        int maxLength = destination.Length;
        Guard.MustBeGreaterThanOrEqualTo(background.Length, maxLength, nameof(background.Length));
        Guard.MustBeBetweenOrEqualTo(amount, 0, 1, nameof(amount));
        Guard.MustBeGreaterThanOrEqualTo(coverage.Length, maxLength, nameof(coverage.Length));
        Guard.MustBeGreaterThanOrEqualTo(workingBuffer.Length, maxLength * 2, nameof(workingBuffer.Length));

        Span<Vector4> destinationVectors = workingBuffer[..maxLength];
        Span<Vector4> backgroundVectors = workingBuffer.Slice(maxLength, maxLength);

        bool compand = configuration.Compand;
        PixelVectorRepresentation representation = this.BlendRepresentation;
        PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;
        operations.ToVector4Core(configuration, background[..maxLength], backgroundVectors, representation, compand);
        Vector4 sourceVector = operations.ToVector4Core(configuration, source, representation, compand);

        this.BlendWithCoverageFunction(destinationVectors, backgroundVectors, sourceVector, amount, coverage[..maxLength]);

        operations.FromVector4Core(configuration, destinationVectors, destination, representation, compand);
    }

    /// <summary>
    /// Blends two rows.
    /// </summary>
    /// <param name="configuration">The configuration that selects the working color space.</param>
    /// <param name="destination">The output row.</param>
    /// <param name="background">The background row.</param>
    /// <param name="source">The source row.</param>
    /// <param name="amount">One source weight from 0 to 1 per destination pixel.</param>
    public void Blend(
        Configuration configuration,
        Span<TPixel> destination,
        ReadOnlySpan<TPixel> background,
        ReadOnlySpan<TPixel> source,
        ReadOnlySpan<float> amount)
        => this.Blend<TPixel>(configuration, destination, background, source, amount);

    /// <summary>
    /// Blends two rows with a reusable buffer.
    /// </summary>
    /// <param name="configuration">The configuration that selects the working color space.</param>
    /// <param name="destination">The output row.</param>
    /// <param name="background">The background row.</param>
    /// <param name="source">The source row.</param>
    /// <param name="amount">One source weight from 0 to 1 per destination pixel.</param>
    /// <param name="workingBuffer">Temporary storage for at least three vectors per destination pixel.</param>
    public void Blend(
        Configuration configuration,
        Span<TPixel> destination,
        ReadOnlySpan<TPixel> background,
        ReadOnlySpan<TPixel> source,
        ReadOnlySpan<float> amount,
        Span<Vector4> workingBuffer)
        => this.Blend<TPixel>(configuration, destination, background, source, amount, workingBuffer);

    /// <summary>
    /// Blends two rows.
    /// </summary>
    /// <typeparam name="TPixelSource">The source pixel format.</typeparam>
    /// <param name="configuration">The configuration that selects the working color space.</param>
    /// <param name="destination">The output row.</param>
    /// <param name="background">The background row.</param>
    /// <param name="source">The source row.</param>
    /// <param name="amount">One source weight from 0 to 1 per destination pixel.</param>
    public void Blend<TPixelSource>(
        Configuration configuration,
        Span<TPixel> destination,
        ReadOnlySpan<TPixel> background,
        ReadOnlySpan<TPixelSource> source,
        ReadOnlySpan<float> amount)
        where TPixelSource : unmanaged, IPixel<TPixelSource>
    {
        int maxLength = destination.Length;
        Guard.MustBeGreaterThanOrEqualTo(background.Length, maxLength, nameof(background.Length));
        Guard.MustBeGreaterThanOrEqualTo(source.Length, maxLength, nameof(source.Length));
        Guard.MustBeGreaterThanOrEqualTo(amount.Length, maxLength, nameof(amount.Length));

        using IMemoryOwner<Vector4> buffer = configuration.MemoryAllocator.Allocate<Vector4>(maxLength * 3);
        this.Blend(
            configuration,
            destination,
            background,
            source,
            amount,
            buffer.Memory.Span[..(maxLength * 3)]);
    }

    /// <summary>
    /// Blends a row against a constant source color.
    /// </summary>
    /// <param name="configuration">The configuration that selects the working color space.</param>
    /// <param name="destination">The output row.</param>
    /// <param name="background">The background row.</param>
    /// <param name="source">The source color for all pixels.</param>
    /// <param name="amount">One source weight from 0 to 1 per destination pixel.</param>
    public void Blend(
        Configuration configuration,
        Span<TPixel> destination,
        ReadOnlySpan<TPixel> background,
        TPixel source,
        ReadOnlySpan<float> amount)
    {
        int maxLength = destination.Length;
        Guard.MustBeGreaterThanOrEqualTo(background.Length, maxLength, nameof(background.Length));
        Guard.MustBeGreaterThanOrEqualTo(amount.Length, maxLength, nameof(amount.Length));

        using IMemoryOwner<Vector4> buffer = configuration.MemoryAllocator.Allocate<Vector4>(maxLength * 2);
        this.Blend(
            configuration,
            destination,
            background,
            source,
            amount,
            buffer.Memory.Span[..(maxLength * 2)]);
    }

    /// <summary>
    /// Blends two rows with a reusable buffer.
    /// </summary>
    /// <typeparam name="TPixelSource">The source pixel format.</typeparam>
    /// <param name="configuration">The configuration that selects the working color space.</param>
    /// <param name="destination">The output row.</param>
    /// <param name="background">The background row.</param>
    /// <param name="source">The source row.</param>
    /// <param name="amount">One source weight from 0 to 1 per destination pixel.</param>
    /// <param name="workingBuffer">Temporary storage for at least three vectors per destination pixel.</param>
    public void Blend<TPixelSource>(
        Configuration configuration,
        Span<TPixel> destination,
        ReadOnlySpan<TPixel> background,
        ReadOnlySpan<TPixelSource> source,
        ReadOnlySpan<float> amount,
        Span<Vector4> workingBuffer)
        where TPixelSource : unmanaged, IPixel<TPixelSource>
    {
        int maxLength = destination.Length;
        Guard.MustBeGreaterThanOrEqualTo(background.Length, maxLength, nameof(background.Length));
        Guard.MustBeGreaterThanOrEqualTo(source.Length, maxLength, nameof(source.Length));
        Guard.MustBeGreaterThanOrEqualTo(amount.Length, maxLength, nameof(amount.Length));
        Guard.MustBeGreaterThanOrEqualTo(workingBuffer.Length, maxLength * 3, nameof(workingBuffer.Length));

        Span<Vector4> destinationVectors = workingBuffer[..maxLength];
        Span<Vector4> backgroundVectors = workingBuffer.Slice(maxLength, maxLength);
        Span<Vector4> sourceVectors = workingBuffer.Slice(maxLength * 2, maxLength);

        bool compand = configuration.Compand;
        PixelVectorRepresentation representation = this.BlendRepresentation;
        PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;
        operations.ToVector4Core(configuration, background[..maxLength], backgroundVectors, representation, compand);
        PixelOperations<TPixelSource>.Instance.ToVector4Core(configuration, source[..maxLength], sourceVectors, representation, compand);

        this.BlendFunction(destinationVectors, backgroundVectors, sourceVectors, amount[..maxLength]);

        operations.FromVector4Core(configuration, destinationVectors, destination, representation, compand);
    }

    /// <summary>
    /// Blends a row against a constant source color with a reusable buffer.
    /// </summary>
    /// <param name="configuration">The configuration that selects the working color space.</param>
    /// <param name="destination">The output row.</param>
    /// <param name="background">The background row.</param>
    /// <param name="source">The source color for all pixels.</param>
    /// <param name="amount">One source weight from 0 to 1 per destination pixel.</param>
    /// <param name="workingBuffer">Temporary storage for at least two vectors per destination pixel.</param>
    public void Blend(
        Configuration configuration,
        Span<TPixel> destination,
        ReadOnlySpan<TPixel> background,
        TPixel source,
        ReadOnlySpan<float> amount,
        Span<Vector4> workingBuffer)
    {
        int maxLength = destination.Length;
        Guard.MustBeGreaterThanOrEqualTo(background.Length, maxLength, nameof(background.Length));
        Guard.MustBeGreaterThanOrEqualTo(amount.Length, maxLength, nameof(amount.Length));
        Guard.MustBeGreaterThanOrEqualTo(workingBuffer.Length, maxLength * 2, nameof(workingBuffer.Length));

        Span<Vector4> destinationVectors = workingBuffer[..maxLength];
        Span<Vector4> backgroundVectors = workingBuffer.Slice(maxLength, maxLength);

        bool compand = configuration.Compand;
        PixelVectorRepresentation representation = this.BlendRepresentation;
        PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;
        operations.ToVector4Core(configuration, background[..maxLength], backgroundVectors, representation, compand);
        Vector4 sourceVector = operations.ToVector4Core(configuration, source, representation, compand);

        this.BlendFunction(destinationVectors, backgroundVectors, sourceVector, amount[..maxLength]);

        operations.FromVector4Core(configuration, destinationVectors, destination, representation, compand);
    }

    /// <summary>
    /// Blends two rows with per-pixel coverage.
    /// </summary>
    /// <param name="configuration">The configuration that selects the working color space.</param>
    /// <param name="destination">The output row.</param>
    /// <param name="background">The background row.</param>
    /// <param name="source">The source row.</param>
    /// <param name="amount">One source weight from 0 to 1 per destination pixel.</param>
    /// <param name="coverage">One coverage value from 0 to 1 per destination pixel.</param>
    public void BlendWithCoverage(
        Configuration configuration,
        Span<TPixel> destination,
        ReadOnlySpan<TPixel> background,
        ReadOnlySpan<TPixel> source,
        ReadOnlySpan<float> amount,
        ReadOnlySpan<float> coverage)
        => this.BlendWithCoverage<TPixel>(configuration, destination, background, source, amount, coverage);

    /// <summary>
    /// Blends two rows with per-pixel coverage and a reusable buffer.
    /// </summary>
    /// <param name="configuration">The configuration that selects the working color space.</param>
    /// <param name="destination">The output row.</param>
    /// <param name="background">The background row.</param>
    /// <param name="source">The source row.</param>
    /// <param name="amount">One source weight from 0 to 1 per destination pixel.</param>
    /// <param name="coverage">One coverage value from 0 to 1 per destination pixel.</param>
    /// <param name="workingBuffer">Temporary storage for at least three vectors per destination pixel.</param>
    public void BlendWithCoverage(
        Configuration configuration,
        Span<TPixel> destination,
        ReadOnlySpan<TPixel> background,
        ReadOnlySpan<TPixel> source,
        ReadOnlySpan<float> amount,
        ReadOnlySpan<float> coverage,
        Span<Vector4> workingBuffer)
        => this.BlendWithCoverage<TPixel>(configuration, destination, background, source, amount, coverage, workingBuffer);

    /// <summary>
    /// Blends two rows with per-pixel coverage.
    /// </summary>
    /// <typeparam name="TPixelSource">The source pixel format.</typeparam>
    /// <param name="configuration">The configuration that selects the working color space.</param>
    /// <param name="destination">The output row.</param>
    /// <param name="background">The background row.</param>
    /// <param name="source">The source row.</param>
    /// <param name="amount">One source weight from 0 to 1 per destination pixel.</param>
    /// <param name="coverage">One coverage value from 0 to 1 per destination pixel.</param>
    public void BlendWithCoverage<TPixelSource>(
        Configuration configuration,
        Span<TPixel> destination,
        ReadOnlySpan<TPixel> background,
        ReadOnlySpan<TPixelSource> source,
        ReadOnlySpan<float> amount,
        ReadOnlySpan<float> coverage)
        where TPixelSource : unmanaged, IPixel<TPixelSource>
    {
        int maxLength = destination.Length;
        Guard.MustBeGreaterThanOrEqualTo(background.Length, maxLength, nameof(background.Length));
        Guard.MustBeGreaterThanOrEqualTo(source.Length, maxLength, nameof(source.Length));
        Guard.MustBeGreaterThanOrEqualTo(amount.Length, maxLength, nameof(amount.Length));
        Guard.MustBeGreaterThanOrEqualTo(coverage.Length, maxLength, nameof(coverage.Length));

        using IMemoryOwner<Vector4> buffer = configuration.MemoryAllocator.Allocate<Vector4>(maxLength * 3);
        this.BlendWithCoverage(
            configuration,
            destination,
            background,
            source,
            amount,
            coverage,
            buffer.Memory.Span[..(maxLength * 3)]);
    }

    /// <summary>
    /// Blends a row against a constant source color with per-pixel coverage.
    /// </summary>
    /// <param name="configuration">The configuration that selects the working color space.</param>
    /// <param name="destination">The output row.</param>
    /// <param name="background">The background row.</param>
    /// <param name="source">The source color for all pixels.</param>
    /// <param name="amount">One source weight from 0 to 1 per destination pixel.</param>
    /// <param name="coverage">One coverage value from 0 to 1 per destination pixel.</param>
    public void BlendWithCoverage(
        Configuration configuration,
        Span<TPixel> destination,
        ReadOnlySpan<TPixel> background,
        TPixel source,
        ReadOnlySpan<float> amount,
        ReadOnlySpan<float> coverage)
    {
        int maxLength = destination.Length;
        Guard.MustBeGreaterThanOrEqualTo(background.Length, maxLength, nameof(background.Length));
        Guard.MustBeGreaterThanOrEqualTo(amount.Length, maxLength, nameof(amount.Length));
        Guard.MustBeGreaterThanOrEqualTo(coverage.Length, maxLength, nameof(coverage.Length));

        using IMemoryOwner<Vector4> buffer = configuration.MemoryAllocator.Allocate<Vector4>(maxLength * 2);
        this.BlendWithCoverage(
            configuration,
            destination,
            background,
            source,
            amount,
            coverage,
            buffer.Memory.Span[..(maxLength * 2)]);
    }

    /// <summary>
    /// Blends two rows with per-pixel coverage and a reusable buffer.
    /// </summary>
    /// <typeparam name="TPixelSource">The source pixel format.</typeparam>
    /// <param name="configuration">The configuration that selects the working color space.</param>
    /// <param name="destination">The output row.</param>
    /// <param name="background">The background row.</param>
    /// <param name="source">The source row.</param>
    /// <param name="amount">One source weight from 0 to 1 per destination pixel.</param>
    /// <param name="coverage">One coverage value from 0 to 1 per destination pixel.</param>
    /// <param name="workingBuffer">Temporary storage for at least three vectors per destination pixel.</param>
    public void BlendWithCoverage<TPixelSource>(
        Configuration configuration,
        Span<TPixel> destination,
        ReadOnlySpan<TPixel> background,
        ReadOnlySpan<TPixelSource> source,
        ReadOnlySpan<float> amount,
        ReadOnlySpan<float> coverage,
        Span<Vector4> workingBuffer)
        where TPixelSource : unmanaged, IPixel<TPixelSource>
    {
        int maxLength = destination.Length;
        Guard.MustBeGreaterThanOrEqualTo(background.Length, maxLength, nameof(background.Length));
        Guard.MustBeGreaterThanOrEqualTo(source.Length, maxLength, nameof(source.Length));
        Guard.MustBeGreaterThanOrEqualTo(amount.Length, maxLength, nameof(amount.Length));
        Guard.MustBeGreaterThanOrEqualTo(coverage.Length, maxLength, nameof(coverage.Length));
        Guard.MustBeGreaterThanOrEqualTo(workingBuffer.Length, maxLength * 3, nameof(workingBuffer.Length));

        Span<Vector4> destinationVectors = workingBuffer[..maxLength];
        Span<Vector4> backgroundVectors = workingBuffer.Slice(maxLength, maxLength);
        Span<Vector4> sourceVectors = workingBuffer.Slice(maxLength * 2, maxLength);

        bool compand = configuration.Compand;
        PixelVectorRepresentation representation = this.BlendRepresentation;
        PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;
        operations.ToVector4Core(configuration, background[..maxLength], backgroundVectors, representation, compand);
        PixelOperations<TPixelSource>.Instance.ToVector4Core(configuration, source[..maxLength], sourceVectors, representation, compand);

        // Both weights belong to the same pixel. Limit each span to the output row.
        // The equation uses the amount first, then applies coverage to the result.
        this.BlendWithCoverageFunction(destinationVectors, backgroundVectors, sourceVectors, amount[..maxLength], coverage[..maxLength]);

        operations.FromVector4Core(configuration, destinationVectors, destination, representation, compand);
    }

    /// <summary>
    /// Blends a row against a constant source color with per-pixel coverage and a reusable buffer.
    /// </summary>
    /// <param name="configuration">The configuration that selects the working color space.</param>
    /// <param name="destination">The output row.</param>
    /// <param name="background">The background row.</param>
    /// <param name="source">The source color for all pixels.</param>
    /// <param name="amount">One source weight from 0 to 1 per destination pixel.</param>
    /// <param name="coverage">One coverage value from 0 to 1 per destination pixel.</param>
    /// <param name="workingBuffer">Temporary storage for at least two vectors per destination pixel.</param>
    public void BlendWithCoverage(
        Configuration configuration,
        Span<TPixel> destination,
        ReadOnlySpan<TPixel> background,
        TPixel source,
        ReadOnlySpan<float> amount,
        ReadOnlySpan<float> coverage,
        Span<Vector4> workingBuffer)
    {
        int maxLength = destination.Length;
        Guard.MustBeGreaterThanOrEqualTo(background.Length, maxLength, nameof(background.Length));
        Guard.MustBeGreaterThanOrEqualTo(amount.Length, maxLength, nameof(amount.Length));
        Guard.MustBeGreaterThanOrEqualTo(coverage.Length, maxLength, nameof(coverage.Length));
        Guard.MustBeGreaterThanOrEqualTo(workingBuffer.Length, maxLength * 2, nameof(workingBuffer.Length));

        Span<Vector4> destinationVectors = workingBuffer[..maxLength];
        Span<Vector4> backgroundVectors = workingBuffer.Slice(maxLength, maxLength);

        bool compand = configuration.Compand;
        PixelVectorRepresentation representation = this.BlendRepresentation;
        PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;
        operations.ToVector4Core(configuration, background[..maxLength], backgroundVectors, representation, compand);
        Vector4 sourceVector = operations.ToVector4Core(configuration, source, representation, compand);

        this.BlendWithCoverageFunction(destinationVectors, backgroundVectors, sourceVector, amount[..maxLength], coverage[..maxLength]);

        operations.FromVector4Core(configuration, destinationVectors, destination, representation, compand);
    }

    /// <summary>
    /// Blends two rows.
    /// </summary>
    /// <param name="destination">The output row.</param>
    /// <param name="background">The background row.</param>
    /// <param name="source">The source row.</param>
    /// <param name="amount">The source weight from 0 to 1.</param>
    protected abstract void BlendFunction(
        Span<Vector4> destination,
        ReadOnlySpan<Vector4> background,
        ReadOnlySpan<Vector4> source,
        float amount);

    /// <summary>
    /// Blends a row against a constant source color.
    /// </summary>
    /// <param name="destination">The output row.</param>
    /// <param name="background">The background row.</param>
    /// <param name="source">The source vector for all pixels.</param>
    /// <param name="amount">The source weight from 0 to 1.</param>
    protected abstract void BlendFunction(
        Span<Vector4> destination,
        ReadOnlySpan<Vector4> background,
        Vector4 source,
        float amount);

    /// <summary>
    /// Blends two rows.
    /// </summary>
    /// <param name="destination">The output row.</param>
    /// <param name="background">The background row.</param>
    /// <param name="source">The source row.</param>
    /// <param name="amount">One source weight from 0 to 1 per destination pixel.</param>
    protected abstract void BlendFunction(
        Span<Vector4> destination,
        ReadOnlySpan<Vector4> background,
        ReadOnlySpan<Vector4> source,
        ReadOnlySpan<float> amount);

    /// <summary>
    /// Blends a row against a constant source color.
    /// </summary>
    /// <param name="destination">The output row.</param>
    /// <param name="background">The background row.</param>
    /// <param name="source">The source vector for all pixels.</param>
    /// <param name="amount">One source weight from 0 to 1 per destination pixel.</param>
    protected abstract void BlendFunction(
        Span<Vector4> destination,
        ReadOnlySpan<Vector4> background,
        Vector4 source,
        ReadOnlySpan<float> amount);

    /// <summary>
    /// Blends two rows with per-pixel coverage.
    /// </summary>
    /// <param name="destination">The output row.</param>
    /// <param name="background">The background row.</param>
    /// <param name="source">The source row.</param>
    /// <param name="amount">The source weight from 0 to 1.</param>
    /// <param name="coverage">One coverage value from 0 to 1 per destination pixel.</param>
    protected virtual void BlendWithCoverageFunction(
        Span<Vector4> destination,
        ReadOnlySpan<Vector4> background,
        ReadOnlySpan<Vector4> source,
        float amount,
        ReadOnlySpan<float> coverage)
    {
        this.BlendFunction(destination, background, source, amount);

        // The destination now contains the complete result. Use the original background
        // for the part of each pixel that the source does not cover.
        ApplyCoverage(destination, background, coverage, this.IsAssociatedAlpha);
    }

    /// <summary>
    /// Blends a row against a constant source color with per-pixel coverage.
    /// </summary>
    /// <param name="destination">The output row.</param>
    /// <param name="background">The background row.</param>
    /// <param name="source">The source vector for all pixels.</param>
    /// <param name="amount">The source weight from 0 to 1.</param>
    /// <param name="coverage">One coverage value from 0 to 1 per destination pixel.</param>
    protected virtual void BlendWithCoverageFunction(
        Span<Vector4> destination,
        ReadOnlySpan<Vector4> background,
        Vector4 source,
        float amount,
        ReadOnlySpan<float> coverage)
    {
        this.BlendFunction(destination, background, source, amount);
        ApplyCoverage(destination, background, coverage, this.IsAssociatedAlpha);
    }

    /// <summary>
    /// Blends two rows with per-pixel coverage.
    /// </summary>
    /// <param name="destination">The output row.</param>
    /// <param name="background">The background row.</param>
    /// <param name="source">The source row.</param>
    /// <param name="amount">One source weight from 0 to 1 per destination pixel.</param>
    /// <param name="coverage">One coverage value from 0 to 1 per destination pixel.</param>
    protected virtual void BlendWithCoverageFunction(
        Span<Vector4> destination,
        ReadOnlySpan<Vector4> background,
        ReadOnlySpan<Vector4> source,
        ReadOnlySpan<float> amount,
        ReadOnlySpan<float> coverage)
    {
        this.BlendFunction(destination, background, source, amount);
        ApplyCoverage(destination, background, coverage, this.IsAssociatedAlpha);
    }

    /// <summary>
    /// Blends a row against a constant source color with per-pixel coverage.
    /// </summary>
    /// <param name="destination">The output row.</param>
    /// <param name="background">The background row.</param>
    /// <param name="source">The source vector for all pixels.</param>
    /// <param name="amount">One source weight from 0 to 1 per destination pixel.</param>
    /// <param name="coverage">One coverage value from 0 to 1 per destination pixel.</param>
    protected virtual void BlendWithCoverageFunction(
        Span<Vector4> destination,
        ReadOnlySpan<Vector4> background,
        Vector4 source,
        ReadOnlySpan<float> amount,
        ReadOnlySpan<float> coverage)
    {
        this.BlendFunction(destination, background, source, amount);
        ApplyCoverage(destination, background, coverage, this.IsAssociatedAlpha);
    }
}
