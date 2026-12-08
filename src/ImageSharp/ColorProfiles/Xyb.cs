// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.ColorProfiles.WorkingSpaces;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp.ColorProfiles;

/// <summary>
/// Represents an XYB color as defined by the JPEG XL core coding system, ISO/IEC 18181-1.
/// </summary>
/// <remarks>
/// <para>
/// X is half the difference between the transformed long- and medium-wavelength cone responses. Y is their average.
/// B is the transformed short-wavelength cone response. Component values can fall outside the interval from zero to one.
/// </para>
/// <para>
/// XYB originated in the Butteraugli perceptual model and was adopted by JPEG XL.
/// See the <see href="https://jpeg.org/jpegxl/workplan.html">JPEG XL specifications</see> and
/// <see href="https://arxiv.org/html/2506.05987v1">JPEG XL design paper</see>, sections 1.1.12 and 4.2.1.
/// </para>
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
public readonly struct Xyb : IColorProfile<Xyb, CieXyz>
{
    /// <summary>
    /// The cube-root exponent for the shared power helpers.
    /// </summary>
    private const float OneThird = 1F / 3F;

    /// <summary>
    /// Initializes a new instance of the <see cref="Xyb"/> struct.
    /// </summary>
    /// <param name="x">The X opponent component.</param>
    /// <param name="y">The Y opponent component.</param>
    /// <param name="b">The blue absorbance component.</param>
    public Xyb(float x, float y, float b)
    {
        this.X = x;
        this.Y = y;
        this.B = b;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Xyb"/> struct from three components.
    /// </summary>
    /// <param name="source">The X, Y and B components.</param>
    public Xyb(Vector3 source)
        : this(source.X, source.Y, source.Z)
    {
    }

    /// <summary>
    /// Gets the X opponent component.
    /// </summary>
    public float X { get; }

    /// <summary>
    /// Gets the Y opponent component.
    /// </summary>
    public float Y { get; }

    /// <summary>
    /// Gets the blue absorbance component.
    /// </summary>
    public float B { get; }

    /// <summary>
    /// Compares two XYB colors for equality.
    /// </summary>
    /// <param name="left">The first color.</param>
    /// <param name="right">The second color.</param>
    /// <returns>Whether all three components are equal.</returns>
    public static bool operator ==(Xyb left, Xyb right) => left.Equals(right);

    /// <summary>
    /// Compares two XYB colors for inequality.
    /// </summary>
    /// <param name="left">The first color.</param>
    /// <param name="right">The second color.</param>
    /// <returns>Whether any component differs.</returns>
    public static bool operator !=(Xyb left, Xyb right) => !left.Equals(right);

    /// <inheritdoc/>
    public Vector4 ToScaledVector4() => new(this.X, this.Y, this.B, 1F);

    /// <inheritdoc/>
    public static Xyb FromScaledVector4(Vector4 source) => new(source.AsVector3());

    /// <inheritdoc/>
    public static void ToScaledVector4(ReadOnlySpan<Xyb> source, Span<Vector4> destination)
    {
        // Both models store three consecutive floats. Reuse the existing bit-preserving layout conversion.
        Rgb.ToScaledVector4(MemoryMarshal.Cast<Xyb, Rgb>(source), destination);
    }

    /// <inheritdoc/>
    public static void FromScaledVector4(ReadOnlySpan<Vector4> source, Span<Xyb> destination)
        => Rgb.FromScaledVector4(source, MemoryMarshal.Cast<Xyb, Rgb>(destination));

    /// <inheritdoc/>
    public CieXyz ToProfileConnectingSpace(ColorConversionOptions options)
    {
        XybTransform transform = options.PreparedXybTransform;
        InverseOperator operation = new(transform.Inverse, transform.Biases, transform.CubeRootBiases);
        operation.Invoke(this.X, this.Y, this.B, out float x, out float y, out float z);

        return new CieXyz(x, y, z);
    }

    /// <inheritdoc/>
    public static Xyb FromProfileConnectingSpace(ColorConversionOptions options, in CieXyz source)
    {
        XybTransform transform = options.PreparedXybTransform;
        ForwardOperator operation = new(transform.Forward, transform.CubeRootBiases);
        operation.Invoke(source.X, source.Y, source.Z, out float x, out float y, out float b);

        return new Xyb(x, y, b);
    }

    /// <inheritdoc/>
    public static void ToProfileConnectionSpace(ColorConversionOptions options, ReadOnlySpan<Xyb> source, Span<CieXyz> destination)
    {
        Guard.DestinationShouldNotBeTooShort(source, destination, nameof(destination));

        XybTransform transform = options.PreparedXybTransform;
        InverseOperator operation = new(transform.Inverse, transform.Biases, transform.CubeRootBiases);
        ReadOnlySpan<Vector3> packed = MemoryMarshal.Cast<Xyb, Vector3>(source);
        int i = 0;

        // Each register holds one component from consecutive colors. The composed matrix includes the
        // linear RGB/XYZ change of coordinates; no component transfer curve or synthetic alpha is applied.
        // Load all three inputs before storing the matching block, including exact in-place conversion.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint vectorCount = (source.Length - i).Vector512Count<float>();

            for (nuint block = 0; block < vectorCount; block++, i += Vector512<float>.Count)
            {
                SimdUtils.Deinterleave3(packed, i, out Vector512<float> c0, out Vector512<float> c1, out Vector512<float> c2);
                operation.Invoke(c0, c1, c2, out Vector512<float> x, out Vector512<float> y, out Vector512<float> z);
                SimdUtils.Interleave3(x, y, z, ref Unsafe.As<CieXyz, float>(ref destination[i]));
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint vectorCount = (source.Length - i).Vector256Count<float>();

            for (nuint block = 0; block < vectorCount; block++, i += Vector256<float>.Count)
            {
                SimdUtils.Deinterleave3(packed, i, out Vector256<float> c0, out Vector256<float> c1, out Vector256<float> c2);
                operation.Invoke(c0, c1, c2, out Vector256<float> x, out Vector256<float> y, out Vector256<float> z);
                SimdUtils.Interleave3(x, y, z, ref Unsafe.As<CieXyz, float>(ref destination[i]));
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint vectorCount = (source.Length - i).Vector128Count<float>();

            for (nuint block = 0; block < vectorCount; block++, i += Vector128<float>.Count)
            {
                SimdUtils.Deinterleave3(packed, i, out Vector128<float> c0, out Vector128<float> c1, out Vector128<float> c2);
                operation.Invoke(c0, c1, c2, out Vector128<float> x, out Vector128<float> y, out Vector128<float> z);
                SimdUtils.Interleave3(x, y, z, ref Unsafe.As<CieXyz, float>(ref destination[i]));
            }
        }

        // The remaining colors use the same equations and matrix. Read one complete triple before its
        // store so the scalar fallback preserves the SIMD path's layout and in-place behavior.
        for (; i < source.Length; i++)
        {
            Vector3 value = packed[i];
            operation.Invoke(value.X, value.Y, value.Z, out float x, out float y, out float z);
            destination[i] = new CieXyz(x, y, z);
        }
    }

    /// <inheritdoc/>
    public static void FromProfileConnectionSpace(ColorConversionOptions options, ReadOnlySpan<CieXyz> source, Span<Xyb> destination)
    {
        Guard.DestinationShouldNotBeTooShort(source, destination, nameof(destination));

        XybTransform transform = options.PreparedXybTransform;
        ForwardOperator operation = new(transform.Forward, transform.CubeRootBiases);
        ReadOnlySpan<Vector3> packed = MemoryMarshal.Cast<CieXyz, Vector3>(source);
        int i = 0;

        // Each register holds one component from consecutive colors. The composed matrix includes the
        // linear RGB/XYZ change of coordinates; no component transfer curve or synthetic alpha is applied.
        // Load all three inputs before storing the matching block, including exact in-place conversion.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint vectorCount = (source.Length - i).Vector512Count<float>();

            for (nuint block = 0; block < vectorCount; block++, i += Vector512<float>.Count)
            {
                SimdUtils.Deinterleave3(packed, i, out Vector512<float> c0, out Vector512<float> c1, out Vector512<float> c2);
                operation.Invoke(c0, c1, c2, out Vector512<float> x, out Vector512<float> y, out Vector512<float> z);
                SimdUtils.Interleave3(x, y, z, ref Unsafe.As<Xyb, float>(ref destination[i]));
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint vectorCount = (source.Length - i).Vector256Count<float>();

            for (nuint block = 0; block < vectorCount; block++, i += Vector256<float>.Count)
            {
                SimdUtils.Deinterleave3(packed, i, out Vector256<float> c0, out Vector256<float> c1, out Vector256<float> c2);
                operation.Invoke(c0, c1, c2, out Vector256<float> x, out Vector256<float> y, out Vector256<float> z);
                SimdUtils.Interleave3(x, y, z, ref Unsafe.As<Xyb, float>(ref destination[i]));
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint vectorCount = (source.Length - i).Vector128Count<float>();

            for (nuint block = 0; block < vectorCount; block++, i += Vector128<float>.Count)
            {
                SimdUtils.Deinterleave3(packed, i, out Vector128<float> c0, out Vector128<float> c1, out Vector128<float> c2);
                operation.Invoke(c0, c1, c2, out Vector128<float> x, out Vector128<float> y, out Vector128<float> z);
                SimdUtils.Interleave3(x, y, z, ref Unsafe.As<Xyb, float>(ref destination[i]));
            }
        }

        // The remaining colors use the same equations and matrix. Read one complete triple before its
        // store so the scalar fallback preserves the SIMD path's layout and in-place behavior.
        for (; i < source.Length; i++)
        {
            Vector3 value = packed[i];
            operation.Invoke(value.X, value.Y, value.Z, out float x, out float y, out float z);
            destination[i] = new Xyb(x, y, z);
        }
    }

    /// <inheritdoc/>
    public static ChromaticAdaptionWhitePointSource GetChromaticAdaptionWhitePointSource()
        => ChromaticAdaptionWhitePointSource.RgbWorkingSpace;

    /// <inheritdoc/>
    public bool Equals(Xyb other) => this.X == other.X && this.Y == other.Y && this.B == other.B;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is Xyb other && this.Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(this.X, this.Y, this.B);

    /// <inheritdoc/>
    public override string ToString() => FormattableString.Invariant($"Xyb({this.X}, {this.Y}, {this.B})");

    /// <summary>
    /// Applies the prepared XYZ-to-absorbance matrix, roots and opponent mix.
    /// </summary>
    /// <remarks>
    /// The prepared rows contain negative bias, Z, Y and X coefficients. Input [1,Z,Y,X]
    /// retains the native bias-first order through the same homogeneous matrix operation used elsewhere.
    /// </remarks>
    internal readonly struct ForwardOperator
    {
        private readonly Matrix4x4 matrix;
        private readonly Vector3 cubeRootBiases;

        /// <summary>
        /// Initializes a new instance of the <see cref="ForwardOperator"/> struct.
        /// </summary>
        /// <param name="matrix">The prepared homogeneous coefficient rows for input [1,Z,Y,X].</param>
        /// <param name="cubeRootBiases">The signed roots added after the absorbance cube roots.</param>
        public ForwardOperator(in Matrix4x4 matrix, Vector3 cubeRootBiases)
        {
            this.matrix = matrix;
            this.cubeRootBiases = cubeRootBiases;
        }

        /// <summary>
        /// Converts one XYZ sample with the same absorbance, root and opponent order.
        /// </summary>
        /// <param name="cieX">The CIE X component.</param>
        /// <param name="cieY">The CIE Y component.</param>
        /// <param name="cieZ">The CIE Z component.</param>
        /// <param name="x">The X result.</param>
        /// <param name="y">The Y result.</param>
        /// <param name="blue">The B result.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Invoke(
            float cieX,
            float cieY,
            float cieZ,
            out float x,
            out float y,
            out float blue)
        {
            // The leading one selects the embedded negative bias. Z, Y and X then enter in native order.
            // Coefficient rows were permuted during preparation, not during sample traversal.
            Vector4 mixed = Vector4.Transform(new Vector4(1F, cieZ, cieY, cieX), this.matrix);
            float mixed0 = mixed.X;
            float mixed1 = mixed.Y;
            float mixed2 = mixed.Z;

            // Absorbance must be nonnegative before its cube root. Signed root biases follow the root;
            // they are part of XYB's response curve, not a clamp on stored pixel components.
            mixed0 = Numerics.Pow(MathF.Max(0F, mixed0), OneThird) + this.cubeRootBiases.X;
            mixed1 = Numerics.Pow(MathF.Max(0F, mixed1), OneThird) + this.cubeRootBiases.Y;
            mixed2 = Numerics.Pow(MathF.Max(0F, mixed2), OneThird) + this.cubeRootBiases.Z;

            // X is half the long/medium response difference; Y is their average. B retains its response.
            x = 0.5F * (mixed0 - mixed1);
            y = 0.5F * (mixed0 + mixed1);
            blue = mixed2;
        }

        /// <summary>
        /// Converts four XYZ samples with the same absorbance, root and opponent order.
        /// </summary>
        /// <param name="cieX">The CIE X component lanes.</param>
        /// <param name="cieY">The CIE Y component lanes.</param>
        /// <param name="cieZ">The CIE Z component lanes.</param>
        /// <param name="x">The X result lanes.</param>
        /// <param name="y">The Y result lanes.</param>
        /// <param name="blue">The B result lanes.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Invoke(
            Vector128<float> cieX,
            Vector128<float> cieY,
            Vector128<float> cieZ,
            out Vector128<float> x,
            out Vector128<float> y,
            out Vector128<float> blue)
        {
            // The leading one selects the embedded negative bias. Z, Y and X then enter in native order.
            // Coefficient rows were permuted during preparation, not during sample traversal.
            SimdUtils.Transform3(
                in this.matrix,
                Vector128.Create(1F),
                cieZ,
                cieY,
                cieX,
                out Vector128<float> mixed0,
                out Vector128<float> mixed1,
                out Vector128<float> mixed2);

            // Absorbance must be nonnegative before its cube root. Signed root biases follow the root;
            // they are part of XYB's response curve, not a clamp on stored pixel components.
            mixed0 = Vector128_.Pow(Vector128.Max(Vector128<float>.Zero, mixed0), OneThird) + Vector128.Create(this.cubeRootBiases.X);
            mixed1 = Vector128_.Pow(Vector128.Max(Vector128<float>.Zero, mixed1), OneThird) + Vector128.Create(this.cubeRootBiases.Y);
            mixed2 = Vector128_.Pow(Vector128.Max(Vector128<float>.Zero, mixed2), OneThird) + Vector128.Create(this.cubeRootBiases.Z);

            // X is half the long/medium response difference; Y is their average. B retains its response.
            Vector128<float> half = Vector128.Create(0.5F);
            x = half * (mixed0 - mixed1);
            y = half * (mixed0 + mixed1);
            blue = mixed2;
        }

        /// <summary>
        /// Converts eight XYZ samples with the same absorbance, root and opponent order.
        /// </summary>
        /// <param name="cieX">The CIE X component lanes.</param>
        /// <param name="cieY">The CIE Y component lanes.</param>
        /// <param name="cieZ">The CIE Z component lanes.</param>
        /// <param name="x">The X result lanes.</param>
        /// <param name="y">The Y result lanes.</param>
        /// <param name="blue">The B result lanes.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Invoke(
            Vector256<float> cieX,
            Vector256<float> cieY,
            Vector256<float> cieZ,
            out Vector256<float> x,
            out Vector256<float> y,
            out Vector256<float> blue)
        {
            // The leading one selects the embedded negative bias. Z, Y and X then enter in native order.
            // Coefficient rows were permuted during preparation, not during sample traversal.
            SimdUtils.Transform3(
                in this.matrix,
                Vector256.Create(1F),
                cieZ,
                cieY,
                cieX,
                out Vector256<float> mixed0,
                out Vector256<float> mixed1,
                out Vector256<float> mixed2);

            // Absorbance must be nonnegative before its cube root. Signed root biases follow the root;
            // they are part of XYB's response curve, not a clamp on stored pixel components.
            mixed0 = Vector256_.Pow(Vector256.Max(Vector256<float>.Zero, mixed0), OneThird) + Vector256.Create(this.cubeRootBiases.X);
            mixed1 = Vector256_.Pow(Vector256.Max(Vector256<float>.Zero, mixed1), OneThird) + Vector256.Create(this.cubeRootBiases.Y);
            mixed2 = Vector256_.Pow(Vector256.Max(Vector256<float>.Zero, mixed2), OneThird) + Vector256.Create(this.cubeRootBiases.Z);

            // X is half the long/medium response difference; Y is their average. B retains its response.
            Vector256<float> half = Vector256.Create(0.5F);
            x = half * (mixed0 - mixed1);
            y = half * (mixed0 + mixed1);
            blue = mixed2;
        }

        /// <summary>
        /// Converts sixteen XYZ samples with the same absorbance, root and opponent order.
        /// </summary>
        /// <param name="cieX">The CIE X component lanes.</param>
        /// <param name="cieY">The CIE Y component lanes.</param>
        /// <param name="cieZ">The CIE Z component lanes.</param>
        /// <param name="x">The X result lanes.</param>
        /// <param name="y">The Y result lanes.</param>
        /// <param name="blue">The B result lanes.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Invoke(
            Vector512<float> cieX,
            Vector512<float> cieY,
            Vector512<float> cieZ,
            out Vector512<float> x,
            out Vector512<float> y,
            out Vector512<float> blue)
        {
            // The leading one selects the embedded negative bias. Z, Y and X then enter in native order.
            // Coefficient rows were permuted during preparation, not during sample traversal.
            SimdUtils.Transform3(
                in this.matrix,
                Vector512.Create(1F),
                cieZ,
                cieY,
                cieX,
                out Vector512<float> mixed0,
                out Vector512<float> mixed1,
                out Vector512<float> mixed2);

            // Absorbance must be nonnegative before its cube root. Signed root biases follow the root;
            // they are part of XYB's response curve, not a clamp on stored pixel components.
            mixed0 = Vector512_.Pow(Vector512.Max(Vector512<float>.Zero, mixed0), OneThird) + Vector512.Create(this.cubeRootBiases.X);
            mixed1 = Vector512_.Pow(Vector512.Max(Vector512<float>.Zero, mixed1), OneThird) + Vector512.Create(this.cubeRootBiases.Y);
            mixed2 = Vector512_.Pow(Vector512.Max(Vector512<float>.Zero, mixed2), OneThird) + Vector512.Create(this.cubeRootBiases.Z);

            // X is half the long/medium response difference; Y is their average. B retains its response.
            Vector512<float> half = Vector512.Create(0.5F);
            x = half * (mixed0 - mixed1);
            y = half * (mixed0 + mixed1);
            blue = mixed2;
        }
    }

    /// <summary>
    /// Restores linear components from XYB with a prepared absorbance matrix.
    /// </summary>
    /// <remarks>
    /// The matrix determines the output coordinates. Model conversion supplies its composed XYZ matrix;
    /// codec reconstruction supplies the intensity-scaled linear RGB matrix. Both use the same inverse equations.
    /// </remarks>
    internal readonly struct InverseOperator
    {
        private readonly Matrix4x4 matrix;
        private readonly Vector3 biases;
        private readonly Vector3 cubeRootBiases;

        /// <summary>
        /// Initializes a new instance of the <see cref="InverseOperator"/> struct.
        /// </summary>
        /// <param name="matrix">The intensity-scaled absorbance matrix in System.Numerics row-vector order.</param>
        /// <param name="biases">The signed biases added after cubing.</param>
        /// <param name="cubeRootBiases">The signed cube roots subtracted before cubing.</param>
        public InverseOperator(in Matrix4x4 matrix, Vector3 biases, Vector3 cubeRootBiases)
        {
            this.matrix = matrix;
            this.biases = biases;
            this.cubeRootBiases = cubeRootBiases;
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="InverseOperator"/> struct for the selected linear RGB coordinates.
        /// </summary>
        /// <param name="transform">The inverse absorbance matrix, signed biases and original intensity target.</param>
        /// <param name="target">The original compact RGB working space. Its transfer curve is applied separately.</param>
        /// <param name="grayscale">Whether all three results repeat the D65 luminance component.</param>
        /// <exception cref="ArgumentException">The target primaries do not produce an invertible RGB-to-XYZ matrix.</exception>
        public InverseOperator(XybTransform transform, RgbWorkingSpace target, bool grayscale)
        {
            // The coding matrix maps absorbance to linear sRGB. Transpose the serialized row-major
            // coefficients once for System.Numerics row vectors; every SIMD lane uses this same matrix.
            Matrix4x4 inverse = Matrix4x4.Transpose(transform.Inverse);
            RgbWorkingSpace source = KnownRgbWorkingSpaces.SRgb;
            if (grayscale)
            {
                // D65 gray output uses the BT.709 luminance row, as in libjxl.
                // Repeat its column so the existing three-component inverse produces the same gray in X, Y and Z.
                Vector4 luminance = ColorNumerics.Bt709;
                Matrix4x4 gray = new(
                    luminance.X,
                    luminance.X,
                    luminance.X,
                    0F,
                    luminance.Y,
                    luminance.Y,
                    luminance.Y,
                    0F,
                    luminance.Z,
                    luminance.Z,
                    luminance.Z,
                    0F,
                    0F,
                    0F,
                    0F,
                    1F);

                inverse *= gray;
            }
            else if (!target.WhitePoint.Equals(source.WhitePoint) || !target.ChromaticityCoordinates.Equals(source.ChromaticityCoordinates))
            {
                // Both RGB spaces connect through D50-adapted XYZ, as in libjxl.
                // Row vectors therefore use absorbance * sRGB-to-XYZ-D50 * XYZ-D50-to-target.
                // Keep the default sRGB path above free of matrix products that would change its rounding.
                Matrix4x4 adaptation = KnownChromaticAdaptationMatrices.Bradford;
                _ = Matrix4x4.Invert(adaptation, out Matrix4x4 inverseAdaptation);
                Matrix4x4 sourceToD50 = AdaptToD50(source, adaptation, inverseAdaptation);
                if (!TryGetD50ToTargetMatrix(target, out Matrix4x4 d50ToTarget))
                {
                    throw new ArgumentException("The target RGB primaries must produce an invertible matrix.", nameof(target));
                }

                inverse *= sourceToD50 * d50ToTarget;
            }

            // XYB absorbance uses a 255-nit reference. Scale only after composing the coordinate
            // matrices, so linear RGB one represents the original intensity target in every output space.
            this.matrix = inverse * (XybTransform.ReferenceIntensity / transform.IntensityTarget);
            this.biases = transform.Biases;
            this.cubeRootBiases = transform.CubeRootBiases;
        }

        /// <summary>
        /// Gets the matrix from D50-adapted XYZ to the target RGB coordinates.
        /// </summary>
        /// <remarks>
        /// The constructor for the selected linear RGB coordinates uses this matrix. A decoder can call this method first to find target primaries that do not
        /// produce an invertible matrix, with the same arithmetic.
        /// </remarks>
        /// <param name="target">The target RGB working space.</param>
        /// <param name="d50ToTarget">The matrix in row-vector order.</param>
        /// <returns><see langword="true"/> if the target primaries produce an invertible matrix. Otherwise <see langword="false"/>.</returns>
        public static bool TryGetD50ToTargetMatrix(RgbWorkingSpace target, out Matrix4x4 d50ToTarget)
        {
            Matrix4x4 adaptation = KnownChromaticAdaptationMatrices.Bradford;
            _ = Matrix4x4.Invert(adaptation, out Matrix4x4 inverseAdaptation);
            return Matrix4x4.Invert(AdaptToD50(target, adaptation, inverseAdaptation), out d50ToTarget);
        }

        /// <summary>
        /// Adapts each RGB primary's XYZ contribution to the common D50 connection white.
        /// </summary>
        /// <param name="workingSpace">The RGB matrix and its reference white.</param>
        /// <param name="adaptation">The shared Bradford matrix.</param>
        /// <param name="inverseAdaptation">Its inverse, prepared once for both working spaces.</param>
        /// <returns>The RGB-to-D50-XYZ matrix in row-vector order.</returns>
        private static Matrix4x4 AdaptToD50(RgbWorkingSpace workingSpace, Matrix4x4 adaptation, Matrix4x4 inverseAdaptation)
        {
            // Matrix rows contain the red, green and blue contributions to XYZ. Adapt those three
            // vectors through the existing API; no separate chromatic-adaptation formula is required.
            Matrix4x4 matrix = workingSpace.RgbToCieXyzMatrix;
            CieXyz red = new(matrix.M11, matrix.M12, matrix.M13);
            CieXyz green = new(matrix.M21, matrix.M22, matrix.M23);
            CieXyz blue = new(matrix.M31, matrix.M32, matrix.M33);
            (CieXyz From, CieXyz To) whitePoints = (workingSpace.WhitePoint, KnownIlluminants.D50);
            red = VonKriesChromaticAdaptation.Transform(in red, whitePoints, adaptation, inverseAdaptation);
            green = VonKriesChromaticAdaptation.Transform(in green, whitePoints, adaptation, inverseAdaptation);
            blue = VonKriesChromaticAdaptation.Transform(in blue, whitePoints, adaptation, inverseAdaptation);

            return new Matrix4x4(red.X, red.Y, red.Z, 0F, green.X, green.Y, green.Z, 0F, blue.X, blue.Y, blue.Z, 0F, 0F, 0F, 0F, 1F);
        }

        /// <summary>
        /// Applies the inverse opsin equations to one pixel in the same order as each SIMD lane.
        /// </summary>
        /// <param name="x">The X sample.</param>
        /// <param name="y">The Y sample.</param>
        /// <param name="b">The B sample.</param>
        /// <param name="result0">The first transformed component.</param>
        /// <param name="result1">The second transformed component.</param>
        /// <param name="result2">The third transformed component.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Invoke(
            float x,
            float y,
            float b,
            out float result0,
            out float result1,
            out float result2)
        {
            // Undo the opponent mix and the forward transform's cube-root offset before cubing.
            float gammaR = (y + x) - this.cubeRootBiases.X;
            float gammaG = (y - x) - this.cubeRootBiases.Y;
            float gammaB = b - this.cubeRootBiases.Z;

            Vector3 result = this.CubeAndTransform(new Vector3(gammaR, gammaG, gammaB));
            result0 = result.X;
            result1 = result.Y;
            result2 = result.Z;
        }

        /// <summary>
        /// Reconstructs 4 independent pixels; each register holds one component in pixel order.
        /// </summary>
        /// <param name="x">The X samples.</param>
        /// <param name="y">The Y samples.</param>
        /// <param name="b">The B samples.</param>
        /// <param name="result0">The first transformed components.</param>
        /// <param name="result1">The second transformed components.</param>
        /// <param name="result2">The third transformed components.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Invoke(
            Vector128<float> x,
            Vector128<float> y,
            Vector128<float> b,
            out Vector128<float> result0,
            out Vector128<float> result1,
            out Vector128<float> result2)
        {
            // Undo X=(L-M)/2 and Y=(L+M)/2, then remove the cube-root biases in the same order as the scalar path.
            Vector128<float> gammaR = (y + x) - Vector128.Create(this.cubeRootBiases.X);
            Vector128<float> gammaG = (y - x) - Vector128.Create(this.cubeRootBiases.Y);
            Vector128<float> gammaB = b - Vector128.Create(this.cubeRootBiases.Z);

            this.CubeAndTransform(gammaR, gammaG, gammaB, out result0, out result1, out result2);
        }

        /// <summary>
        /// Reconstructs 8 independent pixels; each register holds one component in pixel order.
        /// </summary>
        /// <param name="x">The X samples.</param>
        /// <param name="y">The Y samples.</param>
        /// <param name="b">The B samples.</param>
        /// <param name="result0">The first transformed components.</param>
        /// <param name="result1">The second transformed components.</param>
        /// <param name="result2">The third transformed components.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Invoke(
            Vector256<float> x,
            Vector256<float> y,
            Vector256<float> b,
            out Vector256<float> result0,
            out Vector256<float> result1,
            out Vector256<float> result2)
        {
            // Undo X=(L-M)/2 and Y=(L+M)/2, then remove the cube-root biases in the same order as the scalar path.
            Vector256<float> gammaR = (y + x) - Vector256.Create(this.cubeRootBiases.X);
            Vector256<float> gammaG = (y - x) - Vector256.Create(this.cubeRootBiases.Y);
            Vector256<float> gammaB = b - Vector256.Create(this.cubeRootBiases.Z);

            this.CubeAndTransform(gammaR, gammaG, gammaB, out result0, out result1, out result2);
        }

        /// <summary>
        /// Reconstructs 16 independent pixels; each register holds one component in pixel order.
        /// </summary>
        /// <param name="x">The X samples.</param>
        /// <param name="y">The Y samples.</param>
        /// <param name="b">The B samples.</param>
        /// <param name="result0">The first transformed components.</param>
        /// <param name="result1">The second transformed components.</param>
        /// <param name="result2">The third transformed components.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Invoke(
            Vector512<float> x,
            Vector512<float> y,
            Vector512<float> b,
            out Vector512<float> result0,
            out Vector512<float> result1,
            out Vector512<float> result2)
        {
            // Undo X=(L-M)/2 and Y=(L+M)/2, then remove the cube-root biases in the same order as the scalar path.
            Vector512<float> gammaR = (y + x) - Vector512.Create(this.cubeRootBiases.X);
            Vector512<float> gammaG = (y - x) - Vector512.Create(this.cubeRootBiases.Y);
            Vector512<float> gammaB = b - Vector512.Create(this.cubeRootBiases.Z);

            this.CubeAndTransform(gammaR, gammaG, gammaB, out result0, out result1, out result2);
        }

        /// <summary>
        /// Restores linear components from the three cube-root absorbance components of one pixel.
        /// </summary>
        /// <param name="gamma">The cube-root absorbance components after the input encoding's offsets and domain rules.</param>
        /// <returns>The linear components in the coordinates selected by this operator's matrix.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector3 CubeAndTransform(Vector3 gamma)
        {
            // Cubing restores absorbance. The signed biases remove the forward transform's offsets.
            // Coding XYB retains signed roots; scaled device XYB applies its zero cutoff before this shared stage.
            Vector3 mixed = Vector3.MultiplyAddEstimate(gamma * gamma, gamma, this.biases);
            return Vector3.Transform(mixed, this.matrix);
        }

        /// <summary>
        /// Restores linear components from cube-root absorbance for 4 independent pixels.
        /// </summary>
        /// <param name="gammaR">The first cube-root absorbance components in pixel order.</param>
        /// <param name="gammaG">The second cube-root absorbance components in pixel order.</param>
        /// <param name="gammaB">The third cube-root absorbance components in pixel order.</param>
        /// <param name="result0">The first linear components in pixel order.</param>
        /// <param name="result1">The second linear components in pixel order.</param>
        /// <param name="result2">The third linear components in pixel order.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void CubeAndTransform(
            Vector128<float> gammaR,
            Vector128<float> gammaG,
            Vector128<float> gammaB,
            out Vector128<float> result0,
            out Vector128<float> result1,
            out Vector128<float> result2)
        {
            // Each register holds one component from consecutive pixels. Cube, remove the signed biases,
            // then apply the prepared row-vector matrix in the same order as the scalar pixel operation.
            Vector128<float> mixedR = Vector128.MultiplyAddEstimate(gammaR * gammaR, gammaR, Vector128.Create(this.biases.X));
            Vector128<float> mixedG = Vector128.MultiplyAddEstimate(gammaG * gammaG, gammaG, Vector128.Create(this.biases.Y));
            Vector128<float> mixedB = Vector128.MultiplyAddEstimate(gammaB * gammaB, gammaB, Vector128.Create(this.biases.Z));
            SimdUtils.Transform3(in this.matrix, mixedR, mixedG, mixedB, out result0, out result1, out result2);
        }

        /// <summary>
        /// Restores linear components from cube-root absorbance for 8 independent pixels.
        /// </summary>
        /// <param name="gammaR">The first cube-root absorbance components in pixel order.</param>
        /// <param name="gammaG">The second cube-root absorbance components in pixel order.</param>
        /// <param name="gammaB">The third cube-root absorbance components in pixel order.</param>
        /// <param name="result0">The first linear components in pixel order.</param>
        /// <param name="result1">The second linear components in pixel order.</param>
        /// <param name="result2">The third linear components in pixel order.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void CubeAndTransform(
            Vector256<float> gammaR,
            Vector256<float> gammaG,
            Vector256<float> gammaB,
            out Vector256<float> result0,
            out Vector256<float> result1,
            out Vector256<float> result2)
        {
            // Each register holds one component from consecutive pixels. Cube, remove the signed biases,
            // then apply the prepared row-vector matrix in the same order as the scalar pixel operation.
            Vector256<float> mixedR = Vector256.MultiplyAddEstimate(gammaR * gammaR, gammaR, Vector256.Create(this.biases.X));
            Vector256<float> mixedG = Vector256.MultiplyAddEstimate(gammaG * gammaG, gammaG, Vector256.Create(this.biases.Y));
            Vector256<float> mixedB = Vector256.MultiplyAddEstimate(gammaB * gammaB, gammaB, Vector256.Create(this.biases.Z));
            SimdUtils.Transform3(in this.matrix, mixedR, mixedG, mixedB, out result0, out result1, out result2);
        }

        /// <summary>
        /// Restores linear components from cube-root absorbance for 16 independent pixels.
        /// </summary>
        /// <param name="gammaR">The first cube-root absorbance components in pixel order.</param>
        /// <param name="gammaG">The second cube-root absorbance components in pixel order.</param>
        /// <param name="gammaB">The third cube-root absorbance components in pixel order.</param>
        /// <param name="result0">The first linear components in pixel order.</param>
        /// <param name="result1">The second linear components in pixel order.</param>
        /// <param name="result2">The third linear components in pixel order.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void CubeAndTransform(
            Vector512<float> gammaR,
            Vector512<float> gammaG,
            Vector512<float> gammaB,
            out Vector512<float> result0,
            out Vector512<float> result1,
            out Vector512<float> result2)
        {
            // Each register holds one component from consecutive pixels. Cube, remove the signed biases,
            // then apply the prepared row-vector matrix in the same order as the scalar pixel operation.
            Vector512<float> mixedR = Vector512.MultiplyAddEstimate(gammaR * gammaR, gammaR, Vector512.Create(this.biases.X));
            Vector512<float> mixedG = Vector512.MultiplyAddEstimate(gammaG * gammaG, gammaG, Vector512.Create(this.biases.Y));
            Vector512<float> mixedB = Vector512.MultiplyAddEstimate(gammaB * gammaB, gammaB, Vector512.Create(this.biases.Z));
            SimdUtils.Transform3(in this.matrix, mixedR, mixedG, mixedB, out result0, out result1, out result2);
        }
    }
}
