// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.ColorConverters;

internal abstract partial class JxlColorConverterBase
{
    /// <summary>
    /// Retains normalized RGB components without color arithmetic.
    /// </summary>
    internal readonly struct RgbOperator : IJxlColorConverterOperator<EmptyState>
    {
        /// <inheritdoc/>
        public static int ComponentCount => 3;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(ref float c0, ref float c1, ref float c2, ref float c3, in EmptyState state)
        {
            // Sample normalization already supplied RGB in the required component units.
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
            // Sample normalization already supplied RGB in the required component units.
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
            // Sample normalization already supplied RGB in the required component units.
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
            // Sample normalization already supplied RGB in the required component units.
        }
    }

    /// <summary>
    /// Converts working RGB to one BT.709 luminance component before sample packing.
    /// </summary>
    internal readonly struct LuminanceOperator : IJxlColorConverterOperator<EmptyState>
    {
        /// <inheritdoc/>
        public static int ComponentCount => 1;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(ref float c0, ref float c1, ref float c2, ref float c3, in EmptyState state)
            => c0 = Bt709LuminanceOperator.Invoke(c0, c1, c2);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref Vector128<float> c0,
            ref Vector128<float> c1,
            ref Vector128<float> c2,
            ref Vector128<float> c3,
            in EmptyState state)
            => c0 = Bt709LuminanceOperator.Invoke(c0, c1, c2);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref Vector256<float> c0,
            ref Vector256<float> c1,
            ref Vector256<float> c2,
            ref Vector256<float> c3,
            in EmptyState state)
            => c0 = Bt709LuminanceOperator.Invoke(c0, c1, c2);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref Vector512<float> c0,
            ref Vector512<float> c1,
            ref Vector512<float> c2,
            ref Vector512<float> c3,
            in EmptyState state)
            => c0 = Bt709LuminanceOperator.Invoke(c0, c1, c2);
    }
}
