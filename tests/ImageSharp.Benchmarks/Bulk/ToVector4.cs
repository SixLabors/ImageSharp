// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using BenchmarkDotNet.Attributes;

using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

// ReSharper disable InconsistentNaming
namespace SixLabors.ImageSharp.Benchmarks.Bulk;

public abstract class ToVector4<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    protected IMemoryOwner<TPixel> Source { get; set; }

    protected IMemoryOwner<Vector4> Destination { get; set; }

    protected Configuration Configuration { get; } = Configuration.Default;

    // Short rows and rows with a remainder exercise the final SIMD and scalar steps.
    [Params(7, 16, 64, 67, 256, 2048)]
    public int Count { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        this.Source = this.Configuration.MemoryAllocator.Allocate<TPixel>(this.Count);
        this.Destination = this.Configuration.MemoryAllocator.Allocate<Vector4>(this.Count);
        PixelOperations<TPixel>.Instance.FromVector4WithoutCompanding(
            this.Configuration,
            Vector4Factory.CreateVectors(this.Count),
            this.Source.GetSpan(),
            PixelVectorRepresentation.UnassociatedNormalized);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        this.Source.Dispose();
        this.Destination.Dispose();
    }

    // [Benchmark]
    public void Naive()
    {
        Span<TPixel> s = this.Source.GetSpan();
        Span<Vector4> d = this.Destination.GetSpan();

        for (int i = 0; i < this.Count; i++)
        {
            d[i] = PixelOperations<TPixel>.Instance.ToVector4(this.Configuration, s[i], PixelVectorRepresentation.Native);
        }
    }

    [Benchmark]
    public void PixelOperations_Specialized() => PixelOperations<TPixel>.Instance.ToVector4(
            this.Configuration,
            this.Source.GetSpan(),
            this.Destination.GetSpan(),
            PixelVectorRepresentation.Native);
}
