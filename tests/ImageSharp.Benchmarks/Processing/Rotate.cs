// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using BenchmarkDotNet.Attributes;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace SixLabors.ImageSharp.Benchmarks.Processing;

[Config(typeof(Config.Standard))]
public class Rotate
{
    [Benchmark]
    public Size DoRotate()
    {
        using Image<Rgba32> image = new(Configuration.Default, 400, 400, Color.BlanchedAlmond.ToPixel<Rgba32>());
        image.Mutate(x => x.Rotate(37.5F));

        return image.Size;
    }
}

// #### 2026-12-10 ####
//
// BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10075)
// AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
// .NET SDK 11.0.100
//   [Host]     : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4
//   Job-XVZPDF : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4
//
// Arguments=/p:DebugType=portable
//
// | Method   | Mean     | Error   | StdDev  | Gen0   | Allocated |
// |--------- |---------:|--------:|--------:|-------:|----------:|
// | DoRotate | 769.8 μs | 6.43 μs | 5.70 μs | 0.9766 |  16.54 KB |
