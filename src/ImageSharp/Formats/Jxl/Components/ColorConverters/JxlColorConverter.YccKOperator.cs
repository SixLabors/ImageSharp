// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.ColorConverters;

internal abstract partial class JxlColorConverterBase
{
    /// <summary>
    /// Restores YCbCr-encoded chromatic components before CMYK conversion.
    /// </summary>
    internal readonly struct YccKOperator : IJxlColorConverterOperator<EmptyState>
    {
        /// <inheritdoc/>
        public static int ComponentCount => 4;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(ref float c0, ref float c1, ref float c2, ref float c3, in EmptyState state)
        {
            // Restore CMY first. K remains separate until all four components become ICC ink amounts.
            YCbCrOperator.Invoke(ref c0, ref c1, ref c2, ref c3, in state);
            CmykOperator.Invoke(ref c0, ref c1, ref c2, ref c3, in state);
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
            // Restore CMY first. K remains separate until all four components become ICC ink amounts.
            YCbCrOperator.Invoke(ref c0, ref c1, ref c2, ref c3, in state);
            CmykOperator.Invoke(ref c0, ref c1, ref c2, ref c3, in state);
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
            // Restore CMY first. K remains separate until all four components become ICC ink amounts.
            YCbCrOperator.Invoke(ref c0, ref c1, ref c2, ref c3, in state);
            CmykOperator.Invoke(ref c0, ref c1, ref c2, ref c3, in state);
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
            // Restore CMY first. K remains separate until all four components become ICC ink amounts.
            YCbCrOperator.Invoke(ref c0, ref c1, ref c2, ref c3, in state);
            CmykOperator.Invoke(ref c0, ref c1, ref c2, ref c3, in state);
        }
    }
}
