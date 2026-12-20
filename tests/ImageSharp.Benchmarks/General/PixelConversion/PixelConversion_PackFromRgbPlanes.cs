// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using BenchmarkDotNet.Attributes;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Benchmarks.General.PixelConversion;

public unsafe class PixelConversion_PackFromRgbPlanes
{
    private byte[] rBuf;
    private byte[] gBuf;
    private byte[] bBuf;
    private Rgb24[] rgbBuf;
    private Rgba32[] rgbaBuf;

    private float[] rFloat;
    private float[] gFloat;
    private float[] bFloat;

    private float[] rgbaFloat;

    /// <summary>
    /// Gets the number of samples in each plane. The byte reducers need complete groups of 32.
    /// </summary>
    public int Count { get; } = 1024;

    [GlobalSetup]
    public void Setup()
    {
        this.rBuf = new byte[this.Count];
        this.gBuf = new byte[this.Count];
        this.bBuf = new byte[this.Count];
        this.rgbBuf = new Rgb24[this.Count + 3]; // padded
        this.rgbaBuf = new Rgba32[this.Count];

        this.rFloat = new float[this.Count];
        this.gFloat = new float[this.Count];
        this.bFloat = new float[this.Count];

        this.rgbaFloat = new float[this.Count * 4];

        // Each method reads the same colors from three distinct planes.
        Random random = new(42);
        random.NextBytes(this.rBuf);
        random.NextBytes(this.gBuf);
        random.NextBytes(this.bBuf);
        SimdUtils.ByteToNormalizedFloat(this.rBuf, this.rFloat);
        SimdUtils.ByteToNormalizedFloat(this.gBuf, this.gFloat);
        SimdUtils.ByteToNormalizedFloat(this.bBuf, this.bFloat);
    }

    // [Benchmark]
    public void Rgb24_Scalar_PerElement_Pinned()
    {
        fixed (byte* r = &this.rBuf[0])
        {
            fixed (byte* g = &this.gBuf[0])
            {
                fixed (byte* b = &this.bBuf[0])
                {
                    fixed (Rgb24* rgb = &this.rgbBuf[0])
                    {
                        for (int i = 0; i < this.Count; i++)
                        {
                            Rgb24* d = rgb + i;
                            d->R = r[i];
                            d->G = g[i];
                            d->B = b[i];
                        }
                    }
                }
            }
        }
    }

    [Benchmark]
    public void Rgb24_Scalar_PerElement_Span()
    {
        Span<byte> r = this.rBuf;
        Span<byte> g = this.gBuf;
        Span<byte> b = this.bBuf;
        Span<Rgb24> rgb = this.rgbBuf;

        for (int i = 0; i < r.Length; i++)
        {
            ref Rgb24 d = ref rgb[i];
            d.R = r[i];
            d.G = g[i];
            d.B = b[i];
        }
    }

    [Benchmark]
    public void Rgb24_Scalar_PerElement_Unsafe()
    {
        ref byte r = ref this.rBuf[0];
        ref byte g = ref this.gBuf[0];
        ref byte b = ref this.bBuf[0];
        ref Rgb24 rgb = ref this.rgbBuf[0];

        for (nuint i = 0; i < (uint)this.Count; i++)
        {
            ref Rgb24 d = ref Unsafe.Add(ref rgb, i);
            d.R = Unsafe.Add(ref r, i);
            d.G = Unsafe.Add(ref g, i);
            d.B = Unsafe.Add(ref b, i);
        }
    }

    [Benchmark]
    public void Rgb24_Scalar_PerElement_Batched8()
    {
        ref Byte8 r = ref Unsafe.As<byte, Byte8>(ref this.rBuf[0]);
        ref Byte8 g = ref Unsafe.As<byte, Byte8>(ref this.gBuf[0]);
        ref Byte8 b = ref Unsafe.As<byte, Byte8>(ref this.bBuf[0]);
        ref Rgb24 rgb = ref this.rgbBuf[0];

        int count = this.Count / 8;
        for (nuint i = 0; i < (uint)count; i++)
        {
            ref Rgb24 d0 = ref Unsafe.Add(ref rgb, i * 8);
            ref Rgb24 d1 = ref Unsafe.Add(ref d0, 1);
            ref Rgb24 d2 = ref Unsafe.Add(ref d0, 2);
            ref Rgb24 d3 = ref Unsafe.Add(ref d0, 3);
            ref Rgb24 d4 = ref Unsafe.Add(ref d0, 4);
            ref Rgb24 d5 = ref Unsafe.Add(ref d0, 5);
            ref Rgb24 d6 = ref Unsafe.Add(ref d0, 6);
            ref Rgb24 d7 = ref Unsafe.Add(ref d0, 7);

            ref Byte8 rr = ref Unsafe.Add(ref r, i);
            ref Byte8 gg = ref Unsafe.Add(ref g, i);
            ref Byte8 bb = ref Unsafe.Add(ref b, i);

            d0.R = rr.V0;
            d0.G = gg.V0;
            d0.B = bb.V0;

            d1.R = rr.V1;
            d1.G = gg.V1;
            d1.B = bb.V1;

            d2.R = rr.V2;
            d2.G = gg.V2;
            d2.B = bb.V2;

            d3.R = rr.V3;
            d3.G = gg.V3;
            d3.B = bb.V3;

            d4.R = rr.V4;
            d4.G = gg.V4;
            d4.B = bb.V4;

            d5.R = rr.V5;
            d5.G = gg.V5;
            d5.B = bb.V5;

            d6.R = rr.V6;
            d6.G = gg.V6;
            d6.B = bb.V6;

            d7.R = rr.V7;
            d7.G = gg.V7;
            d7.B = bb.V7;
        }
    }

    [Benchmark]
    public void Rgb24_Scalar_PerElement_Batched4()
    {
        ref Byte4 r = ref Unsafe.As<byte, Byte4>(ref this.rBuf[0]);
        ref Byte4 g = ref Unsafe.As<byte, Byte4>(ref this.gBuf[0]);
        ref Byte4 b = ref Unsafe.As<byte, Byte4>(ref this.bBuf[0]);
        ref Rgb24 rgb = ref this.rgbBuf[0];

        int count = this.Count / 4;
        for (nuint i = 0; i < (uint)count; i++)
        {
            ref Rgb24 d0 = ref Unsafe.Add(ref rgb, i * 4);
            ref Rgb24 d1 = ref Unsafe.Add(ref d0, 1);
            ref Rgb24 d2 = ref Unsafe.Add(ref d0, 2);
            ref Rgb24 d3 = ref Unsafe.Add(ref d0, 3);

            ref Byte4 rr = ref Unsafe.Add(ref r, i);
            ref Byte4 gg = ref Unsafe.Add(ref g, i);
            ref Byte4 bb = ref Unsafe.Add(ref b, i);

            d0.R = rr.V0;
            d0.G = gg.V0;
            d0.B = bb.V0;

            d1.R = rr.V1;
            d1.G = gg.V1;
            d1.B = bb.V1;

            d2.R = rr.V2;
            d2.G = gg.V2;
            d2.B = bb.V2;

            d3.R = rr.V3;
            d3.G = gg.V3;
            d3.B = bb.V3;
        }
    }

    [Benchmark]
    public void Rgba32_Avx2_Float()
    {
        ref Vector256<float> rBase = ref Unsafe.As<float, Vector256<float>>(ref this.rFloat[0]);
        ref Vector256<float> gBase = ref Unsafe.As<float, Vector256<float>>(ref this.gFloat[0]);
        ref Vector256<float> bBase = ref Unsafe.As<float, Vector256<float>>(ref this.bFloat[0]);
        ref Vector256<float> resultBase = ref Unsafe.As<float, Vector256<float>>(ref this.rgbaFloat[0]);

        nuint count = (uint)this.Count / (uint)Vector256<float>.Count;

        Vector256<int> vcontrol = SimdUtils.HwIntrinsics.PermuteMaskEvenOdd8x32().AsInt32();

        Vector256<float> va = Vector256.Create(1F);

        for (nuint i = 0; i < count; i++)
        {
            Vector256<float> r = Unsafe.Add(ref rBase, i);
            Vector256<float> g = Unsafe.Add(ref gBase, i);
            Vector256<float> b = Unsafe.Add(ref bBase, i);

            r = Avx2.PermuteVar8x32(r, vcontrol);
            g = Avx2.PermuteVar8x32(g, vcontrol);
            b = Avx2.PermuteVar8x32(b, vcontrol);

            Vector256<float> vte = Avx.UnpackLow(r, b);
            Vector256<float> vto = Avx.UnpackLow(g, va);

            ref Vector256<float> destination = ref Unsafe.Add(ref resultBase, i * 4);

            destination = Avx.UnpackLow(vte, vto);
            Unsafe.Add(ref destination, 1) = Avx.UnpackHigh(vte, vto);

            vte = Avx.UnpackHigh(r, b);
            vto = Avx.UnpackHigh(g, va);

            Unsafe.Add(ref destination, 2) = Avx.UnpackLow(vte, vto);
            Unsafe.Add(ref destination, 3) = Avx.UnpackHigh(vte, vto);
        }
    }

    [Benchmark]
    public void Rgb24_Avx2_Bytes()
    {
        ReadOnlySpan<byte> r = this.rBuf;
        ReadOnlySpan<byte> g = this.gBuf;
        ReadOnlySpan<byte> b = this.bBuf;
        Span<Rgb24> rgb = this.rgbBuf;
        SimdUtils.HwIntrinsics.PackFromRgbPlanesReduce(ref r, ref g, ref b, ref rgb);
    }

    [Benchmark]
    public void Rgba32_Avx2_Bytes()
    {
        ReadOnlySpan<byte> r = this.rBuf;
        ReadOnlySpan<byte> g = this.gBuf;
        ReadOnlySpan<byte> b = this.bBuf;
        Span<Rgba32> rgb = this.rgbaBuf;
        SimdUtils.HwIntrinsics.PackFromRgbPlanesReduce(ref r, ref g, ref b, ref rgb);
    }

#pragma warning disable SA1132
    private struct Byte8
    {
        public byte V0, V1, V2, V3, V4, V5, V6, V7;
    }

    private struct Byte4
    {
        public byte V0, V1, V2, V3;
    }
#pragma warning restore

    /* Results 17.12.2026
    BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10253)
    AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    .NET SDK 11.0.101
      [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4
      Job-OSLCDH : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4

    IterationCount=5  IterationTime=150ms  LaunchCount=1
    WarmupCount=3

    | Method                           | Mean      | Error      | StdDev    | Allocated |
    |--------------------------------- |----------:|-----------:|----------:|----------:|
    | Rgb24_Scalar_PerElement_Span     | 374.59 ns |  56.161 ns | 14.585 ns |         - |
    | Rgb24_Scalar_PerElement_Unsafe   | 400.85 ns |  33.807 ns |  5.232 ns |         - |
    | Rgb24_Scalar_PerElement_Batched8 | 340.54 ns |  10.590 ns |  1.639 ns |         - |
    | Rgb24_Scalar_PerElement_Batched4 | 444.52 ns | 338.057 ns | 87.792 ns |         - |
    | Rgba32_Avx2_Float                | 113.45 ns |  32.567 ns |  8.457 ns |         - |
    | Rgb24_Avx2_Bytes                 |  45.22 ns |  11.359 ns |  1.758 ns |         - |
    | Rgba32_Avx2_Bytes                |  27.83 ns |   5.290 ns |  1.374 ns |         - |
    */
}
