// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.ColorProfiles.Companding;

/// <summary>
/// Companding utilities that allow the accelerated compression-expansion of color channels.
/// </summary>
/// <remarks>
/// Inputs use normalized color component units. SDR components use [0,1]. Extended components use [-65504,65504].
/// The supplied transfer curve determines whether input components are linear or nonlinear.
/// Vector4 APIs transform RGB in X, Y and Z and retain alpha in W. Component APIs transform every SIMD lane.
/// </remarks>
internal static class CompandingUtilities
{
    /// <summary>
    /// Defines one transfer curve as static scalar and SIMD methods for the two directions.
    /// </summary>
    /// <remarks>
    /// Expand converts nonlinear components to linear components. Compress converts linear components to nonlinear components.
    /// Each method transforms independent components and applies the domain rules of its curve. The entry points of this class apply the color range.
    /// </remarks>
    public interface ICompandingCurve
    {
        /// <summary>
        /// Gets a value indicating whether the curve preserves every component.
        /// </summary>
        public static virtual bool IsIdentity => false;

        /// <summary>
        /// Gets the result range for a pixel conversion that uses this curve.
        /// </summary>
        public static virtual PixelColorRange ColorRange => PixelColorRange.Extended;

        /// <summary>
        /// Converts one nonlinear component to a linear component.
        /// </summary>
        /// <param name="value">The nonlinear component.</param>
        /// <returns>The linear component.</returns>
        public static abstract float Expand(float value);

        /// <summary>
        /// Converts independent nonlinear components to linear components.
        /// </summary>
        /// <param name="value">The nonlinear components.</param>
        /// <returns>The linear components.</returns>
        public static abstract Vector128<float> Expand(Vector128<float> value);

        /// <inheritdoc cref="Expand(Vector128{float})"/>
        public static abstract Vector256<float> Expand(Vector256<float> value);

        /// <inheritdoc cref="Expand(Vector128{float})"/>
        public static abstract Vector512<float> Expand(Vector512<float> value);

        /// <summary>
        /// Converts one linear component to a nonlinear component.
        /// </summary>
        /// <param name="value">The linear component.</param>
        /// <returns>The nonlinear component.</returns>
        public static abstract float Compress(float value);

        /// <summary>
        /// Converts independent linear components to nonlinear components.
        /// </summary>
        /// <param name="value">The linear components.</param>
        /// <returns>The nonlinear components.</returns>
        public static abstract Vector128<float> Compress(Vector128<float> value);

        /// <inheritdoc cref="Compress(Vector128{float})"/>
        public static abstract Vector256<float> Compress(Vector256<float> value);

        /// <inheritdoc cref="Compress(Vector128{float})"/>
        public static abstract Vector512<float> Compress(Vector512<float> value);
    }

    /// <summary>
    /// Defines one transfer curve that uses a value from the caller, as static scalar and SIMD methods for the two directions.
    /// </summary>
    /// <remarks>
    /// The caller prepares the value one time for each span. The value can be different for each direction.
    /// Each method transforms independent components and applies the domain rules of its curve.
    /// </remarks>
    /// <typeparam name="TParameter">The type of the prepared value.</typeparam>
    public interface ICompandingCurve<TParameter>
    {
        /// <summary>
        /// Converts one nonlinear component to a linear component.
        /// </summary>
        /// <param name="value">The nonlinear component.</param>
        /// <param name="parameter">The prepared value of the curve.</param>
        /// <returns>The linear component.</returns>
        public static abstract float Expand(float value, TParameter parameter);

        /// <summary>
        /// Converts independent nonlinear components to linear components.
        /// </summary>
        /// <param name="value">The nonlinear components.</param>
        /// <param name="parameter">The prepared value of the curve.</param>
        /// <returns>The linear components.</returns>
        public static abstract Vector128<float> Expand(Vector128<float> value, TParameter parameter);

        /// <inheritdoc cref="Expand(Vector128{float}, TParameter)"/>
        public static abstract Vector256<float> Expand(Vector256<float> value, TParameter parameter);

        /// <inheritdoc cref="Expand(Vector128{float}, TParameter)"/>
        public static abstract Vector512<float> Expand(Vector512<float> value, TParameter parameter);

        /// <summary>
        /// Converts one linear component to a nonlinear component.
        /// </summary>
        /// <param name="value">The linear component.</param>
        /// <param name="parameter">The prepared value of the curve.</param>
        /// <returns>The nonlinear component.</returns>
        public static abstract float Compress(float value, TParameter parameter);

        /// <summary>
        /// Converts independent linear components to nonlinear components.
        /// </summary>
        /// <param name="value">The linear components.</param>
        /// <param name="parameter">The prepared value of the curve.</param>
        /// <returns>The nonlinear components.</returns>
        public static abstract Vector128<float> Compress(Vector128<float> value, TParameter parameter);

        /// <inheritdoc cref="Compress(Vector128{float}, TParameter)"/>
        public static abstract Vector256<float> Compress(Vector256<float> value, TParameter parameter);

        /// <inheritdoc cref="Compress(Vector128{float}, TParameter)"/>
        public static abstract Vector512<float> Compress(Vector512<float> value, TParameter parameter);
    }

    /// <summary>
    /// Defines the coefficients of a transfer curve that has a linear segment and a power segment.
    /// </summary>
    /// <remarks>
    /// In the compression direction, the power segment is scale * x^g - offset, where g is the compression exponent.
    /// Expansion uses the inverse, ((x + offset) / scale)^(1/g). The curve type gives g and the slope of the linear segment.
    /// The coefficients are static, so the compiler can use them as constants.
    /// </remarks>
    public interface ITransferCoefficients
    {
        /// <summary>
        /// Gets the scale of the power segment.
        /// </summary>
        public static abstract float Scale { get; }

        /// <summary>
        /// Gets the offset of the power segment.
        /// </summary>
        /// <remarks>
        /// This value is not always equal to <see cref="Scale"/> minus one. A float subtraction can change the published value.
        /// </remarks>
        public static abstract float Offset { get; }

        /// <summary>
        /// Gets the nonlinear component at the junction of the two segments. Expansion compares its input with this value.
        /// </summary>
        public static abstract float NonlinearThreshold { get; }

        /// <summary>
        /// Gets the linear component at the junction of the two segments. Compression compares its input with this value.
        /// </summary>
        public static abstract float LinearThreshold { get; }
    }

    /// <summary>
    /// Converts nonlinear RGB to linear RGB in place, and keeps the alpha of each color.
    /// </summary>
    /// <typeparam name="TCurve">The transfer curve.</typeparam>
    /// <param name="values">The normalized RGB colors to transform. Each vector stores RGB in X, Y, Z and alpha in W.</param>
    /// <param name="colorRange">The range of the results. SDR limits them to [0,1]. Extended limits them to [-65504,65504].</param>
    public static void Expand<TCurve>(Span<Vector4> values, PixelColorRange colorRange)
        where TCurve : ICompandingCurve
        => Apply<ExpandOperator<TCurve>, ColorRangeLimits>(values, new ColorRangeLimits(colorRange));

    /// <summary>
    /// Converts linear RGB to nonlinear RGB in place, and keeps the alpha of each color.
    /// </summary>
    /// <typeparam name="TCurve">The transfer curve.</typeparam>
    /// <param name="values">The normalized RGB colors to transform. Each vector stores RGB in X, Y, Z and alpha in W.</param>
    /// <param name="colorRange">The range of the results. SDR limits them to [0,1]. Extended limits them to [-65504,65504].</param>
    public static void Compress<TCurve>(Span<Vector4> values, PixelColorRange colorRange)
        where TCurve : ICompandingCurve
        => Apply<CompressOperator<TCurve>, ColorRangeLimits>(values, new ColorRangeLimits(colorRange));

    /// <summary>
    /// Converts nonlinear RGB to linear RGB in place with a prepared curve value, and keeps the alpha of each color.
    /// </summary>
    /// <typeparam name="TCurve">The transfer curve.</typeparam>
    /// <typeparam name="TParameter">The type of the prepared value.</typeparam>
    /// <param name="values">The normalized RGB colors to transform. Each vector stores RGB in X, Y, Z and alpha in W.</param>
    /// <param name="parameter">The prepared value of the curve.</param>
    /// <param name="colorRange">The range of the results. SDR limits them to [0,1]. Extended limits them to [-65504,65504].</param>
    public static void Expand<TCurve, TParameter>(Span<Vector4> values, TParameter parameter, PixelColorRange colorRange)
        where TCurve : ICompandingCurve<TParameter>
        => Apply<ExpandOperator<TCurve, TParameter>, ExpandOperator<TCurve, TParameter>>(values, new ExpandOperator<TCurve, TParameter>(parameter, colorRange));

    /// <summary>
    /// Converts linear RGB to nonlinear RGB in place with a prepared curve value, and keeps the alpha of each color.
    /// </summary>
    /// <typeparam name="TCurve">The transfer curve.</typeparam>
    /// <typeparam name="TParameter">The type of the prepared value.</typeparam>
    /// <param name="values">The normalized RGB colors to transform. Each vector stores RGB in X, Y, Z and alpha in W.</param>
    /// <param name="parameter">The prepared value of the curve.</param>
    /// <param name="colorRange">The range of the results. SDR limits them to [0,1]. Extended limits them to [-65504,65504].</param>
    public static void Compress<TCurve, TParameter>(Span<Vector4> values, TParameter parameter, PixelColorRange colorRange)
        where TCurve : ICompandingCurve<TParameter>
        => Apply<CompressOperator<TCurve, TParameter>, CompressOperator<TCurve, TParameter>>(
            values,
            new CompressOperator<TCurve, TParameter>(parameter, colorRange));

    /// <summary>
    /// Converts nonlinear RGB to linear RGB in one color, and keeps its alpha.
    /// </summary>
    /// <typeparam name="TCurve">The transfer curve.</typeparam>
    /// <param name="value">The normalized RGB color. The vector stores RGB in X, Y, Z and alpha in W.</param>
    /// <param name="colorRange">The range of the results. SDR limits them to [0,1]. Extended limits them to [-65504,65504].</param>
    /// <returns>The transformed color with its original alpha.</returns>
    public static Vector4 Expand<TCurve>(Vector4 value, PixelColorRange colorRange)
        where TCurve : ICompandingCurve
        => Apply<ExpandOperator<TCurve>, ColorRangeLimits>(value, new ColorRangeLimits(colorRange));

    /// <summary>
    /// Converts linear RGB to nonlinear RGB in one color, and keeps its alpha.
    /// </summary>
    /// <typeparam name="TCurve">The transfer curve.</typeparam>
    /// <param name="value">The normalized RGB color. The vector stores RGB in X, Y, Z and alpha in W.</param>
    /// <param name="colorRange">The range of the results. SDR limits them to [0,1]. Extended limits them to [-65504,65504].</param>
    /// <returns>The transformed color with its original alpha.</returns>
    public static Vector4 Compress<TCurve>(Vector4 value, PixelColorRange colorRange)
        where TCurve : ICompandingCurve
        => Apply<CompressOperator<TCurve>, ColorRangeLimits>(value, new ColorRangeLimits(colorRange));

    /// <summary>
    /// Converts nonlinear RGB to linear RGB in one color with a prepared curve value, and keeps its alpha.
    /// </summary>
    /// <typeparam name="TCurve">The transfer curve.</typeparam>
    /// <typeparam name="TParameter">The type of the prepared value.</typeparam>
    /// <param name="value">The normalized RGB color. The vector stores RGB in X, Y, Z and alpha in W.</param>
    /// <param name="parameter">The prepared value of the curve.</param>
    /// <param name="colorRange">The range of the results. SDR limits them to [0,1]. Extended limits them to [-65504,65504].</param>
    /// <returns>The transformed color with its original alpha.</returns>
    public static Vector4 Expand<TCurve, TParameter>(Vector4 value, TParameter parameter, PixelColorRange colorRange)
        where TCurve : ICompandingCurve<TParameter>
        => Apply<ExpandOperator<TCurve, TParameter>, ExpandOperator<TCurve, TParameter>>(value, new ExpandOperator<TCurve, TParameter>(parameter, colorRange));

    /// <summary>
    /// Converts linear RGB to nonlinear RGB in one color with a prepared curve value, and keeps its alpha.
    /// </summary>
    /// <typeparam name="TCurve">The transfer curve.</typeparam>
    /// <typeparam name="TParameter">The type of the prepared value.</typeparam>
    /// <param name="value">The normalized RGB color. The vector stores RGB in X, Y, Z and alpha in W.</param>
    /// <param name="parameter">The prepared value of the curve.</param>
    /// <param name="colorRange">The range of the results. SDR limits them to [0,1]. Extended limits them to [-65504,65504].</param>
    /// <returns>The transformed color with its original alpha.</returns>
    public static Vector4 Compress<TCurve, TParameter>(Vector4 value, TParameter parameter, PixelColorRange colorRange)
        where TCurve : ICompandingCurve<TParameter>
        => Apply<CompressOperator<TCurve, TParameter>, CompressOperator<TCurve, TParameter>>(
            value,
            new CompressOperator<TCurve, TParameter>(parameter, colorRange));

    /// <summary>
    /// Converts one independent nonlinear component to a linear component, and applies the color range.
    /// </summary>
    /// <typeparam name="TCurve">The transfer curve.</typeparam>
    /// <param name="value">The normalized nonlinear component.</param>
    /// <param name="colorRange">The range of the results. SDR limits them to [0,1]. Extended limits them to [-65504,65504].</param>
    /// <returns>The finite linear component in the color range.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Expand<TCurve>(float value, PixelColorRange colorRange)
        where TCurve : ICompandingCurve
        => ExpandOperator<TCurve>.Invoke(value, new ColorRangeLimits(colorRange));

    /// <summary>
    /// Converts independent nonlinear components to linear components, and applies the color range.
    /// </summary>
    /// <typeparam name="TCurve">The transfer curve.</typeparam>
    /// <param name="value">The normalized nonlinear components. Every lane is color data.</param>
    /// <param name="colorRange">The range of the results. SDR limits them to [0,1]. Extended limits them to [-65504,65504].</param>
    /// <returns>The finite linear components in the color range.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Expand<TCurve>(Vector128<float> value, PixelColorRange colorRange)
        where TCurve : ICompandingCurve
        => ExpandOperator<TCurve>.Invoke(value, new ColorRangeLimits(colorRange));

    /// <inheritdoc cref="Expand{TCurve}(Vector128{float}, PixelColorRange)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> Expand<TCurve>(Vector256<float> value, PixelColorRange colorRange)
        where TCurve : ICompandingCurve
        => ExpandOperator<TCurve>.Invoke(value, new ColorRangeLimits(colorRange));

    /// <inheritdoc cref="Expand{TCurve}(Vector128{float}, PixelColorRange)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> Expand<TCurve>(Vector512<float> value, PixelColorRange colorRange)
        where TCurve : ICompandingCurve
        => ExpandOperator<TCurve>.Invoke(value, new ColorRangeLimits(colorRange));

    /// <summary>
    /// Converts one independent linear component to a nonlinear component, and applies the color range.
    /// </summary>
    /// <typeparam name="TCurve">The transfer curve.</typeparam>
    /// <param name="value">The normalized linear component.</param>
    /// <param name="colorRange">The range of the results. SDR limits them to [0,1]. Extended limits them to [-65504,65504].</param>
    /// <returns>The finite nonlinear component in the color range.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Compress<TCurve>(float value, PixelColorRange colorRange)
        where TCurve : ICompandingCurve
        => CompressOperator<TCurve>.Invoke(value, new ColorRangeLimits(colorRange));

    /// <summary>
    /// Converts independent linear components to nonlinear components, and applies the color range.
    /// </summary>
    /// <typeparam name="TCurve">The transfer curve.</typeparam>
    /// <param name="value">The normalized linear components. Every lane is color data.</param>
    /// <param name="colorRange">The range of the results. SDR limits them to [0,1]. Extended limits them to [-65504,65504].</param>
    /// <returns>The finite nonlinear components in the color range.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Compress<TCurve>(Vector128<float> value, PixelColorRange colorRange)
        where TCurve : ICompandingCurve
        => CompressOperator<TCurve>.Invoke(value, new ColorRangeLimits(colorRange));

    /// <inheritdoc cref="Compress{TCurve}(Vector128{float}, PixelColorRange)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> Compress<TCurve>(Vector256<float> value, PixelColorRange colorRange)
        where TCurve : ICompandingCurve
        => CompressOperator<TCurve>.Invoke(value, new ColorRangeLimits(colorRange));

    /// <inheritdoc cref="Compress{TCurve}(Vector128{float}, PixelColorRange)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> Compress<TCurve>(Vector512<float> value, PixelColorRange colorRange)
        where TCurve : ICompandingCurve
        => CompressOperator<TCurve>.Invoke(value, new ColorRangeLimits(colorRange));

    /// <summary>
    /// Transforms RGB in place and retains each color's alpha.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This traversal treats each vector as RGBA. The component operator has no knowledge of that layout.
    /// Alpha remains unchanged because transfer curves apply to RGB, not opacity.
    /// </para>
    /// <para>
    /// Each loop inlines a full curve. Dynamic PGO can inline this method into a hot caller. Then the inline budget of the
    /// caller can end before the 512-bit curve. The JIT then calls the curve helpers for each block and spills the vector
    /// registers around each call. NoInlining keeps this method as the root of its own inline budget.
    /// </para>
    /// </remarks>
    /// <typeparam name="TOperator">The transfer curve in one direction.</typeparam>
    /// <typeparam name="TState">The type of the prepared state of <typeparamref name="TOperator"/>.</typeparam>
    /// <param name="values">The normalized RGB colors to transform. Each vector stores RGB in X, Y, Z and alpha in W.</param>
    /// <param name="state">The color range limits, with the prepared value of the curve when the curve has one.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Apply<TOperator, TState>(Span<Vector4> values, in TState state)
        where TOperator : struct, TensorPrimitives_.IUnaryOperator<TState>
        where TState : struct
    {
        // Copy the prepared state once. Stores to the colors then cannot force the JIT to reload the state in each block.
        TState prepared = state;
        Span<float> components = MemoryMarshal.Cast<Vector4, float>(values);
        ref float first = ref MemoryMarshal.GetReference(components);
        int i = 0;

        // The curve can overflow even when its input is bounded. The operator limits its result before any caller consumes it.
        // The operator evaluates every register lane. Restore the input alpha after the curve runs.
        // Full-register counts prevent overreads. Each narrower loop starts at the unprocessed color boundary.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint count = (components.Length - i).Vector512Count<float>();

            // Each register holds four RGBA colors. Restore lanes 3, 7, 11 and 15 from the input to retain alpha.
            for (nuint block = 0; block < count; block++, i += Vector512<float>.Count)
            {
                Vector512<float> input = Vector512.LoadUnsafe(ref first, (uint)i);
                Vector512<float> result = TOperator.Invoke(input, in prepared);
                Numerics.WithW(result, input).StoreUnsafe(ref first, (uint)i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint count = (components.Length - i).Vector256Count<float>();

            // Each register holds two RGBA colors. Restore lanes 3 and 7 without a separate pass over alpha.
            for (nuint block = 0; block < count; block++, i += Vector256<float>.Count)
            {
                Vector256<float> input = Vector256.LoadUnsafe(ref first, (uint)i);
                Vector256<float> result = TOperator.Invoke(input, in prepared);
                Numerics.WithW(result, input).StoreUnsafe(ref first, (uint)i);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint count = (components.Length - i).Vector128Count<float>();

            // Each register holds one complete color. The fourth lane always remains alpha.
            for (nuint block = 0; block < count; block++, i += Vector128<float>.Count)
            {
                Vector128<float> input = Vector128.LoadUnsafe(ref first, (uint)i);
                Vector128<float> result = TOperator.Invoke(input, in prepared);
                Numerics.WithW(result, input).StoreUnsafe(ref first, (uint)i);
            }
        }

        // Every SIMD width ends on a color boundary. The scalar fallback transforms RGB and leaves alpha in place.
        for (; i < components.Length; i += 4)
        {
            Unsafe.Add(ref first, (uint)i) = TOperator.Invoke(Unsafe.Add(ref first, (uint)i), in prepared);
            Unsafe.Add(ref first, (uint)i + 1) = TOperator.Invoke(Unsafe.Add(ref first, (uint)i + 1), in prepared);
            Unsafe.Add(ref first, (uint)i + 2) = TOperator.Invoke(Unsafe.Add(ref first, (uint)i + 2), in prepared);
        }
    }

    /// <summary>
    /// Transforms RGB in one color and retains its alpha.
    /// </summary>
    /// <typeparam name="TOperator">The transfer curve in one direction.</typeparam>
    /// <typeparam name="TState">The type of the prepared state of <typeparamref name="TOperator"/>.</typeparam>
    /// <param name="value">The normalized RGB color. The vector stores RGB in X, Y, Z and alpha in W.</param>
    /// <param name="state">The color range limits, with the prepared value of the curve when the curve has one.</param>
    /// <returns>The transformed color with its original alpha.</returns>
    private static Vector4 Apply<TOperator, TState>(Vector4 value, in TState state)
        where TOperator : struct, TensorPrimitives_.IUnaryOperator<TState>
        where TState : struct
    {
        if (Vector128.IsHardwareAccelerated)
        {
            // Keep the original alpha bits. The curve applies only to RGB.
            Vector128<float> input = value.AsVector128();
            return Numerics.WithW(TOperator.Invoke(input, in state), input).AsVector4();
        }

        return new Vector4(
            TOperator.Invoke(value.X, in state),
            TOperator.Invoke(value.Y, in state),
            TOperator.Invoke(value.Z, in state),
            value.W);
    }

    /// <summary>
    /// Returns each component unchanged. With an entry point of this class, only the color range applies.
    /// </summary>
    public readonly struct IdentityCurve : ICompandingCurve
    {
        /// <inheritdoc/>
        public static bool IsIdentity => true;

        /// <inheritdoc/>
        public static float Expand(float value) => value;

        /// <inheritdoc/>
        public static Vector128<float> Expand(Vector128<float> value) => value;

        /// <inheritdoc/>
        public static Vector256<float> Expand(Vector256<float> value) => value;

        /// <inheritdoc/>
        public static Vector512<float> Expand(Vector512<float> value) => value;

        /// <inheritdoc/>
        public static float Compress(float value) => value;

        /// <inheritdoc/>
        public static Vector128<float> Compress(Vector128<float> value) => value;

        /// <inheritdoc/>
        public static Vector256<float> Compress(Vector256<float> value) => value;

        /// <inheritdoc/>
        public static Vector512<float> Compress(Vector512<float> value) => value;
    }

    /// <summary>
    /// Applies a transfer curve for nonnegative components to the input magnitude, and restores the input sign.
    /// </summary>
    /// <typeparam name="TCurve">The curve for nonnegative components.</typeparam>
    /// <remarks>
    /// Each scalar or SIMD lane applies TCurve to the magnitude. CopySign restores the input sign, also for negative zero.
    /// The entry points of this class apply the color range and keep alpha.
    /// </remarks>
    public readonly struct SymmetricCurve<TCurve> : ICompandingCurve
        where TCurve : ICompandingCurve
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Expand(float value) => MathF.CopySign(TCurve.Expand(MathF.Abs(value)), value);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Expand(Vector128<float> value) => Vector128.CopySign(TCurve.Expand(Vector128.Abs(value)), value);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Expand(Vector256<float> value) => Vector256.CopySign(TCurve.Expand(Vector256.Abs(value)), value);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Expand(Vector512<float> value) => Vector512.CopySign(TCurve.Expand(Vector512.Abs(value)), value);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Compress(float value) => MathF.CopySign(TCurve.Compress(MathF.Abs(value)), value);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Compress(Vector128<float> value) => Vector128.CopySign(TCurve.Compress(Vector128.Abs(value)), value);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Compress(Vector256<float> value) => Vector256.CopySign(TCurve.Compress(Vector256.Abs(value)), value);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Compress(Vector512<float> value) => Vector512.CopySign(TCurve.Compress(Vector512.Abs(value)), value);
    }

    /// <summary>
    /// Applies a transfer curve with a prepared value for nonnegative components to the input magnitude, and restores the input sign.
    /// </summary>
    /// <typeparam name="TCurve">The curve for nonnegative components.</typeparam>
    /// <typeparam name="TParameter">The type of the prepared value.</typeparam>
    /// <remarks>
    /// Each scalar or SIMD lane applies TCurve to the magnitude. CopySign restores the input sign, also for negative zero.
    /// The entry points of this class apply the color range and keep alpha.
    /// </remarks>
    public readonly struct SymmetricCurve<TCurve, TParameter> : ICompandingCurve<TParameter>
        where TCurve : ICompandingCurve<TParameter>
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Expand(float value, TParameter parameter) => MathF.CopySign(TCurve.Expand(MathF.Abs(value), parameter), value);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Expand(Vector128<float> value, TParameter parameter)
            => Vector128.CopySign(TCurve.Expand(Vector128.Abs(value), parameter), value);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Expand(Vector256<float> value, TParameter parameter)
            => Vector256.CopySign(TCurve.Expand(Vector256.Abs(value), parameter), value);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Expand(Vector512<float> value, TParameter parameter)
            => Vector512.CopySign(TCurve.Expand(Vector512.Abs(value), parameter), value);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Compress(float value, TParameter parameter) => MathF.CopySign(TCurve.Compress(MathF.Abs(value), parameter), value);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Compress(Vector128<float> value, TParameter parameter)
            => Vector128.CopySign(TCurve.Compress(Vector128.Abs(value), parameter), value);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Compress(Vector256<float> value, TParameter parameter)
            => Vector256.CopySign(TCurve.Compress(Vector256.Abs(value), parameter), value);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Compress(Vector512<float> value, TParameter parameter)
            => Vector512.CopySign(TCurve.Compress(Vector512.Abs(value), parameter), value);
    }

    /// <summary>
    /// Expands with a static transfer curve and limits the result to the color range of the caller.
    /// </summary>
    /// <remarks>
    /// The curve is static and the operator has no fields. Its state is the limits of the color range that the caller selects at run time.
    /// </remarks>
    /// <typeparam name="TCurve">The transfer curve.</typeparam>
    private readonly struct ExpandOperator<TCurve> : TensorPrimitives_.IUnaryOperator<ColorRangeLimits>
        where TCurve : ICompandingCurve
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Invoke(float value, in ColorRangeLimits state) => state.Clamp(TCurve.Expand(value));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Invoke(Vector128<float> value, in ColorRangeLimits state) => state.Clamp(TCurve.Expand(value));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Invoke(Vector256<float> value, in ColorRangeLimits state) => state.Clamp(TCurve.Expand(value));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Invoke(Vector512<float> value, in ColorRangeLimits state) => state.Clamp(TCurve.Expand(value));
    }

    /// <summary>
    /// Compresses with a static transfer curve and limits the result to the color range of the caller.
    /// </summary>
    /// <remarks>
    /// The curve is static and the operator has no fields. Its state is the limits of the color range that the caller selects at run time.
    /// </remarks>
    /// <typeparam name="TCurve">The transfer curve.</typeparam>
    private readonly struct CompressOperator<TCurve> : TensorPrimitives_.IUnaryOperator<ColorRangeLimits>
        where TCurve : ICompandingCurve
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Invoke(float value, in ColorRangeLimits state) => state.Clamp(TCurve.Compress(value));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Invoke(Vector128<float> value, in ColorRangeLimits state) => state.Clamp(TCurve.Compress(value));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Invoke(Vector256<float> value, in ColorRangeLimits state) => state.Clamp(TCurve.Compress(value));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Invoke(Vector512<float> value, in ColorRangeLimits state) => state.Clamp(TCurve.Compress(value));
    }

    /// <summary>
    /// Expands with a static transfer curve and its prepared value, and limits the result to the color range of the caller.
    /// </summary>
    /// <remarks>
    /// The curve is static. This structure holds the prepared value and the limits of the color range that the caller selects at run time.
    /// The operator is its own state.
    /// </remarks>
    /// <typeparam name="TCurve">The transfer curve.</typeparam>
    /// <typeparam name="TParameter">The type of the prepared value.</typeparam>
    private readonly struct ExpandOperator<TCurve, TParameter> : TensorPrimitives_.IUnaryOperator<ExpandOperator<TCurve, TParameter>>
        where TCurve : ICompandingCurve<TParameter>
    {
        private readonly TParameter parameter;
        private readonly ColorRangeLimits limits;

        /// <summary>
        /// Initializes a new instance of the <see cref="ExpandOperator{TCurve, TParameter}"/> struct.
        /// </summary>
        /// <param name="parameter">The prepared value of the curve.</param>
        /// <param name="colorRange">The range of the results. SDR limits them to [0,1]. Extended limits them to [-65504,65504].</param>
        public ExpandOperator(TParameter parameter, PixelColorRange colorRange)
        {
            this.parameter = parameter;
            this.limits = new ColorRangeLimits(colorRange);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Invoke(float value, in ExpandOperator<TCurve, TParameter> state)
            => state.limits.Clamp(TCurve.Expand(value, state.parameter));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Invoke(Vector128<float> value, in ExpandOperator<TCurve, TParameter> state)
            => state.limits.Clamp(TCurve.Expand(value, state.parameter));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Invoke(Vector256<float> value, in ExpandOperator<TCurve, TParameter> state)
            => state.limits.Clamp(TCurve.Expand(value, state.parameter));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Invoke(Vector512<float> value, in ExpandOperator<TCurve, TParameter> state)
            => state.limits.Clamp(TCurve.Expand(value, state.parameter));
    }

    /// <summary>
    /// Compresses with a static transfer curve and its prepared value, and limits the result to the color range of the caller.
    /// </summary>
    /// <remarks>
    /// The curve is static. This structure holds the prepared value and the limits of the color range that the caller selects at run time.
    /// The operator is its own state.
    /// </remarks>
    /// <typeparam name="TCurve">The transfer curve.</typeparam>
    /// <typeparam name="TParameter">The type of the prepared value.</typeparam>
    private readonly struct CompressOperator<TCurve, TParameter> : TensorPrimitives_.IUnaryOperator<CompressOperator<TCurve, TParameter>>
        where TCurve : ICompandingCurve<TParameter>
    {
        private readonly TParameter parameter;
        private readonly ColorRangeLimits limits;

        /// <summary>
        /// Initializes a new instance of the <see cref="CompressOperator{TCurve, TParameter}"/> struct.
        /// </summary>
        /// <param name="parameter">The prepared value of the curve.</param>
        /// <param name="colorRange">The range of the results. SDR limits them to [0,1]. Extended limits them to [-65504,65504].</param>
        public CompressOperator(TParameter parameter, PixelColorRange colorRange)
        {
            this.parameter = parameter;
            this.limits = new ColorRangeLimits(colorRange);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Invoke(float value, in CompressOperator<TCurve, TParameter> state)
            => state.limits.Clamp(TCurve.Compress(value, state.parameter));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Invoke(Vector128<float> value, in CompressOperator<TCurve, TParameter> state)
            => state.limits.Clamp(TCurve.Compress(value, state.parameter));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Invoke(Vector256<float> value, in CompressOperator<TCurve, TParameter> state)
            => state.limits.Clamp(TCurve.Compress(value, state.parameter));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Invoke(Vector512<float> value, in CompressOperator<TCurve, TParameter> state)
            => state.limits.Clamp(TCurve.Compress(value, state.parameter));
    }

    /// <summary>
    /// Holds the limits of one color range, and limits scalar and SIMD results to them.
    /// </summary>
    /// <remarks>
    /// ClampToFinite changes NaN and negative infinity to the lower limit, and positive infinity to the upper limit.
    /// The limits are fields, not constants, because the caller selects the color range at run time.
    /// </remarks>
    private readonly struct ColorRangeLimits
    {
        private readonly float minimum;
        private readonly float maximum;

        /// <summary>
        /// Initializes a new instance of the <see cref="ColorRangeLimits"/> struct.
        /// </summary>
        /// <param name="colorRange">The range of the results. SDR limits them to [0,1]. Extended limits them to [-65504,65504].</param>
        public ColorRangeLimits(PixelColorRange colorRange)
        {
            this.minimum = colorRange == PixelColorRange.Sdr ? 0F : ColorNumerics.MinColorValue;
            this.maximum = colorRange == PixelColorRange.Sdr ? 1F : ColorNumerics.MaxColorValue;
        }

        /// <summary>
        /// Limits one result to the color range.
        /// </summary>
        /// <param name="value">The result of a transfer curve.</param>
        /// <returns>The finite result in the color range.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float Clamp(float value) => ColorNumerics.ClampToFinite(value, this.minimum, this.maximum);

        /// <inheritdoc cref="Clamp(float)"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector128<float> Clamp(Vector128<float> value)
            => ColorNumerics.ClampToFinite(value, Vector128.Create(this.minimum), Vector128.Create(this.maximum));

        /// <inheritdoc cref="Clamp(float)"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector256<float> Clamp(Vector256<float> value)
            => ColorNumerics.ClampToFinite(value, Vector256.Create(this.minimum), Vector256.Create(this.maximum));

        /// <inheritdoc cref="Clamp(float)"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector512<float> Clamp(Vector512<float> value)
            => ColorNumerics.ClampToFinite(value, Vector512.Create(this.minimum), Vector512.Create(this.maximum));
    }
}
