// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp.PixelFormats.Operations.Converters;

/// <content>
/// Reads stored components before the destination applies its component shuffle.
/// </content>
internal static partial class PixelConverter
{
    /// <summary>
    /// Supplies four components per pixel at the precision the writer needs.
    /// </summary>
    /// <remarks>
    /// The word reader pads each pixel in storage order. Its writer combines the read and write orders.
    /// The luminance reader supplies RGBA order. Its writer needs only the destination order.
    /// The scalar reader and all SIMD readers use the same component order and precision.
    /// </remarks>
    /// <typeparam name="TInput">The stored source pixel or group of four components.</typeparam>
    /// <typeparam name="TComponent">The output component width, byte or unsigned word.</typeparam>
    public interface IComponentSource<TInput, TComponent>
        where TInput : unmanaged
        where TComponent : unmanaged
    {
        /// <summary>
        /// Reads a single pixel or one pixel from the row remainder.
        /// </summary>
        /// <param name="source">The stored pixel.</param>
        /// <returns>Four bytes in the low 32 bits or four words in all 64 bits.</returns>
        public static abstract ulong Invoke(TInput source);

        /// <summary>
        /// Reads four registers of pixels. Each group of four lanes holds one pixel.
        /// </summary>
        /// <param name="row">The first source pixel.</param>
        /// <param name="x">The first pixel index.</param>
        /// <param name="pixels0">The first group.</param>
        /// <param name="pixels1">The second group.</param>
        /// <param name="pixels2">The third group.</param>
        /// <param name="pixels3">The fourth group.</param>
        public static abstract void Invoke(
            ref TInput row,
            nuint x,
            out Vector512<TComponent> pixels0,
            out Vector512<TComponent> pixels1,
            out Vector512<TComponent> pixels2,
            out Vector512<TComponent> pixels3);

        /// <summary>
        /// Reads four registers of pixels. Each group of four lanes holds one pixel.
        /// </summary>
        /// <param name="row">The first source pixel.</param>
        /// <param name="x">The first pixel index.</param>
        /// <param name="pixels0">The first group.</param>
        /// <param name="pixels1">The second group.</param>
        /// <param name="pixels2">The third group.</param>
        /// <param name="pixels3">The fourth group.</param>
        public static abstract void Invoke(
            ref TInput row,
            nuint x,
            out Vector256<TComponent> pixels0,
            out Vector256<TComponent> pixels1,
            out Vector256<TComponent> pixels2,
            out Vector256<TComponent> pixels3);

        /// <summary>
        /// Reads four registers of pixels. Each group of four lanes holds one pixel.
        /// </summary>
        /// <param name="row">The first source pixel.</param>
        /// <param name="x">The first pixel index.</param>
        /// <param name="pixels0">The first group.</param>
        /// <param name="pixels1">The second group.</param>
        /// <param name="pixels2">The third group.</param>
        /// <param name="pixels3">The fourth group.</param>
        public static abstract void Invoke(
            ref TInput row,
            nuint x,
            out Vector128<TComponent> pixels0,
            out Vector128<TComponent> pixels1,
            out Vector128<TComponent> pixels2,
            out Vector128<TComponent> pixels3);
    }
}
