// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using BenchmarkDotNet.Attributes;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Benchmarks.PixelBlenders;

/// <summary>
/// Compares straight-alpha and associated-alpha bulk pixel blending.
/// </summary>
[Config(typeof(Config.Short))]
public class AssociatedAlphaPixelBlenderBenchmark
{
    private const int PixelCount = 1024;

    private readonly Rgba32[] unassociatedDestination = new Rgba32[PixelCount];
    private readonly Rgba32[] unassociatedBackground = new Rgba32[PixelCount];
    private readonly Rgba32[] unassociatedSource = new Rgba32[PixelCount];
    private readonly Rgba32P[] associatedDestination = new Rgba32P[PixelCount];
    private readonly Rgba32P[] associatedBackground = new Rgba32P[PixelCount];
    private readonly Rgba32P[] associatedSource = new Rgba32P[PixelCount];
    private readonly float[] amounts = new float[PixelCount];
    private readonly Vector4[] unassociatedWorkingBuffer = new Vector4[PixelCount * 3];
    private readonly Vector4[] associatedWorkingBuffer = new Vector4[PixelCount * 3];
    private PixelBlender<Rgba32> unassociatedBlender;
    private PixelBlender<Rgba32P> associatedBlender;

    /// <summary>
    /// Gets or sets the color-blending mode measured by the benchmark.
    /// </summary>
    [ParamsAllValues]
    public PixelColorBlendingMode ColorMode { get; set; }

    /// <summary>
    /// Gets or sets the alpha-composition mode measured by the benchmark.
    /// </summary>
    [ParamsAllValues]
    public PixelAlphaCompositionMode AlphaMode { get; set; }

    /// <summary>
    /// Initializes equivalent straight-alpha and associated-alpha rows.
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        this.unassociatedBlender = PixelBlenders<Rgba32>.GetPixelBlender(this.ColorMode, this.AlphaMode);
        this.associatedBlender = PixelBlenders<Rgba32P>.GetPixelBlender(this.ColorMode, this.AlphaMode);

        Configuration configuration = Configuration.Default;
        Random random = new(42);

        for (int i = 0; i < PixelCount; i++)
        {
            Rgba32 background = new((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(64, 256));
            Rgba32 source = new((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(64, 256));

            this.unassociatedBackground[i] = background;
            this.unassociatedSource[i] = source;
            this.associatedBackground[i] = PixelOperations<Rgba32P>.Instance.From(configuration, background);
            this.associatedSource[i] = PixelOperations<Rgba32P>.Instance.From(configuration, source);
            this.amounts[i] = random.NextSingle();
        }
    }

    /// <summary>
    /// Blends one row stored with straight alpha.
    /// </summary>
    /// <returns>The last destination pixel.</returns>
    [Benchmark(Description = "Straight alpha", Baseline = true)]
    public Rgba32 BlendUnassociated()
    {
        this.unassociatedBlender.Blend<Rgba32>(
            Configuration.Default,
            this.unassociatedDestination,
            this.unassociatedBackground,
            this.unassociatedSource,
            this.amounts,
            this.unassociatedWorkingBuffer);

        return this.unassociatedDestination[^1];
    }

    /// <summary>
    /// Blends one row stored with associated alpha.
    /// </summary>
    /// <returns>The last destination pixel.</returns>
    [Benchmark(Description = "Associated alpha")]
    public Rgba32P BlendAssociated()
    {
        this.associatedBlender.Blend<Rgba32P>(
            Configuration.Default,
            this.associatedDestination,
            this.associatedBackground,
            this.associatedSource,
            this.amounts,
            this.associatedWorkingBuffer);

        return this.associatedDestination[^1];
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

| Method             | ColorMode | AlphaMode | Mean     | Error     | StdDev    | Ratio | RatioSD | Allocated | Alloc Ratio |
|------------------- |---------- |---------- |---------:|----------:|----------:|------:|--------:|----------:|------------:|
| 'Straight alpha'   | Normal    | SrcOver   | 1.676 μs | 0.2170 μs | 0.0336 μs |  1.00 |    0.03 |         - |          NA |
| 'Associated alpha' | Normal    | SrcOver   | 2.055 μs | 0.7075 μs | 0.1837 μs |  1.23 |    0.10 |         - |          NA |
*/
