// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BenchmarkDotNet.Attributes;

using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Benchmarks.General.PixelConversion;

public class PixelConversion_Rgba32_To_Argb32
{
    private Rgba32[] source;
    private Argb32[] destination;

    /// <summary>
    /// Gets the row length. All groups contain complete pixels.
    /// </summary>
    public int Count { get; } = 64;

    [GlobalSetup]
    public void Setup()
    {
        this.source = new Rgba32[this.Count];
        this.destination = new Argb32[this.Count];
        new Random(42).NextBytes(MemoryMarshal.AsBytes(this.source.AsSpan()));
    }

    [Benchmark(Baseline = true)]
    public void Default()
    {
        Configuration configuration = Configuration.Default;
        ref Rgba32 sBase = ref this.source[0];
        ref Argb32 dBase = ref this.destination[0];

        for (nuint i = 0; i < (uint)this.Count; i++)
        {
            Rgba32 s = Unsafe.Add(ref sBase, i);
            Unsafe.Add(ref dBase, i) = PixelOperations<Argb32>.Instance.From(configuration, s);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Default_GenericImpl<TPixel>(ReadOnlySpan<Rgba32> source, Span<TPixel> dest)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Configuration configuration = Configuration.Default;
        ref Rgba32 sBase = ref MemoryMarshal.GetReference(source);
        ref TPixel dBase = ref MemoryMarshal.GetReference(dest);

        for (nuint i = 0; i < (uint)source.Length; i++)
        {
            Rgba32 s = Unsafe.Add(ref sBase, i);
            Unsafe.Add(ref dBase, i) = PixelOperations<TPixel>.Instance.From(configuration, s);
        }
    }

    [Benchmark]
    public void Default_Generic() => Default_GenericImpl(this.source.AsSpan(), this.destination.AsSpan());

    [Benchmark]
    public void Default_Group2()
    {
        Configuration configuration = Configuration.Default;
        ref Rgba32 sBase = ref this.source[0];
        ref Argb32 dBase = ref this.destination[0];

        for (nuint i = 0; i < (uint)this.Count; i += 2)
        {
            ref Rgba32 s0 = ref Unsafe.Add(ref sBase, i);
            Rgba32 s1 = Unsafe.Add(ref s0, 1);

            ref Argb32 d0 = ref Unsafe.Add(ref dBase, i);
            d0 = PixelOperations<Argb32>.Instance.From(configuration, s0);
            Unsafe.Add(ref d0, 1) = PixelOperations<Argb32>.Instance.From(configuration, s1);
        }
    }

    [Benchmark]
    public void Default_Group4()
    {
        Configuration configuration = Configuration.Default;
        ref Rgba32 sBase = ref this.source[0];
        ref Argb32 dBase = ref this.destination[0];

        for (nuint i = 0; i < (uint)this.Count; i += 4)
        {
            ref Rgba32 s0 = ref Unsafe.Add(ref sBase, i);
            ref Rgba32 s1 = ref Unsafe.Add(ref s0, 1);
            ref Rgba32 s2 = ref Unsafe.Add(ref s1, 1);
            Rgba32 s3 = Unsafe.Add(ref s2, 1);

            ref Argb32 d0 = ref Unsafe.Add(ref dBase, i);
            ref Argb32 d1 = ref Unsafe.Add(ref d0, 1);
            ref Argb32 d2 = ref Unsafe.Add(ref d1, 1);

            d0 = PixelOperations<Argb32>.Instance.From(configuration, s0);
            d1 = PixelOperations<Argb32>.Instance.From(configuration, s1);
            d2 = PixelOperations<Argb32>.Instance.From(configuration, s2);
            Unsafe.Add(ref d2, 1) = PixelOperations<Argb32>.Instance.From(configuration, s3);
        }
    }

    [Benchmark]
    public void BitOps()
    {
        ref uint sBase = ref Unsafe.As<Rgba32, uint>(ref this.source[0]);
        ref uint dBase = ref Unsafe.As<Argb32, uint>(ref this.destination[0]);

        for (nuint i = 0; i < (uint)this.Count; i++)
        {
            uint s = Unsafe.Add(ref sBase, i);
            Unsafe.Add(ref dBase, i) = FromRgba32.ToArgb32(s);
        }
    }

    [Benchmark]
    public void BitOps_GroupAsULong()
    {
        ref ulong sBase = ref Unsafe.As<Rgba32, ulong>(ref this.source[0]);
        ref ulong dBase = ref Unsafe.As<Argb32, ulong>(ref this.destination[0]);

        for (nuint i = 0; i < (uint)this.Count / 2; i++)
        {
            ulong s = Unsafe.Add(ref sBase, i);
            uint lo = (uint)s;
            uint hi = (uint)(s >> 32);
            lo = FromRgba32.ToArgb32(lo);
            hi = FromRgba32.ToArgb32(hi);

            // Widen before the shift so the second pixel occupies the high 32 bits.
            s = ((ulong)hi << 32) | lo;

            Unsafe.Add(ref dBase, i) = s;
        }
    }

    public static class FromRgba32
    {
        // Rotate [aa bb gg rr] left by eight bits to get [bb gg rr aa].
        [MethodImpl(InliningOptions.ShortMethod)]
        public static uint ToArgb32(uint packedRgba) => (packedRgba << 8) | (packedRgba >> 24);

        [MethodImpl(InliningOptions.ShortMethod)]
        public static uint ToBgra32(uint packedRgba)
        {
            // packedRgba          = [aa bb gg rr]
            // tmp1                = [aa 00 gg 00]
            // tmp2                = [00 bb 00 rr]
            // tmp3=ROL(16, tmp2)  = [00 rr 00 bb]
            // tmp1 + tmp3         = [aa rr gg bb]
            uint tmp1 = packedRgba & 0xFF00FF00;
            uint tmp2 = packedRgba & 0x00FF00FF;
            uint tmp3 = (tmp2 << 16) | (tmp2 >> 16);
            return tmp1 + tmp3;
        }
    }

    // #### 2026-12-17 ####
    //
    // BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10253)
    // AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    // .NET SDK 11.0.101
    //   [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4
    //   Job-OSLCDH : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4
    //
    // IterationCount=5  IterationTime=150ms  LaunchCount=1
    // WarmupCount=3
    //
    // | Method              | Mean     | Error    | StdDev   | Ratio | RatioSD | Allocated | Alloc Ratio |
    // |-------------------- |---------:|---------:|---------:|------:|--------:|----------:|------------:|
    // | Default             | 42.69 ns | 6.967 ns | 1.078 ns |  1.00 |    0.03 |         - |          NA |
    // | Default_Generic     | 42.60 ns | 2.854 ns | 0.442 ns |  1.00 |    0.02 |         - |          NA |
    // | Default_Group2      | 38.66 ns | 4.327 ns | 0.670 ns |  0.91 |    0.03 |         - |          NA |
    // | Default_Group4      | 36.55 ns | 1.004 ns | 0.261 ns |  0.86 |    0.02 |         - |          NA |
    // | BitOps              | 12.98 ns | 1.670 ns | 0.434 ns |  0.30 |    0.01 |         - |          NA |
    // | BitOps_GroupAsULong | 16.19 ns | 2.225 ns | 0.578 ns |  0.38 |    0.02 |         - |          NA |
}
