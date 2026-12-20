// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp.Common.Helpers.Shuffle;

/// <summary>
/// Reorders four components in each packed pixel. The same order applies to a single pixel
/// and to every pixel in a SIMD register.
/// </summary>
/// <remarks>
/// The caller pads short pixels before the shuffle and removes unused components after it.
/// The first component occupies the low bits of a packed pixel. In a vector, each pixel occupies four consecutive elements.
/// All overloads preserve the bytes within each component and the order of the pixels.
/// </remarks>
/// <typeparam name="TComponent">The type of one component in a vector lane.</typeparam>
/// <typeparam name="TPacked">The type that holds all four components of one pixel.</typeparam>
internal interface IComponentShuffle<TComponent, TPacked>
    where TComponent : unmanaged
    where TPacked : unmanaged
{
    /// <summary>
    /// Reorders one packed pixel.
    /// </summary>
    /// <param name="source">The source pixel with its first component in the low bits.</param>
    /// <returns>The components in the requested order.</returns>
    public static abstract TPacked Invoke(TPacked source);

    /// <summary>
    /// Reorders the packed pixels in a 128-bit vector.
    /// </summary>
    /// <param name="source">The source pixels.</param>
    /// <returns>The reordered pixels.</returns>
    public static abstract Vector128<TComponent> Invoke(Vector128<TComponent> source);

    /// <summary>
    /// Reorders the packed pixels in a 256-bit vector.
    /// </summary>
    /// <param name="source">The source pixels.</param>
    /// <returns>The reordered pixels.</returns>
    public static abstract Vector256<TComponent> Invoke(Vector256<TComponent> source);

    /// <summary>
    /// Reorders the packed pixels in a 512-bit vector.
    /// </summary>
    /// <param name="source">The source pixels.</param>
    /// <returns>The reordered pixels.</returns>
    public static abstract Vector512<TComponent> Invoke(Vector512<TComponent> source);
}
