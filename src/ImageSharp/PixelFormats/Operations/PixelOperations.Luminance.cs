// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp.PixelFormats.Operations;

/// <content>
/// Copies normalized luminance to the color components and supplies opaque alpha.
/// </content>
internal static partial class PixelOperations
{
    /// <summary>
    /// Replicates sixteen normalized luminance samples into sixteen RGB vectors with opaque alpha.
    /// </summary>
    /// <param name="source">The sixteen normalized luminance samples.</param>
    /// <param name="destination">The first destination vector.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void StoreLuminanceVectors(Vector512<float> source, ref Vector4 destination)
    {
        Vector512<int> rgbMask = Vector512.Create(-1, -1, -1, 0, -1, -1, -1, 0, -1, -1, -1, 0, -1, -1, -1, 0);
        Vector512<float> opaqueAlpha = Vector512.Create(0F, 0F, 0F, 1F, 0F, 0F, 0F, 1F, 0F, 0F, 0F, 1F, 0F, 0F, 0F, 1F);
        Vector512<int> indices0 = Vector512.Create(0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3);
        Vector512<int> indices1 = Vector512.Create(4, 4, 4, 4, 5, 5, 5, 5, 6, 6, 6, 6, 7, 7, 7, 7);
        Vector512<int> indices2 = Vector512.Create(8, 8, 8, 8, 9, 9, 9, 9, 10, 10, 10, 10, 11, 11, 11, 11);
        Vector512<int> indices3 = Vector512.Create(12, 12, 12, 12, 13, 13, 13, 13, 14, 14, 14, 14, 15, 15, 15, 15);
        ref Vector512<float> destinationBase = ref Unsafe.As<Vector4, Vector512<float>>(ref destination);

        // Each shuffle repeats four luminance samples in separate groups of four lanes.
        // The mask clears the fourth lane of each group. The final OR inserts opaque alpha in that lane.
        destinationBase = (Vector512.ShuffleNative(source, indices0) & rgbMask.AsSingle()) | opaqueAlpha;
        Unsafe.Add(ref destinationBase, 1) = (Vector512.ShuffleNative(source, indices1) & rgbMask.AsSingle()) | opaqueAlpha;
        Unsafe.Add(ref destinationBase, 2) = (Vector512.ShuffleNative(source, indices2) & rgbMask.AsSingle()) | opaqueAlpha;
        Unsafe.Add(ref destinationBase, 3) = (Vector512.ShuffleNative(source, indices3) & rgbMask.AsSingle()) | opaqueAlpha;
    }

    /// <summary>
    /// Replicates eight normalized luminance samples into eight RGB vectors with opaque alpha.
    /// </summary>
    /// <param name="source">The eight normalized luminance samples.</param>
    /// <param name="destination">The first destination vector.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void StoreLuminanceVectors(Vector256<float> source, ref Vector4 destination)
    {
        Vector256<int> rgbMask = Vector256.Create(-1, -1, -1, 0, -1, -1, -1, 0);
        Vector256<float> opaqueAlpha = Vector256.Create(0F, 0F, 0F, 1F, 0F, 0F, 0F, 1F);
        Vector256<int> indices0 = Vector256.Create(0, 0, 0, 0, 1, 1, 1, 1);
        Vector256<int> indices1 = Vector256.Create(2, 2, 2, 2, 3, 3, 3, 3);
        Vector256<int> indices2 = Vector256.Create(4, 4, 4, 4, 5, 5, 5, 5);
        Vector256<int> indices3 = Vector256.Create(6, 6, 6, 6, 7, 7, 7, 7);
        ref Vector256<float> destinationBase = ref Unsafe.As<Vector4, Vector256<float>>(ref destination);

        // Native indexed shuffles expand two luminance values per store with opaque alpha in lanes 3 and 7.
        destinationBase = (Vector256.ShuffleNative(source, indices0) & rgbMask.AsSingle()) | opaqueAlpha;
        Unsafe.Add(ref destinationBase, 1) = (Vector256.ShuffleNative(source, indices1) & rgbMask.AsSingle()) | opaqueAlpha;
        Unsafe.Add(ref destinationBase, 2) = (Vector256.ShuffleNative(source, indices2) & rgbMask.AsSingle()) | opaqueAlpha;
        Unsafe.Add(ref destinationBase, 3) = (Vector256.ShuffleNative(source, indices3) & rgbMask.AsSingle()) | opaqueAlpha;
    }

    /// <summary>
    /// Replicates four normalized luminance samples into four RGB vectors with opaque alpha.
    /// </summary>
    /// <param name="source">The four normalized luminance samples.</param>
    /// <param name="destination">The first destination vector.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void StoreLuminanceVectors(Vector128<float> source, ref Vector4 destination)
    {
        Vector128<int> rgbMask = Vector128.Create(-1, -1, -1, 0);
        Vector128<float> opaqueAlpha = Vector128.Create(0F, 0F, 0F, 1F);
        ref Vector128<float> destinationBase = ref Unsafe.As<Vector4, Vector128<float>>(ref destination);

        // Each shuffle repeats one luminance sample in all four lanes. The mask clears the fourth lane.
        // The final OR inserts opaque alpha. Each register now holds one RGBA pixel.
        destinationBase = (Vector128_.ShuffleNative(source, 0b_00_00_00_00) & rgbMask.AsSingle()) | opaqueAlpha;
        Unsafe.Add(ref destinationBase, 1) = (Vector128_.ShuffleNative(source, 0b_01_01_01_01) & rgbMask.AsSingle()) | opaqueAlpha;
        Unsafe.Add(ref destinationBase, 2) = (Vector128_.ShuffleNative(source, 0b_10_10_10_10) & rgbMask.AsSingle()) | opaqueAlpha;
        Unsafe.Add(ref destinationBase, 3) = (Vector128_.ShuffleNative(source, 0b_11_11_11_11) & rgbMask.AsSingle()) | opaqueAlpha;
    }
}
