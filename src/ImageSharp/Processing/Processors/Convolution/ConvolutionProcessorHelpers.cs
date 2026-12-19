// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Diagnostics.CodeAnalysis;
using System.Numerics.Tensors;

namespace SixLabors.ImageSharp.Processing.Processors.Convolution;

/// <summary>
/// Provides shared kernel construction and separability analysis helpers for convolution processors.
/// </summary>
internal static class ConvolutionProcessorHelpers
{
    /// <summary>
    /// The maximum standard deviation in pixels on either axis.
    /// </summary>
    public const int MaximumSigma = 532;

    /// <summary>
    /// The largest radius for Gaussian, box and bokeh filters. Each pass samples one axis.
    /// The radius covers three standard deviations on each side of the widest Gaussian.
    /// </summary>
    public const int MaximumRadius = 3 * MaximumSigma;

    /// <summary>
    /// Gets the sampling radius for one Gaussian axis.
    /// </summary>
    /// <param name="sigma">The weight of the blur.</param>
    /// <returns>The kernel radius.</returns>
    public static int GetDefaultGaussianRadius(float sigma)
    {
        if (!float.IsFinite(sigma) || sigma <= 0F)
        {
            return 0;
        }

        // Limit sigma before multiplication. Round outwards so the last sample is inside the kernel.
        return (int)Math.Ceiling(MathF.Min(sigma, MaximumSigma) * 3D);
    }

    /// <summary>
    /// Create a 1 dimensional Gaussian kernel using the Gaussian G(x) function.
    /// </summary>
    /// <returns>The convolution kernel.</returns>
    /// <param name="size">The kernel size.</param>
    /// <param name="weight">The weight of the blur.</param>
    public static float[] CreateGaussianBlurKernel(int size, float weight)
    {
        if (size <= 1 || !float.IsFinite(weight) || weight <= 0F)
        {
            return [1F];
        }

        // Compute 2 * (weight * weight) directly; the 1 / (sqrt(2 * pi) * weight) prefactor cancels on normalization
        // and would otherwise overflow to +Infinity for very large finite sigma, causing 0 / 0 = NaN.
        float twoSigmaSq = 2F * (weight * weight);
        if (twoSigmaSq == 0F)
        {
            return [1F];
        }

        float[] kernel = new float[size];

        // When 2 * weight^2 overflows to +Infinity, exp(-x^2 / +Infinity) == 1 for every finite tap -> uniform weights.
        if (!float.IsFinite(twoSigmaSq))
        {
            kernel.AsSpan().Fill(1F / size);
            return kernel;
        }

        float sum = 0F;
        float midpoint = (size - 1) / 2F;

        for (int i = 0; i < size; i++)
        {
            float x = i - midpoint;
            float gx = Numerics.Exp((-x * x) / twoSigmaSq);
            sum += gx;
            kernel[i] = gx;
        }

        // Guard against all taps underflowing to zero (for example, even kernel sizes with tiny sigma).
        if (!(sum > 0F) || !float.IsFinite(sum))
        {
            return [1F];
        }

        // Divide every weight by the accumulated Gaussian sum so the kernel has unit response.
        TensorPrimitives.Divide(kernel, sum, kernel);

        return kernel;
    }

    /// <summary>
    /// Checks whether or not a given NxM matrix is linearly separable, and if so, it extracts the separable components.
    /// These would be two 1D vectors, <paramref name="row"/> of size N and <paramref name="column"/> of size M.
    /// This algorithm runs in O(NM).
    /// </summary>
    /// <param name="matrix">The input 2D matrix to analyze.</param>
    /// <param name="row">The resulting 1D row vector, if possible.</param>
    /// <param name="column">The resulting 1D column vector, if possible.</param>
    /// <returns>Whether or not <paramref name="matrix"/> was linearly separable.</returns>
    public static bool TryGetLinearlySeparableComponents(
        this DenseMatrix<float> matrix,
        [NotNullWhen(true)] out float[]? row,
        [NotNullWhen(true)] out float[]? column)
    {
        int height = matrix.Rows;
        int width = matrix.Columns;

        // This algorithm checks whether the input matrix is linearly separable and extracts two
        // 1D components if possible. Note that for a given NxM matrix that is linearly separable,
        // there exists an infinite number of possible solutions to the system of linear equations
        // representing the possible 1D components that can produce the input matrix as a product.
        // Let's assume we have a 3x3 input matrix to describe the logic. We have the following:
        //
        //     | m11, m12, m13 |                                                  | c1 |
        // M = | m21, m22, m23 |, and we want to find: R = | r1, r2, r3 | and C = | c2 |.
        //     | m31, m32, m33 |                                                  | c3 |
        //
        // We essentially get the following system of linear equations to solve:
        //
        //   / a11 = r1c1
        //   | a12 = r2c1
        //   | a13 = r3c1
        //   | a21 = r1c2                   a11     a12     a13       a11     a12     a13
        //   / a22 = r2c2, which gives us: ----- = ----- = ----- and ----- = ----- = -----.
        //   \ a23 = r3c2                   a21     a22     a23       a31     a32     a33
        //   | a31 = r1c3
        //   | a32 = r2c3
        //   \ a33 = r3c3
        //
        // As we said, there are infinite solutions to this problem (provided the input matrix is in
        // fact linearly separable), but we can look at the equalities above to find a way to define
        // one specific solution that is very easy to calculate (and that is equivalent to all others
        // anyway). In particular, we can see that in order for it to be linearly separable, the matrix
        // needs to have each row linearly dependent on each other. That is, its rank is just 1. This
        // means that we can express the whole matrix as a function of one row vector (any of the rows
        // in the matrix), and a column vector that represents the ratio of each element in a given column
        // j with the corresponding j-th item in the reference row. This same procedure extends naturally
        // to linearly separable 2D matrices of any size, too. So we end up with the following generalized
        // solution for a matrix M of size NxN (or MxN, that works too) and the R and C vectors:
        //
        //     | m11, m12, m13, ..., m1N |                                       | m11/m11 |
        //     | m21, m22, m23, ..., m2N |                                       | m21/m11 |
        // M = | m31, m32, m33, ..., m3N |, R = | m11, m12, m13, ..., m1N |, C = | m31/m11 |.
        //     | ...  ...  ...  ...  ... |                                       |   ...   |
        //     | mN1, mN2, mN3, ..., mNN |                                       | mN1/m11 |
        //
        // So what this algorithm does is just the following:
        //   1) It finds the entry M[pivotY, pivotX] with the largest absolute value so the reference row and
        //      column never divide by zero (for example, Sobel [-1, 0, 1]^T * [1, 2, 1] has zeros on the top row).
        //   2) It computes each column factor C[i] = M[i, pivotX] / M[pivotY, pivotX] and verifies that every
        //      element M[i, j] matches C[i] * M[pivotY, j] within a tolerance scaled by maxAbs.
        //   3) If validation passes, it returns R = M[pivotY, *] and C = M[*, pivotX] / M[pivotY, pivotX].
        if (height <= 0 || width <= 0)
        {
            row = null;
            column = null;
            return false;
        }

        int pivotY = 0;
        int pivotX = 0;
        float maxAbs = 0F;

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                float value = matrix[y, x];
                if (!float.IsFinite(value))
                {
                    row = null;
                    column = null;

                    return false;
                }

                float abs = MathF.Abs(value);
                if (abs > maxAbs)
                {
                    maxAbs = abs;
                    pivotY = y;
                    pivotX = x;
                }
            }
        }

        // An all-zero matrix has rank 0 and trivially factors into zero row and column vectors.
        if (maxAbs == 0F)
        {
            row = new float[width];
            column = new float[height];
            return true;
        }

        float[] tempY = new float[height];
        float pivot = matrix[pivotY, pivotX];
        float tolerance = maxAbs * 0.0001F;

        for (int y = 0; y < height; y++)
        {
            // Divide directly by pivot instead of multiplying by 1 / pivot so subnormal pivots cannot overflow to +Infinity.
            float ratio = matrix[y, pivotX] / pivot;

            for (int x = 0; x < width; x++)
            {
                if (!(MathF.Abs(matrix[y, x] - (ratio * matrix[pivotY, x])) <= tolerance))
                {
                    row = null;
                    column = null;

                    return false;
                }
            }

            tempY[y] = ratio;
        }

        // The row component is the pivot row of the input matrix. Allocate only after validation succeeds.
        float[] tempX = new float[width];
        for (int x = 0; x < width; x++)
        {
            tempX[x] = matrix[pivotY, x];
        }

        row = tempX;
        column = tempY;

        return true;
    }
}
