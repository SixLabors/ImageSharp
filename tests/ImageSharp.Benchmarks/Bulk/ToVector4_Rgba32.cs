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
        => BasePixelOperations<Rgba32>.Shared.ToVector4(
            this.Configuration,
            this.Source.GetSpan(),
            this.Destination.GetSpan(),
            PixelVectorRepresentation.Native);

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

    /* Results 17.12.2026
    BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10253)
    AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    .NET SDK 11.0.101
      [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4
      Job-RCQXAA : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4

    Arguments=/p:DebugType=portable  IterationCount=3  LaunchCount=1
    WarmupCount=3

    | Method                      | Count | Mean         | Error      | StdDev     | Allocated |
    |---------------------------- |------ |-------------:|-----------:|-----------:|----------:|
    | PixelOperations_Base        | 7     |     9.040 ns |  12.617 ns |  0.6916 ns |         - |
    | HwIntrinsics                | 7     |     9.480 ns |   3.072 ns |  0.1684 ns |         - |
    | PixelOperations_Specialized | 7     |    15.541 ns |  29.714 ns |  1.6287 ns |         - |
    | PixelOperations_Base        | 16    |    15.034 ns |  28.856 ns |  1.5817 ns |         - |
    | HwIntrinsics                | 16    |     8.892 ns |   2.908 ns |  0.1594 ns |         - |
    | PixelOperations_Specialized | 16    |    17.735 ns |   9.148 ns |  0.5014 ns |         - |
    | PixelOperations_Base        | 64    |    53.863 ns |  39.759 ns |  2.1793 ns |         - |
    | HwIntrinsics                | 64    |    13.193 ns |   1.772 ns |  0.0971 ns |         - |
    | PixelOperations_Specialized | 64    |    39.253 ns |  92.080 ns |  5.0472 ns |         - |
    | PixelOperations_Base        | 67    |    56.464 ns |  36.497 ns |  2.0005 ns |         - |
    | HwIntrinsics                | 67    |    13.327 ns |   3.069 ns |  0.1682 ns |         - |
    | PixelOperations_Specialized | 67    |    35.707 ns |  20.043 ns |  1.0986 ns |         - |
    | PixelOperations_Base        | 256   |   216.162 ns | 127.883 ns |  7.0097 ns |         - |
    | HwIntrinsics                | 256   |    28.401 ns |  31.997 ns |  1.7539 ns |         - |
    | PixelOperations_Specialized | 256   |   102.012 ns |  82.032 ns |  4.4965 ns |         - |
    | PixelOperations_Base        | 2048  | 1,211.127 ns | 482.295 ns | 26.4362 ns |         - |
    | HwIntrinsics                | 2048  |   154.157 ns | 218.111 ns | 11.9554 ns |         - |
    | PixelOperations_Specialized | 2048  |   602.509 ns | 195.277 ns | 10.7038 ns |         - |
    */
}
