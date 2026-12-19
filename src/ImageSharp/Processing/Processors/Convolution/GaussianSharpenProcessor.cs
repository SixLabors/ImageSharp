// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Convolution;

/// <summary>
/// Defines Gaussian sharpening (2D unsharp mask) by horizontal and vertical (Sigma, Radius) pairs and sharpening amount.
/// </summary>
/// <remarks>The processor limits each axis to a sigma of 532 pixels and a radius of 1,596 pixels.</remarks>
public sealed class GaussianSharpenProcessor : IImageProcessor
{
    /// <summary>
    /// The default value for <see cref="SigmaX"/> and <see cref="SigmaY"/>.
    /// </summary>
    public const float DefaultSigma = 3F;

    /// <summary>
    /// The default value for <see cref="Amount"/>.
    /// </summary>
    public const float DefaultAmount = 1F;

    /// <summary>
    /// Initializes a new instance of the <see cref="GaussianSharpenProcessor"/> class.
    /// </summary>
    public GaussianSharpenProcessor()
        : this(DefaultSigma)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="GaussianSharpenProcessor"/> class.
    /// </summary>
    /// <param name="sigma">The sigma value representing the weight of the blur along both axes.</param>
    public GaussianSharpenProcessor(float sigma)
        : this(sigma, DefaultAmount, BorderWrappingMode.Repeat, BorderWrappingMode.Repeat)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="GaussianSharpenProcessor"/> class.
    /// </summary>
    /// <param name="sigma">The sigma value representing the weight of the blur along both axes.</param>
    /// <param name="amount">The sharpening strength multiplier.</param>
    public GaussianSharpenProcessor(float sigma, float amount)
        : this(sigma, amount, BorderWrappingMode.Repeat, BorderWrappingMode.Repeat)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="GaussianSharpenProcessor"/> class.
    /// </summary>
    /// <param name="sigma">The sigma value representing the weight of the blur along both axes.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    public GaussianSharpenProcessor(float sigma, BorderWrappingMode borderWrapModeX, BorderWrappingMode borderWrapModeY)
        : this(sigma, DefaultAmount, borderWrapModeX, borderWrapModeY)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="GaussianSharpenProcessor"/> class.
    /// </summary>
    /// <param name="sigma">The sigma value representing the weight of the blur along both axes.</param>
    /// <param name="amount">The sharpening strength multiplier.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    public GaussianSharpenProcessor(float sigma, float amount, BorderWrappingMode borderWrapModeX, BorderWrappingMode borderWrapModeY)
        : this(
            sigma,
            sigma,
            ConvolutionProcessorHelpers.GetDefaultGaussianRadius(sigma),
            ConvolutionProcessorHelpers.GetDefaultGaussianRadius(sigma),
            amount,
            borderWrapModeX,
            borderWrapModeY)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="GaussianSharpenProcessor"/> class.
    /// </summary>
    /// <param name="radius">The radius value representing the size of the area to sample along both axes.</param>
    public GaussianSharpenProcessor(int radius)
        : this(radius / 3F, radius)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="GaussianSharpenProcessor"/> class.
    /// </summary>
    /// <param name="sigma">The sigma value representing the weight of the blur along both axes.</param>
    /// <param name="radius">The radius value representing the size of the area to sample along both axes.</param>
    public GaussianSharpenProcessor(float sigma, int radius)
        : this(sigma, sigma, radius, radius, DefaultAmount, BorderWrappingMode.Repeat, BorderWrappingMode.Repeat)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="GaussianSharpenProcessor"/> class.
    /// </summary>
    /// <param name="sigma">The sigma value representing the weight of the blur along both axes.</param>
    /// <param name="radius">The radius value representing the size of the area to sample along both axes.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    public GaussianSharpenProcessor(float sigma, int radius, BorderWrappingMode borderWrapModeX, BorderWrappingMode borderWrapModeY)
        : this(sigma, sigma, radius, radius, DefaultAmount, borderWrapModeX, borderWrapModeY)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="GaussianSharpenProcessor"/> class.
    /// </summary>
    /// <param name="sigmaX">The horizontal sigma value. Zero skips sharpening along the horizontal axis.</param>
    /// <param name="sigmaY">The vertical sigma value. Zero skips sharpening along the vertical axis.</param>
    /// <param name="radiusX">The horizontal sampling radius. Zero skips sharpening along the horizontal axis.</param>
    /// <param name="radiusY">The vertical sampling radius. Zero skips sharpening along the vertical axis.</param>
    /// <param name="amount">The sharpening strength multiplier.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    public GaussianSharpenProcessor(
        float sigmaX,
        float sigmaY,
        int radiusX,
        int radiusY,
        float amount,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
    {
        Guard.IsTrue(float.IsFinite(sigmaX) && sigmaX >= 0F, nameof(sigmaX), "Sigma must be finite and non-negative.");
        Guard.IsTrue(float.IsFinite(sigmaY) && sigmaY >= 0F, nameof(sigmaY), "Sigma must be finite and non-negative.");
        Guard.MustBeGreaterThanOrEqualTo(radiusX, 0, nameof(radiusX));
        Guard.MustBeGreaterThanOrEqualTo(radiusY, 0, nameof(radiusY));
        Guard.IsTrue(float.IsFinite(amount) && amount >= 0F, nameof(amount), "Amount must be finite and non-negative.");

        this.SigmaX = MathF.Min(sigmaX, ConvolutionProcessorHelpers.MaximumSigma);
        this.SigmaY = MathF.Min(sigmaY, ConvolutionProcessorHelpers.MaximumSigma);
        this.RadiusX = Math.Min(radiusX, ConvolutionProcessorHelpers.MaximumRadius);
        this.RadiusY = Math.Min(radiusY, ConvolutionProcessorHelpers.MaximumRadius);
        this.Amount = amount;
        this.BorderWrapModeX = borderWrapModeX;
        this.BorderWrapModeY = borderWrapModeY;
    }

    /// <summary>
    /// Gets the horizontal sigma value representing the weight of the blur.
    /// </summary>
    public float SigmaX { get; }

    /// <summary>
    /// Gets the vertical sigma value representing the weight of the blur.
    /// </summary>
    public float SigmaY { get; }

    /// <summary>
    /// Gets the horizontal radius defining the size of the area to sample.
    /// </summary>
    public int RadiusX { get; }

    /// <summary>
    /// Gets the vertical radius defining the size of the area to sample.
    /// </summary>
    public int RadiusY { get; }

    /// <summary>
    /// Gets the sharpening strength multiplier.
    /// </summary>
    public float Amount { get; }

    /// <summary>
    /// Gets the <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.
    /// </summary>
    public BorderWrappingMode BorderWrapModeX { get; }

    /// <summary>
    /// Gets the <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.
    /// </summary>
    public BorderWrappingMode BorderWrapModeY { get; }

    /// <inheritdoc />
    public IImageProcessor<TPixel> CreatePixelSpecificProcessor<TPixel>(Configuration configuration, Image<TPixel> source, Rectangle sourceRectangle)
        where TPixel : unmanaged, IPixel<TPixel>
        => new GaussianSharpenProcessor<TPixel>(configuration, this, source, sourceRectangle);

    /// <summary>
    /// Fused SIMD unsharp-mask operator: <c>original + amount * (original - blurred)</c>.
    /// Kept on this non-generic type so JIT and NativeAOT compile it once across all pixel formats.
    /// </summary>
    internal readonly struct UnsharpMaskOperator : ConvolutionOperators.IBinaryOperator<float>
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Invoke(Vector128<float> original, Vector128<float> blurred, in float amount)
            => Vector128.MultiplyAddEstimate(original - blurred, Vector128.Create(amount), original);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Invoke(Vector256<float> original, Vector256<float> blurred, in float amount)
            => Vector256.MultiplyAddEstimate(original - blurred, Vector256.Create(amount), original);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Invoke(Vector512<float> original, Vector512<float> blurred, in float amount)
            => Vector512.MultiplyAddEstimate(original - blurred, Vector512.Create(amount), original);
    }
}
