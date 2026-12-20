// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp.Processing.Processors.Transforms;

/// <summary>
/// Maps destination pixel centers to source edge coordinates in double precision.
/// </summary>
/// <remarks>
/// Source pixel (x, y) covers the half-open interval [x, x + 1) by [y, y + 1). Its center is (x + 0.5, y + 0.5).
/// Double precision prevents exact ties and near-boundary samples from rounding onto the wrong pixel edge in float.
/// Nearest-neighbor and filtered resamplers share this projection so every resampler uses the same source coordinates.
/// </remarks>
internal readonly struct TransformProjection
{
    private readonly double c11;
    private readonly double c12;
    private readonly double c14;
    private readonly double c21;
    private readonly double c22;
    private readonly double c24;
    private readonly double c41;
    private readonly double c42;
    private readonly double c44;
    private readonly double tx;
    private readonly double ty;
    private readonly double det;
    private readonly double invDetHigh;
    private readonly double invDetLow;
    private readonly double minimumW;
    private readonly bool affine;

    /// <summary>
    /// Initializes a new instance of the <see cref="TransformProjection"/> struct for an affine transform.
    /// </summary>
    /// <param name="matrix">The forward affine transform from source edges to destination edges.</param>
    public TransformProjection(Matrix3x2 matrix)
    {
        // Promote the 2x2 linear part to double before forming the adjugate and determinant.
        // The forward map is:
        //   dstX = (srcX * a) + (srcY * c) + tx
        //   dstY = (srcX * b) + (srcY * d) + ty
        // Solving for (srcX, srcY) gives:
        //   srcX = (((dstX - tx) * d) - ((dstY - ty) * c)) / det
        //   srcY = (-((dstX - tx) * b) + ((dstY - ty) * a)) / det
        double a = matrix.M11;
        double b = matrix.M12;
        double c = matrix.M21;
        double d = matrix.M22;

        // Use FusedMultiplyAdd for the 2x2 determinant to avoid catastrophic cancellation
        // when a * d is close to b * c.
        double det = Math.FusedMultiplyAdd(a, d, -(b * c));

        // Scale the determinant into [1, 2) by an exact power of two.
        // Power-of-two scaling changes only the IEEE-754 exponent, so every cofactor keeps its exact
        // mantissa bits while preventing overflow or underflow in the split reciprocal.
        double scale = det != 0D && double.IsFinite(det)
            ? Math.CopySign(Math.ScaleB(1D, -Math.ILogB(Math.Abs(det))), det)
            : 0D;

        this.c11 = d * scale;
        this.c12 = -b * scale;
        this.c21 = -c * scale;
        this.c22 = a * scale;
        this.tx = matrix.M31;
        this.ty = matrix.M32;
        this.det = det * scale;

        // Split 1 / det into high and low reciprocal parts so hardware FMA replaces division
        // with a multiply and a single-rounding FMA while keeping full accuracy.
        if (this.det != 0D)
        {
            Numerics.GetReciprocalParts(this.det, out this.invDetHigh, out this.invDetLow);
        }
        else
        {
            this.invDetHigh = 0D;
            this.invDetLow = 0D;
        }

        this.c44 = this.det;
        this.minimumW = 0D;
        this.affine = true;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TransformProjection"/> struct for a projective transform.
    /// </summary>
    /// <param name="matrix">The forward projective transform from source edges to destination edges.</param>
    public TransformProjection(Matrix4x4 matrix)
    {
        // Promote every forward matrix entry to double so the 4x4 adjugate keeps exact products and
        // avoids float cancellation before the final perspective divide.
        double m11 = matrix.M11;
        double m12 = matrix.M12;
        double m13 = matrix.M13;
        double m14 = matrix.M14;
        double m21 = matrix.M21;
        double m22 = matrix.M22;
        double m23 = matrix.M23;
        double m24 = matrix.M24;
        double m31 = matrix.M31;
        double m32 = matrix.M32;
        double m33 = matrix.M33;
        double m34 = matrix.M34;
        double m41 = matrix.M41;
        double m42 = matrix.M42;
        double m43 = matrix.M43;
        double m44 = matrix.M44;

        // Compute the six 2x2 sub-determinants of the top two rows (rows 1 and 2).
        double a0 = (m11 * m22) - (m12 * m21);
        double a1 = (m11 * m23) - (m13 * m21);
        double a2 = (m11 * m24) - (m14 * m21);
        double a3 = (m12 * m23) - (m13 * m22);
        double a4 = (m12 * m24) - (m14 * m22);
        double a5 = (m13 * m24) - (m14 * m23);

        // Compute the six 2x2 sub-determinants of the bottom two rows (rows 3 and 4).
        double b0 = (m31 * m42) - (m32 * m41);
        double b1 = (m31 * m43) - (m33 * m41);
        double b2 = (m31 * m44) - (m34 * m41);
        double b3 = (m32 * m43) - (m33 * m42);
        double b4 = (m32 * m44) - (m34 * m42);
        double b5 = (m33 * m44) - (m34 * m43);

        // Laplace expansion of det(M) from the 2x2 row minors.
        double det = (a0 * b5) - (a1 * b4) + (a2 * b3) + (a3 * b2) - (a4 * b1) + (a5 * b0);

        // Normalize det into [1, 2) by a power of two and apply the same sign-flipping scale to every
        // adjugate entry. Scaling numerator and denominator by the same factor leaves X/W and Y/W
        // unchanged, guarantees a positive det for minimumW clamping, and keeps exponents in range.
        double scale = det != 0D && double.IsFinite(det)
            ? Math.CopySign(Math.ScaleB(1D, -Math.ILogB(Math.Abs(det))), det)
            : 0D;

        // Destination image points lie on the z = 0 plane: (dstX, dstY, 0, 1).
        // Under row-vector multiplication (dstX, dstY, 0, 1) * adj(M), row 3 of adj(M) multiplies 0
        // and column 3 of adj(M) produces unused Z. Only the nine entries in rows {1, 2, 4} and
        // columns {1, 2, 4} of adj(M) = cofactor(M)^T contribute to (srcX, srcY, W):
        //   c11 = adj[1,1] = +cof(1,1),  c12 = adj[1,2] = +cof(2,1),  c14 = adj[1,4] = +cof(4,1)
        //   c21 = adj[2,1] = +cof(1,2),  c22 = adj[2,2] = +cof(2,2),  c24 = adj[2,4] = +cof(4,2)
        //   c41 = adj[4,1] = +cof(1,4),  c42 = adj[4,2] = +cof(2,4),  c44 = adj[4,4] = +cof(4,4)
        this.c11 = ((m22 * b5) - (m23 * b4) + (m24 * b3)) * scale;
        this.c12 = ((-m12 * b5) + (m13 * b4) - (m14 * b3)) * scale;
        this.c14 = ((-m32 * a5) + (m33 * a4) - (m34 * a3)) * scale;

        this.c21 = ((-m21 * b5) + (m23 * b2) - (m24 * b1)) * scale;
        this.c22 = ((m11 * b5) - (m13 * b2) + (m14 * b1)) * scale;
        this.c24 = ((m31 * a5) - (m33 * a2) + (m34 * a1)) * scale;

        this.c41 = ((-m21 * b3) + (m22 * b1) - (m23 * b0)) * scale;
        this.c42 = ((m11 * b3) - (m12 * b1) + (m13 * b0)) * scale;
        this.c44 = ((m31 * a3) - (m32 * a1) + (m33 * a0)) * scale;

        // Scale the vanishing-line W clamp by normalized det so the un-divided denominator W = det * wInv
        // enforces the same MinimumProjectiveW threshold as the normalized inverse matrix.
        this.det = det * scale;
        this.minimumW = TransformUtilities.MinimumProjectiveW * this.det;
        this.affine = false;
    }

    /// <summary>
    /// Gets a value indicating whether the inverse denominator changes with the destination position.
    /// </summary>
    public bool HasVariableW => !this.affine && (this.c14 != 0D || this.c24 != 0D);

    /// <summary>
    /// Tests whether four corner divisors all exceed the projective lower clamp.
    /// </summary>
    /// <param name="w0">The top-left divisor.</param>
    /// <param name="w1">The top-right divisor.</param>
    /// <param name="w2">The bottom-left divisor.</param>
    /// <param name="w3">The bottom-right divisor.</param>
    /// <returns>True when none of the four corners are clamped to the minimum projective denominator.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsStrictlyAboveMinimumW(double w0, double w1, double w2, double w3)
        => w0 > this.minimumW && w1 > this.minimumW && w2 > this.minimumW && w3 > this.minimumW;

    /// <summary>
    /// Gets a projection for the specified destination row.
    /// </summary>
    /// <param name="y">The destination row index.</param>
    /// <returns>The prepared row projection.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public Row GetRow(int y)
    {
        double edgeY = y + 0.5D;
        if (this.affine)
        {
            // Subtract translation before multiplying by the normalized linear terms
            // so translations near half-pixels keep full double precision.
            double dx = 0.5D - this.tx;
            double dy = edgeY - this.ty;
            double rowX = (dx * this.c11) + (dy * this.c21);
            double rowY = (dx * this.c12) + (dy * this.c22);

            return new Row(
                this.c11,
                this.c12,
                0D,
                rowX,
                rowY,
                this.det,
                this.det,
                this.invDetHigh,
                this.invDetLow,
                0D,
                true);
        }

        // Precompute the constant row terms at destination column 0 (center x = 0.5, y = edgeY).
        double pRowX = (0.5D * this.c11) + (edgeY * this.c21) + this.c41;
        double pRowY = (0.5D * this.c12) + (edgeY * this.c22) + this.c42;
        double pRowW = (0.5D * this.c14) + (edgeY * this.c24) + this.c44;

        return new Row(
            this.c11,
            this.c12,
            this.c14,
            pRowX,
            pRowY,
            pRowW,
            this.det,
            0D,
            0D,
            this.minimumW,
            false);
    }

    /// <summary>
    /// Gets the filter scale at a projected source edge position.
    /// </summary>
    /// <param name="edgeX">The source horizontal coordinate measured from the image edge.</param>
    /// <param name="edgeY">The source vertical coordinate measured from the image edge.</param>
    /// <param name="w">The inverse projection divisor returned by <see cref="Row"/>.</param>
    /// <returns>The filter scale on each source axis.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public Vector2 GetScale(double edgeX, double edgeY, double w)
    {
        double hx = this.c11;
        double hy = this.c12;
        double vx = this.c21;
        double vy = this.c22;

        // By the quotient rule, d(N / W)/dx = (N' - (N / W) * W') / W.
        // If W is clamped at minimumW, W is locally constant so W' = 0.
        if (!this.affine && w > this.minimumW)
        {
            hx -= edgeX * this.c14;
            hy -= edgeY * this.c14;
            vx -= edgeX * this.c24;
            vy -= edgeY * this.c24;
        }

        double invW = 1D / w;

        return TransformSampling.GetSamplingScale(
            new Vector2((float)(hx * invW), (float)(hy * invW)),
            new Vector2((float)(vx * invW), (float)(vy * invW)));
    }

    /// <summary>
    /// Gets an upper bound on the filter scale before the source coordinates wrap.
    /// </summary>
    /// <param name="destination">The destination size.</param>
    /// <returns>The upper bound on each source axis.</returns>
    public Vector2 GetMaximumScale(Size destination)
    {
        // W is linear. Its minimum is at the corner opposite its gradient.
        int x = this.c14 < 0D ? destination.Width - 1 : 0;
        int y = this.c24 < 0D ? destination.Height - 1 : 0;
        this.GetRow(y).Invoke(x, out _, out _, out double w);

        // The filter width depends on the change in the projected position.
        // A repeated image can be many tiles away from the first source pixel.
        // Use the destination limits so a whole tile shift does not change the scale.
        double acrossX = this.GetMaximumStep(this.c11, this.c21, this.c41, this.c14, this.c24, destination.Height, w);
        double acrossY = this.GetMaximumStep(this.c12, this.c22, this.c42, this.c14, this.c24, destination.Height, w);
        double downX = this.GetMaximumStep(this.c21, this.c11, this.c41, this.c24, this.c14, destination.Width, w);
        double downY = this.GetMaximumStep(this.c22, this.c12, this.c42, this.c24, this.c14, destination.Width, w);

        return TransformSampling.GetSamplingScale(
            new Vector2((float)acrossX, (float)acrossY),
            new Vector2((float)downX, (float)downY));
    }

    /// <summary>
    /// Bounds the change in one source coordinate for a step along one destination axis.
    /// </summary>
    /// <param name="step">The numerator step along this axis.</param>
    /// <param name="cross">The numerator step along the other axis.</param>
    /// <param name="offset">The constant part of the numerator.</param>
    /// <param name="wStep">The divisor step along this axis.</param>
    /// <param name="wCross">The divisor step along the other axis.</param>
    /// <param name="length">The number of pixels on the other axis.</param>
    /// <param name="w">The smallest divisor in the destination.</param>
    /// <returns>The largest possible step in source pixels.</returns>
    private double GetMaximumStep(double step, double cross, double offset, double wStep, double wCross, int length, double w)
    {
        // A constant divisor on this axis cancels one factor of W. Keep this
        // bound tight so magnification can use the fixed-width SIMD filter.
        if (wStep == 0)
        {
            return Math.Abs(step) / w;
        }

        // For the projection N / W the derivative is (N' W - N W') / W².
        // The terms on the step axis cancel. The remaining numerator is linear
        // on the other axis, so its largest magnitude is at one of the two ends.
        double slope = (step * wCross) - (cross * wStep);
        double intercept = (step * this.c44) - (offset * wStep);
        double first = intercept + (0.5D * slope);
        double last = intercept + ((length - 0.5D) * slope);
        double maximum = Math.Max(Math.Abs(first), Math.Abs(last)) / w;

        // Where W is clamped, only the numerator changes.
        return (w == this.minimumW ? Math.Max(maximum, Math.Abs(step)) : maximum) / w;
    }

    /// <summary>
    /// Evaluates the inverse map on one destination row.
    /// </summary>
    public readonly struct Row
    {
        private readonly double c11;
        private readonly double c12;
        private readonly double c14;
        private readonly double rowX;
        private readonly double rowY;
        private readonly double rowW;
        private readonly double det;
        private readonly double invDetHigh;
        private readonly double invDetLow;
        private readonly double minimumW;
        private readonly bool affine;

        /// <summary>
        /// Initializes a new instance of the <see cref="Row"/> struct.
        /// </summary>
        /// <param name="c11">The column step for the X numerator.</param>
        /// <param name="c12">The column step for the Y numerator.</param>
        /// <param name="c14">The column step for the W denominator.</param>
        /// <param name="rowX">The X numerator at column 0.</param>
        /// <param name="rowY">The Y numerator at column 0.</param>
        /// <param name="rowW">The W denominator at column 0.</param>
        /// <param name="det">The normalized affine determinant.</param>
        /// <param name="invDetHigh">The high part of the affine reciprocal determinant.</param>
        /// <param name="invDetLow">The low part of the affine reciprocal determinant.</param>
        /// <param name="minimumW">The lower clamp for the projective denominator.</param>
        /// <param name="affine">Whether the transform has a constant affine denominator.</param>
        internal Row(
            double c11,
            double c12,
            double c14,
            double rowX,
            double rowY,
            double rowW,
            double det,
            double invDetHigh,
            double invDetLow,
            double minimumW,
            bool affine)
        {
            this.c11 = c11;
            this.c12 = c12;
            this.c14 = c14;
            this.rowX = rowX;
            this.rowY = rowY;
            this.rowW = rowW;
            this.det = det;
            this.invDetHigh = invDetHigh;
            this.invDetLow = invDetLow;
            this.minimumW = minimumW;
            this.affine = affine;
        }

        /// <summary>
        /// Maps one destination center to source edge coordinates.
        /// </summary>
        /// <param name="column">The destination column.</param>
        /// <param name="edgeX">The source X coordinate measured from the image edge.</param>
        /// <param name="edgeY">The source Y coordinate measured from the image edge.</param>
        /// <param name="divisor">The projection divisor.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Invoke(int column, out double edgeX, out double edgeY, out double divisor)
        {
            double x = column;
            double numX = double.MultiplyAddEstimate(x, this.c11, this.rowX);
            double numY = double.MultiplyAddEstimate(x, this.c12, this.rowY);

            if (this.affine)
            {
                divisor = this.det;
                edgeX = Numerics.DivideByReciprocalParts(numX, this.det, this.invDetHigh, this.invDetLow);
                edgeY = Numerics.DivideByReciprocalParts(numY, this.det, this.invDetHigh, this.invDetLow);
                return;
            }

            divisor = Math.Max(double.MultiplyAddEstimate(x, this.c14, this.rowW), this.minimumW);
            edgeX = numX / divisor;
            edgeY = numY / divisor;
        }

        /// <summary>
        /// Maps consecutive destination centers on this row to source edge coordinates.
        /// </summary>
        /// <param name="startColumn">The first destination column to map.</param>
        /// <param name="edgeX">The destination buffer for source X edge coordinates.</param>
        /// <param name="edgeY">The destination buffer for source Y edge coordinates.</param>
        public void Project(int startColumn, Span<double> edgeX, Span<double> edgeY)
        {
            ref double xBase = ref MemoryMarshal.GetReference(edgeX);
            ref double yBase = ref MemoryMarshal.GetReference(edgeY);
            int count = edgeX.Length;
            int i = 0;

            // Process 8 columns per iteration in Vector512<double>, then 4 in Vector256<double>,
            // then 2 in Vector128<double>, and finish the scalar remainder.
            // Every lane evaluates the exact same MultiplyAddEstimate and split-reciprocal or
            // division sequence as scalar Invoke so SIMD and scalar results are bit-identical.
            if (Vector512.IsHardwareAccelerated && count >= Vector512<double>.Count)
            {
                Vector512<double> vC11 = Vector512.Create(this.c11);
                Vector512<double> vC12 = Vector512.Create(this.c12);
                Vector512<double> vRowX = Vector512.Create(this.rowX);
                Vector512<double> vRowY = Vector512.Create(this.rowY);
                Vector512<double> step = Vector512.Create(8D);

                // Lanes 0..7 hold consecutive absolute destination column indices [c, c + 1, ..., c + 7].
                Vector512<double> columns = Vector512.Create(
                    startColumn,
                    startColumn + 1D,
                    startColumn + 2D,
                    startColumn + 3D,
                    startColumn + 4D,
                    startColumn + 5D,
                    startColumn + 6D,
                    startColumn + 7D);

                if (this.affine)
                {
                    Vector512<double> vHigh = Vector512.Create(this.invDetHigh);
                    Vector512<double> vLow = Vector512.Create(this.invDetLow);

                    for (; i <= count - Vector512<double>.Count; i += Vector512<double>.Count, columns += step)
                    {
                        Vector512<double> numX = Vector512.MultiplyAddEstimate(columns, vC11, vRowX);
                        Vector512<double> numY = Vector512.MultiplyAddEstimate(columns, vC12, vRowY);

                        Vector512_.DivideByReciprocalParts(numX, vHigh, vLow).StoreUnsafe(ref xBase, (nuint)i);
                        Vector512_.DivideByReciprocalParts(numY, vHigh, vLow).StoreUnsafe(ref yBase, (nuint)i);
                    }
                }
                else
                {
                    Vector512<double> vC14 = Vector512.Create(this.c14);
                    Vector512<double> vRowW = Vector512.Create(this.rowW);
                    Vector512<double> vMinimumW = Vector512.Create(this.minimumW);

                    for (; i <= count - Vector512<double>.Count; i += Vector512<double>.Count, columns += step)
                    {
                        Vector512<double> numX = Vector512.MultiplyAddEstimate(columns, vC11, vRowX);
                        Vector512<double> numY = Vector512.MultiplyAddEstimate(columns, vC12, vRowY);
                        Vector512<double> w = Vector512.Max(Vector512.MultiplyAddEstimate(columns, vC14, vRowW), vMinimumW);

                        (numX / w).StoreUnsafe(ref xBase, (nuint)i);
                        (numY / w).StoreUnsafe(ref yBase, (nuint)i);
                    }
                }
            }

            if (Vector256.IsHardwareAccelerated && count - i >= Vector256<double>.Count)
            {
                Vector256<double> vC11 = Vector256.Create(this.c11);
                Vector256<double> vC12 = Vector256.Create(this.c12);
                Vector256<double> vRowX = Vector256.Create(this.rowX);
                Vector256<double> vRowY = Vector256.Create(this.rowY);
                Vector256<double> step = Vector256.Create(4D);
                double baseCol = startColumn + i;

                // Lanes 0..3 hold four consecutive column indices.
                Vector256<double> columns = Vector256.Create(baseCol, baseCol + 1D, baseCol + 2D, baseCol + 3D);

                if (this.affine)
                {
                    Vector256<double> vDet = Vector256.Create(this.det);
                    Vector256<double> vHigh = Vector256.Create(this.invDetHigh);
                    Vector256<double> vLow = Vector256.Create(this.invDetLow);

                    for (; i <= count - Vector256<double>.Count; i += Vector256<double>.Count, columns += step)
                    {
                        Vector256<double> numX = Vector256.MultiplyAddEstimate(columns, vC11, vRowX);
                        Vector256<double> numY = Vector256.MultiplyAddEstimate(columns, vC12, vRowY);

                        Vector256_.DivideByReciprocalParts(numX, vDet, vHigh, vLow).StoreUnsafe(ref xBase, (nuint)i);
                        Vector256_.DivideByReciprocalParts(numY, vDet, vHigh, vLow).StoreUnsafe(ref yBase, (nuint)i);
                    }
                }
                else
                {
                    Vector256<double> vC14 = Vector256.Create(this.c14);
                    Vector256<double> vRowW = Vector256.Create(this.rowW);
                    Vector256<double> vMinimumW = Vector256.Create(this.minimumW);

                    for (; i <= count - Vector256<double>.Count; i += Vector256<double>.Count, columns += step)
                    {
                        Vector256<double> numX = Vector256.MultiplyAddEstimate(columns, vC11, vRowX);
                        Vector256<double> numY = Vector256.MultiplyAddEstimate(columns, vC12, vRowY);
                        Vector256<double> w = Vector256.Max(Vector256.MultiplyAddEstimate(columns, vC14, vRowW), vMinimumW);

                        (numX / w).StoreUnsafe(ref xBase, (nuint)i);
                        (numY / w).StoreUnsafe(ref yBase, (nuint)i);
                    }
                }
            }

            if (Vector128.IsHardwareAccelerated && count - i >= Vector128<double>.Count)
            {
                Vector128<double> vC11 = Vector128.Create(this.c11);
                Vector128<double> vC12 = Vector128.Create(this.c12);
                Vector128<double> vRowX = Vector128.Create(this.rowX);
                Vector128<double> vRowY = Vector128.Create(this.rowY);
                Vector128<double> step = Vector128.Create(2D);
                double baseCol = startColumn + i;

                // Lanes 0..1 hold two consecutive column indices.
                Vector128<double> columns = Vector128.Create(baseCol, baseCol + 1D);

                if (this.affine)
                {
                    Vector128<double> vDet = Vector128.Create(this.det);
                    Vector128<double> vHigh = Vector128.Create(this.invDetHigh);
                    Vector128<double> vLow = Vector128.Create(this.invDetLow);

                    for (; i <= count - Vector128<double>.Count; i += Vector128<double>.Count, columns += step)
                    {
                        Vector128<double> numX = Vector128.MultiplyAddEstimate(columns, vC11, vRowX);
                        Vector128<double> numY = Vector128.MultiplyAddEstimate(columns, vC12, vRowY);

                        Vector128_.DivideByReciprocalParts(numX, vDet, vHigh, vLow).StoreUnsafe(ref xBase, (nuint)i);
                        Vector128_.DivideByReciprocalParts(numY, vDet, vHigh, vLow).StoreUnsafe(ref yBase, (nuint)i);
                    }
                }
                else
                {
                    Vector128<double> vC14 = Vector128.Create(this.c14);
                    Vector128<double> vRowW = Vector128.Create(this.rowW);
                    Vector128<double> vMinimumW = Vector128.Create(this.minimumW);

                    for (; i <= count - Vector128<double>.Count; i += Vector128<double>.Count, columns += step)
                    {
                        Vector128<double> numX = Vector128.MultiplyAddEstimate(columns, vC11, vRowX);
                        Vector128<double> numY = Vector128.MultiplyAddEstimate(columns, vC12, vRowY);
                        Vector128<double> w = Vector128.Max(Vector128.MultiplyAddEstimate(columns, vC14, vRowW), vMinimumW);

                        (numX / w).StoreUnsafe(ref xBase, (nuint)i);
                        (numY / w).StoreUnsafe(ref yBase, (nuint)i);
                    }
                }
            }

            // Handle any remaining columns when count is not a multiple of the active SIMD width.
            for (; i < count; i++)
            {
                this.Invoke(startColumn + i, out double ex, out double ey, out _);
                edgeX[i] = ex;
                edgeY[i] = ey;
            }
        }

        /// <summary>
        /// Maps consecutive destination centers on this row to source edge coordinates and projective divisors.
        /// </summary>
        /// <param name="startColumn">The first destination column to map.</param>
        /// <param name="edgeX">The destination buffer for source X edge coordinates.</param>
        /// <param name="edgeY">The destination buffer for source Y edge coordinates.</param>
        /// <param name="divisors">The destination buffer for projective W divisors.</param>
        public void Project(int startColumn, Span<double> edgeX, Span<double> edgeY, Span<double> divisors)
        {
            ref double xBase = ref MemoryMarshal.GetReference(edgeX);
            ref double yBase = ref MemoryMarshal.GetReference(edgeY);
            ref double wBase = ref MemoryMarshal.GetReference(divisors);
            int count = edgeX.Length;
            int i = 0;

            // Callers invoke this overload for variable-W projective downsampling, which needs
            // the clamped divisor W alongside (edgeX, edgeY) to compute the per-pixel filter scale.
            if (Vector512.IsHardwareAccelerated && count >= Vector512<double>.Count)
            {
                Vector512<double> vC11 = Vector512.Create(this.c11);
                Vector512<double> vC12 = Vector512.Create(this.c12);
                Vector512<double> vC14 = Vector512.Create(this.c14);
                Vector512<double> vRowX = Vector512.Create(this.rowX);
                Vector512<double> vRowY = Vector512.Create(this.rowY);
                Vector512<double> vRowW = Vector512.Create(this.rowW);
                Vector512<double> vMinimumW = Vector512.Create(this.minimumW);
                Vector512<double> step = Vector512.Create(8D);

                Vector512<double> columns = Vector512.Create(
                    startColumn,
                    startColumn + 1D,
                    startColumn + 2D,
                    startColumn + 3D,
                    startColumn + 4D,
                    startColumn + 5D,
                    startColumn + 6D,
                    startColumn + 7D);

                for (; i <= count - Vector512<double>.Count; i += Vector512<double>.Count, columns += step)
                {
                    Vector512<double> numX = Vector512.MultiplyAddEstimate(columns, vC11, vRowX);
                    Vector512<double> numY = Vector512.MultiplyAddEstimate(columns, vC12, vRowY);
                    Vector512<double> w = Vector512.Max(Vector512.MultiplyAddEstimate(columns, vC14, vRowW), vMinimumW);

                    (numX / w).StoreUnsafe(ref xBase, (nuint)i);
                    (numY / w).StoreUnsafe(ref yBase, (nuint)i);
                    w.StoreUnsafe(ref wBase, (nuint)i);
                }
            }

            if (Vector256.IsHardwareAccelerated && count - i >= Vector256<double>.Count)
            {
                Vector256<double> vC11 = Vector256.Create(this.c11);
                Vector256<double> vC12 = Vector256.Create(this.c12);
                Vector256<double> vC14 = Vector256.Create(this.c14);
                Vector256<double> vRowX = Vector256.Create(this.rowX);
                Vector256<double> vRowY = Vector256.Create(this.rowY);
                Vector256<double> vRowW = Vector256.Create(this.rowW);
                Vector256<double> vMinimumW = Vector256.Create(this.minimumW);
                Vector256<double> step = Vector256.Create(4D);
                double baseCol = startColumn + i;

                Vector256<double> columns = Vector256.Create(baseCol, baseCol + 1D, baseCol + 2D, baseCol + 3D);

                for (; i <= count - Vector256<double>.Count; i += Vector256<double>.Count, columns += step)
                {
                    Vector256<double> numX = Vector256.MultiplyAddEstimate(columns, vC11, vRowX);
                    Vector256<double> numY = Vector256.MultiplyAddEstimate(columns, vC12, vRowY);
                    Vector256<double> w = Vector256.Max(Vector256.MultiplyAddEstimate(columns, vC14, vRowW), vMinimumW);

                    (numX / w).StoreUnsafe(ref xBase, (nuint)i);
                    (numY / w).StoreUnsafe(ref yBase, (nuint)i);
                    w.StoreUnsafe(ref wBase, (nuint)i);
                }
            }

            if (Vector128.IsHardwareAccelerated && count - i >= Vector128<double>.Count)
            {
                Vector128<double> vC11 = Vector128.Create(this.c11);
                Vector128<double> vC12 = Vector128.Create(this.c12);
                Vector128<double> vC14 = Vector128.Create(this.c14);
                Vector128<double> vRowX = Vector128.Create(this.rowX);
                Vector128<double> vRowY = Vector128.Create(this.rowY);
                Vector128<double> vRowW = Vector128.Create(this.rowW);
                Vector128<double> vMinimumW = Vector128.Create(this.minimumW);
                Vector128<double> step = Vector128.Create(2D);
                double baseCol = startColumn + i;

                Vector128<double> columns = Vector128.Create(baseCol, baseCol + 1D);

                for (; i <= count - Vector128<double>.Count; i += Vector128<double>.Count, columns += step)
                {
                    Vector128<double> numX = Vector128.MultiplyAddEstimate(columns, vC11, vRowX);
                    Vector128<double> numY = Vector128.MultiplyAddEstimate(columns, vC12, vRowY);
                    Vector128<double> w = Vector128.Max(Vector128.MultiplyAddEstimate(columns, vC14, vRowW), vMinimumW);

                    (numX / w).StoreUnsafe(ref xBase, (nuint)i);
                    (numY / w).StoreUnsafe(ref yBase, (nuint)i);
                    w.StoreUnsafe(ref wBase, (nuint)i);
                }
            }

            // Handle any remaining columns when count is not a multiple of the active SIMD width.
            for (; i < count; i++)
            {
                this.Invoke(startColumn + i, out double ex, out double ey, out double w);
                edgeX[i] = ex;
                edgeY[i] = ey;
                divisors[i] = w;
            }
        }
    }
}
