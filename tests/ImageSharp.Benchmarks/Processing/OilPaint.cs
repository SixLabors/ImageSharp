// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using BenchmarkDotNet.Attributes;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace SixLabors.ImageSharp.Benchmarks.Processing;

[Config(typeof(Config.Standard))]
public class OilPaint
{
    [Benchmark]
    public void DoOilPaint()
    {
        using Image<RgbaVector> image = new(1920, 1200, new RgbaVector { R = 127, G = 191, B = 255, A = 1F });
        image.Mutate(ctx => ctx.OilPaint());
    }
}
