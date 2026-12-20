// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;

namespace SixLabors.ImageSharp.PixelFormats.PixelBlenders;

/// <summary>
/// Blends pixels using the selected color blending and alpha composition operator.
/// </summary>
/// <typeparam name="TPixel">The destination pixel format.</typeparam>
/// <typeparam name="TOperator">The color blending and alpha composition operator.</typeparam>
internal sealed class PixelBlender<TPixel, TOperator> : PixelBlender<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
    where TOperator : struct, IPixelBlenderOperator
{
    // This type connects pixel conversion to shared vector blending. The base class manages row buffers.
    // The operator owns composition arithmetic and declares its required alpha representation.
    // Pixel operations convert both inputs and round the result to the destination precision.

    /// <summary>
    /// Initializes a new instance of the <see cref="PixelBlender{TPixel, TOperator}"/> class.
    /// </summary>
    private PixelBlender()
    {
    }

    /// <summary>
    /// Gets the shared blender instance for this exact pixel and equation combination.
    /// </summary>
    // Each combination of pixel format and operator has its own static field.
    // Requesting one blend mode does not create instances for the other modes.
    public static PixelBlender<TPixel> Instance { get; } = new PixelBlender<TPixel, TOperator>();

    /// <inheritdoc />
    protected override bool IsAssociatedAlpha => TOperator.IsAssociatedAlpha;

    /// <inheritdoc />
    public override TPixel Blend(Configuration configuration, TPixel background, TPixel source, float amount)
    {
        // Both inputs and the result must use the same transfer curve and alpha representation.
        bool compand = configuration.Compand;
        PixelVectorRepresentation representation = this.BlendRepresentation;
        PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;
        Vector4 back = operations.ToVector4Core(configuration, background, representation, compand);
        Vector4 front = operations.ToVector4Core(configuration, source, representation, compand);
        Vector4 result = TOperator.Invoke(back, front, ColorNumerics.ClampToFinite(amount, 0F, 1F));
        return operations.FromVector4Core(configuration, result, representation, compand);
    }

    /// <inheritdoc />
    protected sealed override void BlendFunction(Span<Vector4> destination, ReadOnlySpan<Vector4> background, ReadOnlySpan<Vector4> source, float amount)
        => PixelBlenders.Blend<TOperator>(destination, background, source, amount);

    /// <inheritdoc />
    protected sealed override void BlendFunction(Span<Vector4> destination, ReadOnlySpan<Vector4> background, Vector4 source, float amount)
        => PixelBlenders.Blend<TOperator>(destination, background, source, amount);

    /// <inheritdoc />
    protected sealed override void BlendFunction(
        Span<Vector4> destination,
        ReadOnlySpan<Vector4> background,
        ReadOnlySpan<Vector4> source,
        ReadOnlySpan<float> amount)
        => PixelBlenders.Blend<TOperator>(destination, background, source, amount);

    /// <inheritdoc />
    protected sealed override void BlendFunction(Span<Vector4> destination, ReadOnlySpan<Vector4> background, Vector4 source, ReadOnlySpan<float> amount)
        => PixelBlenders.Blend<TOperator>(destination, background, source, amount);

    /// <inheritdoc />
    protected sealed override void BlendWithCoverageFunction(
        Span<Vector4> destination,
        ReadOnlySpan<Vector4> background,
        ReadOnlySpan<Vector4> source,
        float amount,
        ReadOnlySpan<float> coverage)
        => PixelBlenders.BlendWithCoverage<TOperator>(destination, background, source, amount, coverage);

    /// <inheritdoc />
    protected sealed override void BlendWithCoverageFunction(
        Span<Vector4> destination,
        ReadOnlySpan<Vector4> background,
        Vector4 source,
        float amount,
        ReadOnlySpan<float> coverage)
        => PixelBlenders.BlendWithCoverage<TOperator>(destination, background, source, amount, coverage);

    /// <inheritdoc />
    protected sealed override void BlendWithCoverageFunction(
        Span<Vector4> destination,
        ReadOnlySpan<Vector4> background,
        ReadOnlySpan<Vector4> source,
        ReadOnlySpan<float> amount,
        ReadOnlySpan<float> coverage)
        => PixelBlenders.BlendWithCoverage<TOperator>(destination, background, source, amount, coverage);

    /// <inheritdoc />
    protected sealed override void BlendWithCoverageFunction(
        Span<Vector4> destination,
        ReadOnlySpan<Vector4> background,
        Vector4 source,
        ReadOnlySpan<float> amount,
        ReadOnlySpan<float> coverage)
        => PixelBlenders.BlendWithCoverage<TOperator>(destination, background, source, amount, coverage);
}
