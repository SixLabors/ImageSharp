// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using BenchmarkDotNet.Attributes;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp.Benchmarks.Codecs.Jpeg;

/// <summary>
/// Compares two ways to compute <c>(maximum - c) / maximum</c> in the vector loops of
/// <c>JpegColorConverter&lt;CmykOperator&gt;.UnpackProfileComponents</c>: a vector division, and a multiply by a two-part
/// reciprocal with FMA. Both methods use the loads and interleaved stores of that loop at the widest accelerated width.
/// Only the arithmetic is different.
/// </summary>
[Config(typeof(Config.Short))]
public class JpegProfileNormalization
{
    private const float Maximum = 255F;

    private float[] c0;

    private float[] c1;

    private float[] c2;

    private float[] c3;

    private float[] destination;

    /// <summary>
    /// Gets or sets the number of pixels in the row. Each value is a multiple of 16, so only the vector loop runs.
    /// </summary>
    [Params(64, 1024, 4096)]
    public int Count { get; set; }

    /// <summary>
    /// Fills the four component planes with random 8-bit IDCT samples. The samples are not integers.
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        Random random = new(42);
        this.c0 = CreatePlane(random, this.Count);
        this.c1 = CreatePlane(random, this.Count);
        this.c2 = CreatePlane(random, this.Count);
        this.c3 = CreatePlane(random, this.Count);
        this.destination = new float[this.Count * 4];
    }

    /// <summary>
    /// Divides each inverted sample by the maximum.
    /// </summary>
    [Benchmark(Baseline = true)]
    public void Divide() => this.Unpack<DivideOperator>();

    /// <summary>
    /// Multiplies each inverted sample by the two-part reciprocal of the maximum with one multiply and one FMA.
    /// </summary>
    [Benchmark]
    public void ReciprocalFma() => this.Unpack<ReciprocalFmaOperator>();

    /// <summary>
    /// Creates one component plane of samples in [0, 255].
    /// </summary>
    /// <param name="random">The seeded random source.</param>
    /// <param name="count">The number of samples.</param>
    /// <returns>The plane.</returns>
    private static float[] CreatePlane(Random random, int count)
    {
        float[] plane = new float[count];
        for (int i = 0; i < plane.Length; i++)
        {
            plane[i] = (float)random.NextDouble() * Maximum;
        }

        return plane;
    }

    /// <summary>
    /// Converts the four planes to normalized CMYK tuples with the vector loops of
    /// <c>JpegColorConverter&lt;CmykOperator&gt;.UnpackProfileComponents</c>.
    /// </summary>
    /// <typeparam name="TOperator">The arithmetic that maps a sample to <c>(maximum - c) / maximum</c>.</typeparam>
    private void Unpack<TOperator>()
        where TOperator : struct, INormalizeOperator
    {
        ref float c0 = ref MemoryMarshal.GetArrayDataReference(this.c0);
        ref float c1 = ref MemoryMarshal.GetArrayDataReference(this.c1);
        ref float c2 = ref MemoryMarshal.GetArrayDataReference(this.c2);
        ref float c3 = ref MemoryMarshal.GetArrayDataReference(this.c3);
        ref float packed = ref MemoryMarshal.GetArrayDataReference(this.destination);
        nuint count = (uint)this.Count;

        if (Vector512.IsHardwareAccelerated)
        {
            for (nuint i = 0; i < count; i += (uint)Vector512<float>.Count)
            {
                Vector512<float> x = TOperator.Apply(Vector512.LoadUnsafe(ref c0, i));
                Vector512<float> y = TOperator.Apply(Vector512.LoadUnsafe(ref c1, i));
                Vector512<float> z = TOperator.Apply(Vector512.LoadUnsafe(ref c2, i));
                Vector512<float> k = TOperator.Apply(Vector512.LoadUnsafe(ref c3, i));
                SimdUtils.Interleave4(x, y, z, k, ref Unsafe.Add(ref packed, i * 4));
            }
        }
        else if (Vector256.IsHardwareAccelerated)
        {
            for (nuint i = 0; i < count; i += (uint)Vector256<float>.Count)
            {
                Vector256<float> x = TOperator.Apply(Vector256.LoadUnsafe(ref c0, i));
                Vector256<float> y = TOperator.Apply(Vector256.LoadUnsafe(ref c1, i));
                Vector256<float> z = TOperator.Apply(Vector256.LoadUnsafe(ref c2, i));
                Vector256<float> k = TOperator.Apply(Vector256.LoadUnsafe(ref c3, i));
                SimdUtils.Interleave4(x, y, z, k, ref Unsafe.Add(ref packed, i * 4));
            }
        }
        else
        {
            for (nuint i = 0; i < count; i += (uint)Vector128<float>.Count)
            {
                Vector128<float> x = TOperator.Apply(Vector128.LoadUnsafe(ref c0, i));
                Vector128<float> y = TOperator.Apply(Vector128.LoadUnsafe(ref c1, i));
                Vector128<float> z = TOperator.Apply(Vector128.LoadUnsafe(ref c2, i));
                Vector128<float> k = TOperator.Apply(Vector128.LoadUnsafe(ref c3, i));

                // The production loop transposes the four component registers into four pixels, then stores them in sequence.
                SimdUtils.Transpose4(
                    x,
                    y,
                    z,
                    k,
                    out Vector128<float> pixel0,
                    out Vector128<float> pixel1,
                    out Vector128<float> pixel2,
                    out Vector128<float> pixel3);

                nuint offset = i * 4;
                pixel0.StoreUnsafe(ref packed, offset);
                pixel1.StoreUnsafe(ref packed, offset + 4);
                pixel2.StoreUnsafe(ref packed, offset + 8);
                pixel3.StoreUnsafe(ref packed, offset + 12);
            }
        }
    }

    /// <summary>
    /// Maps inverted CMYK samples to <c>(maximum - c) / maximum</c>.
    /// </summary>
    private interface INormalizeOperator
    {
        /// <summary>
        /// Maps each lane to the maximum minus the lane, divided by the maximum.
        /// </summary>
        /// <param name="value">The samples.</param>
        /// <returns>The normalized values.</returns>
        public static abstract Vector512<float> Apply(Vector512<float> value);

        /// <inheritdoc cref="Apply(Vector512{float})"/>
        public static abstract Vector256<float> Apply(Vector256<float> value);

        /// <inheritdoc cref="Apply(Vector512{float})"/>
        public static abstract Vector128<float> Apply(Vector128<float> value);
    }

    /// <summary>
    /// Divides by the maximum with a vector division. This operator uses the arithmetic of <c>CmykOperator</c> on main.
    /// </summary>
    private readonly struct DivideOperator : INormalizeOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Apply(Vector512<float> value)
            => (Vector512.Create(Maximum) - value) / Vector512.Create(Maximum);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Apply(Vector256<float> value)
            => (Vector256.Create(Maximum) - value) / Vector256.Create(Maximum);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Apply(Vector128<float> value)
            => (Vector128.Create(Maximum) - value) / Vector128.Create(Maximum);
    }

    /// <summary>
    /// Divides by 255 with <c>DivideByReciprocalParts</c>, which uses the two-part reciprocal and one FMA.
    /// This operator uses the arithmetic of <c>CmykOperator</c> on this branch.
    /// </summary>
    private readonly struct ReciprocalFmaOperator : INormalizeOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Apply(Vector512<float> value)
            => Vector512_.DivideByReciprocalParts(
                Vector512.Create(Maximum) - value,
                Vector512.Create(Numerics.ByteReciprocalHigh),
                Vector512.Create(Numerics.ByteReciprocalLow));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Apply(Vector256<float> value)
            => Vector256_.DivideByReciprocalParts(
                Vector256.Create(Maximum) - value,
                Vector256.Create(Maximum),
                Vector256.Create(Numerics.ByteReciprocalHigh),
                Vector256.Create(Numerics.ByteReciprocalLow));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Apply(Vector128<float> value)
            => Vector128_.DivideByReciprocalParts(
                Vector128.Create(Maximum) - value,
                Vector128.Create(Maximum),
                Vector128.Create(Numerics.ByteReciprocalHigh),
                Vector128.Create(Numerics.ByteReciprocalLow));
    }

    /* Results 07.12.2026
    BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10075)
    AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    .NET SDK 11.0.100
      [Host]     : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4
      Job-RCQXAA : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4

    Arguments=/p:DebugType=portable  IterationCount=3  LaunchCount=1
    WarmupCount=3

    | Method        | Count | Mean       | Error     | StdDev    | Ratio | Allocated | Alloc Ratio |
    |-------------- |------ |-----------:|----------:|----------:|------:|----------:|------------:|
    | Divide        | 64    |   8.757 ns |  1.275 ns | 0.0699 ns |  1.00 |         - |          NA |
    | ReciprocalFma | 64    |   9.431 ns |  1.314 ns | 0.0720 ns |  1.08 |         - |          NA |
    |               |       |            |           |           |       |           |             |
    | Divide        | 1024  | 151.252 ns |  1.733 ns | 0.0950 ns |  1.00 |         - |          NA |
    | ReciprocalFma | 1024  | 123.705 ns | 11.299 ns | 0.6194 ns |  0.82 |         - |          NA |
    |               |       |            |           |           |       |           |             |
    | Divide        | 4096  | 606.594 ns |  2.239 ns | 0.1227 ns |  1.00 |         - |          NA |
    | ReciprocalFma | 4096  | 586.843 ns | 54.164 ns | 2.9689 ns |  0.97 |         - |          NA |

    256-bit vectors:

      Job-DNFSQS : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4

    EnvironmentVariables=DOTNET_EnableAVX512F=0  Arguments=/p:DebugType=portable  IterationCount=3
    LaunchCount=1  WarmupCount=3

    | Method        | Count | Mean       | Error      | StdDev    | Ratio | Allocated | Alloc Ratio |
    |-------------- |------ |-----------:|-----------:|----------:|------:|----------:|------------:|
    | Divide        | 64    |   8.863 ns |  0.1367 ns | 0.0075 ns |  1.00 |         - |          NA |
    | ReciprocalFma | 64    |   9.451 ns |  0.2609 ns | 0.0143 ns |  1.07 |         - |          NA |
    |               |       |            |            |           |       |           |             |
    | Divide        | 1024  | 151.873 ns |  3.4050 ns | 0.1866 ns |  1.00 |         - |          NA |
    | ReciprocalFma | 1024  | 131.179 ns | 21.3073 ns | 1.1679 ns |  0.86 |         - |          NA |
    |               |       |            |            |           |       |           |             |
    | Divide        | 4096  | 630.336 ns | 37.9806 ns | 2.0818 ns |  1.00 |         - |          NA |
    | ReciprocalFma | 4096  | 610.335 ns | 34.6690 ns | 1.9003 ns |  0.97 |         - |          NA |

    128-bit vectors without FMA. The host ran with DOTNET_EnableAVX=0 and --inProcess. With DOTNET_EnableAVX=0, the
    build of the out-of-process job did not complete in 600 s. Without a hardware FMA, ReciprocalFma divides:

      [Host]     : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v2
      Job-JWQWGO : InProcessEmitToolchain

    | Method        | Count | Mean        | Error    | StdDev   | Ratio | Allocated | Alloc Ratio |
    |-------------- |------ |------------:|---------:|---------:|------:|----------:|------------:|
    | Divide        | 64    |    30.39 ns | 0.049 ns | 0.043 ns |  1.00 |         - |          NA |
    | ReciprocalFma | 64    |    30.37 ns | 0.035 ns | 0.031 ns |  1.00 |         - |          NA |
    |               |       |             |          |          |       |           |             |
    | Divide        | 1024  |   514.08 ns | 0.851 ns | 0.796 ns |  1.00 |         - |          NA |
    | ReciprocalFma | 1024  |   510.95 ns | 0.701 ns | 0.655 ns |  0.99 |         - |          NA |
    |               |       |             |          |          |       |           |             |
    | Divide        | 4096  | 2,052.61 ns | 4.659 ns | 4.130 ns |  1.00 |         - |          NA |
    | ReciprocalFma | 4096  | 2,049.12 ns | 1.679 ns | 1.488 ns |  1.00 |         - |          NA |
    */
}
