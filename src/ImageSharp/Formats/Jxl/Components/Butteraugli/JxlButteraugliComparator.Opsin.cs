// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Butteraugli;

/// <content>
/// Converts linear sRGB to the opsin dynamics XYB space.
/// </content>
internal sealed partial class JxlButteraugliComparator
{
    /// <summary>
    /// The red weight of the first cone absorbance.
    /// </summary>
    private const float OpsinMix0 = 0.29956550340058319F;

    /// <summary>
    /// The green weight of the first cone absorbance.
    /// </summary>
    private const float OpsinMix1 = 0.63373087833825936F;

    /// <summary>
    /// The blue weight of the first cone absorbance.
    /// </summary>
    private const float OpsinMix2 = 0.077705617820981968F;

    /// <summary>
    /// The bias of the first cone absorbance. It is also the lower limit of the blurred absorbance.
    /// </summary>
    private const float OpsinMix3 = 1.7557483643287353F;

    /// <summary>
    /// The red weight of the second cone absorbance.
    /// </summary>
    private const float OpsinMix4 = 0.22158691104574774F;

    /// <summary>
    /// The green weight of the second cone absorbance.
    /// </summary>
    private const float OpsinMix5 = 0.69391388044116142F;

    /// <summary>
    /// The blue weight of the second cone absorbance.
    /// </summary>
    private const float OpsinMix6 = 0.0987313588422F;

    /// <summary>
    /// The bias of the second cone absorbance. It is also the lower limit of the blurred absorbance.
    /// </summary>
    private const float OpsinMix7 = 1.7557483643287353F;

    /// <summary>
    /// The red weight of the third cone absorbance.
    /// </summary>
    private const float OpsinMix8 = 0.02F;

    /// <summary>
    /// The green weight of the third cone absorbance.
    /// </summary>
    private const float OpsinMix9 = 0.02F;

    /// <summary>
    /// The blue weight of the third cone absorbance.
    /// </summary>
    private const float OpsinMix10 = 0.20480129041026129F;

    /// <summary>
    /// The bias of the third cone absorbance. It is also the lower limit of the blurred absorbance.
    /// </summary>
    private const float OpsinMix11 = 12.226454707163354F;

    /// <summary>
    /// The lower limit of the blurred absorbance and of the sensitivity. It keeps the gamma ratio finite.
    /// </summary>
    private const float OpsinMinimum = 1E-4F;

    /// <summary>
    /// The lower limit of the first two scaled absorbances.
    /// </summary>
    private const float OpsinMinimum01 = 1.7557483643287353F;

    /// <summary>
    /// The lower limit of the third scaled absorbance.
    /// </summary>
    private const float OpsinMinimum2 = 12.226454707163354F;

    /// <summary>
    /// The natural logarithm of two. It converts the base-two logarithm of the gamma function to a natural logarithm.
    /// </summary>
    private const float InverseLog2E = 0.6931471805599453F;

    /// <summary>
    /// The multiplier of the logarithm in the gamma function.
    /// </summary>
    private const float GammaMultiplier = 19.245013259874995F * InverseLog2E;

    /// <summary>
    /// The offset of the gamma function.
    /// </summary>
    private const float GammaOffset = -23.16046239805755F;

    /// <summary>
    /// The bias added to the absorbance before the logarithm of the gamma function.
    /// </summary>
    private const float GammaBias = 9.9710635769299145F;

    /// <summary>
    /// Converts a linear sRGB image to the opsin dynamics XYB space.
    /// </summary>
    /// <remarks>
    /// The sensitivity of each cone comes from the blurred image: the gamma value of the blurred absorbance divided by the absorbance.
    /// The sensitivity then scales the absorbance of the sharp image. X is the difference of the first two cones, Y their sum and B the third cone.
    /// </remarks>
    /// <param name="red">The red plane.</param>
    /// <param name="green">The green plane.</param>
    /// <param name="blue">The blue plane.</param>
    /// <param name="blurredRed">The red plane after the opsin blur.</param>
    /// <param name="blurredGreen">The green plane after the opsin blur.</param>
    /// <param name="blurredBlue">The blue plane after the opsin blur.</param>
    /// <param name="intensityTarget">The luminance in nits of the input value one.</param>
    /// <param name="x">The X output plane.</param>
    /// <param name="y">The Y output plane.</param>
    /// <param name="b">The B output plane.</param>
    private static void ApplyOpsinDynamics(
        Buffer2D<float> red,
        Buffer2D<float> green,
        Buffer2D<float> blue,
        Buffer2D<float> blurredRed,
        Buffer2D<float> blurredGreen,
        Buffer2D<float> blurredBlue,
        float intensityTarget,
        Buffer2D<float> x,
        Buffer2D<float> y,
        Buffer2D<float> b)
    {
        int width = red.Width;
        for (int row = 0; row < red.Height; row++)
        {
            ref float inputRed = ref MemoryMarshal.GetReference(red.DangerousGetRowSpan(row));
            ref float inputGreen = ref MemoryMarshal.GetReference(green.DangerousGetRowSpan(row));
            ref float inputBlue = ref MemoryMarshal.GetReference(blue.DangerousGetRowSpan(row));
            ref float inputBlurredRed = ref MemoryMarshal.GetReference(blurredRed.DangerousGetRowSpan(row));
            ref float inputBlurredGreen = ref MemoryMarshal.GetReference(blurredGreen.DangerousGetRowSpan(row));
            ref float inputBlurredBlue = ref MemoryMarshal.GetReference(blurredBlue.DangerousGetRowSpan(row));
            ref float outputX = ref MemoryMarshal.GetReference(x.DangerousGetRowSpan(row));
            ref float outputY = ref MemoryMarshal.GetReference(y.DangerousGetRowSpan(row));
            ref float outputB = ref MemoryMarshal.GetReference(b.DangerousGetRowSpan(row));
            int i = 0;

            // Each lane converts one pixel with the scalar formula. The scalar loop handles the remainder.
            if (Vector512.IsHardwareAccelerated)
            {
                Vector512<float> intensity = Vector512.Create(intensityTarget);
                for (; i + Vector512<float>.Count <= width; i += Vector512<float>.Count)
                {
                    nuint offset = (nuint)i;
                    OpsinDynamics(
                        Vector512.LoadUnsafe(ref inputRed, offset) * intensity,
                        Vector512.LoadUnsafe(ref inputGreen, offset) * intensity,
                        Vector512.LoadUnsafe(ref inputBlue, offset) * intensity,
                        Vector512.LoadUnsafe(ref inputBlurredRed, offset) * intensity,
                        Vector512.LoadUnsafe(ref inputBlurredGreen, offset) * intensity,
                        Vector512.LoadUnsafe(ref inputBlurredBlue, offset) * intensity,
                        out Vector512<float> valueX,
                        out Vector512<float> valueY,
                        out Vector512<float> valueB);

                    valueX.StoreUnsafe(ref outputX, offset);
                    valueY.StoreUnsafe(ref outputY, offset);
                    valueB.StoreUnsafe(ref outputB, offset);
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                Vector256<float> intensity = Vector256.Create(intensityTarget);
                for (; i + Vector256<float>.Count <= width; i += Vector256<float>.Count)
                {
                    nuint offset = (nuint)i;
                    OpsinDynamics(
                        Vector256.LoadUnsafe(ref inputRed, offset) * intensity,
                        Vector256.LoadUnsafe(ref inputGreen, offset) * intensity,
                        Vector256.LoadUnsafe(ref inputBlue, offset) * intensity,
                        Vector256.LoadUnsafe(ref inputBlurredRed, offset) * intensity,
                        Vector256.LoadUnsafe(ref inputBlurredGreen, offset) * intensity,
                        Vector256.LoadUnsafe(ref inputBlurredBlue, offset) * intensity,
                        out Vector256<float> valueX,
                        out Vector256<float> valueY,
                        out Vector256<float> valueB);

                    valueX.StoreUnsafe(ref outputX, offset);
                    valueY.StoreUnsafe(ref outputY, offset);
                    valueB.StoreUnsafe(ref outputB, offset);
                }
            }

            if (Vector128.IsHardwareAccelerated)
            {
                Vector128<float> intensity = Vector128.Create(intensityTarget);
                for (; i + Vector128<float>.Count <= width; i += Vector128<float>.Count)
                {
                    nuint offset = (nuint)i;
                    OpsinDynamics(
                        Vector128.LoadUnsafe(ref inputRed, offset) * intensity,
                        Vector128.LoadUnsafe(ref inputGreen, offset) * intensity,
                        Vector128.LoadUnsafe(ref inputBlue, offset) * intensity,
                        Vector128.LoadUnsafe(ref inputBlurredRed, offset) * intensity,
                        Vector128.LoadUnsafe(ref inputBlurredGreen, offset) * intensity,
                        Vector128.LoadUnsafe(ref inputBlurredBlue, offset) * intensity,
                        out Vector128<float> valueX,
                        out Vector128<float> valueY,
                        out Vector128<float> valueB);

                    valueX.StoreUnsafe(ref outputX, offset);
                    valueY.StoreUnsafe(ref outputY, offset);
                    valueB.StoreUnsafe(ref outputB, offset);
                }
            }

            for (; i < width; i++)
            {
                nuint offset = (nuint)i;
                OpsinDynamics(
                    Unsafe.Add(ref inputRed, offset) * intensityTarget,
                    Unsafe.Add(ref inputGreen, offset) * intensityTarget,
                    Unsafe.Add(ref inputBlue, offset) * intensityTarget,
                    Unsafe.Add(ref inputBlurredRed, offset) * intensityTarget,
                    Unsafe.Add(ref inputBlurredGreen, offset) * intensityTarget,
                    Unsafe.Add(ref inputBlurredBlue, offset) * intensityTarget,
                    out Unsafe.Add(ref outputX, offset),
                    out Unsafe.Add(ref outputY, offset),
                    out Unsafe.Add(ref outputB, offset));
            }
        }
    }

    /// <summary>
    /// Converts one pixel to the opsin dynamics XYB space.
    /// </summary>
    /// <param name="red">The red value times the intensity target.</param>
    /// <param name="green">The green value times the intensity target.</param>
    /// <param name="blue">The blue value times the intensity target.</param>
    /// <param name="blurredRed">The blurred red value times the intensity target.</param>
    /// <param name="blurredGreen">The blurred green value times the intensity target.</param>
    /// <param name="blurredBlue">The blurred blue value times the intensity target.</param>
    /// <param name="x">The X value.</param>
    /// <param name="y">The Y value.</param>
    /// <param name="b">The B value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void OpsinDynamics(
        float red,
        float green,
        float blue,
        float blurredRed,
        float blurredGreen,
        float blurredBlue,
        out float x,
        out float y,
        out float b)
    {
        // The blurred absorbance has the bias as its lower limit, and then the common lower limit.
        OpsinAbsorbance(blurredRed, blurredGreen, blurredBlue, out float blurred0, out float blurred1, out float blurred2);
        blurred0 = MathF.Max(MathF.Max(blurred0, OpsinMix3), OpsinMinimum);
        blurred1 = MathF.Max(MathF.Max(blurred1, OpsinMix7), OpsinMinimum);
        blurred2 = MathF.Max(MathF.Max(blurred2, OpsinMix11), OpsinMinimum);
        float sensitivity0 = MathF.Max(Gamma(blurred0) / blurred0, OpsinMinimum);
        float sensitivity1 = MathF.Max(Gamma(blurred1) / blurred1, OpsinMinimum);
        float sensitivity2 = MathF.Max(Gamma(blurred2) / blurred2, OpsinMinimum);

        OpsinAbsorbance(red, green, blue, out float mixed0, out float mixed1, out float mixed2);
        mixed0 = MathF.Max(mixed0 * sensitivity0, OpsinMinimum01);
        mixed1 = MathF.Max(mixed1 * sensitivity1, OpsinMinimum01);
        mixed2 = MathF.Max(mixed2 * sensitivity2, OpsinMinimum2);
        x = mixed0 - mixed1;
        y = mixed0 + mixed1;
        b = mixed2;
    }

    /// <summary>
    /// Converts the pixels of one vector to the opsin dynamics XYB space. Each lane uses the scalar formula.
    /// </summary>
    /// <param name="red">The red values times the intensity target.</param>
    /// <param name="green">The green values times the intensity target.</param>
    /// <param name="blue">The blue values times the intensity target.</param>
    /// <param name="blurredRed">The blurred red values times the intensity target.</param>
    /// <param name="blurredGreen">The blurred green values times the intensity target.</param>
    /// <param name="blurredBlue">The blurred blue values times the intensity target.</param>
    /// <param name="x">The X values.</param>
    /// <param name="y">The Y values.</param>
    /// <param name="b">The B values.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void OpsinDynamics(
        Vector512<float> red,
        Vector512<float> green,
        Vector512<float> blue,
        Vector512<float> blurredRed,
        Vector512<float> blurredGreen,
        Vector512<float> blurredBlue,
        out Vector512<float> x,
        out Vector512<float> y,
        out Vector512<float> b)
    {
        Vector512<float> minimum = Vector512.Create(OpsinMinimum);
        OpsinAbsorbance(blurredRed, blurredGreen, blurredBlue, out Vector512<float> blurred0, out Vector512<float> blurred1, out Vector512<float> blurred2);
        blurred0 = Vector512.Max(Vector512.Max(blurred0, Vector512.Create(OpsinMix3)), minimum);
        blurred1 = Vector512.Max(Vector512.Max(blurred1, Vector512.Create(OpsinMix7)), minimum);
        blurred2 = Vector512.Max(Vector512.Max(blurred2, Vector512.Create(OpsinMix11)), minimum);
        Vector512<float> sensitivity0 = Vector512.Max(Gamma(blurred0) / blurred0, minimum);
        Vector512<float> sensitivity1 = Vector512.Max(Gamma(blurred1) / blurred1, minimum);
        Vector512<float> sensitivity2 = Vector512.Max(Gamma(blurred2) / blurred2, minimum);

        OpsinAbsorbance(red, green, blue, out Vector512<float> mixed0, out Vector512<float> mixed1, out Vector512<float> mixed2);
        mixed0 = Vector512.Max(mixed0 * sensitivity0, Vector512.Create(OpsinMinimum01));
        mixed1 = Vector512.Max(mixed1 * sensitivity1, Vector512.Create(OpsinMinimum01));
        mixed2 = Vector512.Max(mixed2 * sensitivity2, Vector512.Create(OpsinMinimum2));
        x = mixed0 - mixed1;
        y = mixed0 + mixed1;
        b = mixed2;
    }

    /// <summary>
    /// Converts the pixels of one vector to the opsin dynamics XYB space. Each lane uses the scalar formula.
    /// </summary>
    /// <param name="red">The red values times the intensity target.</param>
    /// <param name="green">The green values times the intensity target.</param>
    /// <param name="blue">The blue values times the intensity target.</param>
    /// <param name="blurredRed">The blurred red values times the intensity target.</param>
    /// <param name="blurredGreen">The blurred green values times the intensity target.</param>
    /// <param name="blurredBlue">The blurred blue values times the intensity target.</param>
    /// <param name="x">The X values.</param>
    /// <param name="y">The Y values.</param>
    /// <param name="b">The B values.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void OpsinDynamics(
        Vector256<float> red,
        Vector256<float> green,
        Vector256<float> blue,
        Vector256<float> blurredRed,
        Vector256<float> blurredGreen,
        Vector256<float> blurredBlue,
        out Vector256<float> x,
        out Vector256<float> y,
        out Vector256<float> b)
    {
        Vector256<float> minimum = Vector256.Create(OpsinMinimum);
        OpsinAbsorbance(blurredRed, blurredGreen, blurredBlue, out Vector256<float> blurred0, out Vector256<float> blurred1, out Vector256<float> blurred2);
        blurred0 = Vector256.Max(Vector256.Max(blurred0, Vector256.Create(OpsinMix3)), minimum);
        blurred1 = Vector256.Max(Vector256.Max(blurred1, Vector256.Create(OpsinMix7)), minimum);
        blurred2 = Vector256.Max(Vector256.Max(blurred2, Vector256.Create(OpsinMix11)), minimum);
        Vector256<float> sensitivity0 = Vector256.Max(Gamma(blurred0) / blurred0, minimum);
        Vector256<float> sensitivity1 = Vector256.Max(Gamma(blurred1) / blurred1, minimum);
        Vector256<float> sensitivity2 = Vector256.Max(Gamma(blurred2) / blurred2, minimum);

        OpsinAbsorbance(red, green, blue, out Vector256<float> mixed0, out Vector256<float> mixed1, out Vector256<float> mixed2);
        mixed0 = Vector256.Max(mixed0 * sensitivity0, Vector256.Create(OpsinMinimum01));
        mixed1 = Vector256.Max(mixed1 * sensitivity1, Vector256.Create(OpsinMinimum01));
        mixed2 = Vector256.Max(mixed2 * sensitivity2, Vector256.Create(OpsinMinimum2));
        x = mixed0 - mixed1;
        y = mixed0 + mixed1;
        b = mixed2;
    }

    /// <summary>
    /// Converts the pixels of one vector to the opsin dynamics XYB space. Each lane uses the scalar formula.
    /// </summary>
    /// <param name="red">The red values times the intensity target.</param>
    /// <param name="green">The green values times the intensity target.</param>
    /// <param name="blue">The blue values times the intensity target.</param>
    /// <param name="blurredRed">The blurred red values times the intensity target.</param>
    /// <param name="blurredGreen">The blurred green values times the intensity target.</param>
    /// <param name="blurredBlue">The blurred blue values times the intensity target.</param>
    /// <param name="x">The X values.</param>
    /// <param name="y">The Y values.</param>
    /// <param name="b">The B values.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void OpsinDynamics(
        Vector128<float> red,
        Vector128<float> green,
        Vector128<float> blue,
        Vector128<float> blurredRed,
        Vector128<float> blurredGreen,
        Vector128<float> blurredBlue,
        out Vector128<float> x,
        out Vector128<float> y,
        out Vector128<float> b)
    {
        Vector128<float> minimum = Vector128.Create(OpsinMinimum);
        OpsinAbsorbance(blurredRed, blurredGreen, blurredBlue, out Vector128<float> blurred0, out Vector128<float> blurred1, out Vector128<float> blurred2);
        blurred0 = Vector128.Max(Vector128.Max(blurred0, Vector128.Create(OpsinMix3)), minimum);
        blurred1 = Vector128.Max(Vector128.Max(blurred1, Vector128.Create(OpsinMix7)), minimum);
        blurred2 = Vector128.Max(Vector128.Max(blurred2, Vector128.Create(OpsinMix11)), minimum);
        Vector128<float> sensitivity0 = Vector128.Max(Gamma(blurred0) / blurred0, minimum);
        Vector128<float> sensitivity1 = Vector128.Max(Gamma(blurred1) / blurred1, minimum);
        Vector128<float> sensitivity2 = Vector128.Max(Gamma(blurred2) / blurred2, minimum);

        OpsinAbsorbance(red, green, blue, out Vector128<float> mixed0, out Vector128<float> mixed1, out Vector128<float> mixed2);
        mixed0 = Vector128.Max(mixed0 * sensitivity0, Vector128.Create(OpsinMinimum01));
        mixed1 = Vector128.Max(mixed1 * sensitivity1, Vector128.Create(OpsinMinimum01));
        mixed2 = Vector128.Max(mixed2 * sensitivity2, Vector128.Create(OpsinMinimum2));
        x = mixed0 - mixed1;
        y = mixed0 + mixed1;
        b = mixed2;
    }

    /// <summary>
    /// Computes the three cone absorbances of one pixel: a weighted sum of red, green and blue plus a bias, with fused multiply-adds
    /// from the blue term outward.
    /// </summary>
    /// <param name="red">The red value.</param>
    /// <param name="green">The green value.</param>
    /// <param name="blue">The blue value.</param>
    /// <param name="mixed0">The first absorbance.</param>
    /// <param name="mixed1">The second absorbance.</param>
    /// <param name="mixed2">The third absorbance.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void OpsinAbsorbance(float red, float green, float blue, out float mixed0, out float mixed1, out float mixed2)
    {
        float blueTerm0 = float.MultiplyAddEstimate(OpsinMix2, blue, OpsinMix3);
        float blueTerm1 = float.MultiplyAddEstimate(OpsinMix6, blue, OpsinMix7);
        float blueTerm2 = float.MultiplyAddEstimate(OpsinMix10, blue, OpsinMix11);
        mixed0 = float.MultiplyAddEstimate(OpsinMix0, red, float.MultiplyAddEstimate(OpsinMix1, green, blueTerm0));
        mixed1 = float.MultiplyAddEstimate(OpsinMix4, red, float.MultiplyAddEstimate(OpsinMix5, green, blueTerm1));
        mixed2 = float.MultiplyAddEstimate(OpsinMix8, red, float.MultiplyAddEstimate(OpsinMix9, green, blueTerm2));
    }

    /// <summary>
    /// Computes the three cone absorbances of the pixels of one vector. Each lane uses the scalar formula.
    /// </summary>
    /// <param name="red">The red values.</param>
    /// <param name="green">The green values.</param>
    /// <param name="blue">The blue values.</param>
    /// <param name="mixed0">The first absorbances.</param>
    /// <param name="mixed1">The second absorbances.</param>
    /// <param name="mixed2">The third absorbances.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void OpsinAbsorbance(
        Vector512<float> red,
        Vector512<float> green,
        Vector512<float> blue,
        out Vector512<float> mixed0,
        out Vector512<float> mixed1,
        out Vector512<float> mixed2)
    {
        Vector512<float> blueTerm0 = Vector512.MultiplyAddEstimate(Vector512.Create(OpsinMix2), blue, Vector512.Create(OpsinMix3));
        Vector512<float> blueTerm1 = Vector512.MultiplyAddEstimate(Vector512.Create(OpsinMix6), blue, Vector512.Create(OpsinMix7));
        Vector512<float> blueTerm2 = Vector512.MultiplyAddEstimate(Vector512.Create(OpsinMix10), blue, Vector512.Create(OpsinMix11));
        mixed0 = Vector512.MultiplyAddEstimate(Vector512.Create(OpsinMix0), red, Vector512.MultiplyAddEstimate(Vector512.Create(OpsinMix1), green, blueTerm0));
        mixed1 = Vector512.MultiplyAddEstimate(Vector512.Create(OpsinMix4), red, Vector512.MultiplyAddEstimate(Vector512.Create(OpsinMix5), green, blueTerm1));
        mixed2 = Vector512.MultiplyAddEstimate(Vector512.Create(OpsinMix8), red, Vector512.MultiplyAddEstimate(Vector512.Create(OpsinMix9), green, blueTerm2));
    }

    /// <summary>
    /// Computes the three cone absorbances of the pixels of one vector. Each lane uses the scalar formula.
    /// </summary>
    /// <param name="red">The red values.</param>
    /// <param name="green">The green values.</param>
    /// <param name="blue">The blue values.</param>
    /// <param name="mixed0">The first absorbances.</param>
    /// <param name="mixed1">The second absorbances.</param>
    /// <param name="mixed2">The third absorbances.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void OpsinAbsorbance(
        Vector256<float> red,
        Vector256<float> green,
        Vector256<float> blue,
        out Vector256<float> mixed0,
        out Vector256<float> mixed1,
        out Vector256<float> mixed2)
    {
        Vector256<float> blueTerm0 = Vector256.MultiplyAddEstimate(Vector256.Create(OpsinMix2), blue, Vector256.Create(OpsinMix3));
        Vector256<float> blueTerm1 = Vector256.MultiplyAddEstimate(Vector256.Create(OpsinMix6), blue, Vector256.Create(OpsinMix7));
        Vector256<float> blueTerm2 = Vector256.MultiplyAddEstimate(Vector256.Create(OpsinMix10), blue, Vector256.Create(OpsinMix11));
        mixed0 = Vector256.MultiplyAddEstimate(Vector256.Create(OpsinMix0), red, Vector256.MultiplyAddEstimate(Vector256.Create(OpsinMix1), green, blueTerm0));
        mixed1 = Vector256.MultiplyAddEstimate(Vector256.Create(OpsinMix4), red, Vector256.MultiplyAddEstimate(Vector256.Create(OpsinMix5), green, blueTerm1));
        mixed2 = Vector256.MultiplyAddEstimate(Vector256.Create(OpsinMix8), red, Vector256.MultiplyAddEstimate(Vector256.Create(OpsinMix9), green, blueTerm2));
    }

    /// <summary>
    /// Computes the three cone absorbances of the pixels of one vector. Each lane uses the scalar formula.
    /// </summary>
    /// <param name="red">The red values.</param>
    /// <param name="green">The green values.</param>
    /// <param name="blue">The blue values.</param>
    /// <param name="mixed0">The first absorbances.</param>
    /// <param name="mixed1">The second absorbances.</param>
    /// <param name="mixed2">The third absorbances.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void OpsinAbsorbance(
        Vector128<float> red,
        Vector128<float> green,
        Vector128<float> blue,
        out Vector128<float> mixed0,
        out Vector128<float> mixed1,
        out Vector128<float> mixed2)
    {
        Vector128<float> blueTerm0 = Vector128.MultiplyAddEstimate(Vector128.Create(OpsinMix2), blue, Vector128.Create(OpsinMix3));
        Vector128<float> blueTerm1 = Vector128.MultiplyAddEstimate(Vector128.Create(OpsinMix6), blue, Vector128.Create(OpsinMix7));
        Vector128<float> blueTerm2 = Vector128.MultiplyAddEstimate(Vector128.Create(OpsinMix10), blue, Vector128.Create(OpsinMix11));
        mixed0 = Vector128.MultiplyAddEstimate(Vector128.Create(OpsinMix0), red, Vector128.MultiplyAddEstimate(Vector128.Create(OpsinMix1), green, blueTerm0));
        mixed1 = Vector128.MultiplyAddEstimate(Vector128.Create(OpsinMix4), red, Vector128.MultiplyAddEstimate(Vector128.Create(OpsinMix5), green, blueTerm1));
        mixed2 = Vector128.MultiplyAddEstimate(Vector128.Create(OpsinMix8), red, Vector128.MultiplyAddEstimate(Vector128.Create(OpsinMix9), green, blueTerm2));
    }

    /// <summary>
    /// Computes the gamma function of the opsin dynamics: a scaled natural logarithm of the biased value.
    /// </summary>
    /// <remarks>
    /// The base-two logarithm comes from the shared <see cref="TensorPrimitives_.Log2Operator"/> approximation. The multiplier
    /// includes the natural logarithm of two.
    /// </remarks>
    /// <param name="value">The absorbance. A negative value counts as zero.</param>
    /// <returns>The gamma value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Gamma(float value)
    {
        float biased = MathF.Max(value, 0F) + GammaBias;
        return float.MultiplyAddEstimate(GammaMultiplier, default(TensorPrimitives_.Log2Operator).Invoke(biased), GammaOffset);
    }

    /// <summary>
    /// Computes the gamma function of the opsin dynamics for each lane with the scalar formula.
    /// </summary>
    /// <param name="value">The absorbances. A negative value counts as zero.</param>
    /// <returns>The gamma values.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> Gamma(Vector512<float> value)
    {
        Vector512<float> biased = Vector512.Max(value, Vector512<float>.Zero) + Vector512.Create(GammaBias);
        Vector512<float> logarithm = default(TensorPrimitives_.Log2Operator).Invoke(biased);
        return Vector512.MultiplyAddEstimate(Vector512.Create(GammaMultiplier), logarithm, Vector512.Create(GammaOffset));
    }

    /// <summary>
    /// Computes the gamma function of the opsin dynamics for each lane with the scalar formula.
    /// </summary>
    /// <param name="value">The absorbances. A negative value counts as zero.</param>
    /// <returns>The gamma values.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Gamma(Vector256<float> value)
    {
        Vector256<float> biased = Vector256.Max(value, Vector256<float>.Zero) + Vector256.Create(GammaBias);
        Vector256<float> logarithm = default(TensorPrimitives_.Log2Operator).Invoke(biased);
        return Vector256.MultiplyAddEstimate(Vector256.Create(GammaMultiplier), logarithm, Vector256.Create(GammaOffset));
    }

    /// <summary>
    /// Computes the gamma function of the opsin dynamics for each lane with the scalar formula.
    /// </summary>
    /// <param name="value">The absorbances. A negative value counts as zero.</param>
    /// <returns>The gamma values.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Gamma(Vector128<float> value)
    {
        Vector128<float> biased = Vector128.Max(value, Vector128<float>.Zero) + Vector128.Create(GammaBias);
        Vector128<float> logarithm = default(TensorPrimitives_.Log2Operator).Invoke(biased);
        return Vector128.MultiplyAddEstimate(Vector128.Create(GammaMultiplier), logarithm, Vector128.Create(GammaOffset));
    }
}
