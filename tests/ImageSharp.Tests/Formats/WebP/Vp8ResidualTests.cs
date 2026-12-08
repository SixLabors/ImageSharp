// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Text;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Formats.Webp.Lossy;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.Formats.Webp;

[Trait("Format", "Webp")]
public class Vp8ResidualTests
{
    /// <summary>
    /// Reads a residual dump. The dump holds first, last and coefficient type (3 x int32), 16 coefficients (int16),
    /// the probabilities of 8 bands x 3 contexts x 11 probabilities (byte), the level costs of 16 positions x 3 contexts
    /// x 68 levels (uint16), and the statistics of 8 bands x 3 contexts x 11 probabilities (uint32).
    /// The level costs of the dump are the band tables repeated for each position.
    /// </summary>
    private static Vp8Residual ReadVp8Residual(string fileName, out short[] coeffs)
    {
        using FileStream stream = File.Open(fileName, FileMode.Open);
        using BinaryReader reader = new(stream, Encoding.UTF8, false);

        int first = reader.ReadInt32();
        _ = reader.ReadInt32(); // last: GetResidualCost sets it from the coefficients.
        int coeffType = reader.ReadInt32();

        coeffs = new short[16];
        for (int i = 0; i < coeffs.Length; i++)
        {
            coeffs[i] = reader.ReadInt16();
        }

        Vp8EncoderProbabilities proba = new();
        int probaOffset = coeffType * Vp8EncoderProbabilities.ProbasPerType;
        for (int i = 0; i < Vp8EncoderProbabilities.ProbasPerType; i++)
        {
            proba.Coeffs[probaOffset + i] = reader.ReadByte();
        }

        int costOffset = coeffType * Vp8EncoderProbabilities.CostsPerType;
        for (int n = 0; n < 16; n++)
        {
            int band = WebpConstants.Vp8EncBands[n];
            for (int ctx = 0; ctx < WebpConstants.NumCtx; ctx++)
            {
                int tableOffset = costOffset + (((band * WebpConstants.NumCtx) + ctx) * Vp8EncoderProbabilities.CostsPerContext);
                for (int k = 0; k < Vp8EncoderProbabilities.CostsPerContext; k++)
                {
                    proba.LevelCost[tableOffset + k] = reader.ReadUInt16();
                }
            }
        }

        Vp8Residual residual = new(proba);
        residual.Init(first, coeffType);
        return residual;
    }

    private static void RunGetResidualCostTest()
    {
        // arrange
        int ctx0 = 0;
        int expected = 20911;
        Vp8Residual residual = ReadVp8Residual(Path.Combine("TestDataWebp", "Vp8Residual.bin"), out short[] coeffs);

        // act
        int actual = residual.GetResidualCost(ctx0, ref coeffs[0]);

        // assert
        Assert.Equal(expected, actual);
        Assert.Equal(15, residual.Last);
    }

    [Fact]
    public void GetResidualCost_Works() => FeatureTestRunner.RunWithHwIntrinsicsFeature(RunGetResidualCostTest, HwIntrinsics.AllowAll);

    [Fact]
    public void GetResidualCost_WithoutHwIntrinsics_Works()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(RunGetResidualCostTest, HwIntrinsics.DisableHWIntrinsic);

    private static void RunSetCoeffsTest()
    {
        // arrange
        Vp8Residual residual = new(new Vp8EncoderProbabilities());
        short[] coeffs = [110, 0, -2, 0, 0, 0, 0, 0, 0, -1, 0, 0, 0, 0, 0, 0];

        // act
        residual.SetCoeffs(coeffs);

        // assert
        Assert.Equal(9, residual.Last);
    }

    [Fact]
    public void SetCoeffsTest_Works() => FeatureTestRunner.RunWithHwIntrinsicsFeature(RunSetCoeffsTest, HwIntrinsics.AllowAll);

    [Fact]
    public void SetCoeffsTest_WithoutSSE2_Works() => FeatureTestRunner.RunWithHwIntrinsicsFeature(RunSetCoeffsTest, HwIntrinsics.DisableHWIntrinsic);
}
