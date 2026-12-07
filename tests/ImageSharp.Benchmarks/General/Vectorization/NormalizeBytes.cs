// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using BenchmarkDotNet.Attributes;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp.Benchmarks.General.Vectorization;

/// <summary>
/// Compares two ways to compute <c>byte / 255F</c> in the main loop of <c>SimdUtils.HwIntrinsics.ByteToNormalizedFloat</c>:
/// a vector division, and a multiply by a two-part reciprocal with FMA. Both methods use the loads, widens and stores of
/// that loop at the widest accelerated width. Only the arithmetic is different.
/// </summary>
[Config(typeof(Config.Short))]
public class NormalizeBytes
{
    private byte[] source;

    private float[] destination;

    /// <summary>
    /// Gets or sets the number of bytes. Each value is a multiple of 64, so only the main loop runs.
    /// </summary>
    [Params(64, 1024, 16384)]
    public int Count { get; set; }

    /// <summary>
    /// Fills the source with random bytes.
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        this.source = new byte[this.Count];
        this.destination = new float[this.Count];
        new Random(42).NextBytes(this.source);
    }

    /// <summary>
    /// Divides each float by 255.
    /// </summary>
    [Benchmark(Baseline = true)]
    public void Divide() => Convert<DivideOperator>(this.source, this.destination);

    /// <summary>
    /// Multiplies each float by the two-part reciprocal of 255 with one multiply and one FMA.
    /// </summary>
    [Benchmark]
    public void ReciprocalFma() => Convert<ReciprocalFmaOperator>(this.source, this.destination);

    /// <summary>
    /// Converts bytes to normalized floats with the main loop of <c>SimdUtils.HwIntrinsics.ByteToNormalizedFloat</c>.
    /// </summary>
    /// <typeparam name="TOperator">The arithmetic that maps a widened byte to <c>byte / 255F</c>.</typeparam>
    /// <param name="source">The source bytes. The length is a multiple of 64.</param>
    /// <param name="destination">The destination floats.</param>
    private static void Convert<TOperator>(ReadOnlySpan<byte> source, Span<float> destination)
        where TOperator : struct, INormalizeOperator
    {
        ref byte sourceBase = ref MemoryMarshal.GetReference(source);
        ref float destinationBase = ref MemoryMarshal.GetReference(destination);

        if (Vector512.IsHardwareAccelerated)
        {
            for (nuint i = 0; i < (uint)source.Length; i += (uint)Vector512<byte>.Count)
            {
                // Each 16-byte group widens to sixteen 32-bit lanes. All four loads come before the stores, as in production.
                Vector512<float> f0 = Vector512.ConvertToSingle(Vector512_.Widen(Vector128.LoadUnsafe(ref sourceBase, i)));
                Vector512<float> f1 = Vector512.ConvertToSingle(Vector512_.Widen(Vector128.LoadUnsafe(ref sourceBase, i + 16)));
                Vector512<float> f2 = Vector512.ConvertToSingle(Vector512_.Widen(Vector128.LoadUnsafe(ref sourceBase, i + 32)));
                Vector512<float> f3 = Vector512.ConvertToSingle(Vector512_.Widen(Vector128.LoadUnsafe(ref sourceBase, i + 48)));

                TOperator.Apply(f0).StoreUnsafe(ref destinationBase, i);
                TOperator.Apply(f1).StoreUnsafe(ref destinationBase, i + 16);
                TOperator.Apply(f2).StoreUnsafe(ref destinationBase, i + 32);
                TOperator.Apply(f3).StoreUnsafe(ref destinationBase, i + 48);
            }
        }
        else if (Vector256.IsHardwareAccelerated)
        {
            for (nuint i = 0; i < (uint)source.Length; i += (uint)Vector256<byte>.Count)
            {
                // Each 8-byte group widens to eight 32-bit lanes. All four loads come before the stores, as in production.
                Vector256<float> f0 = Vector256.ConvertToSingle(Vector256_.Widen(Vector64.LoadUnsafe(ref sourceBase, i)));
                Vector256<float> f1 = Vector256.ConvertToSingle(Vector256_.Widen(Vector64.LoadUnsafe(ref sourceBase, i + 8)));
                Vector256<float> f2 = Vector256.ConvertToSingle(Vector256_.Widen(Vector64.LoadUnsafe(ref sourceBase, i + 16)));
                Vector256<float> f3 = Vector256.ConvertToSingle(Vector256_.Widen(Vector64.LoadUnsafe(ref sourceBase, i + 24)));

                TOperator.Apply(f0).StoreUnsafe(ref destinationBase, i);
                TOperator.Apply(f1).StoreUnsafe(ref destinationBase, i + 8);
                TOperator.Apply(f2).StoreUnsafe(ref destinationBase, i + 16);
                TOperator.Apply(f3).StoreUnsafe(ref destinationBase, i + 24);
            }
        }
        else
        {
            for (nuint i = 0; i < (uint)source.Length; i += (uint)Vector128<byte>.Count)
            {
                // The 16 bytes widen to four vectors of four 32-bit lanes.
                Vector128_.Widen(
                    Vector128.LoadUnsafe(ref sourceBase, i),
                    out Vector128<int> i0,
                    out Vector128<int> i1,
                    out Vector128<int> i2,
                    out Vector128<int> i3);

                TOperator.Apply(Vector128.ConvertToSingle(i0)).StoreUnsafe(ref destinationBase, i);
                TOperator.Apply(Vector128.ConvertToSingle(i1)).StoreUnsafe(ref destinationBase, i + 4);
                TOperator.Apply(Vector128.ConvertToSingle(i2)).StoreUnsafe(ref destinationBase, i + 8);
                TOperator.Apply(Vector128.ConvertToSingle(i3)).StoreUnsafe(ref destinationBase, i + 12);
            }
        }
    }

    /// <summary>
    /// Maps floats that hold byte values to <c>byte / 255F</c>.
    /// </summary>
    private interface INormalizeOperator
    {
        /// <summary>
        /// Maps each lane to the lane divided by 255.
        /// </summary>
        /// <param name="value">The byte values as floats.</param>
        /// <returns>The normalized values.</returns>
        public static abstract Vector512<float> Apply(Vector512<float> value);

        /// <inheritdoc cref="Apply(Vector512{float})"/>
        public static abstract Vector256<float> Apply(Vector256<float> value);

        /// <inheritdoc cref="Apply(Vector512{float})"/>
        public static abstract Vector128<float> Apply(Vector128<float> value);
    }

    /// <summary>
    /// Divides by 255 with a vector division.
    /// </summary>
    private readonly struct DivideOperator : INormalizeOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Apply(Vector512<float> value) => value / Vector512.Create((float)byte.MaxValue);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Apply(Vector256<float> value) => value / Vector256.Create((float)byte.MaxValue);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Apply(Vector128<float> value) => value / Vector128.Create((float)byte.MaxValue);
    }

    /// <summary>
    /// Multiplies by 1 / 255 as a high float part and a low float part: <c>FusedMultiplyAdd(x, high, x * low)</c>.
    /// This is the arithmetic of <c>SimdUtils.HwIntrinsics.ByteToNormalizedFloat</c> on main.
    /// </summary>
    private readonly struct ReciprocalFmaOperator : INormalizeOperator
    {
        private const double Reciprocal = 1D / byte.MaxValue;
        private const float High = (float)Reciprocal;
        private const float Low = (float)(Reciprocal - High);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Apply(Vector512<float> value)
            => Vector512.FusedMultiplyAdd(value, Vector512.Create(High), value * Vector512.Create(Low));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Apply(Vector256<float> value)
            => Vector256.FusedMultiplyAdd(value, Vector256.Create(High), value * Vector256.Create(Low));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Apply(Vector128<float> value)
            => Vector128.FusedMultiplyAdd(value, Vector128.Create(High), value * Vector128.Create(Low));
    }

    /* Results 07.12.2026
    BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10075)
    AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    .NET SDK 11.0.100
      [Host]     : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4
      Job-RCQXAA : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4

    Arguments=/p:DebugType=portable  IterationCount=3  LaunchCount=1
    WarmupCount=3

    | Method        | Count | Mean        | Error       | StdDev     | Ratio | RatioSD | Allocated | Alloc Ratio |
    |-------------- |------ |------------:|------------:|-----------:|------:|--------:|----------:|------------:|
    | Divide        | 64    |   1.0533 ns |   0.1320 ns |  0.0072 ns |  1.00 |    0.01 |         - |          NA |
    | ReciprocalFma | 64    |   0.9832 ns |   0.1589 ns |  0.0087 ns |  0.93 |    0.01 |         - |          NA |
    |               |       |             |             |            |       |         |           |             |
    | Divide        | 1024  |  30.8469 ns |   1.6919 ns |  0.0927 ns |  1.00 |    0.00 |         - |          NA |
    | ReciprocalFma | 1024  |  18.9123 ns |   1.7574 ns |  0.0963 ns |  0.61 |    0.00 |         - |          NA |
    |               |       |             |             |            |       |         |           |             |
    | Divide        | 16384 | 512.4690 ns |  28.4389 ns |  1.5588 ns |  1.00 |    0.00 |         - |          NA |
    | ReciprocalFma | 16384 | 370.7148 ns | 238.2979 ns | 13.0619 ns |  0.72 |    0.02 |         - |          NA |
    */
}
