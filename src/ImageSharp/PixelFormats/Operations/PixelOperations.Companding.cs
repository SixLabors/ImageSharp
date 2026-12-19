// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.ColorProfiles.Companding;

namespace SixLabors.ImageSharp.PixelFormats.Operations;

/// <content>
/// Applies a transfer curve to straight RGB and preserves the alpha of each RGBA group.
/// </content>
internal static partial class PixelOperations
{
    /// <summary>
    /// Expands the three stored color components to linear light.
    /// </summary>
    /// <typeparam name="TCurve">The transfer curve or the identity curve.</typeparam>
    /// <param name="source">The straight RGBA pixel.</param>
    /// <returns>The linear pixel with its original alpha.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 Expand<TCurve>(Vector4 source)
        where TCurve : struct, CompandingUtilities.ICompandingCurve
        => TCurve.IsIdentity ? source : CompandingUtilities.Expand<CompandingUtilities.SymmetricCurve<TCurve>>(source, TCurve.ColorRange);

    /// <inheritdoc cref="Expand{TCurve}(Vector4)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Expand<TCurve>(Vector128<float> source)
        where TCurve : struct, CompandingUtilities.ICompandingCurve
    {
        if (TCurve.IsIdentity)
        {
            return source;
        }

        // Lane 3 holds alpha. Restore the original alpha bits after expanding RGB in lanes 0..2.
        Vector128<float> expanded = CompandingUtilities.Expand<CompandingUtilities.SymmetricCurve<TCurve>>(
            source,
            TCurve.ColorRange);

        return Numerics.WithW(expanded, source);
    }

    /// <inheritdoc cref="Expand{TCurve}(Vector4)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> Expand<TCurve>(Vector256<float> source)
        where TCurve : struct, CompandingUtilities.ICompandingCurve
    {
        if (TCurve.IsIdentity)
        {
            return source;
        }

        // Lanes 3 and 7 hold alpha for two RGBA pixels. Restore original alpha bits unchanged.
        Vector256<float> expanded = CompandingUtilities.Expand<CompandingUtilities.SymmetricCurve<TCurve>>(
            source,
            TCurve.ColorRange);

        return Numerics.WithW(expanded, source);
    }

    /// <inheritdoc cref="Expand{TCurve}(Vector4)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> Expand<TCurve>(Vector512<float> source)
        where TCurve : struct, CompandingUtilities.ICompandingCurve
    {
        if (TCurve.IsIdentity)
        {
            return source;
        }

        // Lanes 4n + 3 hold alpha for four RGBA pixels. Restore original alpha bits unchanged.
        Vector512<float> expanded = CompandingUtilities.Expand<CompandingUtilities.SymmetricCurve<TCurve>>(
            source,
            TCurve.ColorRange);

        return Numerics.WithW(expanded, source);
    }

    /// <summary>
    /// Compresses linear RGB for storage. The destination applies its limits after compression.
    /// </summary>
    /// <typeparam name="TCurve">The transfer curve or the identity curve.</typeparam>
    /// <param name="source">The straight linear RGBA pixel.</param>
    /// <returns>The stored color components with the original alpha.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 Compress<TCurve>(Vector4 source)
        where TCurve : struct, CompandingUtilities.ICompandingCurve
    {
        if (TCurve.IsIdentity)
        {
            return source;
        }

        if (Vector128.IsHardwareAccelerated)
        {
            return Compress<TCurve>(source.AsVector128()).AsVector4();
        }

        if (TCurve.ColorRange == PixelColorRange.Extended)
        {
            return CompandingUtilities.Compress<CompandingUtilities.SymmetricCurve<TCurve>>(source, TCurve.ColorRange);
        }

        return new Vector4(
            CompandingUtilities.SymmetricCurve<TCurve>.Compress(source.X),
            CompandingUtilities.SymmetricCurve<TCurve>.Compress(source.Y),
            CompandingUtilities.SymmetricCurve<TCurve>.Compress(source.Z),
            source.W);
    }

    /// <inheritdoc cref="Compress{TCurve}(Vector4)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Compress<TCurve>(Vector128<float> source)
        where TCurve : struct, CompandingUtilities.ICompandingCurve
    {
        if (TCurve.IsIdentity)
        {
            return source;
        }

        // Lane 3 holds alpha. Restore the original alpha bits after compressing RGB in lanes 0..2.
        Vector128<float> compressed = TCurve.ColorRange == PixelColorRange.Extended
            ? CompandingUtilities.Compress<CompandingUtilities.SymmetricCurve<TCurve>>(source, TCurve.ColorRange)
            : CompandingUtilities.SymmetricCurve<TCurve>.Compress(source);

        return Numerics.WithW(compressed, source);
    }

    /// <inheritdoc cref="Compress{TCurve}(Vector4)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> Compress<TCurve>(Vector256<float> source)
        where TCurve : struct, CompandingUtilities.ICompandingCurve
    {
        if (TCurve.IsIdentity)
        {
            return source;
        }

        // Lanes 3 and 7 hold alpha for two RGBA pixels. Restore original alpha bits unchanged.
        Vector256<float> compressed = TCurve.ColorRange == PixelColorRange.Extended
            ? CompandingUtilities.Compress<CompandingUtilities.SymmetricCurve<TCurve>>(source, TCurve.ColorRange)
            : CompandingUtilities.SymmetricCurve<TCurve>.Compress(source);

        return Numerics.WithW(compressed, source);
    }

    /// <inheritdoc cref="Compress{TCurve}(Vector4)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> Compress<TCurve>(Vector512<float> source)
        where TCurve : struct, CompandingUtilities.ICompandingCurve
    {
        if (TCurve.IsIdentity)
        {
            return source;
        }

        // Lanes 4n + 3 hold alpha for four RGBA pixels. Restore original alpha bits unchanged.
        Vector512<float> compressed = TCurve.ColorRange == PixelColorRange.Extended
            ? CompandingUtilities.Compress<CompandingUtilities.SymmetricCurve<TCurve>>(source, TCurve.ColorRange)
            : CompandingUtilities.SymmetricCurve<TCurve>.Compress(source);

        return Numerics.WithW(compressed, source);
    }

    /// <summary>
    /// Expands unsigned RGB to linear light. The input supplies straight, nonnegative components.
    /// </summary>
    /// <remarks>
    /// Unsigned codes cannot produce negative colors, even after division by alpha.
    /// The SDR curve maps these values to nonnegative RGB. Only the upper limit is needed
    /// because the curve can round up at one.
    /// Keep the original alpha in every fourth lane before the output operation runs.
    /// </remarks>
    /// <typeparam name="TInput">The conversion from unsigned codes to straight RGB.</typeparam>
    /// <typeparam name="TOutput">The operation on linear RGBA.</typeparam>
    public readonly struct ExpandUnormOperator<TInput, TOutput> : IRgbaOperator
        where TInput : struct, IRgbaOperator
        where TOutput : struct, IRgbaOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector4 Apply(Vector4 source)
            => TOutput.Apply(CompandingUtilities.Expand<SRgbCompanding.SdrCurve>(TInput.Apply(source), PixelColorRange.Sdr));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Apply(Vector128<float> source)
        {
            Vector128<float> value = TInput.Apply(source);
            Vector128<float> linear = Vector128.MinNative(SRgbCompanding.SdrCurve.Expand(value), Vector128<float>.One);
            return TOutput.Apply(Numerics.WithW(linear, value));
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Apply(Vector256<float> source)
        {
            Vector256<float> value = TInput.Apply(source);
            Vector256<float> linear = Vector256.MinNative(SRgbCompanding.SdrCurve.Expand(value), Vector256<float>.One);
            return TOutput.Apply(Numerics.WithW(linear, value));
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Apply(Vector512<float> source)
        {
            Vector512<float> value = TInput.Apply(source);
            Vector512<float> linear = Vector512.MinNative(SRgbCompanding.SdrCurve.Expand(value), Vector512<float>.One);
            return TOutput.Apply(Numerics.WithW(linear, value));
        }
    }

    /// <summary>
    /// Reads a pixel in one pass. Expand straight RGB before applying the requested association.
    /// </summary>
    /// <typeparam name="TInput">The operation that supplies straight RGB.</typeparam>
    /// <typeparam name="TCurve">The transfer curve for the input.</typeparam>
    /// <typeparam name="TOutput">The requested alpha operation.</typeparam>
    public readonly struct ReadOperator<TInput, TCurve, TOutput> : IRgbaOperator
        where TInput : struct, IRgbaOperator
        where TCurve : struct, CompandingUtilities.ICompandingCurve
        where TOutput : struct, IRgbaOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector4 Apply(Vector4 source) => TOutput.Apply(Expand<TCurve>(TInput.Apply(source)));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Apply(Vector128<float> source) => TOutput.Apply(Expand<TCurve>(TInput.Apply(source)));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Apply(Vector256<float> source) => TOutput.Apply(Expand<TCurve>(TInput.Apply(source)));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Apply(Vector512<float> source) => TOutput.Apply(Expand<TCurve>(TInput.Apply(source)));
    }

    /// <summary>
    /// Writes a pixel in one pass. Compress straight RGB before the destination rounds alpha.
    /// </summary>
    /// <typeparam name="TInput">The input alpha operation.</typeparam>
    /// <typeparam name="TCurve">The transfer curve for the destination.</typeparam>
    /// <typeparam name="TOutput">The storage operation on the encoded values.</typeparam>
    public readonly struct WriteOperator<TInput, TCurve, TOutput> : IRgbaOperator
        where TInput : struct, IRgbaOperator
        where TCurve : struct, CompandingUtilities.ICompandingCurve
        where TOutput : struct, IRgbaOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector4 Apply(Vector4 source) => TOutput.Apply(Compress<TCurve>(TInput.Apply(source)));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Apply(Vector128<float> source) => TOutput.Apply(Compress<TCurve>(TInput.Apply(source)));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Apply(Vector256<float> source) => TOutput.Apply(Compress<TCurve>(TInput.Apply(source)));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Apply(Vector512<float> source) => TOutput.Apply(Compress<TCurve>(TInput.Apply(source)));
    }
}
