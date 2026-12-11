// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Processing.Processors.Convolution;

namespace SixLabors.ImageSharp.Tests.Processing.Processors.Convolution;

[GroupOutput("Convolution")]
public class ConvolutionProcessorHelpersTest
{
    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(9)]
    [InlineData(22)]
    [InlineData(33)]
    [InlineData(80)]
    public void VerifyGaussianKernelDecomposition(int radius)
    {
        int kernelSize = (radius * 2) + 1;
        float sigma = radius / 3F;
        float[] kernel = ConvolutionProcessorHelpers.CreateGaussianBlurKernel(kernelSize, sigma);
        DenseMatrix<float> matrix = DotProduct(kernel, kernel);

        bool result = matrix.TryGetLinearlySeparableComponents(out float[] row, out float[] column);

        Assert.True(result);
        Assert.NotNull(row);
        Assert.NotNull(column);
        Assert.Equal(row.Length, matrix.Rows);
        Assert.Equal(column.Length, matrix.Columns);

        float[,] dotProduct = DotProduct(row, column);

        for (int y = 0; y < column.Length; y++)
        {
            for (int x = 0; x < row.Length; x++)
            {
                Assert.True(Math.Abs(matrix[y, x] - dotProduct[y, x]) < 0.0001F);
            }
        }
    }

    /// <summary>
    /// Verifies that a linearly separable matrix with an all-zero top row factors accurately without dividing by zero.
    /// </summary>
    [Fact]
    public void VerifySeparableMatrixWithZeroTopRow()
    {
        // Sobel Y = [-1, 0, 1]^T * [1, 2, 1] has zeros in its middle row; Sobel X has zeros in its middle column.
        // An edge kernel with a zero top row also must factor cleanly without division by zero.
        DenseMatrix<float> matrix = new float[,]
        {
            { 0F, 0F, 0F },
            { 1F, 2F, 1F },
            { -2F, -4F, -2F }
        };

        bool result = matrix.TryGetLinearlySeparableComponents(out float[] row, out float[] column);

        Assert.True(result);
        Assert.NotNull(row);
        Assert.NotNull(column);

        float[,] reconstructed = DotProduct(row, column);

        for (int y = 0; y < matrix.Rows; y++)
        {
            for (int x = 0; x < matrix.Columns; x++)
            {
                Assert.InRange(MathF.Abs(matrix[y, x] - reconstructed[y, x]), 0F, 0.0001F);
            }
        }
    }

    [Fact]
    public void VerifyNonSeparableMatrix()
    {
        bool result = LaplacianKernels.LaplacianOfGaussianXY.TryGetLinearlySeparableComponents(
            out float[] row,
            out float[] column);

        Assert.False(result);
        Assert.Null(row);
        Assert.Null(column);
    }

    [Theory]
    [InlineData(2.5e-23F, 5)]
    [InlineData(1e-30F, 4)]
    [InlineData(float.NaN, 5)]
    [InlineData(float.PositiveInfinity, 5)]
    public void CreateGaussianBlurKernel_ExtremeUnderflowOrNonFinite_ReturnsFiniteIdentity(float sigma, int size)
    {
        float[] kernel = ConvolutionProcessorHelpers.CreateGaussianBlurKernel(size, sigma);
        Assert.Equal([1F], kernel);
    }

    [Theory]
    [InlineData(2e38F, 5)]
    [InlineData(float.MaxValue, 5)]
    public void CreateGaussianBlurKernel_LargeFiniteSigma_ReturnsUniformWeightsWithoutNaN(float sigma, int size)
    {
        float[] kernel = ConvolutionProcessorHelpers.CreateGaussianBlurKernel(size, sigma);
        Assert.Equal(size, kernel.Length);

        float expected = 1F / size;
        foreach (float tap in kernel)
        {
            Assert.True(float.IsFinite(tap));
            Assert.Equal(expected, tap);
        }
    }

    [Fact]
    public void GetDefaultGaussianRadius_LargeFiniteSigma_DoesNotOverflowInt()
    {
        int radius = ConvolutionProcessorHelpers.GetDefaultGaussianRadius(float.MaxValue);
        Assert.True(radius > 0);
        Assert.True((2L * radius) + 1L <= int.MaxValue);
    }

    [Fact]
    public void TryGetLinearlySeparableComponents_SubnormalRank1Matrix_FactorsWithoutOverflow()
    {
        // Pivot < 1 / float.MaxValue (~2.94e-39F) overflows 1F / pivot to +Infinity if inverted directly.
        const float v = 1e-40F;
        DenseMatrix<float> matrix = new float[,]
        {
            { v, 2F * v, v },
            { -v, -2F * v, -v }
        };

        bool result = matrix.TryGetLinearlySeparableComponents(out float[] row, out float[] column);

        Assert.True(result);
        Assert.NotNull(row);
        Assert.NotNull(column);
        Assert.Equal([1F, -1F], column);
    }

    private static DenseMatrix<float> DotProduct(float[] row, float[] column)
    {
        float[,] matrix = new float[column.Length, row.Length];

        for (int x = 0; x < row.Length; x++)
        {
            for (int y = 0; y < column.Length; y++)
            {
                matrix[y, x] = row[x] * column[y];
            }
        }

        return matrix;
    }
}
