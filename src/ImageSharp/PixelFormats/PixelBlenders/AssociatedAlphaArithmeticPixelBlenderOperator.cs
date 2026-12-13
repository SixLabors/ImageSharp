// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace SixLabors.ImageSharp.PixelFormats.PixelBlenders;

/// <summary>
/// Applies the arithmetic composition equation
/// <c>k1 * source * background + k2 * source + k3 * background + k4</c>
/// for pixel formats whose alpha representation is <see cref="PixelAlphaRepresentation.Associated"/>.
/// </summary>
internal readonly struct AssociatedAlphaArithmeticPixelBlenderOperator : IParameterizedPixelBlenderOperator
{
    private const int BlendAlphaControl = 0b_10_00_10_00;

    private readonly float k1;
    private readonly float k2;
    private readonly float k3;
    private readonly float k4;

    /// <summary>
    /// Initializes a new instance of the <see cref="AssociatedAlphaArithmeticPixelBlenderOperator"/> struct.
    /// </summary>
    /// <param name="k1">The coefficient multiplying the product of source and background channels.</param>
    /// <param name="k2">The coefficient multiplying source channels.</param>
    /// <param name="k3">The coefficient multiplying background channels.</param>
    /// <param name="k4">The constant offset added to each channel.</param>
    public AssociatedAlphaArithmeticPixelBlenderOperator(float k1, float k2, float k3, float k4)
    {
        this.k1 = k1;
        this.k2 = k2;
        this.k3 = k3;
        this.k4 = k4;
    }

    /// <inheritdoc />
    public static bool IsAssociatedAlpha => true;

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector4 Invoke(Vector4 background, Vector4 source, float amount)
        => Evaluate(background, source * amount, this.k1, this.k2, this.k3, this.k4);

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector256<float> Invoke(Vector256<float> background, Vector256<float> source, Vector256<float> amount)
        => Evaluate(background, source * amount, this.k1, this.k2, this.k3, this.k4);

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector512<float> Invoke(Vector512<float> background, Vector512<float> source, Vector512<float> amount)
        => Evaluate(background, source * amount, this.k1, this.k2, this.k3, this.k4);

    /// <summary>
    /// Evaluates <c>k1 * source * background + k2 * source + k3 * background + k4</c> on one associated pixel
    /// and clamps only the alpha lane to <c>[0, 1]</c> so destination pixel storage enforces RGB range.
    /// </summary>
    /// <param name="background">The associated background pixel.</param>
    /// <param name="source">The opacity-scaled associated source pixel.</param>
    /// <param name="k1">The coefficient multiplying the product of source and background channels.</param>
    /// <param name="k2">The coefficient multiplying source channels.</param>
    /// <param name="k3">The coefficient multiplying background channels.</param>
    /// <param name="k4">The constant offset added to each channel.</param>
    /// <returns>The composed associated pixel.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 Evaluate(Vector4 background, Vector4 source, float k1, float k2, float k3, float k4)
    {
        Vector4 result = (k1 * source * background) + (k2 * source) + (k3 * background) + new Vector4(k4);

        // Alpha must stay finite in [0, 1]; leave RGB unclamped so destination pixel storage enforces its own range.
        Vector4 clamped = ColorNumerics.ClampToFinite(result, Vector4.Zero, Vector4.One);

        return Numerics.WithW(result, clamped);
    }

    /// <inheritdoc cref="Evaluate(Vector4, Vector4, float, float, float, float)" />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> Evaluate(Vector256<float> background, Vector256<float> source, float k1, float k2, float k3, float k4)
    {
        // Two contiguous [R, G, B, A] pixels fill the 8 float lanes; alpha sits in lanes 3 and 7.
        Vector256<float> result = (Vector256.Create(k1) * source * background)
            + (Vector256.Create(k2) * source)
            + (Vector256.Create(k3) * background)
            + Vector256.Create(k4);

        // Clamp only alpha lanes (3 and 7) to [0, 1], matching the scalar WithW path while keeping HDR RGB intact.
        Vector256<float> clamped = ColorNumerics.ClampToFinite(result, Vector256<float>.Zero, Vector256<float>.One);

        return Avx.IsSupported
            ? Avx.Blend(result, clamped, BlendAlphaControl)
            : Vector256.ConditionalSelect(Vector256.Create(0, 0, 0, -1, 0, 0, 0, -1).AsSingle(), clamped, result);
    }

    /// <inheritdoc cref="Evaluate(Vector4, Vector4, float, float, float, float)" />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> Evaluate(Vector512<float> background, Vector512<float> source, float k1, float k2, float k3, float k4)
    {
        // Four contiguous [R, G, B, A] pixels fill the 16 float lanes; alpha sits in lanes 3, 7, 11, and 15.
        Vector512<float> result = (Vector512.Create(k1) * source * background)
            + (Vector512.Create(k2) * source)
            + (Vector512.Create(k3) * background)
            + Vector512.Create(k4);

        // Clamp only alpha lanes (3, 7, 11, and 15) to [0, 1], matching the scalar WithW path while keeping HDR RGB intact.
        Vector512<float> clamped = ColorNumerics.ClampToFinite(result, Vector512<float>.Zero, Vector512<float>.One);

        return Vector512.ConditionalSelect(
            Vector512.Create(0, 0, 0, -1, 0, 0, 0, -1, 0, 0, 0, -1, 0, 0, 0, -1).AsSingle(),
            clamped,
            result);
    }
}
