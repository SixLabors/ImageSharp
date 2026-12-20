// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Collections.Concurrent;
using System.Numerics;
using System.Numerics.Tensors;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp.Processing.Processors.Convolution.Parameters;

/// <summary>
/// Provides parameters to be used in the <see cref="BokehBlurProcessor{TPixel}"/>.
/// </summary>
internal static class BokehBlurKernelDataProvider
{
    /// <summary>
    /// Reuses kernels up to the default radius. Larger kernels live only as long as the processor.
    /// </summary>
    private static readonly ConcurrentDictionary<BokehBlurParameters, BokehBlurKernelData> Cache = new();

    /// <summary>
    /// Gets the kernel scales to adjust the component values in each kernel
    /// </summary>
    private static float[] KernelScales { get; } = [1.4f, 1.2f, 1.2f, 1.2f, 1.2f, 1.2f];

    /// <summary>
    /// Gets the available bokeh blur kernel parameters
    /// </summary>
    private static Vector4[][] KernelComponents { get; } =
    [

        // 1 component
        [new Vector4(0.862325f, 1.624835f, 0.767583f, 1.862321f)],

        // 2 components
        [
            new Vector4(0.886528f, 5.268909f, 0.411259f, -0.548794f),
            new Vector4(1.960518f, 1.558213f, 0.513282f, 4.56111f)
        ],

        // 3 components
        [
            new Vector4(2.17649f, 5.043495f, 1.621035f, -2.105439f),
            new Vector4(1.019306f, 9.027613f, -0.28086f, -0.162882f),
            new Vector4(2.81511f, 1.597273f, -0.366471f, 10.300301f)
        ],

        // 4 components
        [
            new Vector4(4.338459f, 1.553635f, -5.767909f, 46.164397f),
            new Vector4(3.839993f, 4.693183f, 9.795391f, -15.227561f),
            new Vector4(2.791880f, 8.178137f, -3.048324f, 0.302959f),
            new Vector4(1.342190f, 12.328289f, 0.010001f, 0.244650f)
        ],

        // 5 components
        [
            new Vector4(4.892608f, 1.685979f, -22.356787f, 85.91246f),
            new Vector4(4.71187f, 4.998496f, 35.918936f, -28.875618f),
            new Vector4(4.052795f, 8.244168f, -13.212253f, -1.578428f),
            new Vector4(2.929212f, 11.900859f, 0.507991f, 1.816328f),
            new Vector4(1.512961f, 16.116382f, 0.138051f, -0.01f)
        ],

        // 6 components
        [
            new Vector4(5.143778f, 2.079813f, -82.326596f, 111.231024f),
            new Vector4(5.612426f, 6.153387f, 113.878661f, 58.004879f),
            new Vector4(5.982921f, 9.802895f, 39.479083f, -162.028887f),
            new Vector4(6.505167f, 11.059237f, -71.286026f, 95.027069f),
            new Vector4(3.869579f, 14.81052f, 1.405746f, -3.704914f),
            new Vector4(2.201904f, 19.032909f, -0.152784f, -0.107988f)
        ]
    ];

    /// <summary>
    /// Gets the bokeh blur kernel data for the specified parameters.
    /// </summary>
    /// <param name="radius">The value representing the size of the area to sample.</param>
    /// <param name="kernelSize">The size of each kernel to compute.</param>
    /// <param name="componentsCount">The number of components to use to approximate the original 2D bokeh blur convolution kernel.</param>
    /// <returns>A <see cref="BokehBlurKernelData"/> instance with the kernel data for the current parameters.</returns>
    public static BokehBlurKernelData GetBokehBlurKernelData(
        int radius,
        int kernelSize,
        int componentsCount)
    {
        // The total size of all cached kernels grows with the square of the largest radius.
        // Keep the common sizes and build larger kernels in one pass per component.
        bool cache = radius <= BokehBlurProcessor.DefaultRadius;
        BokehBlurParameters parameters = new(radius, componentsCount);
        if (cache && Cache.TryGetValue(parameters, out BokehBlurKernelData cached))
        {
            return cached;
        }

        (Vector4[] kernelParameters, float kernelsScale) = GetParameters(componentsCount);
        Complex64[][] kernels = CreateComplexKernels(kernelParameters, radius, kernelSize, kernelsScale);
        NormalizeKernels(kernels, kernelParameters);

        BokehBlurKernelData info = new(kernelParameters, kernels);
        if (cache)
        {
            Cache.TryAdd(parameters, info);
        }

        return info;
    }

    /// <summary>
    /// Gets the kernel parameters and scaling factor for the current count value in the current instance
    /// </summary>
    private static (Vector4[] Parameters, float Scale) GetParameters(int componentsCount)
    {
        // Prepare the kernel components
        int index = Math.Max(0, Math.Min(componentsCount - 1, KernelComponents.Length));

        return (KernelComponents[index], KernelScales[index]);
    }

    /// <summary>
    /// Creates the collection of complex 1D kernels with the specified parameters
    /// </summary>
    /// <param name="kernelParameters">The parameters to use to normalize the kernels</param>
    /// <param name="radius">The value representing the size of the area to sample.</param>
    /// <param name="kernelSize">The size of each kernel to compute.</param>
    /// <param name="kernelsScale">The scale factor for each kernel.</param>
    private static Complex64[][] CreateComplexKernels(
        Vector4[] kernelParameters,
        int radius,
        int kernelSize,
        float kernelsScale)
    {
        Complex64[][] kernels = new Complex64[kernelParameters.Length][];
        for (int i = 0; i < kernelParameters.Length; i++)
        {
            Vector4 parameters = kernelParameters[i];
            kernels[i] = CreateComplex1DKernel(radius, kernelSize, kernelsScale, parameters.X, parameters.Y);
        }

        return kernels;
    }

    /// <summary>
    /// Creates a complex 1D kernel with the specified parameters
    /// </summary>
    /// <param name="radius">The value representing the size of the area to sample.</param>
    /// <param name="kernelSize">The size of each kernel to compute.</param>
    /// <param name="kernelsScale">The scale factor for each kernel.</param>
    /// <param name="a">The exponential parameter for each complex component</param>
    /// <param name="b">The angle component for each complex component</param>
    private static Complex64[] CreateComplex1DKernel(
        int radius,
        int kernelSize,
        float kernelsScale,
        float a,
        float b)
    {
        Complex64[] kernel = new Complex64[kernelSize];
        float inverseRadius = 1F / radius;

        // The squared distance is the same on both sides of the center.
        kernel[radius] = new Complex64(1F, 0F);
        for (int i = 1; i <= radius; i++)
        {
            float value = i * kernelsScale * inverseRadius;
            value *= value;

            float magnitude = Numerics.Exp(-a * value);
            Complex64 weight = new(magnitude * MathF.Cos(b * value), magnitude * MathF.Sin(b * value));
            kernel[radius - i] = weight;
            kernel[radius + i] = weight;
        }

        return kernel;
    }

    /// <summary>
    /// Normalizes the kernels with respect to A * real + B * imaginary
    /// </summary>
    /// <param name="kernels">The current convolution kernels to normalize</param>
    /// <param name="kernelParameters">The parameters to use to normalize the kernels</param>
    private static void NormalizeKernels(Complex64[][] kernels, Vector4[] kernelParameters)
    {
        // Both passes use the same complex kernel. The sum of all products k[j] * k[m]
        // equals the square of the sum of k. Accumulate in double precision because
        // components can have opposite signs and nearly cancel each other.
        double total = 0;
        for (int i = 0; i < kernels.Length; i++)
        {
            Complex sum = Complex.Zero;
            foreach (Complex64 weight in kernels[i])
            {
                sum += new Complex(weight.Real, weight.Imaginary);
            }

            Complex response = sum * sum;
            Vector4 parameters = kernelParameters[i];
            total += (parameters.Z * response.Real) + (parameters.W * response.Imaginary);
        }

        // Each pass applies the scale once. Their product must give a unit response.
        float scalar = (float)(1D / Math.Sqrt(total));
        foreach (Complex64[] kernel in kernels)
        {
            // Complex64 stores each value as adjacent real and imaginary floats. Multiplying that flattened
            // float span scales both parts independently, which is exactly complex multiplication by a real scalar.
            Span<float> values = MemoryMarshal.Cast<Complex64, float>(kernel.AsSpan());
            TensorPrimitives.Multiply(values, scalar, values);
        }
    }
}
