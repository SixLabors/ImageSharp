// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.ColorProfiles;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.ColorConverters;

internal abstract partial class JxlColorConverterBase
{
    /// <summary>
    /// Restores native JPEG XL YCbCr to RGB with the shared BT.601 coefficients.
    /// </summary>
    internal readonly struct YCbCrOperator : IJxlColorConverterOperator<EmptyState>
    {
        /// <summary>
        /// The normalized luma offset removed by JPEG XL's reversible YCbCr transform.
        /// </summary>
        private const float LumaOffset = 128F / 255F;

        // Only four coefficients of the shared BT.601 inverse are nontrivial. The operator keeps only these four coefficients, not a general 4x4 matrix.
        private static readonly float RedCr = KnownYCbCrMatrices.BT601.Inverse.M13;
        private static readonly float GreenCb = KnownYCbCrMatrices.BT601.Inverse.M22;
        private static readonly float GreenCr = KnownYCbCrMatrices.BT601.Inverse.M23;
        private static readonly float BlueCb = KnownYCbCrMatrices.BT601.Inverse.M32;

        /// <inheritdoc/>
        public static int ComponentCount => 3;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(ref float c0, ref float c1, ref float c2, ref float c3, in EmptyState state)
        {
            // Native planes contain [Cb,Y,Cr]. Restore the normalized luma offset; chroma is already centered.
            // Registers contain independent pixels. Only green depends on both chroma components.
            float cb = c0;
            float y = c1 + LumaOffset;
            float cr = c2;

            c0 = float.MultiplyAddEstimate(cr, RedCr, y);
            c1 = float.MultiplyAddEstimate(cr, GreenCr, float.MultiplyAddEstimate(cb, GreenCb, y));
            c2 = float.MultiplyAddEstimate(cb, BlueCb, y);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref Vector128<float> c0,
            ref Vector128<float> c1,
            ref Vector128<float> c2,
            ref Vector128<float> c3,
            in EmptyState state)
        {
            // Native planes contain [Cb,Y,Cr]. Restore the normalized luma offset; chroma is already centered.
            // Registers contain independent pixels. Only green depends on both chroma components.
            Vector128<float> cb = c0;
            Vector128<float> y = c1 + Vector128.Create(LumaOffset);
            Vector128<float> cr = c2;

            c0 = Vector128.MultiplyAddEstimate(cr, Vector128.Create(RedCr), y);
            c1 = Vector128.MultiplyAddEstimate(cr, Vector128.Create(GreenCr), Vector128.MultiplyAddEstimate(cb, Vector128.Create(GreenCb), y));
            c2 = Vector128.MultiplyAddEstimate(cb, Vector128.Create(BlueCb), y);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref Vector256<float> c0,
            ref Vector256<float> c1,
            ref Vector256<float> c2,
            ref Vector256<float> c3,
            in EmptyState state)
        {
            // Native planes contain [Cb,Y,Cr]. Restore the normalized luma offset; chroma is already centered.
            // Registers contain independent pixels. Only green depends on both chroma components.
            Vector256<float> cb = c0;
            Vector256<float> y = c1 + Vector256.Create(LumaOffset);
            Vector256<float> cr = c2;

            c0 = Vector256.MultiplyAddEstimate(cr, Vector256.Create(RedCr), y);
            c1 = Vector256.MultiplyAddEstimate(cr, Vector256.Create(GreenCr), Vector256.MultiplyAddEstimate(cb, Vector256.Create(GreenCb), y));
            c2 = Vector256.MultiplyAddEstimate(cb, Vector256.Create(BlueCb), y);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref Vector512<float> c0,
            ref Vector512<float> c1,
            ref Vector512<float> c2,
            ref Vector512<float> c3,
            in EmptyState state)
        {
            // Native planes contain [Cb,Y,Cr]. Restore the normalized luma offset; chroma is already centered.
            // Registers contain independent pixels. Only green depends on both chroma components.
            Vector512<float> cb = c0;
            Vector512<float> y = c1 + Vector512.Create(LumaOffset);
            Vector512<float> cr = c2;

            c0 = Vector512.MultiplyAddEstimate(cr, Vector512.Create(RedCr), y);
            c1 = Vector512.MultiplyAddEstimate(cr, Vector512.Create(GreenCr), Vector512.MultiplyAddEstimate(cb, Vector512.Create(GreenCb), y));
            c2 = Vector512.MultiplyAddEstimate(cb, Vector512.Create(BlueCb), y);
        }
    }
}
