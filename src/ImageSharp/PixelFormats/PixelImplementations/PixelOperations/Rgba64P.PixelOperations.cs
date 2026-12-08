// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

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
    /// The words already have vector component order. Associated expansion normalizes each word with the division of the
    /// single-pixel API. Unassociated expansion divides each word by the alpha word with the division of the single-pixel API.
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
        {
            Guard.NotNull(configuration, nameof(configuration));
            Guard.DestinationShouldNotBeTooShort(source, destination, nameof(destination));

            ref ushort sourceBase = ref Unsafe.As<Rgba64P, ushort>(ref MemoryMarshal.GetReference(source));
            ref Vector4 destinationBase = ref MemoryMarshal.GetReference(destination);
            int i = 0;

            // The words have [R, G, B, A] order, and widening keeps that order, so each four-lane group is one pixel.
            // Every word fits a signed int lane, so the signed conversion to float is exact.
            // Numerics.UnPremultiply divides the stored words by the alpha word in one division, as the single-pixel API does.
            // It needs no normalization pass before the division, and each lane rounds once.
            // As in the single-pixel API, the minimum bounds RGB above alpha to the pixel range. No other bound can apply.
            if (Vector512.IsHardwareAccelerated)
            {
                // One 256-bit load supplies four pixels, which fill one 512-bit float vector.
                Vector512<float> colorMaximum = Vector512.Create(ColorNumerics.MaxColorValue);
                for (; i <= source.Length - 4; i += 4)
                {
                    Vector256<ushort> words = Vector256.LoadUnsafe(ref sourceBase, (uint)i * 4);
                    Vector512<float> magnitudes = Vector512.ConvertToSingle(Vector512.WidenLower(words.ToVector512()).AsInt32());
                    Unsafe.As<Vector4, Vector512<float>>(ref Unsafe.Add(ref destinationBase, (uint)i)) =
                        Vector512.Min(Numerics.UnPremultiply(magnitudes, ushort.MaxValue), colorMaximum);
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                // One 128-bit load supplies two pixels. After the 512-bit loop, this loop runs at most once.
                // Without 512-bit acceleration, this loop converts all pixel pairs.
                Vector256<float> colorMaximum = Vector256.Create(ColorNumerics.MaxColorValue);
                for (; i <= source.Length - 2; i += 2)
                {
                    Vector128<ushort> words = Vector128.LoadUnsafe(ref sourceBase, (uint)i * 4);
                    Vector256<float> magnitudes = Vector256.ConvertToSingle(Vector256.WidenLower(words.ToVector256()).AsInt32());
                    Unsafe.As<Vector4, Vector256<float>>(ref Unsafe.Add(ref destinationBase, (uint)i)) =
                        Vector256.Min(Numerics.UnPremultiply(magnitudes, ushort.MaxValue), colorMaximum);
                }
            }

            if (Vector128.IsHardwareAccelerated)
            {
                // One 64-bit load supplies one pixel, so this loop converts every remaining pixel.
                Vector128<float> colorMaximum = Vector128.Create(ColorNumerics.MaxColorValue);
                for (; i < source.Length; i++)
                {
                    Vector64<ushort> words = Vector64.LoadUnsafe(ref sourceBase, (uint)i * 4);
                    Vector128<float> magnitudes = Vector128.ConvertToSingle(Vector128.WidenLower(words.ToVector128()).AsInt32());
                    Unsafe.Add(ref destinationBase, (uint)i) =
                        Vector128.Min(Numerics.UnPremultiply(magnitudes, ushort.MaxValue), colorMaximum).AsVector4();
                }
            }

            // Without SIMD, the single-pixel API applies the same rule.
            for (; i < source.Length; i++)
            {
                Unsafe.Add(ref destinationBase, (uint)i) = Unsafe.Add(ref MemoryMarshal.GetReference(source), (uint)i).ToUnassociatedScaledVector4();
            }
        }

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
