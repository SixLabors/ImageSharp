// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp.PixelFormats.Operations.FloatingPoint;

/// <summary>
/// Converts half-precision pixels with alpha and up to three associated color components.
/// </summary>
/// <remarks>
/// Declare the components in storage order in <see cref="PixelComponentInfo"/>. Specify <see cref="PixelAlphaRepresentation.Associated"/>.
/// A native associated read without a transfer curve preserves the stored colors even at zero alpha.
/// </remarks>
/// <typeparam name="TPixel">The associated pixel format.</typeparam>
public class AssociatedHalfPixelOperations<TPixel> : HalfPixelOperations<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <inheritdoc/>
    protected override Vector4 Unpack(TPixel source) => Apply<UnassociatedAlphaOperator>(base.Unpack(source));

    /// <inheritdoc/>
    protected override TPixel Pack(Vector4 source) => base.Pack(Apply<AssociatedHalfAlphaOperator>(source));

    /// <inheritdoc/>
    protected internal override Vector4 ToVector4Core(Configuration configuration, TPixel source, PixelVectorRepresentation representation, bool compand)
        => ReadAssociatedFloatingPoint(base.Unpack(source), representation, compand);

    /// <inheritdoc/>
    protected internal override TPixel FromVector4Core(Configuration configuration, Vector4 source, PixelVectorRepresentation representation, bool compand)
        => base.Pack(WriteAssociatedFloatingPoint<AssociatedHalfAlphaOperator>(source, representation, compand));

    /// <inheritdoc/>
    protected internal override void ToVector4Core(
        Configuration configuration,
        ReadOnlySpan<TPixel> source,
        Span<Vector4> destination,
        PixelVectorRepresentation representation,
        bool compand)
        => this.ReadAssociated(source, destination, representation, compand);

    /// <inheritdoc/>
    protected internal override void FromVector4Core(
        Configuration configuration,
        ReadOnlySpan<Vector4> source,
        Span<TPixel> destination,
        PixelVectorRepresentation representation,
        bool compand)
        => this.WriteAssociated<AssociatedHalfAlphaOperator>(source, destination, representation, compand);

    /// <summary>
    /// Rounds alpha to half precision, bounds components to the normalized pixel range, and associates RGB with that stored alpha.
    /// </summary>
    private readonly struct AssociatedHalfAlphaOperator : IRgbaOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector4 Apply(Vector4 source)
        {
            // Multiply RGB by the alpha that the half pixel stores.
            source.W = HalfTypeHelper.Unpack(HalfTypeHelper.Pack(source.W));
            return Numerics.Premultiply(ClampOperator.Apply(source));
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Apply(Vector128<float> source)
        {
            // Lane 3 holds alpha. Replace alpha with its half-rounded value so RGB associates with stored opacity.
            Vector128<float> rounded = Numerics.WithW(source, HalfTypeHelper.RoundToHalf(source));
            return Numerics.Premultiply(ClampOperator.Apply(rounded));
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Apply(Vector256<float> source)
        {
            // Lanes 3 and 7 hold alpha for two RGBA pixels.
            Vector256<float> rounded = Numerics.WithW(source, HalfTypeHelper.RoundToHalf(source));
            return Numerics.Premultiply(ClampOperator.Apply(rounded));
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Apply(Vector512<float> source)
        {
            // Lanes 4n + 3 hold alpha for four RGBA pixels.
            Vector512<float> rounded = Numerics.WithW(source, HalfTypeHelper.RoundToHalf(source));
            return Numerics.Premultiply(ClampOperator.Apply(rounded));
        }
    }
}
