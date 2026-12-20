// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.ColorProfiles.Companding;
using SixLabors.ImageSharp.PixelFormats.Operations.Shuffle;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp.PixelFormats.Operations.FloatingPoint;

/// <summary>
/// Reads and writes one to four single-precision components in the order declared by the pixel.
/// Missing colors read as zero. Missing alpha reads as one.
/// </summary>
/// <remarks>
/// Declare the components in storage order in <see cref="PixelComponentInfo"/>. Store them consecutively without padding.
/// Specify <see cref="PixelColorRange.Extended"/> for native floating-point values.
/// For colors multiplied by alpha, use <see cref="AssociatedFloatPixelOperations{TPixel}"/>.
/// </remarks>
/// <typeparam name="TPixel">The floating-point pixel format.</typeparam>
public class FloatPixelOperations<TPixel> : FloatingPointPixelOperations<TPixel, float>
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <summary>
    /// Gets the bits of opaque alpha when the last slot is empty. An explicit alpha leaves only missing colors.
    /// </summary>
    private static uint Padding => PixelInfo.AlphaRepresentation == PixelAlphaRepresentation.None ? BitConverter.SingleToUInt32Bits(1F) : 0U;

    /// <inheritdoc/>
    protected internal override TPixel WithAlpha(Configuration configuration, TPixel source, float alpha)
        => IsAssociated
            ? base.WithAlpha(configuration, source, alpha)
            : ReplaceStoredAlpha(source, alpha);

    /// <inheritdoc/>
    protected override Vector4 Unpack(TPixel source)
        => Apply<ComponentShuffle<ReadOrder<TPixel>>>(Load32BitComponents(source, Padding));

    /// <inheritdoc/>
    protected override TPixel Pack(Vector4 source)
    {
        Vector4 stored = Apply<ComponentShuffle<WriteOrder<TPixel>>>(source);
        return Unsafe.As<Vector4, TPixel>(ref stored);
    }

    /// <inheritdoc/>
    private protected sealed override void Unpack<TOperator>(ReadOnlySpan<TPixel> source, Span<Vector4> destination)
    {
        if (ComponentShuffle<ReadOrder<TPixel>>.IsIdentity)
        {
            Convert32BitComponents<TPixel, Vector4, TOperator>(source, destination, Padding);
            return;
        }

        // Move alpha to W before the operator reads the pixel.
        Convert32BitComponents<TPixel, Vector4, ReadOperator<ComponentShuffle<ReadOrder<TPixel>>, CompandingUtilities.IdentityCurve, TOperator>>(
            source,
            destination,
            Padding);
    }

    /// <inheritdoc/>
    private protected sealed override void Pack<TOperator>(ReadOnlySpan<Vector4> source, Span<TPixel> destination)
    {
        if (ComponentShuffle<WriteOrder<TPixel>>.IsIdentity)
        {
            Convert32BitComponents<Vector4, TPixel, TOperator>(source, destination, 0);
            return;
        }

        // Keep alpha in W until the operator finishes.
        Convert32BitComponents<Vector4, TPixel, WriteOperator<TOperator, CompandingUtilities.IdentityCurve, ComponentShuffle<WriteOrder<TPixel>>>>(
            source,
            destination,
            0);
    }
}
