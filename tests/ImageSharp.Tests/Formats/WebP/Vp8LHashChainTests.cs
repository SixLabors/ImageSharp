// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Formats.Webp.Lossless;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Tests.Formats.Webp;

[Trait("Format", "Webp")]
public class Vp8LHashChainTests
{
    /// <summary>
    /// A run of equal pixels that is longer than the maximum copy length links only its last 4095 pixels in the hash chain. The pixels before
    /// them have no predecessor, which libwebp marks with -1 (VP8LHashChainFill). With low effort, a pixel without predecessors has no match.
    /// For this color, the hashes of the run lengths and of the last pixel pair are all different, so no pixel of the run has a predecessor,
    /// and no pixel has a match.
    /// </summary>
    [Fact]
    public void Fill_LongRun_SkippedPixelsHaveNoMatch()
    {
        // 100 pixels more than the 4095 linked pixels and the last pixel pair.
        const int size = 4095 + 2 + 100;
        uint[] bgra = new uint[size];
        bgra.AsSpan().Fill(0xFF336699);

        using Vp8LHashChain hashChain = new(Configuration.Default.MemoryAllocator, size);
        hashChain.Fill(bgra, 75, size, 1, true);

        Assert.True(hashChain.OffsetLength.GetSpan()[..size].IndexOfAnyExcept(0u) < 0);
    }
}
