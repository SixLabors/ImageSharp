// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using BenchmarkDotNet.Attributes;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

// ReSharper disable InconsistentNaming
namespace SixLabors.ImageSharp.Benchmarks.Bulk;

public abstract class FromVector4<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    protected IMemoryOwner<Vector4> Source { get; set; }

    protected IMemoryOwner<TPixel> Destination { get; set; }

    protected Configuration Configuration { get; } = Configuration.Default;

    // Short rows and rows with a remainder exercise the final SIMD and scalar steps.
    [Params(7, 16, 64, 67, 256, 2048)]
    public int Count { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        this.Destination = this.Configuration.MemoryAllocator.Allocate<TPixel>(this.Count);
        this.Source = this.Configuration.MemoryAllocator.Allocate<Vector4>(this.Count);
        Span<Vector4> source = this.Source.GetSpan();
        Vector4Factory.CreateVectors(this.Count).AsSpan().CopyTo(source);

        // Native input has the same alpha representation as the destination.
        if (TPixel.GetPixelTypeInfo().AlphaRepresentation == PixelAlphaRepresentation.Associated)
        {
            Numerics.Premultiply(source);
        }
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        this.Destination.Dispose();
        this.Source.Dispose();
    }

    // [Benchmark]
    public void PerElement()
    {
        ref Vector4 s = ref MemoryMarshal.GetReference(this.Source.GetSpan());
        ref TPixel d = ref MemoryMarshal.GetReference(this.Destination.GetSpan());
        for (nuint i = 0; i < (uint)this.Count; i++)
        {
            Unsafe.Add(ref d, i) = PixelOperations<TPixel>.Instance.FromVector4(this.Configuration, Unsafe.Add(ref s, i), PixelVectorRepresentation.Native);
        }
    }

    [Benchmark(Baseline = true)]
    public void PixelOperations_Base()
        => BasePixelOperations<TPixel>.Shared.FromVector4(
            this.Configuration,
            this.Source.GetSpan(),
            this.Destination.GetSpan(),
            PixelVectorRepresentation.Native);

    [Benchmark]
    public void PixelOperations_Specialized()
        => PixelOperations<TPixel>.Instance.FromVector4(
            this.Configuration,
            this.Source.GetSpan(),
            this.Destination.GetSpan(),
            PixelVectorRepresentation.Native);
}

[Config(typeof(Config.Short))]
public class FromVector4Rgba32 : FromVector4<Rgba32>
{
    /// <summary>
    /// Measures conversion from normalized components to bytes with the available hardware.
    /// </summary>
    [Benchmark]
    public void UseHwIntrinsics()
    {
        ReadOnlySpan<float> source = MemoryMarshal.Cast<Vector4, float>(this.Source.GetSpan());
        Span<byte> destination = MemoryMarshal.Cast<Rgba32, byte>(this.Destination.GetSpan());
        SimdUtils.NormalizedFloatToByteSaturate(source, destination);
    }

    private static ReadOnlySpan<byte> PermuteMaskDeinterleave8x32
        => [0, 0, 0, 0, 4, 0, 0, 0, 1, 0, 0, 0, 5, 0, 0, 0, 2, 0, 0, 0, 6, 0, 0, 0, 3, 0, 0, 0, 7, 0, 0, 0
    ];

    /// <summary>
    /// Packs groups of eight pixels with AVX2. The shared kernel handles the remaining pixels.
    /// </summary>
    [Benchmark]
    public void UseAvx2_Grouped()
    {
        Span<float> src = MemoryMarshal.Cast<Vector4, float>(this.Source.GetSpan());
        Span<byte> dest = MemoryMarshal.Cast<Rgba32, byte>(this.Destination.GetSpan());

        // Each group reads four vectors of eight components and stores 32 bytes.
        // Without AVX2 the shared kernel converts the whole row.
        int groups = Avx2.IsSupported ? dest.Length / Vector256<byte>.Count : 0;

        ref Vector256<float> sourceBase = ref Unsafe.As<float, Vector256<float>>(ref MemoryMarshal.GetReference(src));
        ref Vector256<byte> destBase = ref Unsafe.As<byte, Vector256<byte>>(ref MemoryMarshal.GetReference(dest));

        ref byte maskBase = ref MemoryMarshal.GetReference(PermuteMaskDeinterleave8x32);
        Vector256<int> mask = Unsafe.As<byte, Vector256<int>>(ref maskBase);

        Vector256<float> maxBytes = Vector256.Create(255f);

        for (int i = 0; i < groups; i++)
        {
            ref Vector256<float> s = ref Unsafe.Add(ref sourceBase, i * 4);

            Vector256<float> f0 = s;
            Vector256<float> f1 = Unsafe.Add(ref s, 1);
            Vector256<float> f2 = Unsafe.Add(ref s, 2);
            Vector256<float> f3 = Unsafe.Add(ref s, 3);

            f0 = Avx.Multiply(maxBytes, f0);
            f1 = Avx.Multiply(maxBytes, f1);
            f2 = Avx.Multiply(maxBytes, f2);
            f3 = Avx.Multiply(maxBytes, f3);

            Vector256<int> w0 = Avx.ConvertToVector256Int32(f0);
            Vector256<int> w1 = Avx.ConvertToVector256Int32(f1);
            Vector256<int> w2 = Avx.ConvertToVector256Int32(f2);
            Vector256<int> w3 = Avx.ConvertToVector256Int32(f3);

            Vector256<short> u0 = Avx2.PackSignedSaturate(w0, w1);
            Vector256<short> u1 = Avx2.PackSignedSaturate(w2, w3);
            Vector256<byte> b = Avx2.PackUnsignedSaturate(u0, u1);
            b = Avx2.PermuteVar8x32(b.AsInt32(), mask).AsByte();

            Unsafe.Add(ref destBase, i) = b;
        }

        int offset = groups * Vector256<byte>.Count;
        if (offset < dest.Length)
        {
            SimdUtils.NormalizedFloatToByteSaturate(src[offset..], dest[offset..]);
        }
    }

    /* Results 17.12.2026
    BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10253)
    AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    .NET SDK 11.0.101
      [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4
      Job-QJIJER : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4

    Arguments=/p:DebugType=portable  IterationCount=5  IterationTime=150ms
    LaunchCount=1  WarmupCount=3

    | Method                      | Count | Mean         | Error         | StdDev      | Ratio | RatioSD | Allocated | Alloc Ratio |
    |---------------------------- |------ |-------------:|--------------:|------------:|------:|--------:|----------:|------------:|
    | PixelOperations_Base        | 7     |    10.382 ns |     0.5466 ns |   0.1420 ns |  1.00 |    0.02 |         - |          NA |
    | PixelOperations_Specialized | 7     |    21.743 ns |     1.3709 ns |   0.2121 ns |  2.09 |    0.03 |         - |          NA |
    | UseHwIntrinsics             | 7     |    12.485 ns |     3.4692 ns |   0.9009 ns |  1.20 |    0.08 |         - |          NA |
    | UseAvx2_Grouped             | 7     |    13.794 ns |     8.8678 ns |   2.3029 ns |  1.33 |    0.20 |         - |          NA |
    |                             |       |              |               |             |       |         |           |             |
    | PixelOperations_Base        | 16    |    22.908 ns |    10.1582 ns |   2.6381 ns |  1.01 |    0.16 |         - |          NA |
    | PixelOperations_Specialized | 16    |    13.064 ns |     2.2320 ns |   0.5796 ns |  0.58 |    0.08 |         - |          NA |
    | UseHwIntrinsics             | 16    |     7.949 ns |     2.0990 ns |   0.5451 ns |  0.35 |    0.05 |         - |          NA |
    | UseAvx2_Grouped             | 16    |     5.048 ns |     0.1413 ns |   0.0219 ns |  0.22 |    0.03 |         - |          NA |
    |                             |       |              |               |             |       |         |           |             |
    | PixelOperations_Base        | 64    |    67.196 ns |     9.3813 ns |   2.4363 ns |  1.00 |    0.05 |         - |          NA |
    | PixelOperations_Specialized | 64    |    20.841 ns |     4.2025 ns |   1.0914 ns |  0.31 |    0.02 |         - |          NA |
    | UseHwIntrinsics             | 64    |    11.153 ns |     1.4646 ns |   0.2267 ns |  0.17 |    0.01 |         - |          NA |
    | UseAvx2_Grouped             | 64    |    12.998 ns |     0.9611 ns |   0.1487 ns |  0.19 |    0.01 |         - |          NA |
    |                             |       |              |               |             |       |         |           |             |
    | PixelOperations_Base        | 67    |    69.889 ns |     8.1119 ns |   2.1066 ns |  1.00 |    0.04 |         - |          NA |
    | PixelOperations_Specialized | 67    |    24.776 ns |     4.2258 ns |   1.0974 ns |  0.35 |    0.02 |         - |          NA |
    | UseHwIntrinsics             | 67    |    14.325 ns |     1.5866 ns |   0.4120 ns |  0.21 |    0.01 |         - |          NA |
    | UseAvx2_Grouped             | 67    |    14.630 ns |     4.0712 ns |   1.0573 ns |  0.21 |    0.01 |         - |          NA |
    |                             |       |              |               |             |       |         |           |             |
    | PixelOperations_Base        | 256   |   271.076 ns |    65.8753 ns |  17.1076 ns |  1.00 |    0.08 |         - |          NA |
    | PixelOperations_Specialized | 256   |    66.577 ns |     7.9462 ns |   2.0636 ns |  0.25 |    0.02 |         - |          NA |
    | UseHwIntrinsics             | 256   |    45.104 ns |     4.1702 ns |   1.0830 ns |  0.17 |    0.01 |         - |          NA |
    | UseAvx2_Grouped             | 256   |    29.108 ns |     4.6700 ns |   1.2128 ns |  0.11 |    0.01 |         - |          NA |
    |                             |       |              |               |             |       |         |           |             |
    | PixelOperations_Base        | 2048  | 2,471.942 ns | 1,625.4204 ns | 422.1165 ns |  1.02 |    0.22 |         - |          NA |
    | PixelOperations_Specialized | 2048  |   451.542 ns |    58.2260 ns |  15.1211 ns |  0.19 |    0.03 |         - |          NA |
    | UseHwIntrinsics             | 2048  |   302.104 ns |    26.7213 ns |   4.1352 ns |  0.12 |    0.02 |         - |          NA |
    | UseAvx2_Grouped             | 2048  |   218.339 ns |    16.8549 ns |   2.6083 ns |  0.09 |    0.01 |         - |          NA |
    */
}

/// <summary>
/// Measures bulk conversion from <see cref="Vector4"/> values to premultiplied <see cref="Bgra32P"/> pixels.
/// </summary>
[Config(typeof(Config.Analysis))]
public class FromVector4Bgra32P : FromVector4<Bgra32P>
{
    /* Results 17.12.2026
    BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10253)
    AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    .NET SDK 11.0.101
      [Host]   : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4
      ShortRun : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4

    Job=ShortRun  Arguments=/p:DebugType=portable  IterationCount=5
    IterationTime=150ms  LaunchCount=1  WarmupCount=3

    | Method                      | Count | Mean        | Error        | StdDev     | Ratio | RatioSD | Code Size | Allocated | Alloc Ratio |
    |---------------------------- |------ |------------:|-------------:|-----------:|------:|--------:|----------:|----------:|------------:|
    | PixelOperations_Base        | 7     |    21.88 ns |     8.013 ns |   1.240 ns |  1.00 |    0.07 |   1,266 B |         - |          NA |
    | PixelOperations_Specialized | 7     |    24.77 ns |     7.529 ns |   1.955 ns |  1.13 |    0.10 |   1,580 B |         - |          NA |
    |                             |       |             |              |            |       |         |           |           |             |
    | PixelOperations_Base        | 16    |    46.35 ns |     8.568 ns |   2.225 ns |  1.00 |    0.06 |   1,266 B |         - |          NA |
    | PixelOperations_Specialized | 16    |    17.57 ns |     9.387 ns |   1.453 ns |  0.38 |    0.03 |   1,580 B |         - |          NA |
    |                             |       |             |              |            |       |         |           |           |             |
    | PixelOperations_Base        | 64    |   193.56 ns |    34.074 ns |   8.849 ns |  1.00 |    0.06 |   1,266 B |         - |          NA |
    | PixelOperations_Specialized | 64    |    61.51 ns |    16.369 ns |   4.251 ns |  0.32 |    0.02 |   1,581 B |         - |          NA |
    |                             |       |             |              |            |       |         |           |           |             |
    | PixelOperations_Base        | 67    |   207.46 ns |    41.082 ns |  10.669 ns |  1.00 |    0.07 |   1,266 B |         - |          NA |
    | PixelOperations_Specialized | 67    |    65.27 ns |    13.632 ns |   2.110 ns |  0.32 |    0.02 |   1,581 B |         - |          NA |
    |                             |       |             |              |            |       |         |           |           |             |
    | PixelOperations_Base        | 256   |   808.42 ns |   336.093 ns |  52.011 ns |  1.00 |    0.08 |   1,266 B |         - |          NA |
    | PixelOperations_Specialized | 256   |   240.23 ns |   146.683 ns |  38.093 ns |  0.30 |    0.05 |   1,581 B |         - |          NA |
    |                             |       |             |              |            |       |         |           |           |             |
    | PixelOperations_Base        | 2048  | 6,151.14 ns | 1,028.846 ns | 267.188 ns |  1.00 |    0.06 |   1,266 B |         - |          NA |
    | PixelOperations_Specialized | 2048  | 1,672.18 ns |   377.225 ns |  58.376 ns |  0.27 |    0.01 |   1,581 B |         - |          NA |
    */
}
