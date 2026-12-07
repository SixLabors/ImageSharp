// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BenchmarkDotNet.Attributes;

using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Benchmarks.Bulk;

[Config(typeof(Config.Short))]
public class ToVector4_Rgba32 : ToVector4<Rgba32>
{
    [Benchmark]
    public void PixelOperations_Base()
        => new PixelOperations<Rgba32>().ToVector4(
            this.Configuration,
            this.Source.GetSpan(),
            this.Destination.GetSpan());

    [Benchmark]
    public void HwIntrinsics()
    {
        Span<byte> sBytes = MemoryMarshal.Cast<Rgba32, byte>(this.Source.GetSpan());
        Span<float> dFloats = MemoryMarshal.Cast<Vector4, float>(this.Destination.GetSpan());

        SimdUtils.HwIntrinsics.ByteToNormalizedFloat(sBytes, dFloats);
    }

    // [Benchmark]
    public void ExtendedIntrinsics_BulkConvertByteToNormalizedFloat_2Loops()
    {
        Span<byte> sBytes = MemoryMarshal.Cast<Rgba32, byte>(this.Source.GetSpan());
        Span<float> dFloats = MemoryMarshal.Cast<Vector4, float>(this.Destination.GetSpan());

        nuint n = (uint)dFloats.Length / (uint)Vector<byte>.Count;

        ref Vector<byte> sourceBase = ref Unsafe.As<byte, Vector<byte>>(ref MemoryMarshal.GetReference((ReadOnlySpan<byte>)sBytes));
        ref Vector<float> destBase = ref Unsafe.As<float, Vector<float>>(ref MemoryMarshal.GetReference(dFloats));
        ref Vector<uint> destBaseU = ref Unsafe.As<Vector<float>, Vector<uint>>(ref destBase);

        for (nuint i = 0; i < n; i++)
        {
            Vector<byte> b = Unsafe.Add(ref sourceBase, i);

            Vector.Widen(b, out Vector<ushort> s0, out Vector<ushort> s1);
            Vector.Widen(s0, out Vector<uint> w0, out Vector<uint> w1);
            Vector.Widen(s1, out Vector<uint> w2, out Vector<uint> w3);

            ref Vector<uint> d = ref Unsafe.Add(ref destBaseU, i * 4);
            d = w0;
            Unsafe.Add(ref d, 1) = w1;
            Unsafe.Add(ref d, 2) = w2;
            Unsafe.Add(ref d, 3) = w3;
        }

        n = (uint)(dFloats.Length / Vector<float>.Count);
        Vector<float> scale = new(1f / 255f);

        for (nuint i = 0; i < n; i++)
        {
            ref Vector<float> dRef = ref Unsafe.Add(ref destBase, i);

            Vector<int> du = Vector.AsVectorInt32(dRef);
            Vector<float> v = Vector.ConvertToSingle(du);
            v *= scale;

            dRef = v;
        }
    }

    // [Benchmark]
    public void ExtendedIntrinsics_BulkConvertByteToNormalizedFloat_ConvertInSameLoop()
    {
        Span<byte> sBytes = MemoryMarshal.Cast<Rgba32, byte>(this.Source.GetSpan());
        Span<float> dFloats = MemoryMarshal.Cast<Vector4, float>(this.Destination.GetSpan());

        nuint n = (uint)dFloats.Length / (uint)Vector<byte>.Count;

        ref Vector<byte> sourceBase = ref Unsafe.As<byte, Vector<byte>>(ref MemoryMarshal.GetReference((ReadOnlySpan<byte>)sBytes));
        ref Vector<float> destBase = ref Unsafe.As<float, Vector<float>>(ref MemoryMarshal.GetReference(dFloats));
        Vector<float> scale = new(1f / 255f);

        for (nuint i = 0; i < n; i++)
        {
            Vector<byte> b = Unsafe.Add(ref sourceBase, i);

            Vector.Widen(b, out Vector<ushort> s0, out Vector<ushort> s1);
            Vector.Widen(s0, out Vector<uint> w0, out Vector<uint> w1);
            Vector.Widen(s1, out Vector<uint> w2, out Vector<uint> w3);

            Vector<float> f0 = ConvertToNormalizedSingle(w0, scale);
            Vector<float> f1 = ConvertToNormalizedSingle(w1, scale);
            Vector<float> f2 = ConvertToNormalizedSingle(w2, scale);
            Vector<float> f3 = ConvertToNormalizedSingle(w3, scale);

            ref Vector<float> d = ref Unsafe.Add(ref destBase, i * 4);
            d = f0;
            Unsafe.Add(ref d, 1) = f1;
            Unsafe.Add(ref d, 2) = f2;
            Unsafe.Add(ref d, 3) = f3;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector<float> ConvertToNormalizedSingle(Vector<uint> u, Vector<float> scale)
    {
        Vector<int> vi = Vector.AsVectorInt32(u);
        Vector<float> v = Vector.ConvertToSingle(vi);
        v *= scale;
        return v;
    }

    /*RESULTS (2018 October):

                          Method | Runtime | Count |        Mean |        Error |      StdDev | Scaled | ScaledSD |  Gen 0 | Allocated |
    ---------------------------- |-------- |------ |------------:|-------------:|------------:|-------:|---------:|-------:|----------:|
           FallbackIntrinsics128 |     Clr |    64 |   287.62 ns |     6.026 ns |   0.3405 ns |   1.19 |     0.00 |      - |       0 B |
              BasicIntrinsics256 |     Clr |    64 |   240.83 ns |    10.585 ns |   0.5981 ns |   1.00 |     0.00 |      - |       0 B |
              ExtendedIntrinsics |     Clr |    64 |   168.28 ns |    11.478 ns |   0.6485 ns |   0.70 |     0.00 |      - |       0 B |
            PixelOperations_Base |     Clr |    64 |   334.08 ns |    38.048 ns |   2.1498 ns |   1.39 |     0.01 | 0.0072 |      24 B |
     PixelOperations_Specialized |     Clr |    64 |   255.41 ns |    10.939 ns |   0.6181 ns |   1.06 |     0.00 |      - |       0 B | <--- ceremonial overhead has been minimized!
                                 |         |       |             |              |             |        |          |        |           |
           FallbackIntrinsics128 |    Core |    64 |   183.29 ns |     8.931 ns |   0.5046 ns |   1.32 |     0.00 |      - |       0 B |
              BasicIntrinsics256 |    Core |    64 |   139.18 ns |     7.633 ns |   0.4313 ns |   1.00 |     0.00 |      - |       0 B |
              ExtendedIntrinsics |    Core |    64 |    66.29 ns |    16.366 ns |   0.9247 ns |   0.48 |     0.01 |      - |       0 B |
            PixelOperations_Base |    Core |    64 |   257.75 ns |    16.959 ns |   0.9582 ns |   1.85 |     0.01 | 0.0072 |      24 B |
     PixelOperations_Specialized |    Core |    64 |    90.14 ns |     9.955 ns |   0.5625 ns |   0.65 |     0.00 |      - |       0 B |
                                 |         |       |             |              |             |        |          |        |           |
           FallbackIntrinsics128 |     Clr |  2048 | 5,011.84 ns |   347.991 ns |  19.6621 ns |   1.22 |     0.01 |      - |       0 B |
              BasicIntrinsics256 |     Clr |  2048 | 4,119.35 ns |   720.153 ns |  40.6900 ns |   1.00 |     0.00 |      - |       0 B |
              ExtendedIntrinsics |     Clr |  2048 | 1,195.29 ns |   164.389 ns |   9.2883 ns |!! 0.29 |     0.00 |      - |       0 B | <--- ExtendedIntrinsics rock!
            PixelOperations_Base |     Clr |  2048 | 6,820.58 ns |   823.433 ns |  46.5255 ns |   1.66 |     0.02 |      - |      24 B |
     PixelOperations_Specialized |     Clr |  2048 | 4,203.53 ns |   176.714 ns |   9.9847 ns |   1.02 |     0.01 |      - |       0 B | <--- can't yet detect whether ExtendedIntrinsics are available :(
                                 |         |       |             |              |             |        |          |        |           |
           FallbackIntrinsics128 |    Core |  2048 | 5,017.89 ns | 4,021.533 ns | 227.2241 ns |   1.24 |     0.05 |      - |       0 B |
              BasicIntrinsics256 |    Core |  2048 | 4,046.51 ns | 1,150.390 ns |  64.9992 ns |   1.00 |     0.00 |      - |       0 B |
              ExtendedIntrinsics |    Core |  2048 | 1,130.59 ns |   832.588 ns |  47.0427 ns |!! 0.28 |     0.01 |      - |       0 B | <--- ExtendedIntrinsics rock!
            PixelOperations_Base |    Core |  2048 | 6,752.68 ns |   272.820 ns |  15.4148 ns |   1.67 |     0.02 |      - |      24 B |
     PixelOperations_Specialized |    Core |  2048 | 1,126.13 ns |    79.192 ns |   4.4745 ns |!! 0.28 |     0.00 |      - |       0 B | <--- ExtendedIntrinsics rock!
     */

    /*
    BenchmarkDotNet v0.13.10, Windows 11 (10.0.22631.3085/23H2/2023Update/SunValley3)
    11th Gen Intel Core i7-11370H 3.30GHz, 1 CPU, 8 logical and 4 physical cores
    .NET SDK 8.0.200-preview.23624.5
      [Host]     : .NET 8.0.1 (8.0.123.58001), X64 RyuJIT AVX2
      Job-DFEQJT : .NET 8.0.1 (8.0.123.58001), X64 RyuJIT AVX2

    Runtime=.NET 8.0  Arguments=/p:DebugType=portable  IterationCount=3
    LaunchCount=1  WarmupCount=3

    | Method                      | Count | Mean        | Error      | StdDev    | Allocated |
    |---------------------------- |------ |------------:|-----------:|----------:|----------:|
    | FallbackIntrinsics128       | 64    |   139.66 ns |  27.429 ns |  1.503 ns |         - |
    | PixelOperations_Base        | 64    |   124.65 ns |  29.653 ns |  1.625 ns |         - |
    | HwIntrinsics                | 64    |    18.16 ns |   4.731 ns |  0.259 ns |         - |
    | PixelOperations_Specialized | 64    |    27.94 ns |  15.220 ns |  0.834 ns |         - |
    | FallbackIntrinsics128       | 256   |   525.07 ns |  34.397 ns |  1.885 ns |         - |
    | PixelOperations_Base        | 256   |   464.17 ns |  46.897 ns |  2.571 ns |         - |
    | HwIntrinsics                | 256   |    43.88 ns |   4.525 ns |  0.248 ns |         - |
    | PixelOperations_Specialized | 256   |    55.57 ns |  14.587 ns |  0.800 ns |         - |
    | FallbackIntrinsics128       | 2048  | 4,148.44 ns | 476.583 ns | 26.123 ns |         - |
    | PixelOperations_Base        | 2048  | 3,608.42 ns |  66.293 ns |  3.634 ns |         - |
    | HwIntrinsics                | 2048  |   361.42 ns |  35.576 ns |  1.950 ns |         - |
    | PixelOperations_Specialized | 2048  |   374.82 ns |  33.371 ns |  1.829 ns |         - |
    */

    /* Results 07.12.2026
    BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10075)
    AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    .NET SDK 11.0.100
      [Host]     : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4
      Job-RCQXAA : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4

    Arguments=/p:DebugType=portable  IterationCount=3  LaunchCount=1
    WarmupCount=3

    | Method                      | Count | Mean         | Error       | StdDev     | Gen0   | Allocated |
    |---------------------------- |------ |-------------:|------------:|-----------:|-------:|----------:|
    | PixelOperations_Base        | 7     |    16.652 ns |   3.5750 ns |  0.1960 ns | 0.0014 |      24 B |
    | HwIntrinsics                | 7     |     9.206 ns |   4.2402 ns |  0.2324 ns |      - |         - |
    | PixelOperations_Specialized | 7     |    14.151 ns |   4.8818 ns |  0.2676 ns |      - |         - |
    | PixelOperations_Base        | 16    |    19.675 ns |   1.9316 ns |  0.1059 ns | 0.0014 |      24 B |
    | HwIntrinsics                | 16    |     7.259 ns |   0.3221 ns |  0.0177 ns |      - |         - |
    | PixelOperations_Specialized | 16    |    14.915 ns |   7.7740 ns |  0.4261 ns |      - |         - |
    | PixelOperations_Base        | 64    |    59.686 ns |   6.9070 ns |  0.3786 ns | 0.0014 |      24 B |
    | HwIntrinsics                | 64    |    12.851 ns |   1.9534 ns |  0.1071 ns |      - |         - |
    | PixelOperations_Specialized | 64    |    22.957 ns |  48.3582 ns |  2.6507 ns |      - |         - |
    | PixelOperations_Base        | 67    |    65.633 ns |  31.6502 ns |  1.7349 ns | 0.0014 |      24 B |
    | HwIntrinsics                | 67    |    13.877 ns |   3.8663 ns |  0.2119 ns |      - |         - |
    | PixelOperations_Specialized | 67    |    19.763 ns |   3.8484 ns |  0.2109 ns |      - |         - |
    | PixelOperations_Base        | 256   |   220.422 ns |   6.2815 ns |  0.3443 ns | 0.0014 |      24 B |
    | HwIntrinsics                | 256   |    28.012 ns |   9.1286 ns |  0.5004 ns |      - |         - |
    | PixelOperations_Specialized | 256   |    33.207 ns |   3.5084 ns |  0.1923 ns |      - |         - |
    | PixelOperations_Base        | 2048  | 1,685.485 ns | 342.8239 ns | 18.7913 ns |      - |      24 B |
    | HwIntrinsics                | 2048  |   164.186 ns |  13.2561 ns |  0.7266 ns |      - |         - |
    | PixelOperations_Specialized | 2048  |   176.706 ns |  51.1621 ns |  2.8044 ns |      - |         - |
    */
}
