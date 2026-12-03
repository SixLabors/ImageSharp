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
        static abstract bool ReplacesMatches { get; }

        /// <summary>
        /// Gets a value indicating whether partly transparent pixels become the pixels that source-over blending on the reference
        /// frame turns back into the frame pixels.
        /// </summary>
        static abstract bool Unblends { get; }
    }

    /// <summary>
    /// Supplies row conversion and comparison while keeping frame traversal shared.
    /// </summary>
    /// <typeparam name="TRowPixel">The representation used to compare pixels.</typeparam>
    private interface IRowOperator<TRowPixel>
        where TRowPixel : unmanaged
    {
        /// <summary>
        /// Converts a color after it has been packed into the frame's pixel format.
        /// </summary>
        /// <typeparam name="TPixel">The frame pixel format.</typeparam>
        /// <param name="color">The color in the frame's pixel format.</param>
        /// <returns>The color in the row representation.</returns>
        static abstract TRowPixel ConvertColor<TPixel>(TPixel color)
            where TPixel : unmanaged, IPixel<TPixel>;

        /// <summary>
        /// Converts pixels to the row representation while retaining their alpha representation.
        /// </summary>
        /// <typeparam name="TPixel">The frame pixel format.</typeparam>
        /// <param name="pixelOperations">The pixel operations shared by all rows in this frame.</param>
        /// <param name="configuration">The configuration.</param>
        /// <param name="source">The source pixels.</param>
        /// <param name="destination">The comparison row.</param>
        static abstract void ToRow<TPixel>(
            PixelOperations<TPixel> pixelOperations, Configuration configuration, ReadOnlySpan<TPixel> source, Span<TRowPixel> destination)
            where TPixel : unmanaged, IPixel<TPixel>;

        /// <summary>
        /// Writes the comparison row back into the frame's pixel format.
        /// </summary>
        /// <typeparam name="TPixel">The frame pixel format.</typeparam>
        /// <param name="pixelOperations">The pixel operations shared by all rows in this frame.</param>
        /// <param name="configuration">The configuration.</param>
        /// <param name="source">The comparison row. Its contents may be modified.</param>
        /// <param name="destination">The destination pixels.</param>
        static abstract void FromRow<TPixel>(
            PixelOperations<TPixel> pixelOperations, Configuration configuration, Span<TRowPixel> source, Span<TPixel> destination)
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
        /// <param name="blends">Becomes false when a changed pixel needs alpha that source-over blending cannot give.</param>
        /// <returns>Whether the row needs inclusion in the changed bounds.</returns>
        static abstract bool CompareRow<TBlend>(
            ReadOnlySpan<TRowPixel> reference,
            Span<TRowPixel> current,
            ReadOnlySpan<TRowPixel> next,
            TRowPixel replacement,
            ref int left,
            ref int right,
            ref bool blends)
            where TBlend : struct, IFrameBlend;
    }

    /// <summary>
    /// Copies the current frame and applies the blend mode. Returns the changed bounds, including pixels whose alpha decreases in
    /// the next frame.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="AnimationBlendMode.Mask"/> and <see cref="AnimationBlendMode.Over"/> replace each pixel that matches the reference
    /// frame with <paramref name="replacement"/>.
    /// </para>
    /// <para>
    /// With <see cref="AnimationBlendMode.Over"/>, the decoder draws the result on the reference frame with source-over blending. A
    /// changed pixel that is partly transparent would then mix with the reference pixel. Thus the result holds the unblended pixel
    /// s: the pixel that source-over blending on the reference pixel turns back into the current pixel d. When the reference alpha
    /// is 0 or the alpha of d is 1, s is d. When the alpha of d is not above the reference alpha, no s exists. Source-over blending
    /// cannot lower alpha, so the method then uses <see cref="AnimationBlendMode.Source"/> for the frame and returns that mode.
    /// </para>
    /// </remarks>
    /// <typeparam name="TPixel">The type of pixel format.</typeparam>
    /// <param name="configuration">The configuration.</param>
    /// <param name="referenceFrame">The frame that the decoder draws the current frame on, or null for a canvas of one color.</param>
    /// <param name="currentFrame">The frame to copy and compare.</param>
    /// <param name="nextFrame">The next frame, or null when no frame follows.</param>
    /// <param name="resultFrame">The destination for the result pixels.</param>
    /// <param name="canvas">The color of the decoder canvas when <paramref name="referenceFrame"/> is null.</param>
    /// <param name="replacement">The color to write for pixels that match the reference frame.</param>
    /// <param name="blendMode">How the decoder draws the frame on the reference frame.</param>
    /// <param name="clampingMode">Whether the bounds require even left and top coordinates.</param>
    /// <returns>
    /// Whether pixels differ, the rectangle required to encode the frame, and the blend mode that the encoder must write for the
    /// frame.
    /// </returns>
    public static (bool Difference, Rectangle Bounds, AnimationBlendMode BlendMode) DeDuplicatePixels<TPixel>(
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
        PixelTypeInfo info = TPixel.GetPixelTypeInfo();
        bool associated = info.AlphaRepresentation == PixelAlphaRepresentation.Associated;

        // Component precision selects row storage. PixelOperations handles the channel layout and numeric range.
        // Unknown precision requires scaled vectors; it cannot safely select eight-bit storage.
        if (info.ComponentInfo?.GetMaximumComponentPrecision() <= 8)
        {
            // Keep associated byte samples associated throughout comparison and packing.
            return associated
                ? DeDuplicatePixels<TPixel, Rgba32P, AssociatedByteOperator>(
                    configuration, referenceFrame, currentFrame, nextFrame, resultFrame, canvas, replacement, blendMode, clampingMode)
                : DeDuplicatePixels<TPixel, Rgba32, UnassociatedByteOperator>(
                    configuration, referenceFrame, currentFrame, nextFrame, resultFrame, canvas, replacement, blendMode, clampingMode);
        }

        // Scaled rows keep the alpha representation of the pixel format. The alpha operators give the associated form for unblending.
        return associated
            ? DeDuplicatePixels<TPixel, Vector4, VectorOperator<PixelOperations.NoAlphaOperator, PixelOperations.NoAlphaOperator>>(
                configuration, referenceFrame, currentFrame, nextFrame, resultFrame, canvas, replacement, blendMode, clampingMode)
            : DeDuplicatePixels<TPixel, Vector4, VectorOperator<PixelOperations.AssociateOperator, PixelOperations.UnassociateOperator>>(
                configuration, referenceFrame, currentFrame, nextFrame, resultFrame, canvas, replacement, blendMode, clampingMode);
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
    /// <returns>Whether pixels differ, the rectangle required to encode the frame, and the blend mode of the result.</returns>
    private static (bool Difference, Rectangle Bounds, AnimationBlendMode BlendMode) DeDuplicatePixels<TPixel, TRowPixel, TRowOperator>(
        Configuration configuration,
        ImageFrame<TPixel>? referenceFrame,
        ImageFrame<TPixel> currentFrame,
        ImageFrame<TPixel>? nextFrame,
        ImageFrame<TPixel> resultFrame,
        Color canvas,
        Color replacement,
        AnimationBlendMode blendMode,
        ClampingMode clampingMode)
        where TPixel : unmanaged, IPixel<TPixel>
        where TRowPixel : unmanaged
        where TRowOperator : struct, IRowOperator<TRowPixel>
    {
        bool difference;
        Rectangle bounds;
        if (blendMode == AnimationBlendMode.Over)
        {
            (difference, bounds, bool blends) = DeDuplicatePixels<TPixel, TRowPixel, TRowOperator, OverBlend>(
                configuration, referenceFrame, currentFrame, nextFrame, resultFrame, canvas, replacement, clampingMode);

            if (blends)
            {
                return (difference, bounds, AnimationBlendMode.Over);
            }

            // Source-over blending cannot lower alpha. A frame with such a change needs Source blending, which writes each pixel as
            // it is. That pass writes the whole result again, so no Over result remains.
            blendMode = AnimationBlendMode.Source;
        }

        (difference, bounds, _) = blendMode == AnimationBlendMode.Mask
            ? DeDuplicatePixels<TPixel, TRowPixel, TRowOperator, MaskBlend>(
                configuration, referenceFrame, currentFrame, nextFrame, resultFrame, canvas, replacement, clampingMode)
            : DeDuplicatePixels<TPixel, TRowPixel, TRowOperator, SourceBlend>(
                configuration, referenceFrame, currentFrame, nextFrame, resultFrame, canvas, replacement, clampingMode);

        return (difference, bounds, blendMode);
    }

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
    /// <returns>
    /// Whether pixels differ, the rectangle required to encode the frame, and whether source-over blending of the result gives the
    /// current frame.
    /// </returns>
    // Keep this loop out of callers so each row representation has its own compiled frame traversal.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (bool Difference, Rectangle Bounds, bool Blends) DeDuplicatePixels<TPixel, TRowPixel, TRowOperator, TBlend>(
        Configuration configuration,
        ImageFrame<TPixel>? referenceFrame,
        ImageFrame<TPixel> currentFrame,
        ImageFrame<TPixel>? nextFrame,
        ImageFrame<TPixel> resultFrame,
        Color canvas,
        Color replacement,
        ClampingMode clampingMode)
        where TPixel : unmanaged, IPixel<TPixel>
        where TRowPixel : unmanaged
        where TRowOperator : struct, IRowOperator<TRowPixel>
        where TBlend : struct, IFrameBlend
    {
        // Resolve the pixel operations once; every row uses the same instance.
        PixelOperations<TPixel> pixelOperations = PixelOperations<TPixel>.Instance;

        // Convert the replacement through TPixel so its channels and alpha match the frame's pixel format.
        TRowPixel replacementPixel = TRowOperator.ConvertColor(replacement.ToPixel<TPixel>());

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
            reference.Fill(TRowOperator.ConvertColor(canvas.ToPixel<TPixel>()));
        }

        // An empty following row tells both comparison paths to skip next-frame alpha work.
        ReadOnlySpan<TRowPixel> following = nextFrame is null ? default : next;

        int top = int.MinValue;
        int bottom = int.MaxValue;
        int left = int.MaxValue;
        int right = int.MinValue;
        bool hasDiff = false;
        bool blends = true;

        for (int y = 0; y < currentFrame.Height; y++)
        {
            if (referenceFrame is not null)
            {
                TRowOperator.ToRow(pixelOperations, configuration, referenceFrame.DangerousGetPixelRowMemory(y).Span, reference);
            }

            ReadOnlySpan<TPixel> sourceRow = currentFrame.DangerousGetPixelRowMemory(y).Span;
            TRowOperator.ToRow(pixelOperations, configuration, sourceRow, current);

            if (nextFrame is not null)
            {
                TRowOperator.ToRow(pixelOperations, configuration, nextFrame.DangerousGetPixelRowMemory(y).Span, next);
            }

            Span<TPixel> resultRow = resultFrame.DangerousGetPixelRowMemory(y).Span;
            bool hasRowDiff = TRowOperator.CompareRow<TBlend>(reference, current, following, replacementPixel, ref left, ref right, ref blends);

            // The frame's blend mode is constant. The JIT removes the unused output path and its condition.
            if (TBlend.ReplacesMatches)
            {
                // Use the packing API that matches the row's numeric range and alpha representation.
                TRowOperator.FromRow(pixelOperations, configuration, current, resultRow);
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

        return (hasDiff, bounds, blends);
    }

    /// <summary>
    /// Compares four channels per pixel, writes the result of the blend mode, and updates the changed bounds.
    /// </summary>
    /// <remarks>
    /// The rows hold scaled vectors, so alpha is in [0, 1] for every pixel format. When the blend mode replaces matches, a matching
    /// pixel becomes the replacement. When the blend mode unblends, a pixel with alpha below one and above the alpha of a visible
    /// reference pixel becomes its unblended pixel. Only changed blocks with such a pixel run the unblend arithmetic.
    /// </remarks>
    /// <typeparam name="TBlend">The frame blend mode.</typeparam>
    /// <typeparam name="TAssociate">Converts row pixels to associated alpha.</typeparam>
    /// <typeparam name="TUnassociate">Converts associated pixels back to the alpha representation of the row.</typeparam>
    /// <param name="reference">The reference row, or a row filled with the canvas color.</param>
    /// <param name="current">The current row. When the blend mode replaces matches, this row receives the result.</param>
    /// <param name="next">The next row, or an empty span when there is no next frame.</param>
    /// <param name="replacement">The replacement in the same pixel format as the frame.</param>
    /// <param name="left">The leftmost changed pixel found so far.</param>
    /// <param name="right">The exclusive rightmost changed pixel found so far.</param>
    /// <param name="blends">Becomes false when a changed pixel needs alpha that source-over blending cannot give.</param>
    /// <returns>Whether any pixel differs or has alpha that decreases in the next frame.</returns>
    private static bool DeDuplicatePixelRow<TBlend, TAssociate, TUnassociate>(
        ReadOnlySpan<Vector4> reference,
        Span<Vector4> current,
        ReadOnlySpan<Vector4> next,
        Vector4 replacement,
        ref int left,
        ref int right,
        ref bool blends)
        where TBlend : struct, IFrameBlend
        where TAssociate : struct, PixelOperations.IAlphaOperator
        where TUnassociate : struct, PixelOperations.IAlphaOperator
    {
        ReadOnlySpan<float> components = MemoryMarshal.Cast<Vector4, float>(current);
        ref float referenceRef = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(reference));
        ref float currentRef = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(current));
        ref float nextRef = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(next));
        bool hasNextFrame = !next.IsEmpty;
        nuint offset = 0;
        uint rowDifferences = 0;

        // Set alpha-lane bits mark changed pixels that source-over blending cannot give.
        uint blocked = 0;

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
            nuint end = components.Vector512Count<float>() * (nuint)Vector512<float>.Count;

            for (; offset < end; offset += (nuint)Vector512<float>.Count)
            {
                Vector512<float> value = Vector512.LoadUnsafe(ref currentRef, offset);
                Vector512<float> referenceValue = Vector512.LoadUnsafe(ref referenceRef, offset);

                // Compare R, G, B and alpha separately; matching components produce all-one bit masks.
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

                        // A changed pixel that is partly transparent over a visible reference pixel, with alpha not above the reference alpha, has
                        // no unblended pixel. Source-over blending cannot lower alpha, so the frame needs Source blending.
                        blocked |= (uint)Vector512.AndNot(partial, above | equal.AsSingle()).ExtractMostSignificantBits() & 0x8888U;

                        if ((blended.ExtractMostSignificantBits() & 0x8888UL) != 0)
                        {
                            // Copy each alpha-lane mask to the four lanes of its pixel, so the select replaces whole pixels.
                            blended = Vector512_.ShuffleNative(blended, 0b_11_11_11_11);
                            value = Vector512.ConditionalSelect(blended, Unblend<TAssociate, TUnassociate>(referenceValue, value), value);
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
            nuint end = components.Vector256Count<float>() * (nuint)Vector256<float>.Count;

            for (; offset < end; offset += (nuint)Vector256<float>.Count)
            {
                Vector256<float> value = Vector256.LoadUnsafe(ref currentRef, offset);
                Vector256<float> referenceValue = Vector256.LoadUnsafe(ref referenceRef, offset);

                // Compare R, G, B and alpha separately; matching components produce all-one bit masks.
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

                        // A changed pixel that is partly transparent over a visible reference pixel, with alpha not above the reference alpha, has
                        // no unblended pixel. Source-over blending cannot lower alpha, so the frame needs Source blending.
                        blocked |= Vector256.AndNot(partial, above | equal.AsSingle()).ExtractMostSignificantBits() & 0x88U;

                        if ((blended.ExtractMostSignificantBits() & 0x88U) != 0)
                        {
                            // Copy each alpha-lane mask to the four lanes of its pixel, so the select replaces whole pixels.
                            blended = Vector256_.ShuffleNative(blended, 0b_11_11_11_11);
                            value = Vector256.ConditionalSelect(blended, Unblend<TAssociate, TUnassociate>(referenceValue, value), value);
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

        // A 128-bit vector holds one pixel. Process pixels left after the wider loop here.
        // With hardware intrinsics disabled, the runtime executes these operations in software for every pixel.
        for (; offset < (nuint)components.Length; offset += (nuint)Vector128<float>.Count)
        {
            Vector128<float> value = Vector128.LoadUnsafe(ref currentRef, offset);
            Vector128<float> referenceValue = Vector128.LoadUnsafe(ref referenceRef, offset);

            // Compare R, G, B and alpha separately; matching components produce all-one bit masks.
            Vector128<uint> equal = Vector128.Equals(referenceValue, value).AsUInt32();

            // Bounds need only one different component to include a pixel. Skip the shuffles when the blend mode keeps pixels.
            if (TBlend.ReplacesMatches)
            {
                // Replacement must select all four channels together. Pair R/G and B/alpha, then combine the pairs.
                // AND leaves all four masks set only when the whole pixel matches. AsSingle reinterprets the mask bits.
                equal &= Vector128_.ShuffleNative(equal.AsSingle(), SimdUtils.Shuffle.MMShuffle2301).AsUInt32();
                equal &= Vector128_.ShuffleNative(equal.AsSingle(), SimdUtils.Shuffle.MMShuffle1032).AsUInt32();
            }

            // The four low bits describe this pixel. Bit 3 is alpha.
            uint differences = ~equal.ExtractMostSignificantBits() & 0xFU;
            if (hasNextFrame)
            {
                differences |= Vector128.GreaterThan(value, Vector128.LoadUnsafe(ref nextRef, offset)).ExtractMostSignificantBits() & 0x8U;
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
                    Vector128<float> above = Vector128.GreaterThan(value, referenceValue);
                    Vector128<float> partial = Vector128.LessThan(value, Vector128<float>.One)
                        & Vector128.GreaterThan(referenceValue, Vector128<float>.Zero);
                    Vector128<float> blended = above & partial;

                    // A changed pixel that is partly transparent over a visible reference pixel, with alpha not above the reference alpha, has
                    // no unblended pixel. Source-over blending cannot lower alpha, so the frame needs Source blending.
                    blocked |= Vector128.AndNot(partial, above | equal.AsSingle()).ExtractMostSignificantBits() & 0x8U;

                    if ((blended.ExtractMostSignificantBits() & 0x8U) != 0)
                    {
                        value = Unblend<TAssociate, TUnassociate>(referenceValue, value);
                    }
                }
            }

            // The Source specialization also skips unblending and replacement for the final pixels, including the software fallback.
            if (TBlend.ReplacesMatches)
            {
                Vector128.ConditionalSelect(equal.AsSingle(), replacementPixel, value).StoreUnsafe(ref currentRef, offset);
            }
        }

        left = leftBound.ToScalar();
        right = rightBound.ToScalar();
        blends &= blocked == 0;
        return rowDifferences != 0;
    }

    /// <summary>
    /// Compares packed RGBA words without changing the stored alpha representation.
    /// </summary>
    /// <remarks>
    /// When the blend mode replaces matches, a matching pixel becomes the replacement. When the blend mode unblends, a pixel with
    /// alpha below 255 and above the alpha of a visible reference pixel becomes its unblended pixel. Only changed blocks with such a
    /// pixel convert to floating point.
    /// </remarks>
    /// <typeparam name="TBlend">The frame blend mode.</typeparam>
    /// <typeparam name="TAssociate">Converts scaled row pixels to associated alpha.</typeparam>
    /// <typeparam name="TUnassociate">Converts associated pixels back to the alpha representation of the row.</typeparam>
    /// <param name="reference">The reference row, or the canvas color repeated across the row.</param>
    /// <param name="current">The current row. When the blend mode replaces matches, this row receives the result.</param>
    /// <param name="next">The next row, or an empty span when there is no next frame.</param>
    /// <param name="replacement">The replacement packed in the same alpha representation as the row.</param>
    /// <param name="left">The leftmost changed pixel found so far.</param>
    /// <param name="right">The exclusive rightmost changed pixel found so far.</param>
    /// <param name="blends">Becomes false when a changed pixel needs alpha that source-over blending cannot give.</param>
    /// <returns>Whether any pixel differs or has alpha that decreases in the next frame.</returns>
    private static bool DeDuplicateByteRow<TBlend, TAssociate, TUnassociate>(
        ReadOnlySpan<uint> reference,
        Span<uint> current,
        ReadOnlySpan<uint> next,
        uint replacement,
        ref int left,
        ref int right,
        ref bool blends)
        where TBlend : struct, IFrameBlend
        where TAssociate : struct, PixelOperations.IAlphaOperator
        where TUnassociate : struct, PixelOperations.IAlphaOperator
    {
        // Alpha is the high byte of each packed pixel. Thus one unsigned compare of the packed value tests alpha:
        // a value below OpaqueMinimum is not opaque, and a value above TransparentMaximum is not fully transparent.
        const uint OpaqueMinimum = 0xFF000000U;
        const uint TransparentMaximum = 0x00FFFFFFU;

        ref uint referenceRef = ref MemoryMarshal.GetReference(reference);
        ref uint currentRef = ref MemoryMarshal.GetReference(current);
        ref uint nextRef = ref MemoryMarshal.GetReference(next);
        bool hasNextFrame = !next.IsEmpty;
        nuint offset = 0;
        uint rowDifferences = 0;

        // Set bits mark changed pixels that source-over blending cannot give.
        uint blocked = 0;
        int leftBound = left;
        int rightBound = right;

        if (Vector512.IsHardwareAccelerated)
        {
            // Each uint lane contains one RGBA pixel. Sixteen pixels fit in a complete block.
            Vector512<uint> replacementValues = Vector512.Create(replacement);
            Vector512<uint> opaque = Vector512.Create(OpaqueMinimum);
            Vector512<uint> transparent = Vector512.Create(TransparentMaximum);
            nuint end = current.Vector512Count<uint>() * (nuint)Vector512<uint>.Count;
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

                        // A changed pixel that is partly transparent over a visible reference pixel, with alpha not above the reference alpha, has
                        // no unblended pixel. Source-over blending cannot lower alpha, so the frame needs Source blending.
                        blocked |= (uint)Vector512.AndNot(partial, above | equal).ExtractMostSignificantBits();

                        if (blended != Vector512<uint>.Zero)
                        {
                            value = Vector512.ConditionalSelect(blended, Unblend<TAssociate, TUnassociate>(referenceValue, value), value);
                        }
                    }
                }

                // Equality controls replacement; decreasing alpha changes only the bounds.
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
            Vector256<uint> opaque = Vector256.Create(OpaqueMinimum);
            Vector256<uint> transparent = Vector256.Create(TransparentMaximum);
            nuint end = current.Vector256Count<uint>() * (nuint)Vector256<uint>.Count;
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
                    differences |= (uint)lowerAlpha.ExtractMostSignificantBits();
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

                        // A changed pixel that is partly transparent over a visible reference pixel, with alpha not above the reference alpha, has
                        // no unblended pixel. Source-over blending cannot lower alpha, so the frame needs Source blending.
                        blocked |= Vector256.AndNot(partial, above | equal).ExtractMostSignificantBits();

                        if (blended != Vector256<uint>.Zero)
                        {
                            value = Vector256.ConditionalSelect(blended, Unblend<TAssociate, TUnassociate>(referenceValue, value), value);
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
            Vector128<uint> opaque = Vector128.Create(OpaqueMinimum);
            Vector128<uint> transparent = Vector128.Create(TransparentMaximum);
            nuint end = current.Vector128Count<uint>() * (nuint)Vector128<uint>.Count;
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
                    differences |= (uint)lowerAlpha.ExtractMostSignificantBits();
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

                        // A changed pixel that is partly transparent over a visible reference pixel, with alpha not above the reference alpha, has
                        // no unblended pixel. Source-over blending cannot lower alpha, so the frame needs Source blending.
                        blocked |= Vector128.AndNot(partial, above | equal).ExtractMostSignificantBits();

                        if (blended != Vector128<uint>.Zero)
                        {
                            value = Vector128.ConditionalSelect(blended, Unblend<TAssociate, TUnassociate>(referenceValue, value), value);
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
                // Lane zero of the 128-bit form holds this pixel. The other lanes are zero, and the method ignores their result.
                if (TBlend.Unblends && value < OpaqueMinimum && referenceValue > TransparentMaximum)
                {
                    if ((value >> 24) > (referenceValue >> 24))
                    {
                        value = Unblend<TAssociate, TUnassociate>(Vector128.CreateScalar(referenceValue), Vector128.CreateScalar(value)).ToScalar();
                    }
                    else if (!equal)
                    {
                        // Source-over blending cannot lower alpha, so this changed pixel needs Source blending for the frame.
                        blocked = 1;
                    }
                }

                Unsafe.Add(ref currentRef, offset) = equal ? replacement : value;
            }
        }

        left = leftBound;
        right = rightBound;
        blends &= blocked == 0;
        return rowDifferences != 0;
    }

    /// <summary>
    /// Returns the pixels that source-over blending on the reference pixels turns into the current pixels.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Lanes 4n to 4n + 3 are one RGBA pixel, with alpha in lane 4n + 3. In associated form, source-over blending of a written
    /// pixel s on a reference pixel c gives d = s + c * (1 - a_s), where a_s is the alpha of s. The alpha lane gives
    /// a_d = a_s + a_c * (1 - a_s), so a_s = (a_d - a_c) / (1 - a_c). Then s = d - c * (1 - a_s).
    /// </para>
    /// <para>
    /// The callers use the result only when a_c is above zero and a_d is above a_c and below one. Thus 1 - a_c is above zero and
    /// a_s is in (0, 1). When a_c is 0 or a_d is 1, s is d. When a_d is not above a_c, no s exists, so the frame needs Source
    /// blending. A color component can still have no exact solution. The clamp then gives the nearest valid s, with each color component in [0, a_s].
    /// </para>
    /// </remarks>
    /// <typeparam name="TAssociate">Converts the input pixels to associated alpha.</typeparam>
    /// <typeparam name="TUnassociate">Converts the associated result back to the alpha representation of the input.</typeparam>
    /// <param name="reference">The reference pixels in the scaled range.</param>
    /// <param name="value">The current pixels in the scaled range.</param>
    /// <returns>The unblended pixels in the alpha representation of the input.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> Unblend<TAssociate, TUnassociate>(Vector512<float> reference, Vector512<float> value)
        where TAssociate : struct, PixelOperations.IAlphaOperator
        where TUnassociate : struct, PixelOperations.IAlphaOperator
    {
        Vector512<float> one = Vector512<float>.One;
        reference = TAssociate.Apply(reference);
        value = TAssociate.Apply(value);

        // Association keeps alpha, so these shuffles give each pixel's alpha in all four of its lanes.
        Vector512<float> referenceAlpha = Vector512_.ShuffleNative(reference, 0b_11_11_11_11);
        Vector512<float> alpha = Vector512_.ShuffleNative(value, 0b_11_11_11_11);
        alpha = (alpha - referenceAlpha) / (one - referenceAlpha);

        Vector512<float> color = Vector512.Clamp(value - (reference * (one - alpha)), Vector512<float>.Zero, alpha);
        Vector512<float> alphaMask = Vector512.Create(0, 0, 0, -1, 0, 0, 0, -1, 0, 0, 0, -1, 0, 0, 0, -1).AsSingle();
        return TUnassociate.Apply(Vector512.ConditionalSelect(alphaMask, alpha, color));
    }

    /// <inheritdoc cref="Unblend{TAssociate, TUnassociate}(Vector512{float}, Vector512{float})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Unblend<TAssociate, TUnassociate>(Vector256<float> reference, Vector256<float> value)
        where TAssociate : struct, PixelOperations.IAlphaOperator
        where TUnassociate : struct, PixelOperations.IAlphaOperator
    {
        Vector256<float> one = Vector256<float>.One;
        reference = TAssociate.Apply(reference);
        value = TAssociate.Apply(value);

        // Association keeps alpha, so these shuffles give each pixel's alpha in all four of its lanes.
        Vector256<float> referenceAlpha = Vector256_.ShuffleNative(reference, 0b_11_11_11_11);
        Vector256<float> alpha = Vector256_.ShuffleNative(value, 0b_11_11_11_11);
        alpha = (alpha - referenceAlpha) / (one - referenceAlpha);

        Vector256<float> color = Vector256.Clamp(value - (reference * (one - alpha)), Vector256<float>.Zero, alpha);
        Vector256<float> alphaMask = Vector256.Create(0, 0, 0, -1, 0, 0, 0, -1).AsSingle();
        return TUnassociate.Apply(Vector256.ConditionalSelect(alphaMask, alpha, color));
    }

    /// <inheritdoc cref="Unblend{TAssociate, TUnassociate}(Vector512{float}, Vector512{float})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Unblend<TAssociate, TUnassociate>(Vector128<float> reference, Vector128<float> value)
        where TAssociate : struct, PixelOperations.IAlphaOperator
        where TUnassociate : struct, PixelOperations.IAlphaOperator
    {
        Vector128<float> one = Vector128<float>.One;
        reference = TAssociate.Apply(reference);
        value = TAssociate.Apply(value);

        // Association keeps alpha, so these shuffles give the alpha in all four lanes.
        Vector128<float> referenceAlpha = Vector128_.ShuffleNative(reference, 0b_11_11_11_11);
        Vector128<float> alpha = Vector128_.ShuffleNative(value, 0b_11_11_11_11);
        alpha = (alpha - referenceAlpha) / (one - referenceAlpha);

        Vector128<float> color = Vector128.Clamp(value - (reference * (one - alpha)), Vector128<float>.Zero, alpha);
        Vector128<float> alphaMask = Vector128.Create(0, 0, 0, -1).AsSingle();
        return TUnassociate.Apply(Vector128.ConditionalSelect(alphaMask, alpha, color));
    }

    /// <summary>
    /// Returns the packed pixels that source-over blending on the reference pixels turns into the current pixels.
    /// </summary>
    /// <remarks>
    /// Each uint lane is one RGBA pixel with R in the low byte. The method widens the bytes to scaled floats, unblends them with
    /// <see cref="Unblend{TAssociate, TUnassociate}(Vector512{float}, Vector512{float})"/>, and rounds each component to the nearest
    /// byte, with ties to even. The scaled values are byte / 255 and the rounding matches the byte packers. Thus, an unassociated
    /// row gives the bytes that <see cref="Rgba32.FromAssociatedScaledVector4(Vector4)"/> gives. In an associated row, each color
    /// component is at most alpha before the rounding, and the rounding keeps that order.
    /// </remarks>
    /// <typeparam name="TAssociate">Converts the scaled pixels to associated alpha.</typeparam>
    /// <typeparam name="TUnassociate">Converts the associated result back to the alpha representation of the row.</typeparam>
    /// <param name="reference">The sixteen reference pixels.</param>
    /// <param name="value">The sixteen current pixels.</param>
    /// <returns>The sixteen unblended pixels.</returns>
    private static Vector512<uint> Unblend<TAssociate, TUnassociate>(Vector512<uint> reference, Vector512<uint> value)
        where TAssociate : struct, PixelOperations.IAlphaOperator
        where TUnassociate : struct, PixelOperations.IAlphaOperator
    {
        // Each 16-byte quarter widens to four whole pixels in one float vector.
        Vector512<byte> referenceBytes = reference.AsByte();
        Vector512<byte> valueBytes = value.AsByte();
        Vector512<float> scale = Vector512.Create((float)byte.MaxValue);
        Vector512<float> one = Vector512<float>.One;

        Vector512<float> pixels0 = Unblend<TAssociate, TUnassociate>(
            Vector512.ConvertToSingle(Vector512_.Widen(referenceBytes.GetLower().GetLower())) / scale,
            Vector512.ConvertToSingle(Vector512_.Widen(valueBytes.GetLower().GetLower())) / scale);

        Vector512<float> pixels1 = Unblend<TAssociate, TUnassociate>(
            Vector512.ConvertToSingle(Vector512_.Widen(referenceBytes.GetLower().GetUpper())) / scale,
            Vector512.ConvertToSingle(Vector512_.Widen(valueBytes.GetLower().GetUpper())) / scale);

        Vector512<float> pixels2 = Unblend<TAssociate, TUnassociate>(
            Vector512.ConvertToSingle(Vector512_.Widen(referenceBytes.GetUpper().GetLower())) / scale,
            Vector512.ConvertToSingle(Vector512_.Widen(valueBytes.GetUpper().GetLower())) / scale);

        Vector512<float> pixels3 = Unblend<TAssociate, TUnassociate>(
            Vector512.ConvertToSingle(Vector512_.Widen(referenceBytes.GetUpper().GetUpper())) / scale,
            Vector512.ConvertToSingle(Vector512_.Widen(valueBytes.GetUpper().GetUpper())) / scale);

        // The clamp to [0, 1] makes each value finite before the conversion, as the bulk byte packers do.
        return SimdUtils.HwIntrinsics.FloatToByteSaturate(
            ColorNumerics.ClampToFinite(pixels0, Vector512<float>.Zero, one),
            ColorNumerics.ClampToFinite(pixels1, Vector512<float>.Zero, one),
            ColorNumerics.ClampToFinite(pixels2, Vector512<float>.Zero, one),
            ColorNumerics.ClampToFinite(pixels3, Vector512<float>.Zero, one),
            scale).AsUInt32();
    }

    /// <inheritdoc cref="Unblend{TAssociate, TUnassociate}(Vector512{uint}, Vector512{uint})"/>
    /// <param name="reference">The eight reference pixels.</param>
    /// <param name="value">The eight current pixels.</param>
    /// <returns>The eight unblended pixels.</returns>
    private static Vector256<uint> Unblend<TAssociate, TUnassociate>(Vector256<uint> reference, Vector256<uint> value)
        where TAssociate : struct, PixelOperations.IAlphaOperator
        where TUnassociate : struct, PixelOperations.IAlphaOperator
    {
        // Each 8-byte quarter widens to two whole pixels in one float vector.
        Vector256<byte> referenceBytes = reference.AsByte();
        Vector256<byte> valueBytes = value.AsByte();
        Vector256<float> scale = Vector256.Create((float)byte.MaxValue);
        Vector256<float> one = Vector256<float>.One;

        Vector256<float> pixels0 = Unblend<TAssociate, TUnassociate>(
            Vector256.ConvertToSingle(Vector256_.Widen(referenceBytes.GetLower().GetLower())) / scale,
            Vector256.ConvertToSingle(Vector256_.Widen(valueBytes.GetLower().GetLower())) / scale);

        Vector256<float> pixels1 = Unblend<TAssociate, TUnassociate>(
            Vector256.ConvertToSingle(Vector256_.Widen(referenceBytes.GetLower().GetUpper())) / scale,
            Vector256.ConvertToSingle(Vector256_.Widen(valueBytes.GetLower().GetUpper())) / scale);

        Vector256<float> pixels2 = Unblend<TAssociate, TUnassociate>(
            Vector256.ConvertToSingle(Vector256_.Widen(referenceBytes.GetUpper().GetLower())) / scale,
            Vector256.ConvertToSingle(Vector256_.Widen(valueBytes.GetUpper().GetLower())) / scale);

        Vector256<float> pixels3 = Unblend<TAssociate, TUnassociate>(
            Vector256.ConvertToSingle(Vector256_.Widen(referenceBytes.GetUpper().GetUpper())) / scale,
            Vector256.ConvertToSingle(Vector256_.Widen(valueBytes.GetUpper().GetUpper())) / scale);

        // The clamp to [0, 1] makes each value finite before the conversion, as the bulk byte packers do.
        return SimdUtils.HwIntrinsics.FloatToByteSaturate(
            ColorNumerics.ClampToFinite(pixels0, Vector256<float>.Zero, one),
            ColorNumerics.ClampToFinite(pixels1, Vector256<float>.Zero, one),
            ColorNumerics.ClampToFinite(pixels2, Vector256<float>.Zero, one),
            ColorNumerics.ClampToFinite(pixels3, Vector256<float>.Zero, one),
            scale).AsUInt32();
    }

    /// <inheritdoc cref="Unblend{TAssociate, TUnassociate}(Vector512{uint}, Vector512{uint})"/>
    /// <param name="reference">The four reference pixels.</param>
    /// <param name="value">The four current pixels.</param>
    /// <returns>The four unblended pixels.</returns>
    private static Vector128<uint> Unblend<TAssociate, TUnassociate>(Vector128<uint> reference, Vector128<uint> value)
        where TAssociate : struct, PixelOperations.IAlphaOperator
        where TUnassociate : struct, PixelOperations.IAlphaOperator
    {
        // Each output vector of the widening holds one whole pixel.
        Vector128_.Widen(
            reference.AsByte(), out Vector128<int> reference0, out Vector128<int> reference1, out Vector128<int> reference2, out Vector128<int> reference3);

        Vector128_.Widen(value.AsByte(), out Vector128<int> value0, out Vector128<int> value1, out Vector128<int> value2, out Vector128<int> value3);
        Vector128<float> scale = Vector128.Create((float)byte.MaxValue);
        Vector128<float> one = Vector128<float>.One;

        Vector128<float> pixel0 = Unblend<TAssociate, TUnassociate>(Vector128.ConvertToSingle(reference0) / scale, Vector128.ConvertToSingle(value0) / scale);
        Vector128<float> pixel1 = Unblend<TAssociate, TUnassociate>(Vector128.ConvertToSingle(reference1) / scale, Vector128.ConvertToSingle(value1) / scale);
        Vector128<float> pixel2 = Unblend<TAssociate, TUnassociate>(Vector128.ConvertToSingle(reference2) / scale, Vector128.ConvertToSingle(value2) / scale);
        Vector128<float> pixel3 = Unblend<TAssociate, TUnassociate>(Vector128.ConvertToSingle(reference3) / scale, Vector128.ConvertToSingle(value3) / scale);

        // The clamp to [0, 1] makes each value finite before the conversion, as the bulk byte packers do.
        return SimdUtils.HwIntrinsics.FloatToByteSaturate(
            ColorNumerics.ClampToFinite(pixel0, Vector128<float>.Zero, one),
            ColorNumerics.ClampToFinite(pixel1, Vector128<float>.Zero, one),
            ColorNumerics.ClampToFinite(pixel2, Vector128<float>.Zero, one),
            ColorNumerics.ClampToFinite(pixel3, Vector128<float>.Zero, one),
            scale).AsUInt32();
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
        public static Rgba32 ConvertColor<TPixel>(TPixel color)
            where TPixel : unmanaged, IPixel<TPixel>
            => color.ToRgba32();

        /// <inheritdoc />
        public static void ToRow<TPixel>(
            PixelOperations<TPixel> pixelOperations, Configuration configuration, ReadOnlySpan<TPixel> source, Span<Rgba32> destination)
            where TPixel : unmanaged, IPixel<TPixel>
            => pixelOperations.ToRgba32(configuration, source, destination);

        /// <inheritdoc />
        public static void FromRow<TPixel>(PixelOperations<TPixel> pixelOperations, Configuration configuration, Span<Rgba32> source, Span<TPixel> destination)
            where TPixel : unmanaged, IPixel<TPixel>
            => pixelOperations.FromRgba32(configuration, source, destination);

        /// <inheritdoc />
        public static bool CompareRow<TBlend>(
            ReadOnlySpan<Rgba32> reference,
            Span<Rgba32> current,
            ReadOnlySpan<Rgba32> next,
            Rgba32 replacement,
            ref int left,
            ref int right,
            ref bool blends)
            where TBlend : struct, IFrameBlend
            => DeDuplicateByteRow<TBlend, PixelOperations.AssociateOperator, PixelOperations.UnassociateOperator>(
                MemoryMarshal.Cast<Rgba32, uint>(reference),
                MemoryMarshal.Cast<Rgba32, uint>(current),
                MemoryMarshal.Cast<Rgba32, uint>(next),
                replacement.PackedValue,
                ref left,
                ref right,
                ref blends);
    }

    /// <summary>
    /// Uses Rgba32P rows to retain associated byte channels.
    /// </summary>
    private readonly struct AssociatedByteOperator : IRowOperator<Rgba32P>
    {
        /// <inheritdoc />
        public static Rgba32P ConvertColor<TPixel>(TPixel color)
            where TPixel : unmanaged, IPixel<TPixel>
            => color.ToRgba32P();

        /// <inheritdoc />
        public static void ToRow<TPixel>(
            PixelOperations<TPixel> pixelOperations, Configuration configuration, ReadOnlySpan<TPixel> source, Span<Rgba32P> destination)
            where TPixel : unmanaged, IPixel<TPixel>
            => pixelOperations.ToRgba32P(configuration, source, destination);

        /// <inheritdoc />
        public static void FromRow<TPixel>(PixelOperations<TPixel> pixelOperations, Configuration configuration, Span<Rgba32P> source, Span<TPixel> destination)
            where TPixel : unmanaged, IPixel<TPixel>
            => pixelOperations.FromRgba32P(configuration, source, destination);

        /// <inheritdoc />
        public static bool CompareRow<TBlend>(
            ReadOnlySpan<Rgba32P> reference,
            Span<Rgba32P> current,
            ReadOnlySpan<Rgba32P> next,
            Rgba32P replacement,
            ref int left,
            ref int right,
            ref bool blends)
            where TBlend : struct, IFrameBlend
            => DeDuplicateByteRow<TBlend, PixelOperations.NoAlphaOperator, PixelOperations.NoAlphaOperator>(
                MemoryMarshal.Cast<Rgba32P, uint>(reference),
                MemoryMarshal.Cast<Rgba32P, uint>(current),
                MemoryMarshal.Cast<Rgba32P, uint>(next),
                replacement.PackedValue,
                ref left,
                ref right,
                ref blends);
    }

    /// <summary>
    /// Uses scaled floating-point rows with the native alpha representation of the pixel format.
    /// Each component, alpha included, is in the scaled range, so alpha is in [0, 1] for every pixel format.
    /// </summary>
    /// <typeparam name="TAssociate">Converts row pixels to associated alpha.</typeparam>
    /// <typeparam name="TUnassociate">Converts associated pixels back to the alpha representation of the row.</typeparam>
    private readonly struct VectorOperator<TAssociate, TUnassociate> : IRowOperator<Vector4>
        where TAssociate : struct, PixelOperations.IAlphaOperator
        where TUnassociate : struct, PixelOperations.IAlphaOperator
    {
        /// <inheritdoc />
        public static Vector4 ConvertColor<TPixel>(TPixel color)
            where TPixel : unmanaged, IPixel<TPixel>
            => color.ToScaledVector4();

        /// <inheritdoc />
        public static void ToRow<TPixel>(
            PixelOperations<TPixel> pixelOperations, Configuration configuration, ReadOnlySpan<TPixel> source, Span<Vector4> destination)
            where TPixel : unmanaged, IPixel<TPixel>
            => pixelOperations.ToScaledVector4(configuration, source, destination);

        /// <inheritdoc />
        public static void FromRow<TPixel>(PixelOperations<TPixel> pixelOperations, Configuration configuration, Span<Vector4> source, Span<TPixel> destination)
            where TPixel : unmanaged, IPixel<TPixel>
            => pixelOperations.FromScaledVector4Destructive(configuration, source, destination);

        /// <inheritdoc />
        public static bool CompareRow<TBlend>(
            ReadOnlySpan<Vector4> reference,
            Span<Vector4> current,
            ReadOnlySpan<Vector4> next,
            Vector4 replacement,
            ref int left,
            ref int right,
            ref bool blends)
            where TBlend : struct, IFrameBlend
            => DeDuplicatePixelRow<TBlend, TAssociate, TUnassociate>(reference, current, next, replacement, ref left, ref right, ref blends);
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
    /// Selects <see cref="AnimationBlendMode.Over"/>: the result replaces matching pixels and unblends partly transparent pixels.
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
    /// The decoder draws the frame on the reference frame with source-over blending.
    /// </summary>
    Over,
}
