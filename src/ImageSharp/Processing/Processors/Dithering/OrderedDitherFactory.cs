// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;

namespace SixLabors.ImageSharp.Processing.Processors.Dithering;

/// <summary>
/// Creates ordered dither matrices.
/// </summary>
internal static class OrderedDitherFactory
{
    /// <summary>
    /// Assigns consecutive ranks to the cells of a square in Bayer order.
    /// </summary>
    /// <param name="length">The side length validated by <see cref="OrderedDither"/>.</param>
    /// <returns>The rank of each cell, starting at zero.</returns>
    public static DenseMatrix<uint> CreateDitherMatrix(uint length)
    {
        DenseMatrix<uint> matrix = new((int)length);
        uint side = BitOperations.RoundUpToPowerOf2(length);
        uint rank = 0;

        // Visit the cells in threshold order. For a 3 by 3 matrix, visit the 4 by 4
        // Bayer pattern and skip its last row and column. This keeps the ranks
        // consecutive without searching the matrix for gaps.
        for (uint i = 0; i < side * side; i++)
        {
            uint row = 0;
            uint column = 0;
            uint bits = i;

            // Each pair of bits selects a quadrant in the order top left, bottom right,
            // top right, bottom left. The first pair gives the most significant position bits.
            for (uint size = 1; size < side; size <<= 1)
            {
                row = (row << 1) | (bits & 1);
                column = (column << 1) | ((bits ^ (bits >> 1)) & 1);
                bits >>= 2;
            }

            if (row < length && column < length)
            {
                matrix[(int)row, (int)column] = rank++;
            }
        }

        return matrix;
    }
}
