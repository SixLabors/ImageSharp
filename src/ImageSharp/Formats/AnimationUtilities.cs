// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp.Formats;

/// <summary>
/// Finds changed pixels and frame bounds for animated images.
/// </summary>
internal static class AnimationUtilities
{
    /// <summary>
    /// Selects the frame blend mode at JIT compilation time for each row-method specialization.
    /// </summary>
    private interface IFrameBlend
    {
        /// <summary>
        /// Gets a value indicating whether pixels that match the reference frame become the replacement.
        /// </summary>
        public static abstract bool ReplacesMatches { get; }

        /// <summary>
        /// Gets a value indicating whether the encoder reverses source-over blending for partly transparent pixels.
        /// </summary>
        public static abstract bool Unblends { get; }
    }

    /// <summary>
    /// Supplies row conversion and comparison while keeping frame traversal shared.
    /// </summary>
    /// <typeparam name="TRowPixel">The representation used to compare pixels.</typeparam>
    private interface IRowOperator<TRowPixel>
        where TRowPixel : unmanaged
    {
        /// <summary>
        /// Converts a color from the pixel format of the frame to the row format.
        /// </summary>
        /// <typeparam name="TPixel">The frame pixel format.</typeparam>
        /// <param name="configuration">The configuration for the encoded frame.</param>
        /// <param name="color">The color in the frame's pixel format.</param>
        /// <param name="compand">Whether to expand RGB to linear light.</param>
        /// <returns>The color in the row representation.</returns>
        public static abstract TRowPixel ConvertColor<TPixel>(Configuration configuration, TPixel color, bool compand)
            where TPixel : unmanaged, IPixel<TPixel>;

        /// <summary>
        /// Converts pixels to the row format and preserves their alpha representation.
        /// </summary>
        /// <typeparam name="TPixel">The frame pixel format.</typeparam>
        /// <param name="pixelOperations">The pixel operations shared by all rows in this frame.</param>
        /// <param name="configuration">The configuration.</param>
        /// <param name="source">The source pixels.</param>
        /// <param name="destination">The comparison row.</param>
        /// <param name="compand">Whether to expand RGB to linear light.</param>
        public static abstract void ToRow<TPixel>(
            PixelOperations<TPixel> pixelOperations, Configuration configuration, ReadOnlySpan<TPixel> source, Span<TRowPixel> destination, bool compand)
            where TPixel : unmanaged, IPixel<TPixel>;

        /// <summary>
        /// Writes the comparison row back into the frame's pixel format.
        /// </summary>
        /// <typeparam name="TPixel">The frame pixel format.</typeparam>
        /// <param name="pixelOperations">The pixel operations shared by all rows in this frame.</param>
        /// <param name="configuration">The configuration.</param>
        /// <param name="source">The comparison row. Its contents may be modified.</param>
        /// <param name="destination">The destination pixels.</param>
        /// <param name="compand">Whether to encode linear RGB for storage.</param>
        public static abstract void FromRow<TPixel>(
            PixelOperations<TPixel> pixelOperations, Configuration configuration, Span<TRowPixel> source, Span<TPixel> destination, bool compand)
            where TPixel : unmanaged, IPixel<TPixel>;

        /// <summary>
        /// Compares the row, writes the result of the blend mode, and expands the changed bounds.
        /// </summary>
        /// <typeparam name="TBlend">The frame blend mode.</typeparam>
        /// <param name="reference">The reference row, or the canvas color repeated across the row.</param>
        /// <param name="current">The current row, which also stores the result.</param>
        /// <param name="next">The following row, or an empty span when no frame follows.</param>
        /// <param name="replacement">The replacement in the row representation.</param>
        /// <param name="left">The leftmost changed pixel.</param>
        /// <param name="right">The exclusive rightmost changed pixel.</param>
        /// <returns>Whether the row needs inclusion in the changed bounds.</returns>
        public static abstract bool CompareRow<TBlend>(
            ReadOnlySpan<TRowPixel> reference,
            Span<TRowPixel> current,
            ReadOnlySpan<TRowPixel> next,
            TRowPixel replacement,
            ref int left,
            ref int right)
            where TBlend : struct, IFrameBlend;
    }

    /// <summary>
    /// Copies the current frame and applies the blend mode. Returns the changed bounds, including pixels whose alpha decreases in
    /// the next frame.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Mask and source-over modes replace each pixel that matches the reference frame with <paramref name="replacement"/>.
    /// </para>
    /// <para>
    /// For different pixels in source-over modes, the encoder can reverse the blend to recover the source color and alpha.
    /// If the reference pixel is transparent or the current pixel is opaque, the encoder keeps the current pixel.
    /// </para>
    /// </remarks>
    /// <typeparam name="TPixel">The type of pixel format.</typeparam>
    /// <param name="configuration">The encoder configuration. Its transfer curve applies to <see cref="AnimationBlendMode.Over"/>.</param>
    /// <param name="referenceFrame">The frame that the decoder draws the current frame on, or null for a canvas of one color.</param>
    /// <param name="currentFrame">The frame to copy and compare.</param>
    /// <param name="nextFrame">The next frame, or null when no frame follows.</param>
    /// <param name="resultFrame">The destination for the result pixels.</param>
    /// <param name="canvas">The color of the decoder canvas when <paramref name="referenceFrame"/> is null.</param>
    /// <param name="replacement">The color to write for pixels that match the reference frame.</param>
    /// <param name="blendMode">How the decoder draws the frame on the reference frame.</param>
    /// <param name="clampingMode">Whether the bounds require even left and top coordinates.</param>
    /// <returns>Whether pixels differ, and the rectangle required to encode the frame.</returns>
    public static (bool Difference, Rectangle Bounds) DeDuplicatePixels<TPixel>(
        Configuration configuration,
        ImageFrame<TPixel>? referenceFrame,
        ImageFrame<TPixel> currentFrame,
        ImageFrame<TPixel>? nextFrame,
        ImageFrame<TPixel> resultFrame,
        Color canvas,
        Color replacement,
        AnimationBlendMode blendMode,
        ClampingMode clampingMode = ClampingMode.None)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        PixelTypeInfo info = PixelOperations<TPixel>.PixelInfo;
        bool associated = info.AlphaRepresentation == PixelAlphaRepresentation.Associated;

        // The encoder must reverse source-over blending in the same color space as the decoder.
        // A format without alpha has only opaque pixels. Linear RGB needs floating-point precision to preserve dark colors.
        bool compand = blendMode == AnimationBlendMode.Over && info.AlphaRepresentation != PixelAlphaRepresentation.None && configuration.Compand;
        if (!compand && info.ColorRange == PixelColorRange.Sdr && info.ComponentInfo?.GetMaximumComponentPrecision() <= 8)
        {
            // Keep associated byte samples associated throughout comparison and packing.
            return associated
                ? DeDuplicatePixels<TPixel, Rgba32P, AssociatedByteOperator>(
                    configuration, referenceFrame, currentFrame, nextFrame, resultFrame, canvas, replacement, blendMode, clampingMode, compand)
                : DeDuplicatePixels<TPixel, Rgba32, UnassociatedByteOperator>(
                    configuration, referenceFrame, currentFrame, nextFrame, resultFrame, canvas, replacement, blendMode, clampingMode, compand);
        }

        // The row keeps the alpha representation of the pixel format. Only straight colors need conversion
        // to associated RGB before the inverse blend and conversion back to straight RGB after it.
        return associated
            ? DeDuplicatePixels<TPixel, Vector4, VectorOperator<IdentityOperator, IdentityOperator>>(
                configuration, referenceFrame, currentFrame, nextFrame, resultFrame, canvas, replacement, blendMode, clampingMode, compand)
            : DeDuplicatePixels<TPixel, Vector4, VectorOperator<AssociatedAlphaOperator, UnassociatedAlphaOperator>>(
                configuration, referenceFrame, currentFrame, nextFrame, resultFrame, canvas, replacement, blendMode, clampingMode, compand);
    }

    /// <summary>
    /// Selects the reference frame for the next frame: the frame that <see cref="DeDuplicatePixels{TPixel}"/> compares the next frame with.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The decoders build each frame on the frame that is on screen after the disposal of the current frame. The encoder must compare the
    /// next frame with that same frame. Otherwise, it can drop pixels that the decoder does not have.
    /// </para>
    /// <list type="bullet">
    /// <item><description>
    /// <see cref="FrameDisposalMode.RestoreToPrevious"/>: the decoder removes the current frame and shows the frame from before it again.
    /// The method returns <paramref name="referenceFrame"/>, so the reference does not change.
    /// </description></item>
    /// <item><description>
    /// <see cref="FrameDisposalMode.RestoreToBackground"/>: the method returns null. <see cref="DeDuplicatePixels{TPixel}"/> then
    /// compares the next frame with the canvas color. The GIF, APNG and WebP specifications clear only the area of the current frame,
    /// so the encoder must write such a frame at the full image size.
    /// </description></item>
    /// <item><description>
    /// Each other mode: the current frame stays on screen. The method returns <paramref name="currentFrame"/>.
    /// </description></item>
    /// </list>
    /// </remarks>
    /// <typeparam name="TPixel">The frame pixel format.</typeparam>
    /// <param name="disposalMode">The disposal mode of the current frame.</param>
    /// <param name="currentFrame">The frame that the encoder wrote last.</param>
    /// <param name="referenceFrame">The reference frame of the current frame, or null when it has none.</param>
    /// <returns>The reference frame for the next frame, or null when the next frame has none.</returns>
    public static ImageFrame<TPixel>? SelectReferenceFrame<TPixel>(
        FrameDisposalMode disposalMode,
        ImageFrame<TPixel> currentFrame,
        ImageFrame<TPixel>? referenceFrame)
        where TPixel : unmanaged, IPixel<TPixel>
        => disposalMode switch
        {
            FrameDisposalMode.RestoreToBackground => null,
            FrameDisposalMode.RestoreToPrevious => referenceFrame,
            _ => currentFrame,
        };

    /// <summary>
    /// Selects the frame traversal of the blend mode for one row representation.
    /// </summary>
    /// <typeparam name="TPixel">The frame pixel format.</typeparam>
    /// <typeparam name="TRowPixel">The row comparison format.</typeparam>
    /// <typeparam name="TRowOperator">The conversion and comparison operations for the row.</typeparam>
    /// <param name="configuration">The configuration.</param>
    /// <param name="referenceFrame">The frame that the decoder draws the current frame on, or null for a canvas of one color.</param>
    /// <param name="currentFrame">The frame to copy and compare.</param>
    /// <param name="nextFrame">The next frame, or null when no frame follows.</param>
    /// <param name="resultFrame">The destination for the result pixels.</param>
    /// <param name="canvas">The color of the decoder canvas when <paramref name="referenceFrame"/> is null.</param>
    /// <param name="replacement">The color to write for pixels that match the reference frame.</param>
    /// <param name="blendMode">How the decoder draws the frame on the reference frame.</param>
    /// <param name="clampingMode">Whether the bounds require even left and top coordinates.</param>
    /// <param name="compand">Whether the decoder blends the frame in linear light.</param>
    /// <returns>Whether pixels differ, and the rectangle required to encode the frame.</returns>
    private static (bool Difference, Rectangle Bounds) DeDuplicatePixels<TPixel, TRowPixel, TRowOperator>(
        Configuration configuration,
        ImageFrame<TPixel>? referenceFrame,
        ImageFrame<TPixel> currentFrame,
        ImageFrame<TPixel>? nextFrame,
        ImageFrame<TPixel> resultFrame,
        Color canvas,
        Color replacement,
        AnimationBlendMode blendMode,
        ClampingMode clampingMode,
        bool compand)
        where TPixel : unmanaged, IPixel<TPixel>
        where TRowPixel : unmanaged
        where TRowOperator : struct, IRowOperator<TRowPixel>
        => blendMode switch
        {
            AnimationBlendMode.Over or AnimationBlendMode.EncodedOver => DeDuplicatePixels<TPixel, TRowPixel, TRowOperator, OverBlend>(
                configuration, referenceFrame, currentFrame, nextFrame, resultFrame, canvas, replacement, clampingMode, compand),
            AnimationBlendMode.Mask => DeDuplicatePixels<TPixel, TRowPixel, TRowOperator, MaskBlend>(
                configuration, referenceFrame, currentFrame, nextFrame, resultFrame, canvas, replacement, clampingMode, compand),
            _ => DeDuplicatePixels<TPixel, TRowPixel, TRowOperator, SourceBlend>(
                configuration, referenceFrame, currentFrame, nextFrame, resultFrame, canvas, replacement, clampingMode, compand),
        };

    /// <summary>
    /// Traverses animation frames using the selected row representation without changing the bounds or replacement rules.
    /// </summary>
    /// <typeparam name="TPixel">The frame pixel format.</typeparam>
    /// <typeparam name="TRowPixel">The row comparison format.</typeparam>
    /// <typeparam name="TRowOperator">The conversion and comparison operations for the row.</typeparam>
    /// <typeparam name="TBlend">The frame blend mode.</typeparam>
    /// <param name="configuration">The configuration.</param>
    /// <param name="referenceFrame">The frame that the decoder draws the current frame on, or null for a canvas of one color.</param>
    /// <param name="currentFrame">The frame to copy and compare.</param>
    /// <param name="nextFrame">The next frame, or null when no frame follows.</param>
    /// <param name="resultFrame">The destination for the result pixels.</param>
    /// <param name="canvas">The color of the decoder canvas when <paramref name="referenceFrame"/> is null.</param>
    /// <param name="replacement">The color to write for pixels that match the reference frame.</param>
    /// <param name="clampingMode">Whether the bounds require even left and top coordinates.</param>
    /// <param name="compand">Whether the decoder blends the frame in linear light.</param>
    /// <returns>Whether pixels differ, and the rectangle required to encode the frame.</returns>
    // Keep this loop out of callers so each row representation has its own compiled frame traversal.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (bool Difference, Rectangle Bounds) DeDuplicatePixels<TPixel, TRowPixel, TRowOperator, TBlend>(
        Configuration configuration,
        ImageFrame<TPixel>? referenceFrame,
        ImageFrame<TPixel> currentFrame,
        ImageFrame<TPixel>? nextFrame,
        ImageFrame<TPixel> resultFrame,
        Color canvas,
        Color replacement,
        ClampingMode clampingMode,
        bool compand)
        where TPixel : unmanaged, IPixel<TPixel>
        where TRowPixel : unmanaged
        where TRowOperator : struct, IRowOperator<TRowPixel>
        where TBlend : struct, IFrameBlend
    {
        // Resolve the pixel operations once; every row uses the same instance.
        PixelOperations<TPixel> pixelOperations = PixelOperations<TPixel>.Instance;

        // Convert the replacement through TPixel so its channels and alpha match the frame's pixel format.
        TRowPixel replacementPixel = TRowOperator.ConvertColor(configuration, replacement.ToPixel<TPixel>(configuration), compand);

        // One pooled allocation holds the reference, current and next rows. The current row also holds the output,
        // so replacement needs no fourth row buffer.
        using IMemoryOwner<TRowPixel> buffers = configuration.MemoryAllocator.Allocate<TRowPixel>(currentFrame.Width * 3);
        Span<TRowPixel> rows = buffers.GetSpan();
        Span<TRowPixel> reference = rows[..currentFrame.Width];
        Span<TRowPixel> current = rows.Slice(currentFrame.Width, currentFrame.Width);
        Span<TRowPixel> next = rows.Slice(currentFrame.Width * 2, currentFrame.Width);

        if (referenceFrame is null)
        {
            // Without a reference frame, the decoder draws the frame on a canvas of one color. Compare and unblend against that color.
            // The canvas goes through TPixel too, so a pixel format without alpha compares against the same stored color.
            reference.Fill(TRowOperator.ConvertColor(configuration, canvas.ToPixel<TPixel>(configuration), compand));
        }

        // An empty following row tells both comparison paths to skip next-frame alpha work.
        ReadOnlySpan<TRowPixel> following = nextFrame is null ? default : next;

        int top = int.MinValue;
        int bottom = int.MaxValue;
        int left = int.MaxValue;
        int right = int.MinValue;
        bool hasDiff = false;

        for (int y = 0; y < currentFrame.Height; y++)
        {
            if (referenceFrame is not null)
            {
                TRowOperator.ToRow(pixelOperations, configuration, referenceFrame.DangerousGetPixelRowMemory(y).Span, reference, compand);
            }

            ReadOnlySpan<TPixel> sourceRow = currentFrame.DangerousGetPixelRowMemory(y).Span;
            TRowOperator.ToRow(pixelOperations, configuration, sourceRow, current, compand);

            if (nextFrame is not null)
            {
                // Only the next frame's alpha affects the bounds. The transfer curve changes RGB only.
                TRowOperator.ToRow(pixelOperations, configuration, nextFrame.DangerousGetPixelRowMemory(y).Span, next, compand: false);
            }

            Span<TPixel> resultRow = resultFrame.DangerousGetPixelRowMemory(y).Span;
            bool hasRowDiff = TRowOperator.CompareRow<TBlend>(reference, current, following, replacementPixel, ref left, ref right);

            // The frame's blend mode is constant. The JIT removes the unused output path and its condition.
            if (TBlend.ReplacesMatches)
            {
                // Use the packing API that matches the row's numeric range and alpha representation.
                TRowOperator.FromRow(pixelOperations, configuration, current, resultRow, compand);
            }
            else
            {
                // Source blending keeps the source pixels. A direct copy avoids another pixel conversion.
                sourceRow.CopyTo(resultRow);
            }

            if (hasRowDiff)
            {
                hasDiff = true;
                if (top == int.MinValue)
                {
                    top = y;
                }

                bottom = y + 1;
            }
        }

        // An unchanged frame still needs a nonempty rectangle to encode its timing and disposal settings.
        Rectangle bounds = Rectangle.FromLTRB(
            left = Math.Clamp(left, 0, resultFrame.Width - 1),
            top = Math.Clamp(top, 0, resultFrame.Height - 1),
            Math.Clamp(right, left + 1, resultFrame.Width),
            Math.Clamp(bottom, top + 1, resultFrame.Height));

        // WebP requires even left and top coordinates. Expand the rectangle to include the original changed pixels.
        if (clampingMode == ClampingMode.Even)
        {
            bounds.Width = Math.Min(resultFrame.Width, bounds.Width + (bounds.X & 1));
            bounds.Height = Math.Min(resultFrame.Height, bounds.Height + (bounds.Y & 1));
            bounds.X = Math.Max(0, bounds.X - (bounds.X & 1));
            bounds.Y = Math.Max(0, bounds.Y - (bounds.Y & 1));
        }

        return (hasDiff, bounds);
    }

    /// <summary>
    /// Compares four channels per pixel, writes the result of the blend mode, and updates the changed bounds.
    /// </summary>
    /// <remarks>
    /// Alpha ranges from 0 to 1 in each normalized row. The blend mode determines whether to replace matching pixels.
    /// An inverse blend requires a visible reference pixel and a partly transparent current pixel with greater alpha.
    /// The SIMD loop skips the calculation for blocks that contain no such pixels.
    /// </remarks>
    /// <typeparam name="TBlend">The frame blend mode.</typeparam>
    /// <typeparam name="TAssociated">Converts row pixels to associated alpha.</typeparam>
    /// <typeparam name="TResult">Converts associated pixels back to the alpha representation of the row.</typeparam>
    /// <param name="reference">The reference row, or a row filled with the canvas color.</param>
    /// <param name="current">The current row. When the blend mode replaces matches, this row receives the result.</param>
    /// <param name="next">The next row, or an empty span when there is no next frame.</param>
    /// <param name="replacement">The replacement in the same pixel format as the frame.</param>
    /// <param name="left">The leftmost changed pixel found so far.</param>
    /// <param name="right">The exclusive rightmost changed pixel found so far.</param>
    /// <returns>Whether any pixel differs or has alpha that decreases in the next frame.</returns>
    private static bool DeDuplicatePixelRow<TBlend, TAssociated, TResult>(
        ReadOnlySpan<Vector4> reference,
        Span<Vector4> current,
        ReadOnlySpan<Vector4> next,
        Vector4 replacement,
        ref int left,
        ref int right)
        where TBlend : struct, IFrameBlend
        where TAssociated : struct, IRgbaOperator
        where TResult : struct, IRgbaOperator
    {
        ReadOnlySpan<float> components = MemoryMarshal.Cast<Vector4, float>(current);
        ref float referenceRef = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(reference));
        ref float currentRef = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(current));
        ref float nextRef = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(next));
        bool hasNextFrame = !next.IsEmpty;
        nuint offset = 0;
        uint rowDifferences = 0;

        // Keep both bounds in registers throughout the row. Only changed blocks update them.
        // Only lane zero is used; copy it back to the frame bounds after all blocks have been compared.
        Vector128<int> leftBound = Vector128.CreateScalar(left);
        Vector128<int> rightBound = Vector128.CreateScalar(right);

        // Repeat the replacement's R, G, B and alpha across each vector's pixels.
        Vector128<float> replacementPixel = replacement.AsVector128();

        if (Vector512.IsHardwareAccelerated)
        {
            // A 512-bit vector holds four pixels. Each shuffle stays inside the four lanes of its pixel.
            Vector256<float> replacementPair = Vector256.Create(replacementPixel, replacementPixel);
            Vector512<float> replacementValues = Vector512.Create(replacementPair, replacementPair);
            nuint end = components.Vector512Count() * (nuint)Vector512<float>.Count;

            for (; offset < end; offset += (nuint)Vector512<float>.Count)
            {
                Vector512<float> value = Vector512.LoadUnsafe(ref currentRef, offset);
                Vector512<float> referenceValue = Vector512.LoadUnsafe(ref referenceRef, offset);

                // Each matching component sets all bits in its lane.
                Vector512<uint> equal = Vector512.Equals(referenceValue, value).AsUInt32();

                // Bounds need only one different component to include a pixel. Skip the shuffles when the blend mode keeps pixels.
                if (TBlend.ReplacesMatches)
                {
                    // Replacement must select all four channels together. Pair R/G and B/alpha, then combine the pairs.
                    // AND leaves all four masks set only when the whole pixel matches. AsSingle reinterprets the mask bits.
                    equal &= Vector512_.ShuffleNative(equal.AsSingle(), SimdUtils.Shuffle.MMShuffle2301).AsUInt32();
                    equal &= Vector512_.ShuffleNative(equal.AsSingle(), SimdUtils.Shuffle.MMShuffle1032).AsUInt32();
                }

                // Only the first 16 mask bits describe the four RGBA pixels in this block.
                uint differences = ~(uint)equal.ExtractMostSignificantBits() & 0xFFFFU;

                // Bits 3, 7, 11 and 15 are alpha. Compare them only when a following frame exists.
                if (hasNextFrame)
                {
                    differences |= (uint)Vector512.GreaterThan(value, Vector512.LoadUnsafe(ref nextRef, offset)).ExtractMostSignificantBits() & 0x8888U;
                }

                rowDifferences |= differences;

                // Unchanged blocks need no bit scans or bounds updates.
                if (differences != 0)
                {
                    UpdateBounds(differences, (int)(offset / 4), ref leftBound, ref rightBound);

                    // Only a changed pixel can need unblending, so unchanged blocks skip this test.
                    if (TBlend.Unblends)
                    {
                        // The test reads only the alpha lanes. A set alpha lane marks a pixel with alpha below one and above the alpha of
                        // a visible reference pixel. Alpha above the reference alpha means that the pixel differs.
                        Vector512<float> above = Vector512.GreaterThan(value, referenceValue);
                        Vector512<float> partial = Vector512.LessThan(value, Vector512<float>.One)
                            & Vector512.GreaterThan(referenceValue, Vector512<float>.Zero);
                        Vector512<float> blended = above & partial;

                        if ((blended.ExtractMostSignificantBits() & 0x8888UL) != 0)
                        {
                            // Copy each alpha-lane mask to the four lanes of its pixel, so the select replaces whole pixels.
                            blended = Vector512_.ShuffleNative(blended, 0b_11_11_11_11);
                            value = Vector512.ConditionalSelect(blended, Unblend<TAssociated, TResult>(referenceValue, value), value);
                        }
                    }
                }

                // Each blend mode supplies a constant. The Source specialization has no unblend, selection or store.
                if (TBlend.ReplacesMatches)
                {
                    Vector512.ConditionalSelect(equal.AsSingle(), replacementValues, value).StoreUnsafe(ref currentRef, offset);
                }
            }
        }
        else if (Vector256.IsHardwareAccelerated)
        {
            // A 256-bit vector holds two pixels. The shuffles combine comparisons separately for each pixel.
            Vector256<float> replacementValues = Vector256.Create(replacementPixel, replacementPixel);
            nuint end = components.Vector256Count() * (nuint)Vector256<float>.Count;

            for (; offset < end; offset += (nuint)Vector256<float>.Count)
            {
                Vector256<float> value = Vector256.LoadUnsafe(ref currentRef, offset);
                Vector256<float> referenceValue = Vector256.LoadUnsafe(ref referenceRef, offset);

                // Each matching component sets all bits in its lane.
                Vector256<uint> equal = Vector256.Equals(referenceValue, value).AsUInt32();

                // Bounds need only one different component to include a pixel. Skip the shuffles when the blend mode keeps pixels.
                if (TBlend.ReplacesMatches)
                {
                    // Replacement must select all four channels together. Pair R/G and B/alpha, then combine the pairs.
                    // AND leaves all four masks set only when the whole pixel matches. AsSingle reinterprets the mask bits.
                    equal &= Vector256_.ShuffleNative(equal.AsSingle(), SimdUtils.Shuffle.MMShuffle2301).AsUInt32();
                    equal &= Vector256_.ShuffleNative(equal.AsSingle(), SimdUtils.Shuffle.MMShuffle1032).AsUInt32();
                }

                // Only the first eight mask bits describe the two RGBA pixels in this block.
                uint differences = ~equal.ExtractMostSignificantBits() & 0xFFU;

                // Bits 3 and 7 are alpha. Skip their comparison when there is no following frame.
                if (hasNextFrame)
                {
                    differences |= Vector256.GreaterThan(value, Vector256.LoadUnsafe(ref nextRef, offset)).ExtractMostSignificantBits() & 0x88U;
                }

                rowDifferences |= differences;

                // Unchanged blocks need no bit scans or bounds updates.
                if (differences != 0)
                {
                    UpdateBounds(differences, (int)(offset / 4), ref leftBound, ref rightBound);

                    // Only a changed pixel can need unblending, so unchanged blocks skip this test.
                    if (TBlend.Unblends)
                    {
                        // A set alpha lane marks a pixel with alpha below one and above the alpha of a visible reference pixel.
                        Vector256<float> above = Vector256.GreaterThan(value, referenceValue);
                        Vector256<float> partial = Vector256.LessThan(value, Vector256<float>.One)
                            & Vector256.GreaterThan(referenceValue, Vector256<float>.Zero);
                        Vector256<float> blended = above & partial;

                        if ((blended.ExtractMostSignificantBits() & 0x88U) != 0)
                        {
                            // Copy each alpha-lane mask to the four lanes of its pixel, so the select replaces whole pixels.
                            blended = Vector256_.ShuffleNative(blended, 0b_11_11_11_11);
                            value = Vector256.ConditionalSelect(blended, Unblend<TAssociated, TResult>(referenceValue, value), value);
                        }
                    }
                }

                // The blend mode's constant removes this condition and removes the store from the Source specialization.
                if (TBlend.ReplacesMatches)
                {
                    Vector256.ConditionalSelect(equal.AsSingle(), replacementValues, value).StoreUnsafe(ref currentRef, offset);
                }
            }
        }

        left = leftBound.ToScalar();
        right = rightBound.ToScalar();

        // A single pixel needs only one comparison and one bounds update. Test the next frame
        // separately because a decrease in alpha affects the bounds even for a matching pixel.
        for (int i = (int)(offset / 4); i < current.Length; i++)
        {
            Vector4 value = current[i];
            Vector4 previous = reference[i];
            bool equal = value == previous;
            if (!equal || (hasNextFrame && value.W > next[i].W))
            {
                rowDifferences = 1;
                left = Math.Min(left, i);
                right = Math.Max(right, i + 1);
            }

            if (TBlend.ReplacesMatches)
            {
                if (TBlend.Unblends && value.W < 1F && previous.W > 0F && value.W > previous.W)
                {
                    value = Unblend<TAssociated, TResult>(previous, value);
                }

                current[i] = equal ? replacement : value;
            }
        }

        return rowDifferences != 0;
    }

    /// <summary>
    /// Compares packed RGBA words without changing the stored alpha representation.
    /// </summary>
    /// <remarks>
    /// The blend mode determines whether to replace matching pixels. For source-over blending, the encoder
    /// reverses the blend only for pixels with reference alpha greater than zero and less than the current alpha.
    /// Opaque pixels need no correction. Only blocks that need a correction use floating-point arithmetic.
    /// </remarks>
    /// <typeparam name="TBlend">The frame blend mode.</typeparam>
    /// <typeparam name="TAssociated">Converts normalized row pixels to associated alpha.</typeparam>
    /// <typeparam name="TResult">Converts associated pixels back to the alpha representation of the row.</typeparam>
    /// <param name="reference">The reference row, or the canvas color repeated across the row.</param>
    /// <param name="current">The current row. When the blend mode replaces matches, this row receives the result.</param>
    /// <param name="next">The next row, or an empty span when there is no next frame.</param>
    /// <param name="replacement">The replacement packed in the same alpha representation as the row.</param>
    /// <param name="left">The leftmost changed pixel found so far.</param>
    /// <param name="right">The exclusive rightmost changed pixel found so far.</param>
    /// <returns>Whether any pixel differs or has alpha that decreases in the next frame.</returns>
    private static bool DeDuplicateByteRow<TBlend, TAssociated, TResult>(
        ReadOnlySpan<uint> reference,
        Span<uint> current,
        ReadOnlySpan<uint> next,
        uint replacement,
        ref int left,
        ref int right)
        where TBlend : struct, IFrameBlend
        where TAssociated : struct, IRgbaOperator
        where TResult : struct, IRgbaOperator
    {
        // Alpha occupies the high byte. Every opaque pixel has a value of at least 0xFF000000.
        // Every transparent pixel has a value of at most 0x00FFFFFF, regardless of its RGB components.
        const uint opaqueMinimum = 0xFF000000U;
        const uint transparentMaximum = 0x00FFFFFFU;

        ref uint referenceRef = ref MemoryMarshal.GetReference(reference);
        ref uint currentRef = ref MemoryMarshal.GetReference(current);
        ref uint nextRef = ref MemoryMarshal.GetReference(next);
        bool hasNextFrame = !next.IsEmpty;
        nuint offset = 0;
        uint rowDifferences = 0;

        int leftBound = left;
        int rightBound = right;

        if (Vector512.IsHardwareAccelerated)
        {
            // Each uint lane contains one RGBA pixel. Sixteen pixels fit in a complete block.
            Vector512<uint> replacementValues = Vector512.Create(replacement);
            Vector512<uint> opaque = Vector512.Create(opaqueMinimum);
            Vector512<uint> transparent = Vector512.Create(transparentMaximum);
            nuint end = current.Vector512Count() * (nuint)Vector512<uint>.Count;
            for (; offset < end; offset += (nuint)Vector512<uint>.Count)
            {
                Vector512<uint> value = Vector512.LoadUnsafe(ref currentRef, offset);
                Vector512<uint> referenceValue = Vector512.LoadUnsafe(ref referenceRef, offset);
                Vector512<uint> equal = Vector512.Equals(referenceValue, value);

                // Alpha occupies the high byte. Decreasing next-frame alpha requires this pixel in the bounds.
                // Skip the load and comparison when no next frame exists.
                // Invert the extracted mask, not the vector. Only the low sixteen bits represent pixels.
                uint differences = ~(uint)equal.ExtractMostSignificantBits() & 0xFFFFU;
                if (hasNextFrame)
                {
                    Vector512<uint> lowerAlpha = Vector512.GreaterThan(value >> 24, Vector512.LoadUnsafe(ref nextRef, offset) >> 24);
                    differences |= (uint)lowerAlpha.ExtractMostSignificantBits();
                }

                rowDifferences |= differences;

                // Each mask bit represents one pixel. Skip both bit scans when the entire block is unchanged.
                if (differences != 0)
                {
                    leftBound = Math.Min(leftBound, (int)offset + BitOperations.TrailingZeroCount(differences));
                    rightBound = Math.Max(rightBound, (int)offset + 32 - BitOperations.LeadingZeroCount(differences));

                    // Only a changed pixel can need unblending, so unchanged blocks skip this test.
                    if (TBlend.Unblends)
                    {
                        // A set lane marks a pixel with alpha below 255 and above the alpha of a visible reference pixel.
                        Vector512<uint> above = Vector512.GreaterThan(value >> 24, referenceValue >> 24);
                        Vector512<uint> partial = Vector512.LessThan(value, opaque) & Vector512.GreaterThan(referenceValue, transparent);
                        Vector512<uint> blended = above & partial;

                        if (blended != Vector512<uint>.Zero)
                        {
                            value = Vector512.ConditionalSelect(blended, Unblend<TAssociated, TResult>(referenceValue, value), value);
                        }
                    }
                }

                // Equality controls replacement. A decrease in alpha affects only the bounds.
                // The Source specialization removes this store.
                if (TBlend.ReplacesMatches)
                {
                    Vector512.ConditionalSelect(equal, replacementValues, value).StoreUnsafe(ref currentRef, offset);
                }
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            // Process eight pixels per block, including any complete block left by the wider loop.
            Vector256<uint> replacementValues = Vector256.Create(replacement);
            Vector256<uint> opaque = Vector256.Create(opaqueMinimum);
            Vector256<uint> transparent = Vector256.Create(transparentMaximum);
            nuint end = current.Vector256Count() * (nuint)Vector256<uint>.Count;
            for (; offset < end; offset += (nuint)Vector256<uint>.Count)
            {
                Vector256<uint> value = Vector256.LoadUnsafe(ref currentRef, offset);
                Vector256<uint> referenceValue = Vector256.LoadUnsafe(ref referenceRef, offset);
                Vector256<uint> equal = Vector256.Equals(referenceValue, value);

                // The low eight mask bits represent the eight packed pixels in this block.
                uint differences = ~equal.ExtractMostSignificantBits() & 0xFFU;
                if (hasNextFrame)
                {
                    Vector256<uint> lowerAlpha = Vector256.GreaterThan(value >> 24, Vector256.LoadUnsafe(ref nextRef, offset) >> 24);
                    differences |= lowerAlpha.ExtractMostSignificantBits();
                }

                rowDifferences |= differences;

                // Only changed blocks need bounds calculations. The first and last set bits identify their pixel positions.
                if (differences != 0)
                {
                    leftBound = Math.Min(leftBound, (int)offset + BitOperations.TrailingZeroCount(differences));
                    rightBound = Math.Max(rightBound, (int)offset + 32 - BitOperations.LeadingZeroCount(differences));

                    // Only a changed pixel can need unblending, so unchanged blocks skip this test.
                    if (TBlend.Unblends)
                    {
                        // A set lane marks a pixel with alpha below 255 and above the alpha of a visible reference pixel.
                        Vector256<uint> above = Vector256.GreaterThan(value >> 24, referenceValue >> 24);
                        Vector256<uint> partial = Vector256.LessThan(value, opaque) & Vector256.GreaterThan(referenceValue, transparent);
                        Vector256<uint> blended = above & partial;

                        if (blended != Vector256<uint>.Zero)
                        {
                            value = Vector256.ConditionalSelect(blended, Unblend<TAssociated, TResult>(referenceValue, value), value);
                        }
                    }
                }

                if (TBlend.ReplacesMatches)
                {
                    Vector256.ConditionalSelect(equal, replacementValues, value).StoreUnsafe(ref currentRef, offset);
                }
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            // Process four pixels per block. The scalar loop handles the remaining one to three pixels.
            Vector128<uint> replacementValues = Vector128.Create(replacement);
            Vector128<uint> opaque = Vector128.Create(opaqueMinimum);
            Vector128<uint> transparent = Vector128.Create(transparentMaximum);
            nuint end = current.Vector128Count() * (nuint)Vector128<uint>.Count;
            for (; offset < end; offset += (nuint)Vector128<uint>.Count)
            {
                Vector128<uint> value = Vector128.LoadUnsafe(ref currentRef, offset);
                Vector128<uint> referenceValue = Vector128.LoadUnsafe(ref referenceRef, offset);
                Vector128<uint> equal = Vector128.Equals(referenceValue, value);

                // The low four mask bits represent this block's four packed pixels.
                uint differences = ~equal.ExtractMostSignificantBits() & 0xFU;
                if (hasNextFrame)
                {
                    Vector128<uint> lowerAlpha = Vector128.GreaterThan(value >> 24, Vector128.LoadUnsafe(ref nextRef, offset) >> 24);
                    differences |= lowerAlpha.ExtractMostSignificantBits();
                }

                rowDifferences |= differences;

                if (differences != 0)
                {
                    leftBound = Math.Min(leftBound, (int)offset + BitOperations.TrailingZeroCount(differences));
                    rightBound = Math.Max(rightBound, (int)offset + 32 - BitOperations.LeadingZeroCount(differences));

                    // Only a changed pixel can need unblending, so unchanged blocks skip this test.
                    if (TBlend.Unblends)
                    {
                        // A set lane marks a pixel with alpha below 255 and above the alpha of a visible reference pixel.
                        Vector128<uint> above = Vector128.GreaterThan(value >> 24, referenceValue >> 24);
                        Vector128<uint> partial = Vector128.LessThan(value, opaque) & Vector128.GreaterThan(referenceValue, transparent);
                        Vector128<uint> blended = above & partial;

                        if (blended != Vector128<uint>.Zero)
                        {
                            value = Vector128.ConditionalSelect(blended, Unblend<TAssociated, TResult>(referenceValue, value), value);
                        }
                    }
                }

                if (TBlend.ReplacesMatches)
                {
                    Vector128.ConditionalSelect(equal, replacementValues, value).StoreUnsafe(ref currentRef, offset);
                }
            }
        }

        // With SIMD disabled, this loop handles the whole row using the same equality, alpha and unblend rules.
        for (; offset < (nuint)current.Length; offset++)
        {
            uint value = Unsafe.Add(ref currentRef, offset);
            uint referenceValue = Unsafe.Add(ref referenceRef, offset);
            bool equal = value == referenceValue;

            // A pixel needs bounds when its color differs or its alpha decreases in the following frame.
            uint differences = equal && (!hasNextFrame || (value >> 24) <= (Unsafe.Add(ref nextRef, offset) >> 24)) ? 0U : 1U;
            rowDifferences |= differences;
            if (differences != 0)
            {
                leftBound = Math.Min(leftBound, (int)offset);
                rightBound = Math.Max(rightBound, (int)offset + 1);
            }

            if (TBlend.ReplacesMatches)
            {
                // Read one packed pixel. A row can end before the next complete group of four.
                if (TBlend.Unblends && value < opaqueMinimum && referenceValue > transparentMaximum && (value >> 24) > (referenceValue >> 24))
                {
                    Vector4 pixel = Unblend<TAssociated, TResult>(
                        SimdUtils.UnpackUnsigned<byte, NormalizeOperator<byte>>(referenceValue),
                        SimdUtils.UnpackUnsigned<byte, NormalizeOperator<byte>>(value));

                    value = SimdUtils.NormalizedFloatToByteSaturate(pixel);
                }

                Unsafe.Add(ref currentRef, offset) = equal ? replacement : value;
            }
        }

        left = leftBound;
        right = rightBound;
        return rowDifferences != 0;
    }

    /// <summary>
    /// Calculates the source pixels for a source-over blend on the reference frame.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Each group of four lanes holds R, G, B and alpha for one pixel. Let s be the source pixel,
    /// c the reference pixel and d the current pixel. With associated alpha, the decoder computes d = s + c * (1 - a_s).
    /// The alpha component gives a_d = a_s + a_c * (1 - a_s).
    /// Thus a_s = (a_d - a_c) / (1 - a_c) and s = d - c * (1 - a_s).
    /// </para>
    /// <para>
    /// The caller selects a result only for 0 &lt; a_c &lt; a_d &lt; 1. This condition keeps the denominator positive.
    /// Other lanes can contain invalid results. The caller discards them.
    /// If a color component has no exact solution, the clamp limits it to the valid associated range [0, a_s].
    /// </para>
    /// </remarks>
    /// <typeparam name="TAssociated">Converts the input pixels to associated alpha.</typeparam>
    /// <typeparam name="TResult">Converts the associated result back to the alpha representation of the input.</typeparam>
    /// <param name="reference">The reference pixels in the normalized range.</param>
    /// <param name="value">The current pixels in the normalized range.</param>
    /// <returns>The unblended pixels in the alpha representation of the input.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> Unblend<TAssociated, TResult>(Vector512<float> reference, Vector512<float> value)
        where TAssociated : struct, IRgbaOperator
        where TResult : struct, IRgbaOperator
    {
        Vector512<float> one = Vector512<float>.One;
        reference = TAssociated.Apply(reference);
        value = TAssociated.Apply(value);

        // Association keeps alpha, so these shuffles give each pixel's alpha in all four of its lanes.
        Vector512<float> referenceAlpha = Vector512_.ShuffleNative(reference, 0b_11_11_11_11);
        Vector512<float> alpha = Vector512_.ShuffleNative(value, 0b_11_11_11_11);
        alpha = (alpha - referenceAlpha) / (one - referenceAlpha);

        Vector512<float> color = Vector512.Clamp(value - (reference * (one - alpha)), Vector512<float>.Zero, alpha);
        Vector512<float> alphaMask = Vector512.Create(0, 0, 0, -1, 0, 0, 0, -1, 0, 0, 0, -1, 0, 0, 0, -1).AsSingle();
        return TResult.Apply(Vector512.ConditionalSelect(alphaMask, alpha, color));
    }

    /// <inheritdoc cref="Unblend{TAssociated, TResult}(Vector512{float}, Vector512{float})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Unblend<TAssociated, TResult>(Vector256<float> reference, Vector256<float> value)
        where TAssociated : struct, IRgbaOperator
        where TResult : struct, IRgbaOperator
    {
        Vector256<float> one = Vector256<float>.One;
        reference = TAssociated.Apply(reference);
        value = TAssociated.Apply(value);

        // Association keeps alpha, so these shuffles give each pixel's alpha in all four of its lanes.
        Vector256<float> referenceAlpha = Vector256_.ShuffleNative(reference, 0b_11_11_11_11);
        Vector256<float> alpha = Vector256_.ShuffleNative(value, 0b_11_11_11_11);
        alpha = (alpha - referenceAlpha) / (one - referenceAlpha);

        Vector256<float> color = Vector256.Clamp(value - (reference * (one - alpha)), Vector256<float>.Zero, alpha);
        Vector256<float> alphaMask = Vector256.Create(0, 0, 0, -1, 0, 0, 0, -1).AsSingle();
        return TResult.Apply(Vector256.ConditionalSelect(alphaMask, alpha, color));
    }

    /// <inheritdoc cref="Unblend{TAssociated, TResult}(Vector512{float}, Vector512{float})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Unblend<TAssociated, TResult>(Vector128<float> reference, Vector128<float> value)
        where TAssociated : struct, IRgbaOperator
        where TResult : struct, IRgbaOperator
    {
        Vector128<float> one = Vector128<float>.One;
        reference = TAssociated.Apply(reference);
        value = TAssociated.Apply(value);

        // Association keeps alpha, so these shuffles give the alpha in all four lanes.
        Vector128<float> referenceAlpha = Vector128_.ShuffleNative(reference, 0b_11_11_11_11);
        Vector128<float> alpha = Vector128_.ShuffleNative(value, 0b_11_11_11_11);
        alpha = (alpha - referenceAlpha) / (one - referenceAlpha);

        Vector128<float> color = Vector128.Clamp(value - (reference * (one - alpha)), Vector128<float>.Zero, alpha);
        Vector128<float> alphaMask = Vector128.Create(0, 0, 0, -1).AsSingle();
        return TResult.Apply(Vector128.ConditionalSelect(alphaMask, alpha, color));
    }

    /// <inheritdoc cref="Unblend{TAssociated, TResult}(Vector512{float}, Vector512{float})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector4 Unblend<TAssociated, TResult>(Vector4 reference, Vector4 value)
        where TAssociated : struct, IRgbaOperator
        where TResult : struct, IRgbaOperator
    {
        reference = Apply<TAssociated>(reference);
        value = Apply<TAssociated>(value);

        // The caller requires a visible reference pixel with less alpha than the current pixel. The denominator is positive.
        float alpha = (value.W - reference.W) / (1F - reference.W);
        Vector4 color = Vector4.Clamp(value - (reference * (1F - alpha)), Vector4.Zero, new Vector4(alpha));
        color.W = alpha;
        return Apply<TResult>(color);
    }

    /// <summary>
    /// Calculates the packed source pixels for a source-over blend on the reference frame.
    /// </summary>
    /// <remarks>
    /// Each uint lane holds one RGBA pixel with red in the low byte and alpha in the high byte.
    /// The input can contain straight or associated RGB. Each group of four bytes expands to four normalized floats.
    /// <see cref="Unblend{TAssociated, TResult}(Vector512{float}, Vector512{float})"/> reverses the blend in associated RGB
    /// and restores the alpha representation of the row. The packer rounds each component to the nearest byte with ties to even.
    /// </remarks>
    /// <typeparam name="TAssociated">Converts the normalized pixels to associated alpha.</typeparam>
    /// <typeparam name="TResult">Converts the associated result back to the alpha representation of the row.</typeparam>
    /// <param name="reference">The sixteen reference pixels.</param>
    /// <param name="value">The sixteen current pixels.</param>
    /// <returns>The sixteen unblended pixels.</returns>
    private static Vector512<uint> Unblend<TAssociated, TResult>(Vector512<uint> reference, Vector512<uint> value)
        where TAssociated : struct, IRgbaOperator
        where TResult : struct, IRgbaOperator
    {
        // Each 16-byte quarter widens to four whole pixels in one float vector.
        Vector512<byte> referenceBytes = reference.AsByte();
        Vector512<byte> valueBytes = value.AsByte();

        Vector512<float> pixels0 = Unblend<TAssociated, TResult>(
            NormalizeOperator<byte>.Apply(Vector512.ConvertToSingle(Vector512_.Widen(referenceBytes.GetLower().GetLower()))),
            NormalizeOperator<byte>.Apply(Vector512.ConvertToSingle(Vector512_.Widen(valueBytes.GetLower().GetLower()))));

        Vector512<float> pixels1 = Unblend<TAssociated, TResult>(
            NormalizeOperator<byte>.Apply(Vector512.ConvertToSingle(Vector512_.Widen(referenceBytes.GetLower().GetUpper()))),
            NormalizeOperator<byte>.Apply(Vector512.ConvertToSingle(Vector512_.Widen(valueBytes.GetLower().GetUpper()))));

        Vector512<float> pixels2 = Unblend<TAssociated, TResult>(
            NormalizeOperator<byte>.Apply(Vector512.ConvertToSingle(Vector512_.Widen(referenceBytes.GetUpper().GetLower()))),
            NormalizeOperator<byte>.Apply(Vector512.ConvertToSingle(Vector512_.Widen(valueBytes.GetUpper().GetLower()))));

        Vector512<float> pixels3 = Unblend<TAssociated, TResult>(
            NormalizeOperator<byte>.Apply(Vector512.ConvertToSingle(Vector512_.Widen(referenceBytes.GetUpper().GetUpper()))),
            NormalizeOperator<byte>.Apply(Vector512.ConvertToSingle(Vector512_.Widen(valueBytes.GetUpper().GetUpper()))));

        return SimdUtils.HwIntrinsics.PackByteMagnitudes(
            WriteUnassociatedUnormOperator<byte>.Apply(pixels0),
            WriteUnassociatedUnormOperator<byte>.Apply(pixels1),
            WriteUnassociatedUnormOperator<byte>.Apply(pixels2),
            WriteUnassociatedUnormOperator<byte>.Apply(pixels3)).AsUInt32();
    }

    /// <inheritdoc cref="Unblend{TAssociated, TResult}(Vector512{uint}, Vector512{uint})"/>
    /// <param name="reference">The eight reference pixels.</param>
    /// <param name="value">The eight current pixels.</param>
    /// <returns>The eight unblended pixels.</returns>
    private static Vector256<uint> Unblend<TAssociated, TResult>(Vector256<uint> reference, Vector256<uint> value)
        where TAssociated : struct, IRgbaOperator
        where TResult : struct, IRgbaOperator
    {
        // Each 8-byte quarter widens to two whole pixels in one float vector.
        Vector256<byte> referenceBytes = reference.AsByte();
        Vector256<byte> valueBytes = value.AsByte();

        Vector256<float> pixels0 = Unblend<TAssociated, TResult>(
            NormalizeOperator<byte>.Apply(Vector256.ConvertToSingle(Vector256_.Widen(referenceBytes.GetLower().GetLower()))),
            NormalizeOperator<byte>.Apply(Vector256.ConvertToSingle(Vector256_.Widen(valueBytes.GetLower().GetLower()))));

        Vector256<float> pixels1 = Unblend<TAssociated, TResult>(
            NormalizeOperator<byte>.Apply(Vector256.ConvertToSingle(Vector256_.Widen(referenceBytes.GetLower().GetUpper()))),
            NormalizeOperator<byte>.Apply(Vector256.ConvertToSingle(Vector256_.Widen(valueBytes.GetLower().GetUpper()))));

        Vector256<float> pixels2 = Unblend<TAssociated, TResult>(
            NormalizeOperator<byte>.Apply(Vector256.ConvertToSingle(Vector256_.Widen(referenceBytes.GetUpper().GetLower()))),
            NormalizeOperator<byte>.Apply(Vector256.ConvertToSingle(Vector256_.Widen(valueBytes.GetUpper().GetLower()))));

        Vector256<float> pixels3 = Unblend<TAssociated, TResult>(
            NormalizeOperator<byte>.Apply(Vector256.ConvertToSingle(Vector256_.Widen(referenceBytes.GetUpper().GetUpper()))),
            NormalizeOperator<byte>.Apply(Vector256.ConvertToSingle(Vector256_.Widen(valueBytes.GetUpper().GetUpper()))));

        return SimdUtils.HwIntrinsics.PackByteMagnitudes(
            WriteUnassociatedUnormOperator<byte>.Apply(pixels0),
            WriteUnassociatedUnormOperator<byte>.Apply(pixels1),
            WriteUnassociatedUnormOperator<byte>.Apply(pixels2),
            WriteUnassociatedUnormOperator<byte>.Apply(pixels3)).AsUInt32();
    }

    /// <inheritdoc cref="Unblend{TAssociated, TResult}(Vector512{uint}, Vector512{uint})"/>
    /// <param name="reference">The four reference pixels.</param>
    /// <param name="value">The four current pixels.</param>
    /// <returns>The four unblended pixels.</returns>
    private static Vector128<uint> Unblend<TAssociated, TResult>(Vector128<uint> reference, Vector128<uint> value)
        where TAssociated : struct, IRgbaOperator
        where TResult : struct, IRgbaOperator
    {
        // Each output vector of the widening holds one whole pixel.
        Vector128_.Widen(
            reference.AsByte(), out Vector128<int> reference0, out Vector128<int> reference1, out Vector128<int> reference2, out Vector128<int> reference3);

        Vector128_.Widen(value.AsByte(), out Vector128<int> value0, out Vector128<int> value1, out Vector128<int> value2, out Vector128<int> value3);

        Vector128<float> pixel0 = Unblend<TAssociated, TResult>(
            NormalizeOperator<byte>.Apply(Vector128.ConvertToSingle(reference0)),
            NormalizeOperator<byte>.Apply(Vector128.ConvertToSingle(value0)));

        Vector128<float> pixel1 = Unblend<TAssociated, TResult>(
            NormalizeOperator<byte>.Apply(Vector128.ConvertToSingle(reference1)),
            NormalizeOperator<byte>.Apply(Vector128.ConvertToSingle(value1)));

        Vector128<float> pixel2 = Unblend<TAssociated, TResult>(
            NormalizeOperator<byte>.Apply(Vector128.ConvertToSingle(reference2)),
            NormalizeOperator<byte>.Apply(Vector128.ConvertToSingle(value2)));

        Vector128<float> pixel3 = Unblend<TAssociated, TResult>(
            NormalizeOperator<byte>.Apply(Vector128.ConvertToSingle(reference3)),
            NormalizeOperator<byte>.Apply(Vector128.ConvertToSingle(value3)));

        return SimdUtils.HwIntrinsics.PackByteMagnitudes(
            WriteUnassociatedUnormOperator<byte>.Apply(pixel0),
            WriteUnassociatedUnormOperator<byte>.Apply(pixel1),
            WriteUnassociatedUnormOperator<byte>.Apply(pixel2),
            WriteUnassociatedUnormOperator<byte>.Apply(pixel3)).AsUInt32();
    }

    /// <summary>
    /// Expands the left and right bounds to include the changed pixels in one SIMD block.
    /// </summary>
    /// <param name="differences">A nonzero mask. Each pixel uses four component bits; a set bit marks a change.</param>
    /// <param name="offset">The first pixel index in the block.</param>
    /// <param name="left">The leftmost changed pixel in lane zero.</param>
    /// <param name="right">The exclusive rightmost changed pixel in lane zero.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void UpdateBounds(uint differences, int offset, ref Vector128<int> left, ref Vector128<int> right)
    {
        // Four adjacent mask bits represent R, G, B and alpha for one pixel.
        // Dividing the first set-bit index by four selects the first changed pixel.
        int first = offset + (BitOperations.TrailingZeroCount(differences) / 4);

        // Round the significant-bit count up to a whole pixel to obtain the exclusive right edge.
        int last = offset + ((32 - BitOperations.LeadingZeroCount(differences) + 3) / 4);
        left = Vector128.Min(left, Vector128.CreateScalar(first));
        right = Vector128.Max(right, Vector128.CreateScalar(last));
    }

    /// <summary>
    /// Uses Rgba32 rows to retain unassociated byte channels.
    /// </summary>
    private readonly struct UnassociatedByteOperator : IRowOperator<Rgba32>
    {
        /// <inheritdoc />
        public static Rgba32 ConvertColor<TPixel>(Configuration configuration, TPixel color, bool compand)
            where TPixel : unmanaged, IPixel<TPixel>
            => PixelOperations<TPixel>.Instance.To<Rgba32>(configuration, color);

        /// <inheritdoc />
        public static void ToRow<TPixel>(
            PixelOperations<TPixel> pixelOperations, Configuration configuration, ReadOnlySpan<TPixel> source, Span<Rgba32> destination, bool compand)
            where TPixel : unmanaged, IPixel<TPixel>
            => pixelOperations.To(configuration, source, destination);

        /// <inheritdoc />
        public static void FromRow<TPixel>(
            PixelOperations<TPixel> pixelOperations, Configuration configuration, Span<Rgba32> source, Span<TPixel> destination, bool compand)
            where TPixel : unmanaged, IPixel<TPixel>
            => pixelOperations.From(configuration, source, destination);

        /// <inheritdoc />
        public static bool CompareRow<TBlend>(
            ReadOnlySpan<Rgba32> reference,
            Span<Rgba32> current,
            ReadOnlySpan<Rgba32> next,
            Rgba32 replacement,
            ref int left,
            ref int right)
            where TBlend : struct, IFrameBlend
            => DeDuplicateByteRow<TBlend, AssociatedAlphaOperator, UnassociatedAlphaOperator>(
                MemoryMarshal.Cast<Rgba32, uint>(reference),
                MemoryMarshal.Cast<Rgba32, uint>(current),
                MemoryMarshal.Cast<Rgba32, uint>(next),
                replacement.PackedValue,
                ref left,
                ref right);
    }

    /// <summary>
    /// Uses Rgba32P rows to retain associated byte channels.
    /// </summary>
    private readonly struct AssociatedByteOperator : IRowOperator<Rgba32P>
    {
        /// <inheritdoc />
        public static Rgba32P ConvertColor<TPixel>(Configuration configuration, TPixel color, bool compand)
            where TPixel : unmanaged, IPixel<TPixel>
            => PixelOperations<TPixel>.Instance.To<Rgba32P>(configuration, color);

        /// <inheritdoc />
        public static void ToRow<TPixel>(
            PixelOperations<TPixel> pixelOperations, Configuration configuration, ReadOnlySpan<TPixel> source, Span<Rgba32P> destination, bool compand)
            where TPixel : unmanaged, IPixel<TPixel>
            => pixelOperations.To(configuration, source, destination);

        /// <inheritdoc />
        public static void FromRow<TPixel>(
            PixelOperations<TPixel> pixelOperations, Configuration configuration, Span<Rgba32P> source, Span<TPixel> destination, bool compand)
            where TPixel : unmanaged, IPixel<TPixel>
            => pixelOperations.From(configuration, source, destination);

        /// <inheritdoc />
        public static bool CompareRow<TBlend>(
            ReadOnlySpan<Rgba32P> reference,
            Span<Rgba32P> current,
            ReadOnlySpan<Rgba32P> next,
            Rgba32P replacement,
            ref int left,
            ref int right)
            where TBlend : struct, IFrameBlend
            => DeDuplicateByteRow<TBlend, IdentityOperator, IdentityOperator>(
                MemoryMarshal.Cast<Rgba32P, uint>(reference),
                MemoryMarshal.Cast<Rgba32P, uint>(current),
                MemoryMarshal.Cast<Rgba32P, uint>(next),
                replacement.PackedValue,
                ref left,
                ref right);
    }

    /// <summary>
    /// Uses normalized rows with the alpha representation of the pixel format.
    /// Pixel operations apply the selected curve to straight RGB and keep alpha in [0, 1].
    /// </summary>
    /// <typeparam name="TAssociated">Converts row pixels to associated alpha.</typeparam>
    /// <typeparam name="TResult">Converts associated pixels back to the alpha representation of the row.</typeparam>
    private readonly struct VectorOperator<TAssociated, TResult> : IRowOperator<Vector4>
        where TAssociated : struct, IRgbaOperator
        where TResult : struct, IRgbaOperator
    {
        /// <inheritdoc />
        public static Vector4 ConvertColor<TPixel>(Configuration configuration, TPixel color, bool compand)
            where TPixel : unmanaged, IPixel<TPixel>
            => PixelOperations<TPixel>.Instance.ToVector4Core(
                configuration, color, ResolveRepresentation<TPixel>(PixelVectorRepresentation.Normalized), compand);

        /// <inheritdoc />
        public static void ToRow<TPixel>(
            PixelOperations<TPixel> pixelOperations, Configuration configuration, ReadOnlySpan<TPixel> source, Span<Vector4> destination, bool compand)
            where TPixel : unmanaged, IPixel<TPixel>
            => pixelOperations.ToVector4Core(
                configuration, source, destination, ResolveRepresentation<TPixel>(PixelVectorRepresentation.Normalized), compand);

        /// <inheritdoc />
        public static void FromRow<TPixel>(
            PixelOperations<TPixel> pixelOperations, Configuration configuration, Span<Vector4> source, Span<TPixel> destination, bool compand)
            where TPixel : unmanaged, IPixel<TPixel>
            => pixelOperations.FromVector4Core(
                configuration, source, destination, ResolveRepresentation<TPixel>(PixelVectorRepresentation.Normalized), compand);

        /// <inheritdoc />
        public static bool CompareRow<TBlend>(
            ReadOnlySpan<Vector4> reference,
            Span<Vector4> current,
            ReadOnlySpan<Vector4> next,
            Vector4 replacement,
            ref int left,
            ref int right)
            where TBlend : struct, IFrameBlend
            => DeDuplicatePixelRow<TBlend, TAssociated, TResult>(reference, current, next, replacement, ref left, ref right);
    }

    /// <summary>
    /// Selects <see cref="AnimationBlendMode.Source"/>: the result keeps every frame pixel.
    /// </summary>
    private readonly struct SourceBlend : IFrameBlend
    {
        /// <inheritdoc />
        public static bool ReplacesMatches => false;

        /// <inheritdoc />
        public static bool Unblends => false;
    }

    /// <summary>
    /// Selects <see cref="AnimationBlendMode.Mask"/>: the result replaces matching pixels and keeps the other pixels.
    /// </summary>
    private readonly struct MaskBlend : IFrameBlend
    {
        /// <inheritdoc />
        public static bool ReplacesMatches => true;

        /// <inheritdoc />
        public static bool Unblends => false;
    }

    /// <summary>
    /// Replaces matching pixels and unblends partly transparent pixels for both source-over modes.
    /// </summary>
    private readonly struct OverBlend : IFrameBlend
    {
        /// <inheritdoc />
        public static bool ReplacesMatches => true;

        /// <inheritdoc />
        public static bool Unblends => true;
    }
}

/// <summary>
/// Describes the alignment that the changed bounds require.
/// </summary>
#pragma warning disable SA1201 // Elements should appear in the correct order
internal enum ClampingMode
#pragma warning restore SA1201 // Elements should appear in the correct order
{
    /// <summary>
    /// The bounds need no alignment.
    /// </summary>
    None,

    /// <summary>
    /// The left and top coordinates of the bounds must be even.
    /// </summary>
    Even,
}

/// <summary>
/// Describes how the decoder draws an animation frame on its reference frame.
/// </summary>
#pragma warning disable SA1201 // Elements should appear in the correct order
internal enum AnimationBlendMode
#pragma warning restore SA1201 // Elements should appear in the correct order
{
    /// <summary>
    /// The decoder writes the frame pixels as they are.
    /// </summary>
    Source,

    /// <summary>
    /// The decoder keeps the reference pixel under each transparent pixel and writes the other pixels as they are.
    /// </summary>
    Mask,

    /// <summary>
    /// The decoder uses source-over blending in the color space selected by the configuration.
    /// </summary>
    Over,

    /// <summary>
    /// The decoder uses source-over blending on the stored color samples regardless of the configuration.
    /// </summary>
    EncodedOver,
}
