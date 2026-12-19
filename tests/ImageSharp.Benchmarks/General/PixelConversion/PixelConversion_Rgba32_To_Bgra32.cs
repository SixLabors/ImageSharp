// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BenchmarkDotNet.Attributes;

using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Benchmarks.General.PixelConversion;

// [MonoJob]
// [RyuJitX64Job]
public class PixelConversion_Rgba32_To_Bgra32
{
    private Rgba32[] source;

    private Bgra32[] dest;

    [StructLayout(LayoutKind.Sequential)]
    private struct Tuple4OfUInt32
    {
        private uint v0;
        private uint v1;
        private uint v2;
        private uint v3;

        public void ConvertMe()
        {
            this.v0 = FromRgba32.ToBgra32(this.v0);
            this.v1 = FromRgba32.ToBgra32(this.v1);
            this.v2 = FromRgba32.ToBgra32(this.v2);
            this.v3 = FromRgba32.ToBgra32(this.v3);
        }
    }

    /// <summary>
    /// Gets the row length. All groups contain complete pixels.
    /// </summary>
    public int Count { get; } = 64;

    [GlobalSetup]
    public void Setup()
    {
        this.source = new Rgba32[this.Count];
        this.dest = new Bgra32[this.Count];
        new Random(42).NextBytes(MemoryMarshal.AsBytes(this.source.AsSpan()));
    }

    [Benchmark(Baseline = true)]
    public void Default()
    {
        Configuration configuration = Configuration.Default;
        ref Rgba32 sBase = ref this.source[0];
        ref Bgra32 dBase = ref this.dest[0];

        for (nuint i = 0; i < (uint)this.Count; i++)
        {
            ref Rgba32 s = ref Unsafe.Add(ref sBase, i);
            Unsafe.Add(ref dBase, i) = PixelOperations<Bgra32>.Instance.From(configuration, s);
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
            ref Rgba32 s = ref Unsafe.Add(ref sBase, i);
            Unsafe.Add(ref dBase, i) = PixelOperations<TPixel>.Instance.From(configuration, s);
        }
    }

    [Benchmark]
    public void Default_Generic() => Default_GenericImpl(this.source.AsSpan(), this.dest.AsSpan());

    [Benchmark]
    public void Default_Group2()
    {
        Configuration configuration = Configuration.Default;
        ref Rgba32 sBase = ref this.source[0];
        ref Bgra32 dBase = ref this.dest[0];

        for (nuint i = 0; i < (uint)this.Count; i += 2)
        {
            ref Rgba32 s0 = ref Unsafe.Add(ref sBase, i);
            Rgba32 s1 = Unsafe.Add(ref s0, 1);

            ref Bgra32 d0 = ref Unsafe.Add(ref dBase, i);
            d0 = PixelOperations<Bgra32>.Instance.From(configuration, s0);
            Unsafe.Add(ref d0, 1) = PixelOperations<Bgra32>.Instance.From(configuration, s1);
        }
    }

    [Benchmark]
    public void Default_Group4()
    {
        Configuration configuration = Configuration.Default;
        ref Rgba32 sBase = ref this.source[0];
        ref Bgra32 dBase = ref this.dest[0];

        for (nuint i = 0; i < (uint)this.Count; i += 4)
        {
            ref Rgba32 s0 = ref Unsafe.Add(ref sBase, i);
            ref Rgba32 s1 = ref Unsafe.Add(ref s0, 1);
            ref Rgba32 s2 = ref Unsafe.Add(ref s1, 1);
            Rgba32 s3 = Unsafe.Add(ref s2, 1);

            ref Bgra32 d0 = ref Unsafe.Add(ref dBase, i);
            ref Bgra32 d1 = ref Unsafe.Add(ref d0, 1);
            ref Bgra32 d2 = ref Unsafe.Add(ref d1, 1);

            d0 = PixelOperations<Bgra32>.Instance.From(configuration, s0);
            d1 = PixelOperations<Bgra32>.Instance.From(configuration, s1);
            d2 = PixelOperations<Bgra32>.Instance.From(configuration, s2);
            Unsafe.Add(ref d2, 1) = PixelOperations<Bgra32>.Instance.From(configuration, s3);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Group4GenericImpl<TPixel>(ReadOnlySpan<Rgba32> source, Span<TPixel> dest)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Configuration configuration = Configuration.Default;
        ref Rgba32 sBase = ref MemoryMarshal.GetReference(source);
        ref TPixel dBase = ref MemoryMarshal.GetReference(dest);

        for (nuint i = 0; i < (uint)source.Length; i += 4)
        {
            ref Rgba32 s0 = ref Unsafe.Add(ref sBase, i);
            ref Rgba32 s1 = ref Unsafe.Add(ref s0, 1);
            ref Rgba32 s2 = ref Unsafe.Add(ref s1, 1);
            Rgba32 s3 = Unsafe.Add(ref s2, 1);

            ref TPixel d0 = ref Unsafe.Add(ref dBase, i);
            ref TPixel d1 = ref Unsafe.Add(ref d0, 1);
            ref TPixel d2 = ref Unsafe.Add(ref d1, 1);

            d0 = PixelOperations<TPixel>.Instance.From(configuration, s0);
            d1 = PixelOperations<TPixel>.Instance.From(configuration, s1);
            d2 = PixelOperations<TPixel>.Instance.From(configuration, s2);
            Unsafe.Add(ref d2, 1) = PixelOperations<TPixel>.Instance.From(configuration, s3);
        }
    }

    // [Benchmark]
    public void Default_Group4_Generic() => Group4GenericImpl(this.source.AsSpan(), this.dest.AsSpan());

    // [Benchmark]
    public void Default_Group8()
    {
        Configuration configuration = Configuration.Default;
        ref Rgba32 sBase = ref this.source[0];
        ref Bgra32 dBase = ref this.dest[0];

        for (nuint i = 0; i < (uint)this.Count; i += 8)
        {
            ref Rgba32 s0 = ref Unsafe.Add(ref sBase, i);
            ref Rgba32 s1 = ref Unsafe.Add(ref s0, 1);
            ref Rgba32 s2 = ref Unsafe.Add(ref s1, 1);
            ref Rgba32 s3 = ref Unsafe.Add(ref s2, 1);

            ref Rgba32 s4 = ref Unsafe.Add(ref s3, 1);
            ref Rgba32 s5 = ref Unsafe.Add(ref s4, 1);
            ref Rgba32 s6 = ref Unsafe.Add(ref s5, 1);
            Rgba32 s7 = Unsafe.Add(ref s6, 1);

            ref Bgra32 d0 = ref Unsafe.Add(ref dBase, i);
            ref Bgra32 d1 = ref Unsafe.Add(ref d0, 1);
            ref Bgra32 d2 = ref Unsafe.Add(ref d1, 1);
            ref Bgra32 d3 = ref Unsafe.Add(ref d2, 1);
            ref Bgra32 d4 = ref Unsafe.Add(ref d3, 1);

            ref Bgra32 d5 = ref Unsafe.Add(ref d4, 1);
            ref Bgra32 d6 = ref Unsafe.Add(ref d5, 1);

            d0 = PixelOperations<Bgra32>.Instance.From(configuration, s0);
            d1 = PixelOperations<Bgra32>.Instance.From(configuration, s1);
            d2 = PixelOperations<Bgra32>.Instance.From(configuration, s2);
            d3 = PixelOperations<Bgra32>.Instance.From(configuration, s3);

            d4 = PixelOperations<Bgra32>.Instance.From(configuration, s4);
            d5 = PixelOperations<Bgra32>.Instance.From(configuration, s5);
            d6 = PixelOperations<Bgra32>.Instance.From(configuration, s6);
            Unsafe.Add(ref d6, 1) = PixelOperations<Bgra32>.Instance.From(configuration, s7);
        }
    }

    [Benchmark]
    public void BitOps()
    {
        ref uint sBase = ref Unsafe.As<Rgba32, uint>(ref this.source[0]);
        ref uint dBase = ref Unsafe.As<Bgra32, uint>(ref this.dest[0]);

        for (nuint i = 0; i < (uint)this.Count; i++)
        {
            uint s = Unsafe.Add(ref sBase, i);
            Unsafe.Add(ref dBase, i) = FromRgba32.ToBgra32(s);
        }
    }

    [Benchmark]
    public void Bitops_Tuple()
    {
        ref Tuple4OfUInt32 sBase = ref Unsafe.As<Rgba32, Tuple4OfUInt32>(ref this.source[0]);
        ref Tuple4OfUInt32 dBase = ref Unsafe.As<Bgra32, Tuple4OfUInt32>(ref this.dest[0]);

        for (nuint i = 0; i < (uint)this.Count / 4; i++)
        {
            ref Tuple4OfUInt32 d = ref Unsafe.Add(ref dBase, i);
            d = Unsafe.Add(ref sBase, i);
            d.ConvertMe();
        }
    }

    // [Benchmark]
    public void Bitops_SingleTuple()
    {
        ref Tuple4OfUInt32 sBase = ref Unsafe.As<Rgba32, Tuple4OfUInt32>(ref this.source[0]);

        for (nuint i = 0; i < (uint)this.Count / 4; i++)
        {
            Unsafe.Add(ref sBase, i).ConvertMe();
        }
    }

    // [Benchmark]
    public void Bitops_Simd()
    {
        ref InlineArray8<uint> sBase = ref Unsafe.As<Rgba32, InlineArray8<uint>>(ref this.source[0]);
        ref InlineArray8<uint> dBase = ref Unsafe.As<Bgra32, InlineArray8<uint>>(ref this.dest[0]);

        for (nuint i = 0; i < (uint)this.Count / 8; i++)
        {
            BitopsSimdImpl(ref Unsafe.Add(ref sBase, i), ref Unsafe.Add(ref dBase, i));
        }
    }

#pragma warning disable SA1132 // Do not combine fields
    [StructLayout(LayoutKind.Sequential)]
    private struct B
    {
        public uint Tmp2, Tmp5, Tmp8, Tmp11, Tmp14, Tmp17, Tmp20, Tmp23;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct C
    {
        public uint Tmp3, Tmp6, Tmp9, Tmp12, Tmp15, Tmp18, Tmp21, Tmp24;
    }
#pragma warning restore SA1132 // Do not combine fields

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void BitopsSimdImpl(ref InlineArray8<uint> s, ref InlineArray8<uint> d)
    {
        Vector<uint> sVec = Unsafe.As<InlineArray8<uint>, Vector<uint>>(ref s);
        Vector<uint> aMask = new(0xFF00FF00);
        Vector<uint> bMask = new(0x00FF00FF);

        Vector<uint> aa = sVec & aMask;
        Vector<uint> bb = sVec & bMask;

        B b = Unsafe.As<Vector<uint>, B>(ref bb);

        C c = default;

        c.Tmp3 = (b.Tmp2 << 16) | (b.Tmp2 >> 16);
        c.Tmp6 = (b.Tmp5 << 16) | (b.Tmp5 >> 16);
        c.Tmp9 = (b.Tmp8 << 16) | (b.Tmp8 >> 16);
        c.Tmp12 = (b.Tmp11 << 16) | (b.Tmp11 >> 16);
        c.Tmp15 = (b.Tmp14 << 16) | (b.Tmp14 >> 16);
        c.Tmp18 = (b.Tmp17 << 16) | (b.Tmp17 >> 16);
        c.Tmp21 = (b.Tmp20 << 16) | (b.Tmp20 >> 16);
        c.Tmp24 = (b.Tmp23 << 16) | (b.Tmp23 >> 16);

        Vector<uint> cc = Unsafe.As<C, Vector<uint>>(ref c);
        Vector<uint> dd = aa + cc;

        d = Unsafe.As<Vector<uint>, InlineArray8<uint>>(ref dd);
    }

    // [Benchmark]
    public void BitOps_Group2()
    {
        ref uint sBase = ref Unsafe.As<Rgba32, uint>(ref this.source[0]);
        ref uint dBase = ref Unsafe.As<Bgra32, uint>(ref this.dest[0]);

        for (nuint i = 0; i < (uint)this.Count; i += 2)
        {
            ref uint s0 = ref Unsafe.Add(ref sBase, i);
            uint s1 = Unsafe.Add(ref s0, 1);

            ref uint d0 = ref Unsafe.Add(ref dBase, i);
            d0 = FromRgba32.ToBgra32(s0);
            Unsafe.Add(ref d0, 1) = FromRgba32.ToBgra32(s1);
        }
    }

    [Benchmark]
    public void BitOps_GroupAsULong()
    {
        ref ulong sBase = ref Unsafe.As<Rgba32, ulong>(ref this.source[0]);
        ref ulong dBase = ref Unsafe.As<Bgra32, ulong>(ref this.dest[0]);

        for (nuint i = 0; i < (uint)this.Count / 2; i++)
        {
            ulong s = Unsafe.Add(ref sBase, i);
            uint lo = (uint)s;
            uint hi = (uint)(s >> 32);
            lo = FromRgba32.ToBgra32(lo);
            hi = FromRgba32.ToBgra32(hi);

            // Widen before the shift so the second pixel occupies the high 32 bits.
            s = ((ulong)hi << 32) | lo;

            Unsafe.Add(ref dBase, i) = s;
        }
    }

    // [Benchmark]
    public void BitOps_GroupAsULong_V2()
    {
        ref ulong sBase = ref Unsafe.As<Rgba32, ulong>(ref this.source[0]);
        ref ulong dBase = ref Unsafe.As<Bgra32, ulong>(ref this.dest[0]);

        for (nuint i = 0; i < (uint)this.Count / 2; i++)
        {
            ulong s = Unsafe.Add(ref sBase, i);
            uint lo = (uint)s;
            uint hi = (uint)(s >> 32);

            uint tmp1 = lo & 0xFF00FF00;
            uint tmp4 = hi & 0xFF00FF00;

            uint tmp2 = lo & 0x00FF00FF;
            uint tmp5 = hi & 0x00FF00FF;

            uint tmp3 = (tmp2 << 16) | (tmp2 >> 16);
            uint tmp6 = (tmp5 << 16) | (tmp5 >> 16);

            lo = tmp1 + tmp3;
            hi = tmp4 + tmp6;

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
    // | Method              | Mean     | Error     | StdDev   | Ratio | RatioSD | Allocated | Alloc Ratio |
    // |-------------------- |---------:|----------:|---------:|------:|--------:|----------:|------------:|
    // | Default             | 54.45 ns |  3.586 ns | 0.931 ns |  1.00 |    0.02 |         - |          NA |
    // | Default_Generic     | 53.99 ns | 10.927 ns | 2.838 ns |  0.99 |    0.05 |         - |          NA |
    // | Default_Group2      | 44.37 ns |  6.399 ns | 0.990 ns |  0.81 |    0.02 |         - |          NA |
    // | Default_Group4      | 42.93 ns |  4.543 ns | 1.180 ns |  0.79 |    0.02 |         - |          NA |
    // | BitOps              | 20.97 ns |  2.178 ns | 0.566 ns |  0.39 |    0.01 |         - |          NA |
    // | Bitops_Tuple        | 32.08 ns | 17.289 ns | 4.490 ns |  0.59 |    0.08 |         - |          NA |
    // | BitOps_GroupAsULong | 21.91 ns |  1.854 ns | 0.481 ns |  0.40 |    0.01 |         - |          NA |
}
