// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.ColorProfiles;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.ColorConverters;

internal abstract partial class JxlColorConverterBase
{
    // These constants define the scaled XYB device units. The device encoding stores (X + offsetX) * scaleX, Y * scaleY and (B - Y + offsetB) * scaleB.
    // Both encoding and decoding use this one set of constants, independently of the coding matrix.
    private const float XybDeviceXOffset = 0.015386134F;
    private const float XybDeviceBOffset = 0.27770459F;
    private const float XybDeviceXScale = 22.995788804F;
    private const float XybDeviceYScale = 1.183000077F;
    private const float XybDeviceBScale = 1.502141333F;

    // This matrix removes the device sample scale and offset.
    // It also applies the opponent mix and the cube-root biases of the standard 255-nit transform.
    // The three results are Y+X-rootBias, Y-X-rootBias and B-rootBias. B also restores the Y removed by device encoding.
    private static readonly Matrix4x4 XybDeviceInputMapping = new(
        1F / XybDeviceXScale,
        -1F / XybDeviceXScale,
        0F,
        0F,
        1F / XybDeviceYScale,
        1F / XybDeviceYScale,
        1F / XybDeviceYScale,
        0F,
        0F,
        0F,
        1F / XybDeviceBScale,
        0F,
        -XybDeviceXOffset - KnownXybTransforms.Iso18181.CubeRootBiases.X,
        XybDeviceXOffset - KnownXybTransforms.Iso18181.CubeRootBiases.Y,
        -XybDeviceBOffset - KnownXybTransforms.Iso18181.CubeRootBiases.Z,
        1F);

    // The device encoding always uses the standard 255-nit transform, independently of the coding transform of the image.
    private static readonly Xyb.InverseOperator XybDeviceInverse = new(
        Matrix4x4.Transpose(KnownXybTransforms.Iso18181.Inverse),
        KnownXybTransforms.Iso18181.Biases,
        KnownXybTransforms.Iso18181.CubeRootBiases);

    /// <summary>
    /// Maps coding XYB to the original scaled XYB device samples before composition or reference saving.
    /// </summary>
    /// <remarks>
    /// This is the XYB output path. It changes sample units, not color coordinates.
    /// No opsin inverse, transfer curve, intensity scaling or pixel clipping applies.
    /// </remarks>
    internal readonly struct XybEncodingOperator : IJxlColorConverterOperator<EmptyState>
    {
        /// <inheritdoc/>
        public static int ComponentCount => 3;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(ref float c0, ref float c1, ref float c2, ref float c3, in EmptyState state)
        {
            // B stores its difference from the original Y. Retain Y before changing its units.
            // Keep add/subtract and multiply separate, matching the reference's rounding order.
            float y = c1;
            c0 = (c0 + XybDeviceXOffset) * XybDeviceXScale;
            c1 = y * XybDeviceYScale;
            c2 = ((c2 - y) + XybDeviceBOffset) * XybDeviceBScale;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref Vector128<float> c0,
            ref Vector128<float> c1,
            ref Vector128<float> c2,
            ref Vector128<float> c3,
            in EmptyState state)
        {
            // Each register holds one component from consecutive pixels. The fourth component is
            // unused; alpha and other extras stay in their separate planes. Every lane matches scalar.
            Vector128<float> y = c1;
            c0 = (c0 + Vector128.Create(XybDeviceXOffset)) * Vector128.Create(XybDeviceXScale);
            c1 = y * Vector128.Create(XybDeviceYScale);
            c2 = ((c2 - y) + Vector128.Create(XybDeviceBOffset)) * Vector128.Create(XybDeviceBScale);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref Vector256<float> c0,
            ref Vector256<float> c1,
            ref Vector256<float> c2,
            ref Vector256<float> c3,
            in EmptyState state)
        {
            // Component registers retain the same planar layout and scalar arithmetic order.
            Vector256<float> y = c1;
            c0 = (c0 + Vector256.Create(XybDeviceXOffset)) * Vector256.Create(XybDeviceXScale);
            c1 = y * Vector256.Create(XybDeviceYScale);
            c2 = ((c2 - y) + Vector256.Create(XybDeviceBOffset)) * Vector256.Create(XybDeviceBScale);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref Vector512<float> c0,
            ref Vector512<float> c1,
            ref Vector512<float> c2,
            ref Vector512<float> c3,
            in EmptyState state)
        {
            // Component registers retain the same planar layout and scalar arithmetic order.
            Vector512<float> y = c1;
            c0 = (c0 + Vector512.Create(XybDeviceXOffset)) * Vector512.Create(XybDeviceXScale);
            c1 = y * Vector512.Create(XybDeviceYScale);
            c2 = ((c2 - y) + Vector512.Create(XybDeviceBOffset)) * Vector512.Create(XybDeviceBScale);
        }
    }

    /// <summary>
    /// Converts the scaled XYB device encoding to linear sRGB without an intermediate ICC profile.
    /// </summary>
    /// <remarks>
    /// These samples differ from coding XYB. The device encoding scales X and Y separately and stores B minus Y.
    /// Conversion uses the standard 255-nit transform, independently of the image's custom coding transform.
    /// </remarks>
    /// <typeparam name="TComponentOperator">The existing RGB or YCbCr component restoration selected for this frame.</typeparam>
    internal readonly struct XybDeviceOperator<TComponentOperator> : IJxlColorConverterOperator<EmptyState>
        where TComponentOperator : struct, IJxlColorConverterOperator<EmptyState>
    {
        /// <inheritdoc/>
        public static int ComponentCount => 3;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(ref float c0, ref float c1, ref float c2, ref float c3, in EmptyState state)
        {
            TComponentOperator.Invoke(ref c0, ref c1, ref c2, ref c3, in state);

            // Native ICC conversion bounds the three device coordinates before its CLUT.
            // This direct mapping replaces that CLUT, so apply its [0,1] input domain before unmapping.
            Vector3 device = Vector3.Clamp(new Vector3(c0, c1, c2), Vector3.Zero, Vector3.One);
            Vector3 gamma = Vector3.Transform(device, XybDeviceInputMapping);

            // The declared device curve is zero below its root-domain cutoff. This is part of that
            // encoding's curve, not pixel clipping. Linear RGB keeps its extended range after the matrix.
            Vector3 result = XybDeviceInverse.CubeAndTransform(Vector3.Max(gamma, Vector3.Zero));
            c0 = result.X;
            c1 = result.Y;
            c2 = result.Z;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref Vector128<float> c0,
            ref Vector128<float> c1,
            ref Vector128<float> c2,
            ref Vector128<float> c3,
            in EmptyState state)
        {
            // Each register holds one component from consecutive pixels. Restore RGB/YCbCr coding first,
            // then apply the native ICC CLUT's [0,1] device domain before the combined input mapping.
            // Only device coordinates are bounded. The following inverse retains extended linear RGB.
            TComponentOperator.Invoke(ref c0, ref c1, ref c2, ref c3, in state);
            c0 = Vector128.Clamp(c0, Vector128<float>.Zero, Vector128<float>.One);
            c1 = Vector128.Clamp(c1, Vector128<float>.Zero, Vector128<float>.One);
            c2 = Vector128.Clamp(c2, Vector128<float>.Zero, Vector128<float>.One);

            SimdUtils.Transform3(in XybDeviceInputMapping, c0, c1, c2, out c0, out c1, out c2);
            c0 = Vector128.Max(c0, Vector128<float>.Zero);
            c1 = Vector128.Max(c1, Vector128<float>.Zero);
            c2 = Vector128.Max(c2, Vector128<float>.Zero);
            XybDeviceInverse.CubeAndTransform(c0, c1, c2, out c0, out c1, out c2);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref Vector256<float> c0,
            ref Vector256<float> c1,
            ref Vector256<float> c2,
            ref Vector256<float> c3,
            in EmptyState state)
        {
            // Each register holds one component from consecutive pixels. Restore RGB/YCbCr coding first,
            // then apply the native ICC CLUT's [0,1] device domain before the combined input mapping.
            // Only device coordinates are bounded. The following inverse retains extended linear RGB.
            TComponentOperator.Invoke(ref c0, ref c1, ref c2, ref c3, in state);
            c0 = Vector256.Clamp(c0, Vector256<float>.Zero, Vector256<float>.One);
            c1 = Vector256.Clamp(c1, Vector256<float>.Zero, Vector256<float>.One);
            c2 = Vector256.Clamp(c2, Vector256<float>.Zero, Vector256<float>.One);

            SimdUtils.Transform3(in XybDeviceInputMapping, c0, c1, c2, out c0, out c1, out c2);
            c0 = Vector256.Max(c0, Vector256<float>.Zero);
            c1 = Vector256.Max(c1, Vector256<float>.Zero);
            c2 = Vector256.Max(c2, Vector256<float>.Zero);
            XybDeviceInverse.CubeAndTransform(c0, c1, c2, out c0, out c1, out c2);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref Vector512<float> c0,
            ref Vector512<float> c1,
            ref Vector512<float> c2,
            ref Vector512<float> c3,
            in EmptyState state)
        {
            // Each register holds one component from consecutive pixels. Restore RGB/YCbCr coding first,
            // then apply the native ICC CLUT's [0,1] device domain before the combined input mapping.
            // Only device coordinates are bounded. The following inverse retains extended linear RGB.
            TComponentOperator.Invoke(ref c0, ref c1, ref c2, ref c3, in state);
            c0 = Vector512.Clamp(c0, Vector512<float>.Zero, Vector512<float>.One);
            c1 = Vector512.Clamp(c1, Vector512<float>.Zero, Vector512<float>.One);
            c2 = Vector512.Clamp(c2, Vector512<float>.Zero, Vector512<float>.One);

            SimdUtils.Transform3(in XybDeviceInputMapping, c0, c1, c2, out c0, out c1, out c2);
            c0 = Vector512.Max(c0, Vector512<float>.Zero);
            c1 = Vector512.Max(c1, Vector512<float>.Zero);
            c2 = Vector512.Max(c2, Vector512<float>.Zero);
            XybDeviceInverse.CubeAndTransform(c0, c1, c2, out c0, out c1, out c2);
        }
    }
}
