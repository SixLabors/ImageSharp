// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp.PixelFormats.PixelBlenders;

/// <summary>
/// Applies the arithmetic composition equation
/// <c>k1 * source * background + k2 * source + k3 * background + k4</c>
/// for pixel formats whose alpha representation is <see cref="PixelAlphaRepresentation.Unassociated"/>.
/// </summary>
internal readonly struct ArithmeticPixelBlenderOperator : IParameterizedPixelBlenderOperator
{
    private readonly float k1;
    private readonly float k2;
    private readonly float k3;
    private readonly float k4;

    /// <summary>
    /// Initializes a new instance of the <see cref="ArithmeticPixelBlenderOperator"/> struct.
    /// </summary>
    /// <param name="k1">The coefficient multiplying the product of source and background channels.</param>
    /// <param name="k2">The coefficient multiplying source channels.</param>
    /// <param name="k3">The coefficient multiplying background channels.</param>
    /// <param name="k4">The constant offset added to each channel.</param>
    public ArithmeticPixelBlenderOperator(float k1, float k2, float k3, float k4)
    {
        this.k1 = k1;
        this.k2 = k2;
        this.k3 = k3;
        this.k4 = k4;
    }

    /// <inheritdoc />
    public static bool IsAssociatedAlpha => false;

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector4 Invoke(Vector4 background, Vector4 source, float amount)
    {
        // Premultiply straight RGBA inputs, evaluate the arithmetic equation, and unpremultiply back to straight RGBA.
        Vector4 premultipliedBackground = Numerics.Premultiply(background.AsVector128()).AsVector4();
        Vector4 premultipliedSource = Numerics.Premultiply(source.AsVector128()).AsVector4() * amount;
        Vector4 result = AssociatedAlphaArithmeticPixelBlenderOperator.Evaluate(
            premultipliedBackground,
            premultipliedSource,
            this.k1,
            this.k2,
            this.k3,
            this.k4);

        return Numerics.UnPremultiply(result.AsVector128()).AsVector4();
    }

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector256<float> Invoke(Vector256<float> background, Vector256<float> source, Vector256<float> amount)
    {
        // Two contiguous [R, G, B, A] straight pixels; premultiply, evaluate, and unpremultiply in registers.
        Vector256<float> premultipliedBackground = Numerics.Premultiply(background);
        Vector256<float> premultipliedSource = Numerics.Premultiply(source) * amount;
        Vector256<float> result = AssociatedAlphaArithmeticPixelBlenderOperator.Evaluate(
            premultipliedBackground,
            premultipliedSource,
            this.k1,
            this.k2,
            this.k3,
            this.k4);

        return Numerics.UnPremultiply(result);
    }

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector512<float> Invoke(Vector512<float> background, Vector512<float> source, Vector512<float> amount)
    {
        // Four contiguous [R, G, B, A] straight pixels; premultiply, evaluate, and unpremultiply in registers.
        Vector512<float> premultipliedBackground = Numerics.Premultiply(background);
        Vector512<float> premultipliedSource = Numerics.Premultiply(source) * amount;
        Vector512<float> result = AssociatedAlphaArithmeticPixelBlenderOperator.Evaluate(
            premultipliedBackground,
            premultipliedSource,
            this.k1,
            this.k2,
            this.k3,
            this.k4);

        return Numerics.UnPremultiply(result);
    }
}
