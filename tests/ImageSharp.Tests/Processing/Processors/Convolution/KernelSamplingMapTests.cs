// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Processing.Processors.Convolution;

namespace SixLabors.ImageSharp.Tests.Processing.Processors.Convolution;

[Trait("Category", "Processors")]
[GroupOutput("Convolution")]
public class KernelSamplingMapTests
{
    public static readonly TheoryData<BorderWrappingMode, int, int> BoundsSmallerThanKernel = new()
    {
        { BorderWrappingMode.Repeat, 8, 5 },
        { BorderWrappingMode.Mirror, 8, 5 },
        { BorderWrappingMode.Bounce, 8, 5 },
        { BorderWrappingMode.Wrap, 8, 5 },
        { BorderWrappingMode.Repeat, 1, 1 },
        { BorderWrappingMode.Mirror, 1, 1 },
        { BorderWrappingMode.Bounce, 1, 1 },
        { BorderWrappingMode.Wrap, 1, 1 },
        { BorderWrappingMode.Repeat, 30, 30 },
        { BorderWrappingMode.Mirror, 30, 30 },
        { BorderWrappingMode.Bounce, 30, 30 },
        { BorderWrappingMode.Wrap, 30, 30 },
        { BorderWrappingMode.None, 8, 5 },
    };

    [Theory]
    [MemberData(nameof(BoundsSmallerThanKernel))]
    public void MapIndex_BoundsSmallerThanKernelRadius_StaysInBoundsOrSentinelForNone(BorderWrappingMode mode, int width, int height)
    {
        // A 61-tap kernel has radius 30, so these bounds are covered entirely by the border
        // regions and offsets can overshoot the bounds by more than one sampling extent.
        const int kernelSize = 61;
        const int radius = kernelSize >> 1;

        for (int x = 0; x < width; x++)
        {
            for (int kx = 0; kx < kernelSize; kx++)
            {
                int raw = x - radius + kx;
                int mapped = ConvolutionBorder.MapIndex(raw, width, mode);

                if (mode == BorderWrappingMode.None && (raw < 0 || raw >= width))
                {
                    Assert.Equal(-1, mapped);
                }
                else
                {
                    Assert.InRange(mapped, 0, width - 1);
                }
            }
        }

        for (int y = 0; y < height; y++)
        {
            for (int ky = 0; ky < kernelSize; ky++)
            {
                int raw = y - radius + ky;
                int mapped = ConvolutionBorder.MapIndex(raw, height, mode);

                if (mode == BorderWrappingMode.None && (raw < 0 || raw >= height))
                {
                    Assert.Equal(-1, mapped);
                }
                else
                {
                    Assert.InRange(mapped, 0, height - 1);
                }
            }
        }
    }
}
