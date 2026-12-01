// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Formats.Webp.Lossy;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.Formats.Webp;

[Trait("Format", "Webp")]
public class Vp8QuantizationTests
{
    private static unsafe void RunQuantizeBlockTest()
    {
        // arrange
        short[] input = [378, 777, -851, 888, 259, 148, 0, -111, -185, -185, -74, -37, 148, 74, 111, 74];
        short[] output = new short[16];
        ushort[] q = [42, 37, 37, 37, 37, 37, 37, 37, 37, 37, 37, 37, 37, 37, 37, 37];
        ushort[] iq = [3120, 3542, 3542, 3542, 3542, 3542, 3542, 3542, 3542, 3542, 3542, 3542, 3542, 3542, 3542, 3542];
        uint[] bias = [49152, 55296, 55296, 55296, 55296, 55296, 55296, 55296, 55296, 55296, 55296, 55296, 55296, 55296, 55296, 55296
        ];

        uint[] zthresh = [26, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21];
        short[] expectedOutput = [9, 21, 7, -5, 4, -23, 24, 0, -5, 4, 2, -2, -3, -1, 3, 2];
        int expectedResult = 1;
        Vp8Matrix vp8Matrix = default;
        for (int i = 0; i < 16; i++)
        {
            vp8Matrix.Q[i] = q[i];
            vp8Matrix.IQ[i] = iq[i];
            vp8Matrix.Bias[i] = bias[i];
            vp8Matrix.ZThresh[i] = zthresh[i];
        }

        // act
        int actualResult = Vp8Quantization.QuantizeBlocks(ref input[0], ref output[0], ref vp8Matrix, 1);

        // assert
        Assert.True(output.SequenceEqual(expectedOutput));
        Assert.Equal(expectedResult, actualResult);
    }

    /// <summary>
    /// Checks luma sharpening at quantization boundaries against fixed results from local libwebp.
    /// </summary>
    private static void RunQuantizeBlockWithSharpeningTest()
    {
        // The AC quantizer step is 200. Its sharpening biases are 2, 5 or 8.
        // Several magnitudes require that bias to reach the next level.
        // The input includes positive and negative coefficients.
        // The expected values come from libwebp's scalar quantizer.
        // Levels use VP8 zigzag order. Reconstructed coefficients use the input's 4 by 4 order.
        short[] input = [300, -110, 112, -310, 113, -500, 290, -115, 700, -108, 295, -490, 111, -298, 505, -299];
        short[] output = new short[16];
        short[] expectedOutput = [7, 0, 1, 3, -2, 1, -2, 1, -1, 1, -1, 1, -1, -2, 2, -1];
        short[] expectedReconstructed = [280, 0, 200, -400, 200, -400, 200, -200, 600, -200, 200, -400, 200, -200, 400, -200];
        Vp8Matrix vp8Matrix = default;
        vp8Matrix.Q[0] = 40;
        vp8Matrix.Q[1] = 200;
        vp8Matrix.Expand(0);

        // act
        int actualResult = Vp8Quantization.QuantizeBlocks(ref input[0], ref output[0], ref vp8Matrix, 1);

        // assert
        Assert.Equal(expectedOutput, output);
        Assert.Equal(expectedReconstructed, input);
        Assert.Equal(1, actualResult);
    }

    /// <summary>
    /// Checks that each block of a group gets the levels and the non-zero bit of a single block.
    /// </summary>
    private static void RunQuantizeBlocksTest()
    {
        // arrange
        // The matrix is the matrix of RunQuantizeBlockTest: Expand gives the same reciprocals, biases and thresholds from the steps.
        // The second block is zero. Three blocks run the two-block and the one-block steps of the 512-bit form.
        short[] block = [378, 777, -851, 888, 259, 148, 0, -111, -185, -185, -74, -37, 148, 74, 111, 74];
        short[] expectedBlock = [9, 21, 7, -5, 4, -23, 24, 0, -5, 4, 2, -2, -3, -1, 3, 2];
        short[] input = [.. block, .. new short[16], .. block];
        short[] expectedOutput = [.. expectedBlock, .. new short[16], .. expectedBlock];
        short[] output = new short[48];
        Vp8Matrix vp8Matrix = default;
        vp8Matrix.Q[0] = 42;
        vp8Matrix.Q[1] = 37;
        vp8Matrix.Expand(1);

        // act
        int actualResult = Vp8Quantization.QuantizeBlocks(ref input[0], ref output[0], ref vp8Matrix, 3);

        // assert
        Assert.Equal(expectedOutput, output);
        Assert.Equal(0b101, actualResult);
    }

    [Fact]
    public void QuantizeBlock_Works() => RunQuantizeBlockTest();

    [Fact]
    public void QuantizeBlocks_Works() => FeatureTestRunner.RunWithHwIntrinsicsFeature(RunQuantizeBlocksTest, HwIntrinsics.AllowAll);

    [Fact]
    public void QuantizeBlocks_WithoutAVX512_Works() => FeatureTestRunner.RunWithHwIntrinsicsFeature(RunQuantizeBlocksTest, HwIntrinsics.DisableAVX512F);

    [Fact]
    public void QuantizeBlocks_WithoutAVX2_Works() => FeatureTestRunner.RunWithHwIntrinsicsFeature(RunQuantizeBlocksTest, HwIntrinsics.DisableAVX2);

    [Fact]
    public void QuantizeBlocks_WithoutHardwareIntrinsics_Works()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(RunQuantizeBlocksTest, HwIntrinsics.DisableHWIntrinsic);

    [Fact]
    public void QuantizeBlock_WithHardwareIntrinsics_Works() => FeatureTestRunner.RunWithHwIntrinsicsFeature(RunQuantizeBlockTest, HwIntrinsics.AllowAll);

    [Fact]
    public void QuantizeBlock_WithoutSSE2_Works() => FeatureTestRunner.RunWithHwIntrinsicsFeature(RunQuantizeBlockTest, HwIntrinsics.DisableHWIntrinsic);

    [Fact]
    public void QuantizeBlock_WithoutAVX2_Works() => FeatureTestRunner.RunWithHwIntrinsicsFeature(RunQuantizeBlockTest, HwIntrinsics.DisableAVX2);

    /// <summary>
    /// Runs the sharpening regression with the available hardware intrinsics.
    /// </summary>
    [Fact]
    public void QuantizeBlock_WithSharpening_Works() => FeatureTestRunner.RunWithHwIntrinsicsFeature(RunQuantizeBlockWithSharpeningTest, HwIntrinsics.AllowAll);

    /// <summary>
    /// Runs the sharpening regression through the scalar fallback.
    /// </summary>
    [Fact]
    public void QuantizeBlock_WithSharpening_WithoutHardwareIntrinsics_Works()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(RunQuantizeBlockWithSharpeningTest, HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Runs the sharpening regression without AVX2, including the SSE4.1 path on supported x86 hardware.
    /// </summary>
    [Fact]
    public void QuantizeBlock_WithSharpening_WithoutAVX2_Works()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(RunQuantizeBlockWithSharpeningTest, HwIntrinsics.DisableAVX2);
}
