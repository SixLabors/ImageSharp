// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.InteropServices;

namespace SixLabors.ImageSharp.PixelFormats;

/// <content>
/// Provides the bulk vector conversions of the associated 16-bit storage.
/// </content>
public partial struct Rgba64P
{
    /// <summary>
    /// Converts associated RGBA words to and from scaled vectors in one pass, with the alpha step in registers.
    /// </summary>
    /// <remarks>
    /// The words already have vector component order. Expansion normalizes each word with the division of the single-pixel API.
    /// Packing applies the association operator of the single-pixel API, then rounds each word magnitude.
    /// </remarks>
    internal partial class PixelOperations : PixelOperations<Rgba64P>
    {
        /// <inheritdoc />
        public override void ToAssociatedScaledVector4(Configuration configuration, ReadOnlySpan<Rgba64P> source, Span<Vector4> destination)
            => this.ToAssociatedVector4(configuration, source, destination);

        /// <inheritdoc />
        public override void ToAssociatedVector4(Configuration configuration, ReadOnlySpan<Rgba64P> source, Span<Vector4> destination)
            => this.ToAssociatedScaledVector4<PixelFormats.PixelOperations.NoAlphaOperator>(configuration, source, destination);

        /// <inheritdoc />
        public override void ToUnassociatedScaledVector4(Configuration configuration, ReadOnlySpan<Rgba64P> source, Span<Vector4> destination)
            => this.ToUnassociatedVector4(configuration, source, destination);

        /// <inheritdoc />
        public override void ToUnassociatedVector4(Configuration configuration, ReadOnlySpan<Rgba64P> source, Span<Vector4> destination)
            => this.ToAssociatedScaledVector4<PixelFormats.PixelOperations.UnassociateOperator>(configuration, source, destination);

        /// <inheritdoc />
        internal override void ToAssociatedScaledVector4<TAlpha>(Configuration configuration, ReadOnlySpan<Rgba64P> source, Span<Vector4> destination)
        {
            Guard.NotNull(configuration, nameof(configuration));
            Guard.DestinationShouldNotBeTooShort(source, destination, nameof(destination));

            // Normalized associated words are the associated scaled vectors. The alpha step runs on them in the same pass.
            SimdUtils.UInt16ToNormalizedFloat<TAlpha>(
                MemoryMarshal.Cast<Rgba64P, ushort>(source),
                MemoryMarshal.Cast<Vector4, float>(destination[..source.Length]));
        }

        /// <inheritdoc />
        public override void FromAssociatedVector4Destructive(Configuration configuration, Span<Vector4> source, Span<Rgba64P> destination)
            => this.FromAssociatedScaledVector4Destructive(configuration, source, destination);

        /// <inheritdoc />
        public override void FromAssociatedScaledVector4Destructive(Configuration configuration, Span<Vector4> source, Span<Rgba64P> destination)
        {
            Guard.NotNull(configuration, nameof(configuration));
            Guard.DestinationShouldNotBeTooShort(source, destination, nameof(destination));

            // Reassociate RGB with the rounded alpha word, and pack the word magnitudes in the same pass.
            SimdUtils.FloatToUInt16Saturate<PixelFormats.PixelOperations.ReassociateToUnormOperator<ushort>>(
                MemoryMarshal.Cast<Vector4, float>(source),
                MemoryMarshal.Cast<Rgba64P, ushort>(destination[..source.Length]));
        }

        /// <inheritdoc />
        public override void FromUnassociatedVector4Destructive(Configuration configuration, Span<Vector4> source, Span<Rgba64P> destination)
            => this.FromUnassociatedScaledVector4Destructive(configuration, source, destination);

        /// <inheritdoc />
        public override void FromUnassociatedScaledVector4Destructive(Configuration configuration, Span<Vector4> source, Span<Rgba64P> destination)
        {
            Guard.NotNull(configuration, nameof(configuration));
            Guard.DestinationShouldNotBeTooShort(source, destination, nameof(destination));

            // Associate RGB with the rounded alpha word, and pack the word magnitudes in the same pass.
            SimdUtils.FloatToUInt16Saturate<PixelFormats.PixelOperations.AssociateToUnormOperator<ushort>>(
                MemoryMarshal.Cast<Vector4, float>(source),
                MemoryMarshal.Cast<Rgba64P, ushort>(destination[..source.Length]));
        }
    }
}
