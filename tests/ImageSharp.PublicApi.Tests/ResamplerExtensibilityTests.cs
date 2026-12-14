// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Transforms;

namespace SixLabors.ImageSharp.PublicApi.Tests;

/// <summary>
/// Verifies that <see cref="IResampler"/>, <see cref="IVectorizedResampler"/>, and
/// <see cref="IResamplingTransformImageProcessor{TPixel}"/> can be implemented outside the ImageSharp assembly.
/// </summary>
public class ResamplerExtensibilityTests
{
    /// <summary>
    /// Verifies that external scalar and vectorized resamplers produce identical results through Resize and DisplacementMap.
    /// </summary>
    [Fact]
    public void ExternalVectorizedResamplerMatchesBuiltInTriangle()
    {
        using Image<Rgba32> source = new(8, 8);
        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                source[x, y] = new Rgba32((byte)(x * 32), (byte)(y * 32), 128, 255);
            }
        }

        using Image<Rgba32> map = new(8, 8, new Rgba32(192, 64, 128, 255));

        using Image<Rgba32> resizedExpected = source.Clone(x => x.Resize(12, 12, KnownResamplers.Triangle));
        using Image<Rgba32> resizedScalar = source.Clone(x => x.Resize(12, 12, default(ExternalScalarTriangleResampler)));
        using Image<Rgba32> resizedVectorized = source.Clone(x => x.Resize(12, 12, default(ExternalVectorizedTriangleResampler)));

        AssertPixelsEqual(resizedExpected, resizedScalar);
        AssertPixelsEqual(resizedExpected, resizedVectorized);

        using Image<Rgba32> displacedExpected = source.Clone(
            x => x.DisplacementMap(map, 4F, PixelComponent.Red, PixelComponent.Green, KnownResamplers.Triangle));

        using Image<Rgba32> displacedVectorized = source.Clone(
            x => x.DisplacementMap(map, 4F, PixelComponent.Red, PixelComponent.Green, default(ExternalVectorizedTriangleResampler)));

        AssertPixelsEqual(displacedExpected, displacedVectorized);
    }

    /// <summary>
    /// Verifies that an external <see cref="IResamplingTransformImageProcessor{TPixel}"/> implementing only
    /// <see cref="IResamplingTransformImageProcessor{TPixel}.ApplyTransform{TResampler}(in TResampler)"/> receives vectorized resamplers
    /// via the default interface forwarding method.
    /// </summary>
    [Fact]
    public void ExternalResamplingProcessorReceivesVectorizedResamplerViaDefaultForwarding()
    {
        using ScalarOnlyResamplingProcessor processor = new();

        KnownResamplers.Bicubic.ApplyTransform(processor);

        Assert.True(processor.Applied);
    }

    /// <summary>
    /// Asserts that two images have identical dimensions and pixel values.
    /// </summary>
    /// <param name="expected">The expected image.</param>
    /// <param name="actual">The actual image.</param>
    private static void AssertPixelsEqual(Image<Rgba32> expected, Image<Rgba32> actual)
    {
        Assert.Equal(expected.Size, actual.Size);

        for (int y = 0; y < expected.Height; y++)
        {
            for (int x = 0; x < expected.Width; x++)
            {
                Assert.Equal(expected[x, y], actual[x, y]);
            }
        }
    }

    /// <summary>
    /// External scalar-only <see cref="IResampler"/> implementing a triangle kernel.
    /// </summary>
    private readonly struct ExternalScalarTriangleResampler : IResampler
    {
        /// <inheritdoc />
        public float Radius => 1F;

        /// <inheritdoc />
        public float GetValue(float x) => MathF.Max(0F, 1F - MathF.Abs(x));

        /// <inheritdoc />
        public void ApplyTransform<TPixel>(IResamplingTransformImageProcessor<TPixel> processor)
            where TPixel : unmanaged, IPixel<TPixel>
            => processor.ApplyTransform(in this);
    }

    /// <summary>
    /// External <see cref="IVectorizedResampler"/> implementing a SIMD triangle kernel.
    /// </summary>
    private readonly struct ExternalVectorizedTriangleResampler : IVectorizedResampler
    {
        /// <inheritdoc />
        public float Radius => 1F;

        /// <inheritdoc />
        public float GetValue(float x) => MathF.Max(0F, 1F - MathF.Abs(x));

        /// <inheritdoc />
        public Vector128<float> GetValue(Vector128<float> x)
            => Vector128.Max(Vector128<float>.Zero, Vector128<float>.One - Vector128.Abs(x));

        /// <inheritdoc />
        public Vector256<float> GetValue(Vector256<float> x)
            => Vector256.Max(Vector256<float>.Zero, Vector256<float>.One - Vector256.Abs(x));

        /// <inheritdoc />
        public Vector512<float> GetValue(Vector512<float> x)
            => Vector512.Max(Vector512<float>.Zero, Vector512<float>.One - Vector512.Abs(x));

        /// <inheritdoc />
        public void ApplyTransform<TPixel>(IResamplingTransformImageProcessor<TPixel> processor)
            where TPixel : unmanaged, IPixel<TPixel>
            => processor.ApplyVectorizedTransform(in this);
    }

    /// <summary>
    /// External <see cref="IResamplingTransformImageProcessor{TPixel}"/> that implements only <see cref="ApplyTransform{TResampler}"/>.
    /// </summary>
    private sealed class ScalarOnlyResamplingProcessor : IResamplingTransformImageProcessor<Rgba32>
    {
        /// <summary>
        /// Gets a value indicating whether <see cref="ApplyTransform{TResampler}"/> was invoked.
        /// </summary>
        public bool Applied { get; private set; }

        /// <inheritdoc />
        public void Execute()
        {
        }

        /// <inheritdoc />
        public void ApplyTransform<TResampler>(in TResampler sampler)
            where TResampler : struct, IResampler
            => this.Applied = true;

        /// <inheritdoc />
        public void Dispose()
        {
        }
    }
}
