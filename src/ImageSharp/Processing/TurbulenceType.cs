// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Processing;

/// <summary>
/// Specifies the Perlin noise mode for <see cref="Processors.Effects.TurbulenceProcessor"/>.
/// </summary>
public enum TurbulenceType : byte
{
    /// <summary>
    /// Sums the absolute value of each noise octave. This mode produces sharp ridge-like turbulence in <c>[0, 1]</c>.
    /// </summary>
    Turbulence = 0,

    /// <summary>
    /// Sums signed noise octaves and shifts the result with <c>(sum + 1) / 2</c>. This mode produces smooth cloud-like noise in <c>[0, 1]</c>.
    /// </summary>
    FractalNoise = 1
}
