// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using BenchmarkDotNet.Attributes;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace SixLabors.ImageSharp.Benchmarks.Processing;

[Config(typeof(Config.Standard))]
public class Diffuse
{
    [Benchmark]
    public Size DoDiffuse()
    {
        using Image<Rgba32> image = new(Configuration.Default, 800, 800, Color.BlanchedAlmond.ToPixel<Rgba32>());
        image.Mutate(x => x.Dither(KnownDitherings.FloydSteinberg));

        return image.Size;
    }

    [Benchmark]
    public Size DoDither()
    {
        using Image<Rgba32> image = new(Configuration.Default, 800, 800, Color.BlanchedAlmond.ToPixel<Rgba32>());
        image.Mutate(x => x.Dither());

        return image.Size;
    }
}

// #### 2026-12-17 ####
//
// BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10253)
// AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
// .NET SDK 11.0.101
//   [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4
//   Job-RCQXAA : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4
//
// Arguments=/p:DebugType=portable  IterationCount=3  LaunchCount=1
// WarmupCount=3
//
// | Method    | Mean      | Error     | StdDev    | Allocated |
// |---------- |----------:|----------:|----------:|----------:|
// | DoDiffuse |  5.318 ms | 0.5406 ms | 0.0296 ms |   3.87 KB |
// | DoDither  | 10.800 ms | 8.1891 ms | 0.4489 ms |   3.87 KB |
