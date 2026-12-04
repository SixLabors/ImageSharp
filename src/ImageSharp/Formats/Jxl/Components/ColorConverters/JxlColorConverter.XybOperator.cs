// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.ColorProfiles;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.ColorConverters;

internal abstract partial class JxlColorConverterBase
{
    /// <summary>
    /// Reconstructs coding XYB directly to prepared linear RGB coordinates with shared scalar and SIMD arithmetic.
    /// </summary>
    internal readonly struct XybOperator : IJxlColorConverterOperator<Xyb.InverseOperator>
    {
        /// <inheritdoc/>
        public static int ComponentCount => 3;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(ref float c0, ref float c1, ref float c2, ref float c3, in Xyb.InverseOperator state)
        {
            // Restore linear RGB directly. No intermediate XYZ coordinates or packed color row are needed.
            state.Invoke(c0, c1, c2, out c0, out c1, out c2);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref Vector128<float> c0,
            ref Vector128<float> c1,
            ref Vector128<float> c2,
            ref Vector128<float> c3,
            in Xyb.InverseOperator state)
        {
            // Restore linear RGB directly. No intermediate XYZ coordinates or packed color row are needed.
            state.Invoke(c0, c1, c2, out c0, out c1, out c2);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref Vector256<float> c0,
            ref Vector256<float> c1,
            ref Vector256<float> c2,
            ref Vector256<float> c3,
            in Xyb.InverseOperator state)
        {
            // Restore linear RGB directly. No intermediate XYZ coordinates or packed color row are needed.
            state.Invoke(c0, c1, c2, out c0, out c1, out c2);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref Vector512<float> c0,
            ref Vector512<float> c1,
            ref Vector512<float> c2,
            ref Vector512<float> c3,
            in Xyb.InverseOperator state)
        {
            // Restore linear RGB directly. No intermediate XYZ coordinates or packed color row are needed.
            state.Invoke(c0, c1, c2, out c0, out c1, out c2);
        }
    }

    /// <summary>
    /// Converts linear sRGB to coding XYB.
    /// </summary>
    internal readonly struct XybForwardOperator : IJxlColorConverterOperator<Xyb.ForwardOperator>
    {
        /// <inheritdoc/>
        public static int ComponentCount => 3;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(ref float c0, ref float c1, ref float c2, ref float c3, in Xyb.ForwardOperator state)
            => state.Invoke(c0, c1, c2, out c0, out c1, out c2);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref Vector128<float> c0,
            ref Vector128<float> c1,
            ref Vector128<float> c2,
            ref Vector128<float> c3,
            in Xyb.ForwardOperator state)
        {
            // Each register contains one linear RGB component from consecutive pixels. Shared XYB arithmetic
            // returns X, Y and B in the same lane order. The fourth component remains separate from color.
            state.Invoke(c0, c1, c2, out c0, out c1, out c2);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref Vector256<float> c0,
            ref Vector256<float> c1,
            ref Vector256<float> c2,
            ref Vector256<float> c3,
            in Xyb.ForwardOperator state)
        {
            // Each register contains one linear RGB component from consecutive pixels. Shared XYB arithmetic
            // returns X, Y and B in the same lane order. The fourth component remains separate from color.
            state.Invoke(c0, c1, c2, out c0, out c1, out c2);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref Vector512<float> c0,
            ref Vector512<float> c1,
            ref Vector512<float> c2,
            ref Vector512<float> c3,
            in Xyb.ForwardOperator state)
        {
            // Each register contains one linear RGB component from consecutive pixels. Shared XYB arithmetic
            // returns X, Y and B in the same lane order. The fourth component remains separate from color.
            state.Invoke(c0, c1, c2, out c0, out c1, out c2);
        }
    }
}
