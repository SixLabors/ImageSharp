// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp.Processing.Processors.Effects;

/// <summary>
/// Provides pixel-format-independent Perlin turbulence and fractal noise tables and SIMD row evaluators.
/// </summary>
internal static class TurbulenceOperators
{
    /// <summary>
    /// The number of unique lattice entries in the W3C Perlin noise permutation table.
    /// </summary>
    public const int LatticeSize = 0x100;

    /// <summary>
    /// The maximum number of octaves that affect binary32 output in <c>[0, 1]</c>.
    /// Octaves beyond 30 scale by less than 2^-30 (~9.3e-10).
    /// </summary>
    public const int MaxEffectiveOctaves = 30;

    // Constants for the Park-Miller minimal standard PRNG from the W3C SVG 1.1 Perlin reference code.
    private const int RandM = 2147483647; // 2^31 - 1
    private const int RandA = 16807;      // 7^5, a primitive root modulo RandM
    private const int RandQ = 127773;     // RandM / RandA
    private const int RandR = 2836;       // RandM % RandA

    private const int LatticeMask = 0xFF;
    private const int PerlinOffset = 0x1000;

    /// <summary>
    /// Defines per-octave shaping and final-channel clamping for one <see cref="TurbulenceType"/>.
    /// </summary>
    private interface ITurbulenceMode
    {
        /// <summary>
        /// Transforms one 16-lane noise octave before accumulation.
        /// </summary>
        /// <param name="noise">The signed octave noise vector.</param>
        /// <returns>The transformed octave vector.</returns>
        static abstract Vector512<float> Transform(Vector512<float> noise);

        /// <summary>
        /// Transforms one 8-lane noise octave before accumulation.
        /// </summary>
        /// <param name="noise">The signed octave noise vector.</param>
        /// <returns>The transformed octave vector.</returns>
        static abstract Vector256<float> Transform(Vector256<float> noise);

        /// <summary>
        /// Transforms one 4-lane noise octave before accumulation.
        /// </summary>
        /// <param name="noise">The signed octave noise vector.</param>
        /// <returns>The transformed octave vector.</returns>
        static abstract Vector128<float> Transform(Vector128<float> noise);

        /// <summary>
        /// Transforms one scalar pixel noise octave before accumulation.
        /// </summary>
        /// <param name="noise">The signed octave noise vector.</param>
        /// <returns>The transformed octave vector.</returns>
        static abstract Vector4 Transform(Vector4 noise);

        /// <summary>
        /// Maps 16 accumulated noise lanes into <c>[0, 1]</c>.
        /// </summary>
        /// <param name="sum">The finite accumulated noise vector.</param>
        /// <returns>The finalized vector in <c>[0, 1]</c>.</returns>
        static abstract Vector512<float> Finalize(Vector512<float> sum);

        /// <summary>
        /// Maps 8 accumulated noise lanes into <c>[0, 1]</c>.
        /// </summary>
        /// <param name="sum">The finite accumulated noise vector.</param>
        /// <returns>The finalized vector in <c>[0, 1]</c>.</returns>
        static abstract Vector256<float> Finalize(Vector256<float> sum);

        /// <summary>
        /// Maps 4 accumulated noise lanes into <c>[0, 1]</c>.
        /// </summary>
        /// <param name="sum">The finite accumulated noise vector.</param>
        /// <returns>The finalized vector in <c>[0, 1]</c>.</returns>
        static abstract Vector128<float> Finalize(Vector128<float> sum);

        /// <summary>
        /// Maps one scalar accumulated pixel into <c>[0, 1]</c>.
        /// </summary>
        /// <param name="sum">The finite accumulated noise vector.</param>
        /// <returns>The finalized vector in <c>[0, 1]</c>.</returns>
        static abstract Vector4 Finalize(Vector4 sum);
    }

    /// <summary>
    /// Defines how one octave writes or accumulates into the row buffer.
    /// </summary>
    private interface IOctaveStore
    {
        /// <summary>
        /// Writes 16 lanes (4 RGBA pixels) of octave noise to <paramref name="sumFloatRef"/>.
        /// </summary>
        /// <typeparam name="TMode">The noise mode operator.</typeparam>
        /// <param name="sumFloatRef">The reference to the start of the row float buffer.</param>
        /// <param name="floatOffset">The float element offset of pixel 0.</param>
        /// <param name="noise">The signed octave noise vector.</param>
        /// <param name="invRatio">The octave amplitude multiplier broadcast across 16 lanes.</param>
        static abstract void Write<TMode>(ref float sumFloatRef, nuint floatOffset, Vector512<float> noise, Vector512<float> invRatio)
            where TMode : struct, ITurbulenceMode;

        /// <summary>
        /// Writes 8 lanes (2 RGBA pixels) of octave noise to <paramref name="sumFloatRef"/>.
        /// </summary>
        /// <typeparam name="TMode">The noise mode operator.</typeparam>
        /// <param name="sumFloatRef">The reference to the start of the row float buffer.</param>
        /// <param name="floatOffset">The float element offset of pixel 0.</param>
        /// <param name="noise">The signed octave noise vector.</param>
        /// <param name="invRatio">The octave amplitude multiplier broadcast across 8 lanes.</param>
        static abstract void Write<TMode>(ref float sumFloatRef, nuint floatOffset, Vector256<float> noise, Vector256<float> invRatio)
            where TMode : struct, ITurbulenceMode;

        /// <summary>
        /// Writes 4 lanes (1 RGBA pixel) of octave noise to <paramref name="target"/>.
        /// </summary>
        /// <typeparam name="TMode">The noise mode operator.</typeparam>
        /// <param name="target">The destination pixel reference.</param>
        /// <param name="noise">The signed octave noise vector.</param>
        /// <param name="invRatio">The octave amplitude multiplier broadcast across 4 lanes.</param>
        static abstract void Write<TMode>(ref Vector128<float> target, Vector128<float> noise, Vector128<float> invRatio)
            where TMode : struct, ITurbulenceMode;

        /// <summary>
        /// Writes one scalar RGBA pixel of octave noise to <paramref name="target"/>.
        /// </summary>
        /// <typeparam name="TMode">The noise mode operator.</typeparam>
        /// <param name="target">The destination pixel reference.</param>
        /// <param name="noise">The signed octave noise vector.</param>
        /// <param name="invRatio">The octave amplitude multiplier.</param>
        static abstract void Write<TMode>(ref Vector4 target, Vector4 noise, float invRatio)
            where TMode : struct, ITurbulenceMode;
    }

    /// <summary>
    /// Advances the Park-Miller random number generator by one step with the overflow-free Schrage decomposition.
    /// </summary>
    /// <param name="seed">The previous state in <c>[1, 2^31 - 2]</c>.</param>
    /// <returns>The next state in <c>[1, 2^31 - 2]</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long NextRandom(long seed)
    {
        long result = (RandA * (seed % RandQ)) - (RandR * (seed / RandQ));
        return result <= 0 ? result + RandM : result;
    }

    /// <summary>
    /// Populates the 512-byte permutation table and the 256-entry gradient table for four channels
    /// from <paramref name="rawSeed"/> with the W3C SVG 1.1 Perlin noise algorithm.
    /// </summary>
    /// <param name="rawSeed">The integer seed.</param>
    /// <param name="lattice">The 512-byte destination permutation table.</param>
    /// <param name="gradients">The 256-entry destination table of interleaved X and Y gradient pairs.</param>
    public static void InitializeTables(
        int rawSeed,
        Span<byte> lattice,
        Span<GradientPair> gradients)
    {
        // Map the signed seed into the Park-Miller generator range [1, RandM - 1].
        long seed = rawSeed;
        if (seed <= 0)
        {
            seed = -(seed % (RandM - 1)) + 1;
        }

        if (seed > RandM - 1)
        {
            seed = RandM - 1;
        }

        // Draw 256 unit-length 2D gradients per RGBA channel in W3C order and reject zero vectors.
        // Write directly into interleaved float lanes so the loop reads no uninitialized vector lanes.
        // Each GradientPair holds 8 floats: X lanes at [i * 8 + 0..3], Y lanes at [i * 8 + 4..7].
        Span<float> gradFloats = MemoryMarshal.Cast<GradientPair, float>(gradients);

        for (int channel = 0; channel < 4; channel++)
        {
            for (int i = 0; i < LatticeSize; i++)
            {
                float gx;
                float gy;
                do
                {
                    seed = NextRandom(seed);
                    gx = (float)((seed % (LatticeSize * 2)) - LatticeSize) / LatticeSize;
                    seed = NextRandom(seed);
                    gy = (float)((seed % (LatticeSize * 2)) - LatticeSize) / LatticeSize;
                }
                while (gx == 0F && gy == 0F);

                double length = Math.Sqrt((gx * (double)gx) + (gy * (double)gy));
                int baseIndex = (i * 8) + channel;
                gradFloats[baseIndex] = (float)(gx / length);
                gradFloats[baseIndex + 4] = (float)(gy / length);
            }
        }

        // Shuffle the 256-entry permutation table with the W3C algorithm, then copy it into the upper 256 entries.
        // Then lattice[i + by] needs no modulo for indices in [0, 255].
        for (int i = 0; i < LatticeSize; i++)
        {
            lattice[i] = (byte)i;
        }

        for (int i = LatticeSize - 1; i > 0; i--)
        {
            seed = NextRandom(seed);
            int j = (int)(seed % LatticeSize);
            (lattice[i], lattice[j]) = (lattice[j], lattice[i]);
        }

        lattice.Slice(0, LatticeSize).CopyTo(lattice.Slice(LatticeSize, LatticeSize));
    }

    /// <summary>
    /// Precomputes the horizontal lattice indices and fade weights for each column across all octaves.
    /// </summary>
    /// <param name="lattice">The 512-byte permutation table.</param>
    /// <param name="columns">The destination buffer of <c>octaves * width</c> column samples.</param>
    /// <param name="minX">The first target pixel X coordinate.</param>
    /// <param name="width">The target rectangle width.</param>
    /// <param name="octaves">The effective octave count.</param>
    /// <param name="offsetX">The horizontal pixel-space offset.</param>
    /// <param name="axisX">The horizontal frequency and tile stitching state for octave 0.</param>
    public static void PrecomputeColumnSamples(
        ReadOnlySpan<byte> lattice,
        Span<ColumnSample> columns,
        int minX,
        int width,
        int octaves,
        double offsetX,
        StitchAxis axisX)
    {
        ref byte latticeRef = ref MemoryMarshal.GetReference(lattice);
        ref ColumnSample columnsRef = ref MemoryMarshal.GetReference(columns);
        StitchAxis octaveAxis = axisX;

        for (int octave = 0; octave < octaves; octave++)
        {
            ref ColumnSample rowRef = ref Unsafe.Add(ref columnsRef, (uint)(octave * width));

            for (int c = 0; c < width; c++)
            {
                octaveAxis.GetLatticeIndices(minX + c + offsetX, out int bx0, out int bx1, out float rx0);
                byte i = Unsafe.Add(ref latticeRef, (uint)bx0);
                byte j = Unsafe.Add(ref latticeRef, (uint)bx1);
                Unsafe.Add(ref rowRef, (uint)c) = new ColumnSample(rx0, SCurve(rx0), i, j);
            }

            octaveAxis = octaveAxis.NextOctave();
        }
    }

    /// <summary>
    /// Evaluates one target row of Perlin turbulence or fractal noise across all octaves into unassociated
    /// <c>[0, 1]</c> <see cref="Vector4"/> pixels.
    /// </summary>
    /// <param name="y">The target row Y coordinate.</param>
    /// <param name="span">The destination row buffer of <see cref="Vector4"/> pixels.</param>
    /// <param name="lattice">The 512-byte permutation table.</param>
    /// <param name="gradients">The 256-entry table of interleaved X and Y gradient pairs.</param>
    /// <param name="allColumns">The precomputed column samples for all octaves.</param>
    /// <param name="octaves">The effective octave count (at least 1).</param>
    /// <param name="fractalNoise">
    /// <see langword="true"/> to evaluate fractal noise, or <see langword="false"/> to evaluate turbulence.
    /// </param>
    /// <param name="offsetY">The vertical pixel-space offset.</param>
    /// <param name="axisY">The vertical frequency and tile stitching state for octave 0.</param>
    public static void EvaluateRow(
        int y,
        Span<Vector4> span,
        ReadOnlySpan<byte> lattice,
        ReadOnlySpan<GradientPair> gradients,
        ReadOnlySpan<ColumnSample> allColumns,
        int octaves,
        bool fractalNoise,
        double offsetY,
        StitchAxis axisY)
    {
        if (fractalNoise)
        {
            EvaluateRowCore<FractalNoiseMode>(y, span, lattice, gradients, allColumns, octaves, offsetY, axisY);
        }
        else
        {
            EvaluateRowCore<TurbulenceMode>(y, span, lattice, gradients, allColumns, octaves, offsetY, axisY);
        }
    }

    /// <summary>
    /// Evaluates the cubic Perlin fade curve <c>3t^2 - 2t^3</c>.
    /// </summary>
    /// <param name="t">The fractional cell coordinate in <c>[0, 1]</c>.</param>
    /// <returns>The smoothstep interpolation weight.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float SCurve(float t)
        => t * t * float.MultiplyAddEstimate(-2F, t, 3F);

    /// <summary>
    /// Evaluates all octaves for one row with compile-time mode specialization.
    /// Writes octave 0 directly without clearing the buffer and fuses finalization into the last octave store.
    /// </summary>
    /// <typeparam name="TMode">The noise mode operator.</typeparam>
    /// <param name="y">The target row Y coordinate.</param>
    /// <param name="span">The destination row buffer of <see cref="Vector4"/> pixels.</param>
    /// <param name="lattice">The 512-byte permutation table.</param>
    /// <param name="gradients">The 256-entry table of interleaved X and Y gradient pairs.</param>
    /// <param name="allColumns">The precomputed column samples for all octaves.</param>
    /// <param name="octaves">The effective octave count (at least 1).</param>
    /// <param name="offsetY">The vertical pixel-space offset.</param>
    /// <param name="axisY">The vertical frequency and tile stitching state for octave 0.</param>
    private static void EvaluateRowCore<TMode>(
        int y,
        Span<Vector4> span,
        ReadOnlySpan<byte> lattice,
        ReadOnlySpan<GradientPair> gradients,
        ReadOnlySpan<ColumnSample> allColumns,
        int octaves,
        double offsetY,
        StitchAxis axisY)
        where TMode : struct, ITurbulenceMode
    {
        int width = span.Length;
        double pointY = y + offsetY;
        StitchAxis octaveAxis = axisY;

        octaveAxis.GetLatticeIndices(pointY, out int by0, out int by1, out float ry0);
        float ry1 = ry0 - 1F;
        float sy = SCurve(ry0);
        ReadOnlySpan<ColumnSample> firstColumns = allColumns.Slice(0, width);

        if (octaves == 1)
        {
            ProcessOctave<TMode, StoreFirstAndFinalize>(lattice, gradients, firstColumns, span, by0, by1, ry0, ry1, sy, 1F);
            return;
        }

        ProcessOctave<TMode, StoreFirst>(lattice, gradients, firstColumns, span, by0, by1, ry0, ry1, sy, 1F);

        octaveAxis = octaveAxis.NextOctave();
        float invRatio = 0.5F;
        int lastOctave = octaves - 1;

        for (int octave = 1; octave < lastOctave; octave++)
        {
            octaveAxis.GetLatticeIndices(pointY, out by0, out by1, out ry0);
            ry1 = ry0 - 1F;
            sy = SCurve(ry0);
            ReadOnlySpan<ColumnSample> rowColumns = allColumns.Slice(octave * width, width);

            ProcessOctave<TMode, Accumulate>(lattice, gradients, rowColumns, span, by0, by1, ry0, ry1, sy, invRatio);

            octaveAxis = octaveAxis.NextOctave();
            invRatio *= 0.5F;
        }

        octaveAxis.GetLatticeIndices(pointY, out by0, out by1, out ry0);
        ry1 = ry0 - 1F;
        sy = SCurve(ry0);
        ReadOnlySpan<ColumnSample> lastColumns = allColumns.Slice(lastOctave * width, width);

        ProcessOctave<TMode, AccumulateAndFinalize>(lattice, gradients, lastColumns, span, by0, by1, ry0, ry1, sy, invRatio);
    }

    /// <summary>
    /// Evaluates one Perlin noise octave across a row of <see cref="Vector4"/> pixels.
    /// Processes 4 pixels with <see cref="Vector512{T}"/>, 2 pixels with <see cref="Vector256{T}"/>,
    /// and 1 pixel with <see cref="Vector128{T}"/>.
    /// When hardware SIMD is not available, uses scalar <see cref="Vector4"/> math.
    /// </summary>
    /// <typeparam name="TMode">The noise mode operator.</typeparam>
    /// <typeparam name="TStore">The octave store and finalization policy.</typeparam>
    /// <param name="latticeSpan">The 512-byte permutation table.</param>
    /// <param name="gradSpan">The 256-entry table of interleaved X and Y gradient pairs.</param>
    /// <param name="columns">The precomputed column samples for the current octave.</param>
    /// <param name="sums">The row accumulator buffer of <c>width</c> RGBA pixels.</param>
    /// <param name="by0">The lower vertical lattice index in <c>[0, 255]</c>.</param>
    /// <param name="by1">The upper vertical lattice index in <c>[0, 255]</c>.</param>
    /// <param name="ry0">The lower vertical fractional offset.</param>
    /// <param name="ry1">The upper vertical fractional offset (<c>ry0 - 1</c>).</param>
    /// <param name="sy">The vertical smoothstep fade weight.</param>
    /// <param name="invRatio">The octave amplitude multiplier (<c>2^-octave</c>).</param>
    private static void ProcessOctave<TMode, TStore>(
        ReadOnlySpan<byte> latticeSpan,
        ReadOnlySpan<GradientPair> gradSpan,
        ReadOnlySpan<ColumnSample> columns,
        Span<Vector4> sums,
        int by0,
        int by1,
        float ry0,
        float ry1,
        float sy,
        float invRatio)
        where TMode : struct, ITurbulenceMode
        where TStore : struct, IOctaveStore
    {
        int width = columns.Length;
        ref byte latticeRef = ref MemoryMarshal.GetReference(latticeSpan);
        ref GradientPair gradRef = ref MemoryMarshal.GetReference(gradSpan);
        ref ColumnSample colRef = ref MemoryMarshal.GetReference(columns);
        int x = 0;

        // Each RGBA pixel is 4 floats (16 bytes).
        // When Vector128 is hardware-accelerated, the 4px -> 2px -> 1px cascade consumes every pixel with zero scalar remainder.
        // Vector4 row buffers from MemoryAllocator are not guaranteed 32- or 64-byte aligned, so Vector512/Vector256 use unaligned LoadUnsafe/StoreUnsafe.
        // All SIMD widths and the scalar fallback execute the same MultiplyAddEstimate order for cross-width equivalence.
        if (Vector128.IsHardwareAccelerated)
        {
            Span<float> sumFloats = MemoryMarshal.Cast<Vector4, float>(sums);
            ref float sumFloatRef = ref MemoryMarshal.GetReference(sumFloats);

            if (Vector512.IsHardwareAccelerated)
            {
                // Process 4 RGBA pixels (16 floats) per Vector512 iteration.
                // Lane layout: [R0, G0, B0, A0, R1, G1, B1, A1, R2, G2, B2, A2, R3, G3, B3, A3].
                Vector512<float> vRy0 = Vector512.Create(ry0);
                Vector512<float> vRy1 = Vector512.Create(ry1);
                Vector512<float> vSy = Vector512.Create(sy);
                Vector512<float> vInvRatio = Vector512.Create(invRatio);
                nuint count = sumFloats.Length.Vector512Count<float>();

                for (nuint block = 0; block < count; block++, x += 4)
                {
                    ref ColumnSample c0 = ref Unsafe.Add(ref colRef, (uint)x);
                    ref ColumnSample c1 = ref Unsafe.Add(ref colRef, (uint)(x + 1));
                    ref ColumnSample c2 = ref Unsafe.Add(ref colRef, (uint)(x + 2));
                    ref ColumnSample c3 = ref Unsafe.Add(ref colRef, (uint)(x + 3));

                    Vector512<float> noise = SampleNoise512(
                        ref latticeRef,
                        ref gradRef,
                        in c0,
                        in c1,
                        in c2,
                        in c3,
                        by0,
                        by1,
                        vRy0,
                        vRy1,
                        vSy);

                    TStore.Write<TMode>(ref sumFloatRef, (nuint)(uint)x * 4, noise, vInvRatio);
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                // Process 2 RGBA pixels (8 floats) per Vector256 iteration.
                // Lane layout: [R0, G0, B0, A0, R1, G1, B1, A1].
                Vector256<float> vRy0 = Vector256.Create(ry0);
                Vector256<float> vRy1 = Vector256.Create(ry1);
                Vector256<float> vSy = Vector256.Create(sy);
                Vector256<float> vInvRatio = Vector256.Create(invRatio);
                nuint count = (sumFloats.Length - (x * 4)).Vector256Count<float>();

                for (nuint block = 0; block < count; block++, x += 2)
                {
                    ref ColumnSample c0 = ref Unsafe.Add(ref colRef, (uint)x);
                    ref ColumnSample c1 = ref Unsafe.Add(ref colRef, (uint)(x + 1));

                    Vector256<float> noise = SampleNoise256(
                        ref latticeRef,
                        ref gradRef,
                        in c0,
                        in c1,
                        by0,
                        by1,
                        vRy0,
                        vRy1,
                        vSy);

                    TStore.Write<TMode>(ref sumFloatRef, (nuint)(uint)x * 4, noise, vInvRatio);
                }
            }

            if (x < width)
            {
                // Process remaining single RGBA pixels (4 floats) in Vector128 lanes [R, G, B, A].
                Vector128<float> vRy0 = Vector128.Create(ry0);
                Vector128<float> vRy1 = Vector128.Create(ry1);
                Vector128<float> vSy = Vector128.Create(sy);
                Vector128<float> vInvRatio = Vector128.Create(invRatio);
                ref Vector128<float> sum128Ref = ref Unsafe.As<float, Vector128<float>>(ref sumFloatRef);

                for (; x < width; x++)
                {
                    Vector128<float> noise = SampleNoise128(
                        ref latticeRef,
                        ref gradRef,
                        in Unsafe.Add(ref colRef, (uint)x),
                        by0,
                        by1,
                        vRy0,
                        vRy1,
                        vSy);

                    TStore.Write<TMode>(ref Unsafe.Add(ref sum128Ref, (uint)x), noise, vInvRatio);
                }
            }

            return;
        }

        // When hardware SIMD is not available, this scalar path avoids software Vector128 emulation.
        // It uses the same MultiplyAddEstimate operation order as the SIMD paths.
        ref Vector4 sumRef = ref MemoryMarshal.GetReference(sums);

        for (; x < width; x++)
        {
            Vector4 noise = SampleNoiseScalar(
                ref latticeRef,
                ref gradRef,
                in Unsafe.Add(ref colRef, (uint)x),
                by0,
                by1,
                ry0,
                ry1,
                sy);

            TStore.Write<TMode>(ref Unsafe.Add(ref sumRef, (uint)x), noise, invRatio);
        }
    }

    /// <summary>
    /// Evaluates 2D Perlin gradient noise for four RGBA pixels in one <see cref="Vector512{T}"/>.
    /// </summary>
    /// <param name="latticeRef">The reference to the start of the 512-byte permutation table.</param>
    /// <param name="gradRef">The reference to the start of the 256-entry gradient table.</param>
    /// <param name="c0">The column sample for pixel 0.</param>
    /// <param name="c1">The column sample for pixel 1.</param>
    /// <param name="c2">The column sample for pixel 2.</param>
    /// <param name="c3">The column sample for pixel 3.</param>
    /// <param name="by0">The lower vertical lattice index in <c>[0, 255]</c>.</param>
    /// <param name="by1">The upper vertical lattice index in <c>[0, 255]</c>.</param>
    /// <param name="vRy0">The lower vertical fractional offset broadcast across 16 lanes.</param>
    /// <param name="vRy1">The upper vertical fractional offset (<c>ry0 - 1</c>) broadcast across 16 lanes.</param>
    /// <param name="vSy">The vertical smoothstep fade weight broadcast across 16 lanes.</param>
    /// <returns>The signed Perlin noise values for four RGBA pixels.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> SampleNoise512(
        ref byte latticeRef,
        ref GradientPair gradRef,
        in ColumnSample c0,
        in ColumnSample c1,
        in ColumnSample c2,
        in ColumnSample c3,
        int by0,
        int by1,
        Vector512<float> vRy0,
        Vector512<float> vRy1,
        Vector512<float> vSy)
    {
        // LatticeI and by are both in [0, 255], so their sum indexes the 512-byte doubled table with no mask.
        int b00_0 = Unsafe.Add(ref latticeRef, (uint)(c0.LatticeI + by0));
        int b00_1 = Unsafe.Add(ref latticeRef, (uint)(c1.LatticeI + by0));
        int b00_2 = Unsafe.Add(ref latticeRef, (uint)(c2.LatticeI + by0));
        int b00_3 = Unsafe.Add(ref latticeRef, (uint)(c3.LatticeI + by0));

        int b10_0 = Unsafe.Add(ref latticeRef, (uint)(c0.LatticeJ + by0));
        int b10_1 = Unsafe.Add(ref latticeRef, (uint)(c1.LatticeJ + by0));
        int b10_2 = Unsafe.Add(ref latticeRef, (uint)(c2.LatticeJ + by0));
        int b10_3 = Unsafe.Add(ref latticeRef, (uint)(c3.LatticeJ + by0));

        int b01_0 = Unsafe.Add(ref latticeRef, (uint)(c0.LatticeI + by1));
        int b01_1 = Unsafe.Add(ref latticeRef, (uint)(c1.LatticeI + by1));
        int b01_2 = Unsafe.Add(ref latticeRef, (uint)(c2.LatticeI + by1));
        int b01_3 = Unsafe.Add(ref latticeRef, (uint)(c3.LatticeI + by1));

        int b11_0 = Unsafe.Add(ref latticeRef, (uint)(c0.LatticeJ + by1));
        int b11_1 = Unsafe.Add(ref latticeRef, (uint)(c1.LatticeJ + by1));
        int b11_2 = Unsafe.Add(ref latticeRef, (uint)(c2.LatticeJ + by1));
        int b11_3 = Unsafe.Add(ref latticeRef, (uint)(c3.LatticeJ + by1));

        Vector512<float> vRx0 = Vector512.Create(
            Vector256.Create(Vector128.Create(c0.Rx0), Vector128.Create(c1.Rx0)),
            Vector256.Create(Vector128.Create(c2.Rx0), Vector128.Create(c3.Rx0)));

        Vector512<float> vRx1 = vRx0 - Vector512<float>.One;
        Vector512<float> vSx = Vector512.Create(
            Vector256.Create(Vector128.Create(c0.Sx), Vector128.Create(c1.Sx)),
            Vector256.Create(Vector128.Create(c2.Sx), Vector128.Create(c3.Sx)));

        LoadPair4(ref gradRef, b00_0, b00_1, b00_2, b00_3, out Vector512<float> gx00, out Vector512<float> gy00);
        LoadPair4(ref gradRef, b10_0, b10_1, b10_2, b10_3, out Vector512<float> gx10, out Vector512<float> gy10);

        Vector512<float> u0 = Vector512.MultiplyAddEstimate(gx00, vRx0, gy00 * vRy0);
        Vector512<float> v0 = Vector512.MultiplyAddEstimate(gx10, vRx1, gy10 * vRy0);
        Vector512<float> a = Vector512.MultiplyAddEstimate(v0 - u0, vSx, u0);

        LoadPair4(ref gradRef, b01_0, b01_1, b01_2, b01_3, out Vector512<float> gx01, out Vector512<float> gy01);
        LoadPair4(ref gradRef, b11_0, b11_1, b11_2, b11_3, out Vector512<float> gx11, out Vector512<float> gy11);

        Vector512<float> u1 = Vector512.MultiplyAddEstimate(gx01, vRx0, gy01 * vRy1);
        Vector512<float> v1 = Vector512.MultiplyAddEstimate(gx11, vRx1, gy11 * vRy1);
        Vector512<float> b = Vector512.MultiplyAddEstimate(v1 - u1, vSx, u1);

        return Vector512.MultiplyAddEstimate(b - a, vSy, a);
    }

    /// <summary>
    /// Evaluates 2D Perlin gradient noise for two RGBA pixels in one <see cref="Vector256{T}"/>.
    /// </summary>
    /// <param name="latticeRef">The reference to the start of the 512-byte permutation table.</param>
    /// <param name="gradRef">The reference to the start of the 256-entry gradient table.</param>
    /// <param name="c0">The column sample for pixel 0.</param>
    /// <param name="c1">The column sample for pixel 1.</param>
    /// <param name="by0">The lower vertical lattice index in <c>[0, 255]</c>.</param>
    /// <param name="by1">The upper vertical lattice index in <c>[0, 255]</c>.</param>
    /// <param name="vRy0">The lower vertical fractional offset broadcast across 8 lanes.</param>
    /// <param name="vRy1">The upper vertical fractional offset (<c>ry0 - 1</c>) broadcast across 8 lanes.</param>
    /// <param name="vSy">The vertical smoothstep fade weight broadcast across 8 lanes.</param>
    /// <returns>The signed Perlin noise values for two RGBA pixels.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> SampleNoise256(
        ref byte latticeRef,
        ref GradientPair gradRef,
        in ColumnSample c0,
        in ColumnSample c1,
        int by0,
        int by1,
        Vector256<float> vRy0,
        Vector256<float> vRy1,
        Vector256<float> vSy)
    {
        int b00_0 = Unsafe.Add(ref latticeRef, (uint)(c0.LatticeI + by0));
        int b00_1 = Unsafe.Add(ref latticeRef, (uint)(c1.LatticeI + by0));
        int b10_0 = Unsafe.Add(ref latticeRef, (uint)(c0.LatticeJ + by0));
        int b10_1 = Unsafe.Add(ref latticeRef, (uint)(c1.LatticeJ + by0));

        int b01_0 = Unsafe.Add(ref latticeRef, (uint)(c0.LatticeI + by1));
        int b01_1 = Unsafe.Add(ref latticeRef, (uint)(c1.LatticeI + by1));
        int b11_0 = Unsafe.Add(ref latticeRef, (uint)(c0.LatticeJ + by1));
        int b11_1 = Unsafe.Add(ref latticeRef, (uint)(c1.LatticeJ + by1));

        Vector256<float> vRx0 = Vector256.Create(Vector128.Create(c0.Rx0), Vector128.Create(c1.Rx0));
        Vector256<float> vRx1 = vRx0 - Vector256<float>.One;
        Vector256<float> vSx = Vector256.Create(Vector128.Create(c0.Sx), Vector128.Create(c1.Sx));

        LoadPair2(ref gradRef, b00_0, b00_1, out Vector256<float> gx00, out Vector256<float> gy00);
        LoadPair2(ref gradRef, b10_0, b10_1, out Vector256<float> gx10, out Vector256<float> gy10);

        Vector256<float> u0 = Vector256.MultiplyAddEstimate(gx00, vRx0, gy00 * vRy0);
        Vector256<float> v0 = Vector256.MultiplyAddEstimate(gx10, vRx1, gy10 * vRy0);
        Vector256<float> a = Vector256.MultiplyAddEstimate(v0 - u0, vSx, u0);

        LoadPair2(ref gradRef, b01_0, b01_1, out Vector256<float> gx01, out Vector256<float> gy01);
        LoadPair2(ref gradRef, b11_0, b11_1, out Vector256<float> gx11, out Vector256<float> gy11);

        Vector256<float> u1 = Vector256.MultiplyAddEstimate(gx01, vRx0, gy01 * vRy1);
        Vector256<float> v1 = Vector256.MultiplyAddEstimate(gx11, vRx1, gy11 * vRy1);
        Vector256<float> b = Vector256.MultiplyAddEstimate(v1 - u1, vSx, u1);

        return Vector256.MultiplyAddEstimate(b - a, vSy, a);
    }

    /// <summary>
    /// Evaluates 2D Perlin gradient noise for one RGBA pixel in one <see cref="Vector128{T}"/>.
    /// </summary>
    /// <param name="latticeRef">The reference to the start of the 512-byte permutation table.</param>
    /// <param name="gradRef">The reference to the start of the 256-entry gradient table.</param>
    /// <param name="column">The precomputed horizontal lattice indices and smoothstep weight for the current column.</param>
    /// <param name="by0">The lower vertical lattice index in <c>[0, 255]</c>.</param>
    /// <param name="by1">The upper vertical lattice index in <c>[0, 255]</c>.</param>
    /// <param name="vRy0">The lower vertical fractional offset broadcast across four lanes.</param>
    /// <param name="vRy1">The upper vertical fractional offset (<c>ry0 - 1</c>) broadcast across four lanes.</param>
    /// <param name="vSy">The vertical smoothstep fade weight broadcast across four lanes.</param>
    /// <returns>The signed Perlin noise values for the four RGBA channels.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> SampleNoise128(
        ref byte latticeRef,
        ref GradientPair gradRef,
        in ColumnSample column,
        int by0,
        int by1,
        Vector128<float> vRy0,
        Vector128<float> vRy1,
        Vector128<float> vSy)
    {
        int b00 = Unsafe.Add(ref latticeRef, (uint)(column.LatticeI + by0));
        int b10 = Unsafe.Add(ref latticeRef, (uint)(column.LatticeJ + by0));
        int b01 = Unsafe.Add(ref latticeRef, (uint)(column.LatticeI + by1));
        int b11 = Unsafe.Add(ref latticeRef, (uint)(column.LatticeJ + by1));

        Vector128<float> vRx0 = Vector128.Create(column.Rx0);
        Vector128<float> vRx1 = vRx0 - Vector128<float>.One;
        Vector128<float> vSx = Vector128.Create(column.Sx);

        ref GradientPair g00 = ref Unsafe.Add(ref gradRef, (uint)b00);
        ref GradientPair g10 = ref Unsafe.Add(ref gradRef, (uint)b10);
        Vector128<float> u0 = Vector128.MultiplyAddEstimate(g00.X.AsVector128(), vRx0, g00.Y.AsVector128() * vRy0);
        Vector128<float> v0 = Vector128.MultiplyAddEstimate(g10.X.AsVector128(), vRx1, g10.Y.AsVector128() * vRy0);
        Vector128<float> a = Vector128.MultiplyAddEstimate(v0 - u0, vSx, u0);

        ref GradientPair g01 = ref Unsafe.Add(ref gradRef, (uint)b01);
        ref GradientPair g11 = ref Unsafe.Add(ref gradRef, (uint)b11);
        Vector128<float> u1 = Vector128.MultiplyAddEstimate(g01.X.AsVector128(), vRx0, g01.Y.AsVector128() * vRy1);
        Vector128<float> v1 = Vector128.MultiplyAddEstimate(g11.X.AsVector128(), vRx1, g11.Y.AsVector128() * vRy1);
        Vector128<float> b = Vector128.MultiplyAddEstimate(v1 - u1, vSx, u1);

        return Vector128.MultiplyAddEstimate(b - a, vSy, a);
    }

    /// <summary>
    /// When hardware SIMD is not available, evaluates 2D Perlin gradient noise for one RGBA pixel with scalar
    /// <see cref="Vector4"/> math.
    /// </summary>
    /// <param name="latticeRef">The reference to the start of the 512-byte permutation table.</param>
    /// <param name="gradRef">The reference to the start of the 256-entry gradient table.</param>
    /// <param name="column">The precomputed horizontal lattice indices and smoothstep weight for the current column.</param>
    /// <param name="by0">The lower vertical lattice index in <c>[0, 255]</c>.</param>
    /// <param name="by1">The upper vertical lattice index in <c>[0, 255]</c>.</param>
    /// <param name="ry0">The lower vertical fractional offset.</param>
    /// <param name="ry1">The upper vertical fractional offset (<c>ry0 - 1</c>).</param>
    /// <param name="sy">The vertical smoothstep fade weight.</param>
    /// <returns>The signed Perlin noise values for the four RGBA channels.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector4 SampleNoiseScalar(
        ref byte latticeRef,
        ref GradientPair gradRef,
        in ColumnSample column,
        int by0,
        int by1,
        float ry0,
        float ry1,
        float sy)
    {
        int b00 = Unsafe.Add(ref latticeRef, (uint)(column.LatticeI + by0));
        int b10 = Unsafe.Add(ref latticeRef, (uint)(column.LatticeJ + by0));
        int b01 = Unsafe.Add(ref latticeRef, (uint)(column.LatticeI + by1));
        int b11 = Unsafe.Add(ref latticeRef, (uint)(column.LatticeJ + by1));

        float rx0 = column.Rx0;
        float rx1 = rx0 - 1F;
        float sx = column.Sx;

        ref GradientPair g00 = ref Unsafe.Add(ref gradRef, (uint)b00);
        ref GradientPair g10 = ref Unsafe.Add(ref gradRef, (uint)b10);
        Vector4 u0 = MultiplyAddScalar(g00.X, rx0, g00.Y * ry0);
        Vector4 v0 = MultiplyAddScalar(g10.X, rx1, g10.Y * ry0);
        Vector4 a = MultiplyAddScalar(v0 - u0, sx, u0);

        ref GradientPair g01 = ref Unsafe.Add(ref gradRef, (uint)b01);
        ref GradientPair g11 = ref Unsafe.Add(ref gradRef, (uint)b11);
        Vector4 u1 = MultiplyAddScalar(g01.X, rx0, g01.Y * ry1);
        Vector4 v1 = MultiplyAddScalar(g11.X, rx1, g11.Y * ry1);
        Vector4 b = MultiplyAddScalar(v1 - u1, sx, u1);

        return MultiplyAddScalar(b - a, sy, a);
    }

    /// <summary>
    /// Loads four interleaved X and Y gradient pairs into two <see cref="Vector512{T}"/> registers.
    /// </summary>
    /// <param name="gradRef">The reference to the start of the 256-entry gradient table.</param>
    /// <param name="i0">The gradient index for pixel 0.</param>
    /// <param name="i1">The gradient index for pixel 1.</param>
    /// <param name="i2">The gradient index for pixel 2.</param>
    /// <param name="i3">The gradient index for pixel 3.</param>
    /// <param name="gx">Receives the packed X gradients for four pixels.</param>
    /// <param name="gy">Receives the packed Y gradients for four pixels.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void LoadPair4(
        ref GradientPair gradRef,
        int i0,
        int i1,
        int i2,
        int i3,
        out Vector512<float> gx,
        out Vector512<float> gy)
    {
        ref GradientPair g0 = ref Unsafe.Add(ref gradRef, (uint)i0);
        ref GradientPair g1 = ref Unsafe.Add(ref gradRef, (uint)i1);
        ref GradientPair g2 = ref Unsafe.Add(ref gradRef, (uint)i2);
        ref GradientPair g3 = ref Unsafe.Add(ref gradRef, (uint)i3);

        gx = Vector512.Create(
            Vector256.Create(g0.X.AsVector128(), g1.X.AsVector128()),
            Vector256.Create(g2.X.AsVector128(), g3.X.AsVector128()));

        gy = Vector512.Create(
            Vector256.Create(g0.Y.AsVector128(), g1.Y.AsVector128()),
            Vector256.Create(g2.Y.AsVector128(), g3.Y.AsVector128()));
    }

    /// <summary>
    /// Loads two interleaved X and Y gradient pairs into two <see cref="Vector256{T}"/> registers.
    /// </summary>
    /// <param name="gradRef">The reference to the start of the 256-entry gradient table.</param>
    /// <param name="i0">The gradient index for pixel 0.</param>
    /// <param name="i1">The gradient index for pixel 1.</param>
    /// <param name="gx">Receives the packed X gradients for two pixels.</param>
    /// <param name="gy">Receives the packed Y gradients for two pixels.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void LoadPair2(
        ref GradientPair gradRef,
        int i0,
        int i1,
        out Vector256<float> gx,
        out Vector256<float> gy)
    {
        ref GradientPair g0 = ref Unsafe.Add(ref gradRef, (uint)i0);
        ref GradientPair g1 = ref Unsafe.Add(ref gradRef, (uint)i1);

        gx = Vector256.Create(g0.X.AsVector128(), g1.X.AsVector128());
        gy = Vector256.Create(g0.Y.AsVector128(), g1.Y.AsVector128());
    }

    /// <summary>
    /// Evaluates component-wise <c>a * b + c</c> with <see cref="float.MultiplyAddEstimate"/> on scalar lanes.
    /// </summary>
    /// <param name="a">The multiplicand vector.</param>
    /// <param name="b">The scalar multiplier.</param>
    /// <param name="c">The addend vector.</param>
    /// <returns>The fused multiply-add result.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector4 MultiplyAddScalar(Vector4 a, float b, Vector4 c)
        => new(
            float.MultiplyAddEstimate(a.X, b, c.X),
            float.MultiplyAddEstimate(a.Y, b, c.Y),
            float.MultiplyAddEstimate(a.Z, b, c.Z),
            float.MultiplyAddEstimate(a.W, b, c.W));

    /// <summary>
    /// Stores the X and Y gradient vectors for all four RGBA channels of one lattice entry in a single 32-byte half-cache-line.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public readonly struct GradientPair
    {
        /// <summary>
        /// The X gradient components for channels R, G, B, and A.
        /// </summary>
        public readonly Vector4 X;

        /// <summary>
        /// The Y gradient components for channels R, G, B, and A.
        /// </summary>
        public readonly Vector4 Y;
    }

    /// <summary>
    /// Encapsulates per-axis frequency and tile stitching state for one octave.
    /// </summary>
    public readonly struct StitchAxis
    {
        // Largest exact consecutive integer range for IEEE 754 double (2^53), safely within Int64 across architectures.
        private const double MaxExactIntDouble = 9007199254740992D;

        private readonly double frequency;
        private readonly long size;
        private readonly long wrap;

        /// <summary>
        /// Initializes a new instance of the <see cref="StitchAxis"/> struct.
        /// </summary>
        /// <param name="frequency">The active frequency.</param>
        /// <param name="size">The tile period in lattice cells, or 0 when tile stitching is inactive.</param>
        /// <param name="wrap">The wrap threshold in biased lattice coordinates.</param>
        private StitchAxis(double frequency, long size, long wrap)
        {
            this.frequency = frequency;
            this.size = size;
            this.wrap = wrap;
        }

        /// <summary>
        /// Creates the octave-0 axis state.
        /// When <paramref name="stitchTiles"/> is <see langword="true"/>, adjusts <paramref name="frequency"/>
        /// to fit a whole number of lattice cells across <paramref name="tileSize"/>.
        /// </summary>
        /// <remarks>
        /// Callers guarantee <paramref name="frequency"/> is finite and non-negative, <paramref name="tileSize"/> is positive,
        /// and <paramref name="offset"/> is finite.
        /// </remarks>
        /// <param name="frequency">The non-negative base frequency along this axis.</param>
        /// <param name="tileStart">The tile origin coordinate along this axis.</param>
        /// <param name="tileSize">The positive tile extent along this axis.</param>
        /// <param name="offset">The finite pixel-space offset along this axis.</param>
        /// <param name="stitchTiles">
        /// <see langword="true"/> to wrap the lattice across the tile, or <see langword="false"/>.
        /// </param>
        /// <returns>The initialized <see cref="StitchAxis"/>.</returns>
        public static StitchAxis Create(double frequency, int tileStart, int tileSize, double offset, bool stitchTiles)
        {
            if (!stitchTiles || frequency == 0D)
            {
                return new StitchAxis(frequency, 0, 0);
            }

            double low = Math.Floor(tileSize * frequency) / tileSize;
            double high = Math.Ceiling(tileSize * frequency) / tileSize;
            double adjusted = frequency / low < high / frequency ? low : high;
            double period = Math.Floor((tileSize * adjusted) + 0.5D);
            double wrapValue = Math.Floor(((tileStart + offset) * adjusted) + PerlinOffset + period);

            // If the tile period or wrap coordinate exceeds exact integer double precision, fall back to unstitched indexing.
            if (period >= MaxExactIntDouble || Math.Abs(wrapValue) >= MaxExactIntDouble)
            {
                return new StitchAxis(adjusted, 0, 0);
            }

            return new StitchAxis(adjusted, (long)period, (long)wrapValue);
        }

        /// <summary>
        /// Returns the axis state for the next octave with doubled frequency and doubled stitch period.
        /// </summary>
        /// <returns>The <see cref="StitchAxis"/> for the next octave.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public StitchAxis NextOctave()
        {
            double nextFrequency = this.frequency * 2D;
            if (this.size > 0 && this.size <= (long.MaxValue / 2) && Math.Abs(this.wrap) <= (long.MaxValue / 4))
            {
                return new StitchAxis(nextFrequency, this.size * 2, (2 * this.wrap) - PerlinOffset);
            }

            return new StitchAxis(nextFrequency, 0, 0);
        }

        /// <summary>
        /// Maps a pixel-space coordinate to its wrapped 8-bit lattice indices and fractional offset.
        /// </summary>
        /// <param name="coordinate">The finite pixel-space coordinate.</param>
        /// <param name="b0">Receives the lower lattice index in <c>[0, 255]</c>.</param>
        /// <param name="b1">Receives the upper lattice index in <c>[0, 255]</c>.</param>
        /// <param name="r0">Receives the fractional offset in <c>[0, 1)</c>.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void GetLatticeIndices(double coordinate, out int b0, out int b1, out float r0)
        {
            double t = (coordinate * this.frequency) + PerlinOffset;
            double cell = Math.Floor(t);
            if (Math.Abs(cell) >= MaxExactIntDouble)
            {
                // Beyond 2^53 every double is an exact integer (and beyond 2^61 a multiple of 256).
                // Modulo-256 reduction in double avoids platform-specific double-to-Int64 overflow differences.
                int mod = (int)(cell - (Math.Floor(cell / LatticeSize) * LatticeSize)) & LatticeMask;
                b0 = mod;
                b1 = (mod + 1) & LatticeMask;
                r0 = 0F;
                return;
            }

            long i0 = (long)cell;
            if (this.size > 0 && i0 >= this.wrap)
            {
                i0 -= this.size;
            }

            // Compute i1 after i0 wraps so period-1 tiles with non-zero fractional origins wrap both corners.
            long i1 = i0 + 1;
            if (this.size > 0 && i1 >= this.wrap)
            {
                i1 -= this.size;
            }

            b0 = (int)(i0 & LatticeMask);
            b1 = (int)(i1 & LatticeMask);
            r0 = (float)(t - cell);
        }
    }

    /// <summary>
    /// Stores the precomputed horizontal lattice indices and smoothstep weights for one column and octave.
    /// </summary>
    public readonly struct ColumnSample
    {
        /// <summary>
        /// The fractional distance from the left lattice point.
        /// </summary>
        public readonly float Rx0;

        /// <summary>
        /// The horizontal Perlin fade weight <c>3 * Rx0^2 - 2 * Rx0^3</c>.
        /// </summary>
        public readonly float Sx;

        /// <summary>
        /// The hashed permutation index for the left lattice column.
        /// </summary>
        public readonly byte LatticeI;

        /// <summary>
        /// The hashed permutation index for the right lattice column.
        /// </summary>
        public readonly byte LatticeJ;

        /// <summary>
        /// Initializes a new instance of the <see cref="ColumnSample"/> struct.
        /// </summary>
        /// <param name="rx0">The fractional distance from the left lattice point.</param>
        /// <param name="sx">The horizontal fade weight.</param>
        /// <param name="latticeI">The left permutation index.</param>
        /// <param name="latticeJ">The right permutation index.</param>
        public ColumnSample(float rx0, float sx, byte latticeI, byte latticeJ)
        {
            this.Rx0 = rx0;
            this.Sx = sx;
            this.LatticeI = latticeI;
            this.LatticeJ = latticeJ;
        }
    }

    /// <summary>
    /// Implements <see cref="TurbulenceType.Turbulence"/>: takes the absolute value of each octave and clamps at 1.
    /// </summary>
    private readonly struct TurbulenceMode : ITurbulenceMode
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Transform(Vector512<float> noise) => Vector512.Abs(noise);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Transform(Vector256<float> noise) => Vector256.Abs(noise);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Transform(Vector128<float> noise) => Vector128.Abs(noise);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector4 Transform(Vector4 noise) => Vector4.Abs(noise);

        // Accumulated values are finite and non-negative from Abs, so MinNative clamps to [0, 1] in one instruction.

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Finalize(Vector512<float> sum) => Vector512.MinNative(sum, Vector512<float>.One);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Finalize(Vector256<float> sum) => Vector256.MinNative(sum, Vector256<float>.One);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Finalize(Vector128<float> sum) => Vector128.MinNative(sum, Vector128<float>.One);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector4 Finalize(Vector4 sum) => Vector4.Min(sum, Vector4.One);
    }

    /// <summary>
    /// Implements <see cref="TurbulenceType.FractalNoise"/>: accumulates signed octaves and maps <c>0.5 * sum + 0.5</c> to <c>[0, 1]</c>.
    /// </summary>
    private readonly struct FractalNoiseMode : ITurbulenceMode
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Transform(Vector512<float> noise) => noise;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Transform(Vector256<float> noise) => noise;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Transform(Vector128<float> noise) => noise;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector4 Transform(Vector4 noise) => noise;

        // Accumulated sums are guaranteed finite, so MinNative/MaxNative emit single native min/max instructions.

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Finalize(Vector512<float> sum)
        {
            Vector512<float> half = Vector512.Create(0.5F);
            Vector512<float> shifted = Vector512.MultiplyAddEstimate(sum, half, half);
            return Vector512.MinNative(Vector512.MaxNative(shifted, Vector512<float>.Zero), Vector512<float>.One);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Finalize(Vector256<float> sum)
        {
            Vector256<float> half = Vector256.Create(0.5F);
            Vector256<float> shifted = Vector256.MultiplyAddEstimate(sum, half, half);
            return Vector256.MinNative(Vector256.MaxNative(shifted, Vector256<float>.Zero), Vector256<float>.One);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Finalize(Vector128<float> sum)
        {
            Vector128<float> half = Vector128.Create(0.5F);
            Vector128<float> shifted = Vector128.MultiplyAddEstimate(sum, half, half);
            return Vector128.MinNative(Vector128.MaxNative(shifted, Vector128<float>.Zero), Vector128<float>.One);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector4 Finalize(Vector4 sum)
            => Vector4.Clamp(MultiplyAddScalar(sum, 0.5F, new Vector4(0.5F)), Vector4.Zero, Vector4.One);
    }

    /// <summary>
    /// Writes octave 0 directly without reading prior buffer contents.
    /// </summary>
    private readonly struct StoreFirst : IOctaveStore
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Write<TMode>(ref float sumFloatRef, nuint floatOffset, Vector512<float> noise, Vector512<float> invRatio)
            where TMode : struct, ITurbulenceMode
            => TMode.Transform(noise).StoreUnsafe(ref sumFloatRef, floatOffset);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Write<TMode>(ref float sumFloatRef, nuint floatOffset, Vector256<float> noise, Vector256<float> invRatio)
            where TMode : struct, ITurbulenceMode
            => TMode.Transform(noise).StoreUnsafe(ref sumFloatRef, floatOffset);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Write<TMode>(ref Vector128<float> target, Vector128<float> noise, Vector128<float> invRatio)
            where TMode : struct, ITurbulenceMode
            => target = TMode.Transform(noise);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Write<TMode>(ref Vector4 target, Vector4 noise, float invRatio)
            where TMode : struct, ITurbulenceMode
            => target = TMode.Transform(noise);
    }

    /// <summary>
    /// Writes and finalizes a single-octave run in one pass without reading prior buffer contents.
    /// </summary>
    private readonly struct StoreFirstAndFinalize : IOctaveStore
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Write<TMode>(ref float sumFloatRef, nuint floatOffset, Vector512<float> noise, Vector512<float> invRatio)
            where TMode : struct, ITurbulenceMode
            => TMode.Finalize(TMode.Transform(noise)).StoreUnsafe(ref sumFloatRef, floatOffset);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Write<TMode>(ref float sumFloatRef, nuint floatOffset, Vector256<float> noise, Vector256<float> invRatio)
            where TMode : struct, ITurbulenceMode
            => TMode.Finalize(TMode.Transform(noise)).StoreUnsafe(ref sumFloatRef, floatOffset);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Write<TMode>(ref Vector128<float> target, Vector128<float> noise, Vector128<float> invRatio)
            where TMode : struct, ITurbulenceMode
            => target = TMode.Finalize(TMode.Transform(noise));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Write<TMode>(ref Vector4 target, Vector4 noise, float invRatio)
            where TMode : struct, ITurbulenceMode
            => target = TMode.Finalize(TMode.Transform(noise));
    }

    /// <summary>
    /// Accumulates an intermediate octave into the row buffer with fused multiply-add.
    /// </summary>
    private readonly struct Accumulate : IOctaveStore
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Write<TMode>(ref float sumFloatRef, nuint floatOffset, Vector512<float> noise, Vector512<float> invRatio)
            where TMode : struct, ITurbulenceMode
        {
            Vector512<float> acc = Vector512.LoadUnsafe(ref sumFloatRef, floatOffset);
            Vector512.MultiplyAddEstimate(TMode.Transform(noise), invRatio, acc).StoreUnsafe(ref sumFloatRef, floatOffset);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Write<TMode>(ref float sumFloatRef, nuint floatOffset, Vector256<float> noise, Vector256<float> invRatio)
            where TMode : struct, ITurbulenceMode
        {
            Vector256<float> acc = Vector256.LoadUnsafe(ref sumFloatRef, floatOffset);
            Vector256.MultiplyAddEstimate(TMode.Transform(noise), invRatio, acc).StoreUnsafe(ref sumFloatRef, floatOffset);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Write<TMode>(ref Vector128<float> target, Vector128<float> noise, Vector128<float> invRatio)
            where TMode : struct, ITurbulenceMode
            => target = Vector128.MultiplyAddEstimate(TMode.Transform(noise), invRatio, target);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Write<TMode>(ref Vector4 target, Vector4 noise, float invRatio)
            where TMode : struct, ITurbulenceMode
            => target = MultiplyAddScalar(TMode.Transform(noise), invRatio, target);
    }

    /// <summary>
    /// Accumulates the final octave and clamps the result into <c>[0, 1]</c> in the same store.
    /// </summary>
    private readonly struct AccumulateAndFinalize : IOctaveStore
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Write<TMode>(ref float sumFloatRef, nuint floatOffset, Vector512<float> noise, Vector512<float> invRatio)
            where TMode : struct, ITurbulenceMode
        {
            Vector512<float> acc = Vector512.LoadUnsafe(ref sumFloatRef, floatOffset);
            Vector512<float> sum = Vector512.MultiplyAddEstimate(TMode.Transform(noise), invRatio, acc);
            TMode.Finalize(sum).StoreUnsafe(ref sumFloatRef, floatOffset);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Write<TMode>(ref float sumFloatRef, nuint floatOffset, Vector256<float> noise, Vector256<float> invRatio)
            where TMode : struct, ITurbulenceMode
        {
            Vector256<float> acc = Vector256.LoadUnsafe(ref sumFloatRef, floatOffset);
            Vector256<float> sum = Vector256.MultiplyAddEstimate(TMode.Transform(noise), invRatio, acc);
            TMode.Finalize(sum).StoreUnsafe(ref sumFloatRef, floatOffset);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Write<TMode>(ref Vector128<float> target, Vector128<float> noise, Vector128<float> invRatio)
            where TMode : struct, ITurbulenceMode
            => target = TMode.Finalize(Vector128.MultiplyAddEstimate(TMode.Transform(noise), invRatio, target));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Write<TMode>(ref Vector4 target, Vector4 noise, float invRatio)
            where TMode : struct, ITurbulenceMode
            => target = TMode.Finalize(MultiplyAddScalar(TMode.Transform(noise), invRatio, target));
    }
}
