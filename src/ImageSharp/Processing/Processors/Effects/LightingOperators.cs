// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Effects;

/// <summary>
/// Provides pixel-format-independent height extraction and Sobel surface-normal kernels for <see cref="LightingProcessor"/>.
/// </summary>
internal static class LightingOperators
{
    /// <summary>
    /// Selects one RGBA component at compile time for <see cref="ExtractComponent{TSelector}"/>.
    /// </summary>
    private interface IComponentSelector
    {
        /// <summary>
        /// Selects one channel from 16-lane RGBA vectors.
        /// </summary>
        /// <param name="r">The red channel vector.</param>
        /// <param name="g">The green channel vector.</param>
        /// <param name="b">The blue channel vector.</param>
        /// <param name="a">The alpha channel vector.</param>
        /// <returns>The selected channel vector.</returns>
        public static abstract Vector512<float> Select(Vector512<float> r, Vector512<float> g, Vector512<float> b, Vector512<float> a);

        /// <summary>
        /// Selects one channel from 8-lane RGBA vectors.
        /// </summary>
        /// <param name="r">The red channel vector.</param>
        /// <param name="g">The green channel vector.</param>
        /// <param name="b">The blue channel vector.</param>
        /// <param name="a">The alpha channel vector.</param>
        /// <returns>The selected channel vector.</returns>
        public static abstract Vector256<float> Select(Vector256<float> r, Vector256<float> g, Vector256<float> b, Vector256<float> a);

        /// <summary>
        /// Selects one channel from 4-lane RGBA vectors.
        /// </summary>
        /// <param name="r">The red channel vector.</param>
        /// <param name="g">The green channel vector.</param>
        /// <param name="b">The blue channel vector.</param>
        /// <param name="a">The alpha channel vector.</param>
        /// <returns>The selected channel vector.</returns>
        public static abstract Vector128<float> Select(Vector128<float> r, Vector128<float> g, Vector128<float> b, Vector128<float> a);

        /// <summary>
        /// Selects one channel from a scalar <see cref="Vector4"/> pixel.
        /// </summary>
        /// <param name="value">The source pixel.</param>
        /// <returns>The selected channel value.</returns>
        public static abstract float Select(Vector4 value);
    }

    /// <summary>
    /// Extracts one component plane from a row of <see cref="Vector4"/> pixels into <paramref name="destination"/>.
    /// </summary>
    /// <param name="source">The unassociated <see cref="Vector4"/> source row.</param>
    /// <param name="component">The component to extract.</param>
    /// <param name="destination">The destination float span.</param>
    public static void ExtractHeightComponent(ReadOnlySpan<Vector4> source, PixelComponent component, Span<float> destination)
    {
        switch (component)
        {
            case PixelComponent.Red:
                ExtractComponent<RedSelector>(source, destination);
                break;

            case PixelComponent.Green:
                ExtractComponent<GreenSelector>(source, destination);
                break;

            case PixelComponent.Blue:
                ExtractComponent<BlueSelector>(source, destination);
                break;

            default:
                ExtractComponent<AlphaSelector>(source, destination);
                break;
        }
    }

    /// <summary>
    /// Computes unit 3D surface normals and 3D pixel-center surface positions for one horizontal chunk of a height-map row
    /// with adaptive 3x3 Sobel interior, edge, and corner kernels.
    /// </summary>
    /// <param name="above">The clamped full row above the current row (equals <paramref name="center"/> on the top row).</param>
    /// <param name="center">The current full height row in <c>[0, 1]</c>.</param>
    /// <param name="below">The clamped full row below the current row (equals <paramref name="center"/> on the bottom row).</param>
    /// <param name="chunkStart">The starting column index in <paramref name="center"/> for this chunk.</param>
    /// <param name="chunkLength">The number of columns to compute in this chunk.</param>
    /// <param name="hasAbove"><see langword="true"/> when a distinct row exists above <paramref name="center"/>.</param>
    /// <param name="hasBelow"><see langword="true"/> when a distinct row exists below <paramref name="center"/>.</param>
    /// <param name="rowSpan">The vertical pixel span between <paramref name="above"/> and <paramref name="below"/> (0, 1, or 2).</param>
    /// <param name="minX">The first pixel X coordinate of the target rectangle.</param>
    /// <param name="surfaceY">The pixel-center Y coordinate of the row (<c>y + 0.5</c>).</param>
    /// <param name="surfaceScale">
    /// The height of the 3D surface in pixels when the height component is 1.
    /// Larger positive values increase relief depth, 0 flattens the surface, and negative values invert bumps into cavities.
    /// </param>
    /// <param name="normals">The destination span of <paramref name="chunkLength"/> unit surface normals.</param>
    /// <param name="surfacePositions">
    /// The destination span of <paramref name="chunkLength"/> 3D surface positions <c>(x + 0.5, y + 0.5, center * surfaceScale)</c>.
    /// </param>
    public static void ComputeNormalsAndPositions(
        ReadOnlySpan<float> above,
        ReadOnlySpan<float> center,
        ReadOnlySpan<float> below,
        int chunkStart,
        int chunkLength,
        bool hasAbove,
        bool hasBelow,
        int rowSpan,
        int minX,
        float surfaceY,
        float surfaceScale,
        Span<Vector3> normals,
        Span<Vector3> surfacePositions)
    {
        int rowWidth = center.Length;
        int chunkEnd = chunkStart + chunkLength;
        float aboveWeight = hasAbove ? 1F : 0F;
        float belowWeight = hasBelow ? 1F : 0F;
        float rowWeights = 2F + aboveWeight + belowWeight;
        float factor = -2F * surfaceScale;
        float rowFactorX = factor / rowWeights;
        float rowFactorY = rowSpan > 0 ? factor / rowSpan : 0F;
        float startX = minX + 0.5F;

        ref float aRef = ref MemoryMarshal.GetReference(above);
        ref float cRef = ref MemoryMarshal.GetReference(center);
        ref float bRef = ref MemoryMarshal.GetReference(below);
        ref Vector3 normalRef = ref MemoryMarshal.GetReference(normals);
        ref Vector3 posRef = ref MemoryMarshal.GetReference(surfacePositions);

        // Single-column surface has no horizontal difference (nx = 0) and column weight 2.
        if (rowWidth == 1)
        {
            float ny = (bRef - aRef) * rowFactorY;
            normalRef = NormalizeFinite(0F, ny);
            posRef = new Vector3(startX, surfaceY, cRef * surfaceScale);
            return;
        }

        int x = chunkStart;

        // Left edge pixel (x = 0): column span 1 and column weights 3 (center weight 2 + right weight 1).
        if (chunkStart == 0)
        {
            float leftDx = (aboveWeight * (Unsafe.Add(ref aRef, 1) - aRef))
                + (2F * (Unsafe.Add(ref cRef, 1) - cRef))
                + (belowWeight * (Unsafe.Add(ref bRef, 1) - bRef));

            float leftDy = (2F * (bRef - aRef)) + (Unsafe.Add(ref bRef, 1) - Unsafe.Add(ref aRef, 1));
            normalRef = NormalizeFinite(leftDx * rowFactorX, leftDy * (rowFactorY / 3F));
            posRef = new Vector3(startX, surfaceY, cRef * surfaceScale);
            x = 1;
        }

        // Interior pixels (1 .. rowWidth - 2): fixed column span 2 and column weights 4 across all lanes.
        // Vector paths read [x - 1], [x], and [x + 1] with unaligned LoadUnsafe and pack normals and positions with SimdUtils.Interleave3.
        // Infinite gradients and gradient overflow map to normal (0, 0, 0) so downstream shading stays finite.
        int interiorEnd = Math.Min(chunkEnd, rowWidth - 1);
        float interiorFactorX = rowFactorX * 0.5F;
        float interiorFactorY = rowFactorY * 0.25F;
        ref float normalFloatRef = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Vector3, float>(normals));
        ref float posFloatRef = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Vector3, float>(surfacePositions));

        if (Vector512.IsHardwareAccelerated && interiorEnd - x >= Vector512<float>.Count)
        {
            Vector512<float> vAboveW = Vector512.Create(aboveWeight);
            Vector512<float> vBelowW = Vector512.Create(belowWeight);
            Vector512<float> vTwo = Vector512.Create(2F);
            Vector512<float> vFactorX = Vector512.Create(interiorFactorX);
            Vector512<float> vFactorY = Vector512.Create(interiorFactorY);
            Vector512<float> vScale = Vector512.Create(surfaceScale);
            Vector512<float> vSurfaceY = Vector512.Create(surfaceY);
            Vector512<float> vStep = Vector512.Create(16F);
            Vector512<float> vSurfaceX = Vector512.Create(startX + x) + Vector512.Create(0F, 1F, 2F, 3F, 4F, 5F, 6F, 7F, 8F, 9F, 10F, 11F, 12F, 13F, 14F, 15F);
            Vector512<float> vOne = Vector512<float>.One;
            Vector512<float> vInf = Vector512.Create(float.PositiveInfinity);
            nuint count = (interiorEnd - x).Vector512Count<float>();

            for (nuint block = 0; block < count; block++, x += Vector512<float>.Count, vSurfaceX += vStep)
            {
                nuint leftOff = (uint)(x - 1);
                nuint centerOff = (uint)x;
                nuint rightOff = (uint)(x + 1);

                Vector512<float> aL = Vector512.LoadUnsafe(ref aRef, leftOff);
                Vector512<float> aC = Vector512.LoadUnsafe(ref aRef, centerOff);
                Vector512<float> aR = Vector512.LoadUnsafe(ref aRef, rightOff);
                Vector512<float> cL = Vector512.LoadUnsafe(ref cRef, leftOff);
                Vector512<float> cC = Vector512.LoadUnsafe(ref cRef, centerOff);
                Vector512<float> cR = Vector512.LoadUnsafe(ref cRef, rightOff);
                Vector512<float> bL = Vector512.LoadUnsafe(ref bRef, leftOff);
                Vector512<float> bC = Vector512.LoadUnsafe(ref bRef, centerOff);
                Vector512<float> bR = Vector512.LoadUnsafe(ref bRef, rightOff);

                Vector512<float> dx = Vector512.MultiplyAddEstimate(
                    vAboveW,
                    aR - aL,
                    Vector512.MultiplyAddEstimate(vTwo, cR - cL, vBelowW * (bR - bL)));

                Vector512<float> dy = Vector512.MultiplyAddEstimate(vTwo, bC - aC, (bL - aL) + (bR - aR));
                Vector512<float> nx = dx * vFactorX;
                Vector512<float> ny = dy * vFactorY;

                // len = sqrt(nx^2 + ny^2 + 1) >= 1 for finite inputs, so ordered LessThan(+Infinity) rejects both NaN and overflow.
                Vector512<float> len = Vector512.Sqrt(Vector512.MultiplyAddEstimate(nx, nx, Vector512.MultiplyAddEstimate(ny, ny, vOne)));
                Vector512<float> valid = Vector512.LessThan(len, vInf);
                Vector512<float> invLen = Vector512.ConditionalSelect(valid, vOne / len, Vector512<float>.Zero);

                nuint destOff = (nuint)(uint)(x - chunkStart) * 3;
                SimdUtils.Interleave3(
                    Vector512.ConditionalSelect(valid, nx * invLen, Vector512<float>.Zero),
                    Vector512.ConditionalSelect(valid, ny * invLen, Vector512<float>.Zero),
                    invLen,
                    ref Unsafe.Add(ref normalFloatRef, destOff));

                SimdUtils.Interleave3(vSurfaceX, vSurfaceY, cC * vScale, ref Unsafe.Add(ref posFloatRef, destOff));
            }
        }

        if (Vector256.IsHardwareAccelerated && interiorEnd - x >= Vector256<float>.Count)
        {
            Vector256<float> vAboveW = Vector256.Create(aboveWeight);
            Vector256<float> vBelowW = Vector256.Create(belowWeight);
            Vector256<float> vTwo = Vector256.Create(2F);
            Vector256<float> vFactorX = Vector256.Create(interiorFactorX);
            Vector256<float> vFactorY = Vector256.Create(interiorFactorY);
            Vector256<float> vScale = Vector256.Create(surfaceScale);
            Vector256<float> vSurfaceY = Vector256.Create(surfaceY);
            Vector256<float> vStep = Vector256.Create(8F);
            Vector256<float> vSurfaceX = Vector256.Create(startX + x) + Vector256.Create(0F, 1F, 2F, 3F, 4F, 5F, 6F, 7F);
            Vector256<float> vOne = Vector256<float>.One;
            Vector256<float> vInf = Vector256.Create(float.PositiveInfinity);
            nuint count = (interiorEnd - x).Vector256Count<float>();

            for (nuint block = 0; block < count; block++, x += Vector256<float>.Count, vSurfaceX += vStep)
            {
                nuint leftOff = (uint)(x - 1);
                nuint centerOff = (uint)x;
                nuint rightOff = (uint)(x + 1);

                Vector256<float> aL = Vector256.LoadUnsafe(ref aRef, leftOff);
                Vector256<float> aC = Vector256.LoadUnsafe(ref aRef, centerOff);
                Vector256<float> aR = Vector256.LoadUnsafe(ref aRef, rightOff);
                Vector256<float> cL = Vector256.LoadUnsafe(ref cRef, leftOff);
                Vector256<float> cC = Vector256.LoadUnsafe(ref cRef, centerOff);
                Vector256<float> cR = Vector256.LoadUnsafe(ref cRef, rightOff);
                Vector256<float> bL = Vector256.LoadUnsafe(ref bRef, leftOff);
                Vector256<float> bC = Vector256.LoadUnsafe(ref bRef, centerOff);
                Vector256<float> bR = Vector256.LoadUnsafe(ref bRef, rightOff);

                Vector256<float> dx = Vector256.MultiplyAddEstimate(
                    vAboveW,
                    aR - aL,
                    Vector256.MultiplyAddEstimate(vTwo, cR - cL, vBelowW * (bR - bL)));

                Vector256<float> dy = Vector256.MultiplyAddEstimate(vTwo, bC - aC, (bL - aL) + (bR - aR));
                Vector256<float> nx = dx * vFactorX;
                Vector256<float> ny = dy * vFactorY;

                Vector256<float> len = Vector256.Sqrt(Vector256.MultiplyAddEstimate(nx, nx, Vector256.MultiplyAddEstimate(ny, ny, vOne)));
                Vector256<float> valid = Vector256.LessThan(len, vInf);
                Vector256<float> invLen = Vector256.ConditionalSelect(valid, vOne / len, Vector256<float>.Zero);

                nuint destOff = (nuint)(uint)(x - chunkStart) * 3;
                SimdUtils.Interleave3(
                    Vector256.ConditionalSelect(valid, nx * invLen, Vector256<float>.Zero),
                    Vector256.ConditionalSelect(valid, ny * invLen, Vector256<float>.Zero),
                    invLen,
                    ref Unsafe.Add(ref normalFloatRef, destOff));

                SimdUtils.Interleave3(vSurfaceX, vSurfaceY, cC * vScale, ref Unsafe.Add(ref posFloatRef, destOff));
            }
        }

        if (Vector128.IsHardwareAccelerated && interiorEnd - x >= Vector128<float>.Count)
        {
            Vector128<float> vAboveW = Vector128.Create(aboveWeight);
            Vector128<float> vBelowW = Vector128.Create(belowWeight);
            Vector128<float> vTwo = Vector128.Create(2F);
            Vector128<float> vFactorX = Vector128.Create(interiorFactorX);
            Vector128<float> vFactorY = Vector128.Create(interiorFactorY);
            Vector128<float> vScale = Vector128.Create(surfaceScale);
            Vector128<float> vSurfaceY = Vector128.Create(surfaceY);
            Vector128<float> vStep = Vector128.Create(4F);
            Vector128<float> vSurfaceX = Vector128.Create(startX + x) + Vector128.Create(0F, 1F, 2F, 3F);
            Vector128<float> vOne = Vector128<float>.One;
            Vector128<float> vInf = Vector128.Create(float.PositiveInfinity);
            nuint count = (interiorEnd - x).Vector128Count<float>();

            for (nuint block = 0; block < count; block++, x += Vector128<float>.Count, vSurfaceX += vStep)
            {
                nuint leftOff = (uint)(x - 1);
                nuint centerOff = (uint)x;
                nuint rightOff = (uint)(x + 1);

                Vector128<float> aL = Vector128.LoadUnsafe(ref aRef, leftOff);
                Vector128<float> aC = Vector128.LoadUnsafe(ref aRef, centerOff);
                Vector128<float> aR = Vector128.LoadUnsafe(ref aRef, rightOff);
                Vector128<float> cL = Vector128.LoadUnsafe(ref cRef, leftOff);
                Vector128<float> cC = Vector128.LoadUnsafe(ref cRef, centerOff);
                Vector128<float> cR = Vector128.LoadUnsafe(ref cRef, rightOff);
                Vector128<float> bL = Vector128.LoadUnsafe(ref bRef, leftOff);
                Vector128<float> bC = Vector128.LoadUnsafe(ref bRef, centerOff);
                Vector128<float> bR = Vector128.LoadUnsafe(ref bRef, rightOff);

                Vector128<float> dx = Vector128.MultiplyAddEstimate(
                    vAboveW,
                    aR - aL,
                    Vector128.MultiplyAddEstimate(vTwo, cR - cL, vBelowW * (bR - bL)));

                Vector128<float> dy = Vector128.MultiplyAddEstimate(vTwo, bC - aC, (bL - aL) + (bR - aR));
                Vector128<float> nx = dx * vFactorX;
                Vector128<float> ny = dy * vFactorY;

                Vector128<float> len = Vector128.Sqrt(Vector128.MultiplyAddEstimate(nx, nx, Vector128.MultiplyAddEstimate(ny, ny, vOne)));
                Vector128<float> valid = Vector128.LessThan(len, vInf);
                Vector128<float> invLen = Vector128.ConditionalSelect(valid, vOne / len, Vector128<float>.Zero);

                nuint destOff = (nuint)(uint)(x - chunkStart) * 3;
                SimdUtils.Interleave3(
                    Vector128.ConditionalSelect(valid, nx * invLen, Vector128<float>.Zero),
                    Vector128.ConditionalSelect(valid, ny * invLen, Vector128<float>.Zero),
                    invLen,
                    ref Unsafe.Add(ref normalFloatRef, destOff));

                SimdUtils.Interleave3(vSurfaceX, vSurfaceY, cC * vScale, ref Unsafe.Add(ref posFloatRef, destOff));
            }
        }

        for (; x < interiorEnd; x++)
        {
            uint leftIdx = (uint)(x - 1);
            uint centerIdx = (uint)x;
            uint rightIdx = (uint)(x + 1);
            uint localIdx = (uint)(x - chunkStart);

            float dx = float.MultiplyAddEstimate(
                aboveWeight,
                Unsafe.Add(ref aRef, rightIdx) - Unsafe.Add(ref aRef, leftIdx),
                float.MultiplyAddEstimate(
                    2F,
                    Unsafe.Add(ref cRef, rightIdx) - Unsafe.Add(ref cRef, leftIdx),
                    belowWeight * (Unsafe.Add(ref bRef, rightIdx) - Unsafe.Add(ref bRef, leftIdx))));

            float sideDy = (Unsafe.Add(ref bRef, leftIdx) - Unsafe.Add(ref aRef, leftIdx))
                + (Unsafe.Add(ref bRef, rightIdx) - Unsafe.Add(ref aRef, rightIdx));

            float dy = float.MultiplyAddEstimate(
                2F,
                Unsafe.Add(ref bRef, centerIdx) - Unsafe.Add(ref aRef, centerIdx),
                sideDy);

            Unsafe.Add(ref normalRef, localIdx) = NormalizeFinite(dx * interiorFactorX, dy * interiorFactorY);
            Unsafe.Add(ref posRef, localIdx) = new Vector3(startX + x, surfaceY, Unsafe.Add(ref cRef, centerIdx) * surfaceScale);
        }

        // Right edge pixel (x = rowWidth - 1): column span 1 and column weights 3 (left weight 1 + center weight 2).
        if (chunkEnd == rowWidth)
        {
            uint prevIdx = (uint)(rowWidth - 2);
            uint lastIdx = (uint)(rowWidth - 1);
            uint localLast = (uint)(chunkLength - 1);
            float rightDx = (aboveWeight * (Unsafe.Add(ref aRef, lastIdx) - Unsafe.Add(ref aRef, prevIdx)))
                + (2F * (Unsafe.Add(ref cRef, lastIdx) - Unsafe.Add(ref cRef, prevIdx)))
                + (belowWeight * (Unsafe.Add(ref bRef, lastIdx) - Unsafe.Add(ref bRef, prevIdx)));

            float rightDy = (Unsafe.Add(ref bRef, prevIdx) - Unsafe.Add(ref aRef, prevIdx))
                + (2F * (Unsafe.Add(ref bRef, lastIdx) - Unsafe.Add(ref aRef, lastIdx)));

            Unsafe.Add(ref normalRef, localLast) = NormalizeFinite(rightDx * rowFactorX, rightDy * (rowFactorY / 3F));
            Unsafe.Add(ref posRef, localLast) = new Vector3(startX + (rowWidth - 1), surfaceY, Unsafe.Add(ref cRef, lastIdx) * surfaceScale);
        }
    }

    /// <summary>
    /// Extracts one compile-time-selected component plane across 16, 8, and 4 pixel SIMD lanes so the JIT eliminates unused channels.
    /// </summary>
    /// <typeparam name="TSelector">The zero-size channel selector type.</typeparam>
    /// <param name="source">The source <see cref="Vector4"/> span.</param>
    /// <param name="destination">The destination float span.</param>
    private static void ExtractComponent<TSelector>(ReadOnlySpan<Vector4> source, Span<float> destination)
        where TSelector : struct, IComponentSelector
    {
        int length = source.Length;
        ref float destRef = ref MemoryMarshal.GetReference(destination);
        int i = 0;

        // Extracts only the requested component across 16 (Vector512), 8 (Vector256), and 4 (Vector128) pixels with no dummy planes.
        if (Vector512.IsHardwareAccelerated && length >= Vector512<float>.Count)
        {
            nuint count = length.Vector512Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector512<float>.Count)
            {
                SimdUtils.Deinterleave4(source, i, out Vector512<float> r, out Vector512<float> g, out Vector512<float> b, out Vector512<float> a);
                TSelector.Select(r, g, b, a).StoreUnsafe(ref destRef, (uint)i);
            }
        }

        if (Vector256.IsHardwareAccelerated && length - i >= Vector256<float>.Count)
        {
            nuint count = (length - i).Vector256Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector256<float>.Count)
            {
                SimdUtils.Deinterleave4(source, i, out Vector256<float> r, out Vector256<float> g, out Vector256<float> b, out Vector256<float> a);
                TSelector.Select(r, g, b, a).StoreUnsafe(ref destRef, (uint)i);
            }
        }

        if (Vector128.IsHardwareAccelerated && length - i >= Vector128<float>.Count)
        {
            nuint count = (length - i).Vector128Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector128<float>.Count)
            {
                SimdUtils.Deinterleave4(source, i, out Vector128<float> r, out Vector128<float> g, out Vector128<float> b, out Vector128<float> a);
                TSelector.Select(r, g, b, a).StoreUnsafe(ref destRef, (uint)i);
            }
        }

        for (; i < length; i++)
        {
            Unsafe.Add(ref destRef, (uint)i) = TSelector.Select(source[i]);
        }
    }

    /// <summary>
    /// Normalizes <c>(nx, ny, 1)</c> into a unit vector and returns <see cref="Vector3.Zero"/> when the length overflows or is not finite.
    /// </summary>
    /// <param name="nx">The unnormalized normal X component.</param>
    /// <param name="ny">The unnormalized normal Y component.</param>
    /// <returns>The unit normal vector, or <see cref="Vector3.Zero"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector3 NormalizeFinite(float nx, float ny)
    {
        float len = MathF.Sqrt(float.MultiplyAddEstimate(nx, nx, float.MultiplyAddEstimate(ny, ny, 1F)));
        if (float.IsFinite(len))
        {
            float invLen = 1F / len;
            return new Vector3(nx * invLen, ny * invLen, invLen);
        }

        return Vector3.Zero;
    }

    /// <summary>
    /// Selects the red channel.
    /// </summary>
    private readonly struct RedSelector : IComponentSelector
    {
        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Select(Vector512<float> r, Vector512<float> g, Vector512<float> b, Vector512<float> a) => r;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Select(Vector256<float> r, Vector256<float> g, Vector256<float> b, Vector256<float> a) => r;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Select(Vector128<float> r, Vector128<float> g, Vector128<float> b, Vector128<float> a) => r;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Select(Vector4 value) => value.X;
    }

    /// <summary>
    /// Selects the green channel.
    /// </summary>
    private readonly struct GreenSelector : IComponentSelector
    {
        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Select(Vector512<float> r, Vector512<float> g, Vector512<float> b, Vector512<float> a) => g;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Select(Vector256<float> r, Vector256<float> g, Vector256<float> b, Vector256<float> a) => g;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Select(Vector128<float> r, Vector128<float> g, Vector128<float> b, Vector128<float> a) => g;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Select(Vector4 value) => value.Y;
    }

    /// <summary>
    /// Selects the blue channel.
    /// </summary>
    private readonly struct BlueSelector : IComponentSelector
    {
        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Select(Vector512<float> r, Vector512<float> g, Vector512<float> b, Vector512<float> a) => b;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Select(Vector256<float> r, Vector256<float> g, Vector256<float> b, Vector256<float> a) => b;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Select(Vector128<float> r, Vector128<float> g, Vector128<float> b, Vector128<float> a) => b;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Select(Vector4 value) => value.Z;
    }

    /// <summary>
    /// Selects the alpha channel.
    /// </summary>
    private readonly struct AlphaSelector : IComponentSelector
    {
        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Select(Vector512<float> r, Vector512<float> g, Vector512<float> b, Vector512<float> a) => a;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Select(Vector256<float> r, Vector256<float> g, Vector256<float> b, Vector256<float> a) => a;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Select(Vector128<float> r, Vector128<float> g, Vector128<float> b, Vector128<float> a) => a;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Select(Vector4 value) => value.W;
    }
}
