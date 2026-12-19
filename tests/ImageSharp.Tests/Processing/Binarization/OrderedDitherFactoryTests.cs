// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Processing.Processors.Dithering;

namespace SixLabors.ImageSharp.Tests.Processing.Binarization;

[Trait("Category", "Processors")]
public class OrderedDitherFactoryTests
{
    /// <summary>
    /// Checks that unsupported sizes fail before the processor creates the matrix.
    /// </summary>
    /// <param name="length">The requested side length.</param>
    [Theory]
    [InlineData(0U)]
    [InlineData(4097U)]
    [InlineData(uint.MaxValue)]
    public void OrderedDither_RejectsUnsupportedLengths(uint length)
        => Assert.Throws<ArgumentOutOfRangeException>(() => new OrderedDither(length));

#pragma warning disable SA1025 // Code should not contain multiple whitespace in a row

    private static readonly DenseMatrix<uint> Expected2x2Matrix = new(
    new uint[2, 2]
    {
        { 0, 2 },
        { 3, 1 }
    });

    private static readonly DenseMatrix<uint> Expected3x3Matrix = new(
    new uint[3, 3]
    {
        { 0, 5, 2 },
        { 7, 4, 8 },
        { 3, 6, 1 }
    });

    private static readonly DenseMatrix<uint> Expected4x4Matrix = new(
    new uint[4, 4]
    {
        {  0, 8, 2, 10 },
        { 12, 4, 14, 6 },
        {  3, 11, 1, 9 },
        { 15, 7, 13, 5 }
    });

    private static readonly DenseMatrix<uint> Expected8x8Matrix = new(
    new uint[8, 8]
    {
        {  0, 32,  8, 40,  2, 34, 10, 42 },
        { 48, 16, 56, 24, 50, 18, 58, 26 },
        { 12, 44,  4, 36, 14, 46,  6, 38 },
        { 60, 28, 52, 20, 62, 30, 54, 22 },
        {  3, 35, 11, 43,  1, 33,  9, 41 },
        { 51, 19, 59, 27, 49, 17, 57, 25 },
        { 15, 47,  7, 39, 13, 45,  5, 37 },
        { 63, 31, 55, 23, 61, 29, 53, 21 }
    });

#pragma warning restore SA1025 // Code should not contain multiple whitespace in a row

    [Fact]
    public void OrderedDitherFactoryCreatesCorrect2x2Matrix()
    {
        DenseMatrix<uint> actual = OrderedDitherFactory.CreateDitherMatrix(2);
        for (int y = 0; y < actual.Rows; y++)
        {
            for (int x = 0; x < actual.Columns; x++)
            {
                Assert.Equal(Expected2x2Matrix[y, x], actual[y, x]);
            }
        }
    }

    [Fact]
    public void OrderedDitherFactoryCreatesCorrect3x3Matrix()
    {
        DenseMatrix<uint> actual = OrderedDitherFactory.CreateDitherMatrix(3);
        for (int y = 0; y < actual.Rows; y++)
        {
            for (int x = 0; x < actual.Columns; x++)
            {
                Assert.Equal(Expected3x3Matrix[y, x], actual[y, x]);
            }
        }
    }

    [Fact]
    public void OrderedDitherFactoryCreatesCorrect4x4Matrix()
    {
        DenseMatrix<uint> actual = OrderedDitherFactory.CreateDitherMatrix(4);
        for (int y = 0; y < actual.Rows; y++)
        {
            for (int x = 0; x < actual.Columns; x++)
            {
                Assert.Equal(Expected4x4Matrix[y, x], actual[y, x]);
            }
        }
    }

    [Fact]
    public void OrderedDitherFactoryCreatesCorrect8x8Matrix()
    {
        DenseMatrix<uint> actual = OrderedDitherFactory.CreateDitherMatrix(8);
        for (int y = 0; y < actual.Rows; y++)
        {
            for (int x = 0; x < actual.Columns; x++)
            {
                Assert.Equal(Expected8x8Matrix[y, x], actual[y, x]);
            }
        }
    }
}
