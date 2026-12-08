// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.ColorConverters;

/// <summary>
/// Converts between modular integer carriers and their declared integer or floating-point samples.
/// </summary>
/// <remarks>
/// The image header owns precision validation. Floating-point decode preserves signed zero, nonfinite encodings and finite HDR values.
/// Encoding rounds samples to the declared precision. Integer encoding bounds samples to the unsigned interval [0,1].
/// Pixel conversion applies destination bounds after decoding. The operators can also join an existing planar traversal without extra rows.
/// </remarks>
internal static class JxlSampleConverter
{
    /// <summary>
    /// Converts scalar samples and populated SIMD lanes between the declared source and destination representations.
    /// </summary>
    /// <remarks>
    /// The members are static, so traversal calls them through the type argument. The caller passes the prepared state of the
    /// operation to every call. An operation with prepared values is its own state. An operation without prepared values uses
    /// <see cref="EmptyState"/>.
    /// </remarks>
    /// <typeparam name="TSource">The source component or modular carrier type.</typeparam>
    /// <typeparam name="TDestination">The destination component or modular carrier type.</typeparam>
    /// <typeparam name="TState">The type of the prepared state of the operation.</typeparam>
    public interface IConversionOperator<TSource, TDestination, TState>
        where TSource : unmanaged
        where TDestination : unmanaged
        where TState : allows ref struct
    {
        /// <summary>
        /// Converts one source value.
        /// </summary>
        /// <param name="value">The source value in the operator's declared units.</param>
        /// <param name="state">The prepared state of the operation.</param>
        /// <returns>The converted value.</returns>
        public static abstract TDestination Invoke(TSource value, in TState state);

        /// <summary>
        /// Converts populated source lanes without changing their order.
        /// </summary>
        /// <param name="value">Source values in the low lanes. A narrower carrier uses only the lanes needed by the destination.</param>
        /// <param name="state">The prepared state of the operation.</param>
        /// <returns>The converted values in the corresponding destination lanes.</returns>
        public static abstract Vector128<TDestination> Invoke(Vector128<TSource> value, in TState state);

        /// <summary>
        /// Converts populated source lanes without changing their order.
        /// </summary>
        /// <param name="value">Source values in the low lanes. A narrower carrier uses only the lanes needed by the destination.</param>
        /// <param name="state">The prepared state of the operation.</param>
        /// <returns>The converted values in the corresponding destination lanes.</returns>
        public static abstract Vector256<TDestination> Invoke(Vector256<TSource> value, in TState state);

        /// <summary>
        /// Converts populated source lanes without changing their order.
        /// </summary>
        /// <param name="value">Source values in the low lanes. A narrower carrier uses only the lanes needed by the destination.</param>
        /// <param name="state">The prepared state of the operation.</param>
        /// <returns>The converted values in the corresponding destination lanes.</returns>
        public static abstract Vector512<TDestination> Invoke(Vector512<TSource> value, in TState state);
    }

    /// <summary>
    /// Packs normalized integer samples or floating-point bit patterns into their declared modular carriers.
    /// </summary>
    /// <param name="source">The component samples in their encoded color space.</param>
    /// <param name="destination">Signed modular carrier storage with at least the source length.</param>
    /// <param name="bitDepth">The validated precision and floating-point layout for this component.</param>
    public static void Encode(ReadOnlySpan<float> source, Span<int> destination, JxlBitDepth bitDepth)
    {
        if (bitDepth.ExponentBits == 0)
        {
            // From 23 declared bits onward, widen the multiplication to retain the integer endpoint and rounding precision.
            // The storage carrier remains int; its size does not select the encoded precision.
            if (bitDepth.BitsPerSample < 23)
            {
                Encode<float, int, IntegerEncodingOperator, IntegerEncodingOperator>(
                    source,
                    destination,
                    new IntegerEncodingOperator(bitDepth.BitsPerSample));
            }
            else
            {
                Encode<float, int, AccurateIntegerEncodingOperator, AccurateIntegerEncodingOperator>(
                    source,
                    destination,
                    new AccurateIntegerEncodingOperator(bitDepth.BitsPerSample));
            }
        }
        else if (bitDepth.BitsPerSample == 32)
        {
            // A binary32 carrier is its complete IEEE bit pattern. Span copying preserves signed zero and NaN payloads.
            MemoryMarshal.Cast<float, int>(source).CopyTo(destination);
        }
        else if (bitDepth.BitsPerSample == 16 && bitDepth.ExponentBits == 5)
        {
            Encode<float, int, HalfEncodingOperator, EmptyState>(source, destination, default);
        }
        else if (bitDepth.ExponentBits == 8)
        {
            Encode<float, int, Exponent8EncodingOperator, Exponent8EncodingOperator>(
                source,
                destination,
                new Exponent8EncodingOperator(bitDepth.BitsPerSample));
        }
        else
        {
            Encode<float, int, CustomFloatEncodingOperator, CustomFloatEncodingOperator>(source, destination, new CustomFloatEncodingOperator(bitDepth));
        }
    }

    /// <summary>
    /// Packs samples that can be outside [0, 1], for example a frame after the patch subtraction, into their modular carriers.
    /// </summary>
    /// <param name="source">The component samples in their encoded color space.</param>
    /// <param name="destination">Signed modular carrier storage with at least the source length.</param>
    /// <param name="bitDepth">The validated layout: integer samples with at most 22 bits, or a floating-point layout.</param>
    /// <remarks>
    /// The libjxl modular frame encoder does not clamp integer samples. It scales them in single precision and rounds half away from
    /// zero, so a negative residual keeps its sign. Floating-point samples pack their bits as
    /// <see cref="Encode(ReadOnlySpan{float}, Span{int}, JxlBitDepth)"/> does.
    /// </remarks>
    public static void EncodeUnclamped(ReadOnlySpan<float> source, Span<int> destination, JxlBitDepth bitDepth)
    {
        if (bitDepth.ExponentBits == 0)
        {
            Encode<float, int, ScaledIntegerEncodingOperator, ScaledIntegerEncodingOperator>(
                source,
                destination,
                new ScaledIntegerEncodingOperator((1U << bitDepth.BitsPerSample) - 1U, true));
        }
        else
        {
            Encode(source, destination, bitDepth);
        }
    }

    /// <summary>
    /// Converts a complete component row with one sample representation selected before traversal.
    /// </summary>
    /// <param name="source">Reconstructed signed integer carriers, including raw bits for floating-point samples.</param>
    /// <param name="destination">Float storage with at least the source length.</param>
    /// <param name="bitDepth">The validated integer or floating-point sample layout.</param>
    /// <param name="imageBitDepth">The main image precision that selects the integer normalization arithmetic.</param>
    public static void Convert(ReadOnlySpan<int> source, Span<float> destination, JxlBitDepth bitDepth, JxlBitDepth imageBitDepth)
    {
        Guard.DestinationShouldNotBeTooShort(source, destination, nameof(destination));
        if (bitDepth.ExponentBits == 0)
        {
            // The main image precision selects the normalization arithmetic, also for extra channels with a different depth.
            // The channel depth still determines its normalization factor.
            // From 23 main-image bits onward, multiply by the double factor before rounding once to float.
            if (imageBitDepth.BitsPerSample < 23)
            {
                Convert<int, IntegerOperator, IntegerOperator>(source, destination, new IntegerOperator(bitDepth.BitsPerSample));
            }
            else
            {
                Convert<int, AccurateIntegerOperator, AccurateIntegerOperator>(source, destination, new AccurateIntegerOperator(bitDepth.BitsPerSample));
            }
        }
        else if (bitDepth.BitsPerSample == 32)
        {
            Convert<int, Binary32Operator, EmptyState>(source, destination, default);
        }
        else if (bitDepth.ExponentBits == 8)
        {
            Convert<int, Exponent8Operator, Exponent8Operator>(source, destination, new Exponent8Operator(bitDepth.BitsPerSample));
        }
        else
        {
            Convert<int, CustomFloatOperator, CustomFloatOperator>(source, destination, new CustomFloatOperator(bitDepth));
        }
    }

    /// <summary>
    /// Converts a component row retained in signed 16-bit modular storage.
    /// </summary>
    /// <param name="source">The short carriers promised by the image's modular storage flag.</param>
    /// <param name="destination">Float storage with at least the source length.</param>
    /// <param name="bitDepth">The validated integer or floating-point sample layout.</param>
    /// <param name="imageBitDepth">The main image precision that selects the integer normalization arithmetic.</param>
    public static void Convert(ReadOnlySpan<short> source, Span<float> destination, JxlBitDepth bitDepth, JxlBitDepth imageBitDepth)
    {
        Guard.DestinationShouldNotBeTooShort(source, destination, nameof(destination));
        if (bitDepth.ExponentBits == 0)
        {
            // Short storage uses the same main-image precision rule as int storage. In particular,
            // a narrow extra channel in a 32-bit image must retain the accurate factor multiplication.
            if (imageBitDepth.BitsPerSample < 23)
            {
                Convert<short, Int16Operator<IntegerOperator, IntegerOperator>, IntegerOperator>(
                    source,
                    destination,
                    new IntegerOperator(bitDepth.BitsPerSample));
            }
            else
            {
                Convert<short, Int16Operator<AccurateIntegerOperator, AccurateIntegerOperator>, AccurateIntegerOperator>(
                    source,
                    destination,
                    new AccurateIntegerOperator(bitDepth.BitsPerSample));
            }
        }
        else if (bitDepth.BitsPerSample == 32)
        {
            Convert<short, Int16Operator<Binary32Operator, EmptyState>, EmptyState>(source, destination, default);
        }
        else if (bitDepth.ExponentBits == 8)
        {
            Convert<short, Int16Operator<Exponent8Operator, Exponent8Operator>, Exponent8Operator>(
                source,
                destination,
                new Exponent8Operator(bitDepth.BitsPerSample));
        }
        else
        {
            Convert<short, Int16Operator<CustomFloatOperator, CustomFloatOperator>, CustomFloatOperator>(
                source,
                destination,
                new CustomFloatOperator(bitDepth));
        }
    }

    /// <summary>
    /// Traverses independent carriers with one representation operator and its prepared state.
    /// </summary>
    /// <typeparam name="TSample">The signed short or int carrier type.</typeparam>
    /// <typeparam name="TOperator">The selected sample arithmetic.</typeparam>
    /// <typeparam name="TState">The type of the prepared state of <typeparamref name="TOperator"/>.</typeparam>
    /// <param name="source">The reconstructed carriers.</param>
    /// <param name="destination">The validated destination row.</param>
    /// <param name="state">The prepared factors or floating-point bit fields, or the empty state.</param>
    public static void Convert<TSample, TOperator, TState>(ReadOnlySpan<TSample> source, Span<float> destination, in TState state)
        where TSample : unmanaged
        where TOperator : struct, IConversionOperator<TSample, float, TState>
    {
        // Copy the prepared state once. Stores to the destination row then cannot force the JIT to reload it in each block.
        TState prepared = state;
        ref float output = ref MemoryMarshal.GetReference(destination);
        int i = 0;

        // Each register produces one float per column. Short loads populate only the low half;
        // the storage operator widens those samples before applying the same integer or float equations.
        // Counts therefore follow float lanes, not the number of shorts in a full input register.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint count = (source.Length - i).Vector512Count<float>();
            for (nuint block = 0; block < count; block++, i += Vector512<float>.Count)
            {
                TOperator.Invoke(Load512(source, i), in prepared).StoreUnsafe(ref output, (nuint)i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint count = (source.Length - i).Vector256Count<float>();
            for (nuint block = 0; block < count; block++, i += Vector256<float>.Count)
            {
                TOperator.Invoke(Load256(source, i), in prepared).StoreUnsafe(ref output, (nuint)i);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint count = (source.Length - i).Vector128Count<float>();
            for (nuint block = 0; block < count; block++, i += Vector128<float>.Count)
            {
                TOperator.Invoke(Load128(source, i), in prepared).StoreUnsafe(ref output, (nuint)i);
            }
        }

        // The same operator handles the remaining samples, including a complete scalar fallback.
        for (; i < source.Length; i++)
        {
            destination[i] = TOperator.Invoke(source[i], in prepared);
        }
    }

    /// <summary>
    /// Loads the carriers for 4 consecutive float outputs without reading beyond the source row.
    /// </summary>
    /// <typeparam name="TSample">Short, int or float, selected by the calling conversion worker.</typeparam>
    /// <param name="source">The ready source row.</param>
    /// <param name="index">The first of 4 validated columns.</param>
    /// <returns>A register with 4 populated carriers in its low lanes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<TSample> Load128<TSample>(ReadOnlySpan<TSample> source, int index)
        where TSample : unmanaged
    {
        ref TSample first = ref MemoryMarshal.GetReference(source);
        if (typeof(TSample) == typeof(short))
        {
            // A short occupies half a float's storage. The matching operator consumes only these
            // low 4 lanes, so a full output block reads exactly its 4 source samples.
            return Vector64.LoadUnsafe(ref first, (nuint)index).ToVector128();
        }

        return Vector128.LoadUnsafe(ref first, (nuint)index);
    }

    /// <summary>
    /// Loads the carriers for 8 consecutive float outputs without reading beyond the source row.
    /// </summary>
    /// <typeparam name="TSample">Short, int or float, selected by the calling conversion worker.</typeparam>
    /// <param name="source">The ready source row.</param>
    /// <param name="index">The first of 8 validated columns.</param>
    /// <returns>A register with 8 populated carriers in its low lanes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<TSample> Load256<TSample>(ReadOnlySpan<TSample> source, int index)
        where TSample : unmanaged
    {
        ref TSample first = ref MemoryMarshal.GetReference(source);
        if (typeof(TSample) == typeof(short))
        {
            // A short occupies half a float's storage. The matching operator consumes only these
            // low 8 lanes, so a full output block reads exactly its 8 source samples.
            return Vector128.LoadUnsafe(ref first, (nuint)index).ToVector256();
        }

        return Vector256.LoadUnsafe(ref first, (nuint)index);
    }

    /// <summary>
    /// Loads the carriers for 16 consecutive float outputs without reading beyond the source row.
    /// </summary>
    /// <typeparam name="TSample">Short, int or float, selected by the calling conversion worker.</typeparam>
    /// <param name="source">The ready source row.</param>
    /// <param name="index">The first of 16 validated columns.</param>
    /// <returns>A register with 16 populated carriers in its low lanes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<TSample> Load512<TSample>(ReadOnlySpan<TSample> source, int index)
        where TSample : unmanaged
    {
        ref TSample first = ref MemoryMarshal.GetReference(source);
        if (typeof(TSample) == typeof(short))
        {
            // A short occupies half a float's storage. The matching operator consumes only these
            // low 16 lanes, so a full output block reads exactly its 16 source samples.
            return Vector256.LoadUnsafe(ref first, (nuint)index).ToVector512();
        }

        return Vector512.LoadUnsafe(ref first, (nuint)index);
    }

    /// <summary>
    /// Traverses one row of source lanes into destination lanes of the same size with an operation selected before the loop.
    /// </summary>
    /// <typeparam name="TSource">The source sample type.</typeparam>
    /// <typeparam name="TDestination">The destination sample type. It has the same size as <typeparamref name="TSource"/>.</typeparam>
    /// <typeparam name="TOperator">The per-lane operation, for example integer quantization, floating-point bit packing or a table lookup.</typeparam>
    /// <typeparam name="TState">The type of the prepared state of <typeparamref name="TOperator"/>.</typeparam>
    /// <param name="source">The source samples.</param>
    /// <param name="destination">The destination samples, at least as long as the source. It is disjoint from the source or starts at the same address.</param>
    /// <param name="state">The prepared state of the operation, or the empty state.</param>
    public static void Encode<TSource, TDestination, TOperator, TState>(ReadOnlySpan<TSource> source, Span<TDestination> destination, in TState state)
        where TSource : unmanaged
        where TDestination : unmanaged
        where TOperator : struct, IConversionOperator<TSource, TDestination, TState>, allows ref struct
        where TState : allows ref struct
    {
        // Copy the prepared state once. Stores to the destination row then cannot force the JIT to reload it in each block.
        TState prepared = state;
        ref TSource input = ref MemoryMarshal.GetReference(source);
        ref TDestination output = ref MemoryMarshal.GetReference(destination);
        int i = 0;

        // Each source lane produces the destination lane with the same index. Source and destination lanes have the same size, so
        // one register of each covers the same columns. Unaligned loads preserve row order and do not need padding. Each block is
        // loaded before its result is stored, so the destination can be the source row. The same prepared operation handles every
        // vector width and the final scalar remainder.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint count = (source.Length - i).Vector512Count<TSource>();

            for (nuint block = 0; block < count; block++, i += Vector512<TSource>.Count)
            {
                TOperator.Invoke(Vector512.LoadUnsafe(ref input, (nuint)i), in prepared).StoreUnsafe(ref output, (nuint)i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint count = (source.Length - i).Vector256Count<TSource>();

            for (nuint block = 0; block < count; block++, i += Vector256<TSource>.Count)
            {
                TOperator.Invoke(Vector256.LoadUnsafe(ref input, (nuint)i), in prepared).StoreUnsafe(ref output, (nuint)i);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint count = (source.Length - i).Vector128Count<TSource>();

            for (nuint block = 0; block < count; block++, i += Vector128<TSource>.Count)
            {
                TOperator.Invoke(Vector128.LoadUnsafe(ref input, (nuint)i), in prepared).StoreUnsafe(ref output, (nuint)i);
            }
        }

        for (; i < source.Length; i++)
        {
            destination[i] = TOperator.Invoke(source[i], in prepared);
        }
    }

    /// <summary>
    /// Quantizes signed coding components with the scale declared by their reconstruction factors.
    /// </summary>
    public readonly struct ScaledIntegerEncodingOperator : IConversionOperator<float, int, ScaledIntegerEncodingOperator>
    {
        /// <summary>
        /// The reciprocal reconstruction step, prepared from the serialized quantizer.
        /// </summary>
        private readonly float factor;

        /// <summary>
        /// The source sign bit for signed midpoint rounding, or zero for a fixed positive half offset.
        /// </summary>
        private readonly uint signMask;

        /// <summary>
        /// Initializes a new instance of the <see cref="ScaledIntegerEncodingOperator"/> struct.
        /// </summary>
        /// <param name="factor">The reciprocal reconstruction step for this component.</param>
        /// <param name="signedRounding">Whether the half offset follows the source sign.</param>
        public ScaledIntegerEncodingOperator(float factor, bool signedRounding)
        {
            this.factor = factor;
            this.signMask = signedRounding ? 0x80000000U : 0;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Invoke(float value, in ScaledIntegerEncodingOperator state)
        {
            // XYB X and Y round away from zero at a midpoint. B uses a positive half before its Y residual is removed.
            // The caller selects that component rule during setup. A sign mask keeps both cases free of sample branches.
            uint half = 0x3F000000U | (BitConverter.SingleToUInt32Bits(value) & state.signMask);

            return (int)((value * state.factor) + BitConverter.UInt32BitsToSingle(half));
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<int> Invoke(Vector128<float> value, in ScaledIntegerEncodingOperator state)
        {
            // Each lane contains one component from a consecutive pixel. Scale first, add the selected half,
            // then truncate exactly as the scalar operation does. Lane order remains unchanged.
            Vector128<uint> half = Vector128.Create(0x3F000000U) | (value.AsUInt32() & Vector128.Create(state.signMask));

            return Vector128.ConvertToInt32((value * Vector128.Create(state.factor)) + half.AsSingle());
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<int> Invoke(Vector256<float> value, in ScaledIntegerEncodingOperator state)
        {
            // Each lane contains one component from a consecutive pixel. Scale first, add the selected half,
            // then truncate exactly as the scalar operation does. Lane order remains unchanged.
            Vector256<uint> half = Vector256.Create(0x3F000000U) | (value.AsUInt32() & Vector256.Create(state.signMask));

            return Vector256.ConvertToInt32((value * Vector256.Create(state.factor)) + half.AsSingle());
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<int> Invoke(Vector512<float> value, in ScaledIntegerEncodingOperator state)
        {
            // Each lane contains one component from a consecutive pixel. Scale first, add the selected half,
            // then truncate exactly as the scalar operation does. Lane order remains unchanged.
            Vector512<uint> half = Vector512.Create(0x3F000000U) | (value.AsUInt32() & Vector512.Create(state.signMask));

            return Vector512.ConvertToInt32((value * Vector512.Create(state.factor)) + half.AsSingle());
        }
    }

    /// <summary>
    /// Quantizes signed coding components with double-precision multiplication and a final integer conversion.
    /// </summary>
    /// <remarks>
    /// Native modular XYB uses this precision for X and Y at metadata depths of 23 bits or more, and for B at every depth.
    /// The scale still comes from the serialized single-precision reconstruction step. Widen it exactly before sample traversal.
    /// </remarks>
    public readonly struct AccurateScaledIntegerEncodingOperator : IConversionOperator<float, int, AccurateScaledIntegerEncodingOperator>
    {
        /// <summary>
        /// The single-precision reciprocal reconstruction step, widened exactly during setup.
        /// </summary>
        private readonly double factor;

        /// <summary>
        /// The binary64 sign bit for signed midpoint rounding, or zero for a fixed positive half offset.
        /// </summary>
        private readonly ulong signMask;

        /// <summary>
        /// Initializes a new instance of the <see cref="AccurateScaledIntegerEncodingOperator"/> struct.
        /// </summary>
        /// <param name="factor">The positive reciprocal reconstruction step, whose scaled samples fit signed integer carriers.</param>
        /// <param name="signedRounding">Whether the half offset follows the source sign.</param>
        public AccurateScaledIntegerEncodingOperator(float factor, bool signedRounding)
        {
            this.factor = factor;
            this.signMask = signedRounding ? 0x8000000000000000UL : 0;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Invoke(float value, in AccurateScaledIntegerEncodingOperator state)
        {
            // Widen the sample before multiplication. A signed half rounds X and Y away from zero at midpoints;
            // B uses a positive half at every sign. Truncation occurs only after the double-precision addition.
            ulong half = 0x3FE0000000000000UL | (BitConverter.DoubleToUInt64Bits(value) & state.signMask);

            return (int)((value * state.factor) + BitConverter.UInt64BitsToDouble(half));
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<int> Invoke(Vector128<float> value, in AccurateScaledIntegerEncodingOperator state)
        {
            // Each float lane is one component from a consecutive pixel. Widen both halves before multiplication;
            // the prepared mask selects the scalar half-offset rule independently for every source lane.
            (Vector128<double> lower, Vector128<double> upper) = Vector128.Widen(value);
            Vector128<double> multiplier = Vector128.Create(state.factor);
            Vector128<ulong> sign = Vector128.Create(state.signMask);
            Vector128<ulong> half = Vector128.Create(0x3FE0000000000000UL);
            Vector128<double> lowerHalf = (half | (lower.AsUInt64() & sign)).AsDouble();
            Vector128<double> upperHalf = (half | (upper.AsUInt64() & sign)).AsDouble();
            lower = (lower * multiplier) + lowerHalf;
            upper = (upper * multiplier) + upperHalf;

            // Int64 conversion truncates the completed double result. The setup bounds ensure that the codes fit int;
            // narrowing then rejoins the original lane order without another numeric rounding step.
            return Vector128.Narrow(Vector128.ConvertToInt64(lower), Vector128.ConvertToInt64(upper));
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<int> Invoke(Vector256<float> value, in AccurateScaledIntegerEncodingOperator state)
        {
            // Each float lane is one component from a consecutive pixel. Widen both halves before multiplication;
            // the prepared mask selects the scalar half-offset rule independently for every source lane.
            (Vector256<double> lower, Vector256<double> upper) = Vector256.Widen(value);
            Vector256<double> multiplier = Vector256.Create(state.factor);
            Vector256<ulong> sign = Vector256.Create(state.signMask);
            Vector256<ulong> half = Vector256.Create(0x3FE0000000000000UL);
            Vector256<double> lowerHalf = (half | (lower.AsUInt64() & sign)).AsDouble();
            Vector256<double> upperHalf = (half | (upper.AsUInt64() & sign)).AsDouble();
            lower = (lower * multiplier) + lowerHalf;
            upper = (upper * multiplier) + upperHalf;

            // Int64 conversion truncates the completed double result. The setup bounds ensure that the codes fit int;
            // narrowing then rejoins the original lane order without another numeric rounding step.
            return Vector256.Narrow(Vector256.ConvertToInt64(lower), Vector256.ConvertToInt64(upper));
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<int> Invoke(Vector512<float> value, in AccurateScaledIntegerEncodingOperator state)
        {
            // Each float lane is one component from a consecutive pixel. Widen both halves before multiplication;
            // the prepared mask selects the scalar half-offset rule independently for every source lane.
            (Vector512<double> lower, Vector512<double> upper) = Vector512.Widen(value);
            Vector512<double> multiplier = Vector512.Create(state.factor);
            Vector512<ulong> sign = Vector512.Create(state.signMask);
            Vector512<ulong> half = Vector512.Create(0x3FE0000000000000UL);
            Vector512<double> lowerHalf = (half | (lower.AsUInt64() & sign)).AsDouble();
            Vector512<double> upperHalf = (half | (upper.AsUInt64() & sign)).AsDouble();
            lower = (lower * multiplier) + lowerHalf;
            upper = (upper * multiplier) + upperHalf;

            // Int64 conversion truncates the completed double result. The setup bounds ensure that the codes fit int;
            // narrowing then rejoins the original lane order without another numeric rounding step.
            return Vector512.Narrow(Vector512.ConvertToInt64(lower), Vector512.ConvertToInt64(upper));
        }
    }

    /// <summary>
    /// Quantizes integer samples with native single-precision scaling below 23 declared bits.
    /// </summary>
    public readonly struct IntegerEncodingOperator : IConversionOperator<float, int, IntegerEncodingOperator>
    {
        /// <summary>
        /// The largest unsigned sample code at the declared precision.
        /// </summary>
        private readonly float factor;

        /// <summary>
        /// Initializes a new instance of the <see cref="IntegerEncodingOperator"/> struct.
        /// </summary>
        /// <param name="bitsPerSample">The validated integer precision from one through 22 bits.</param>
        public IntegerEncodingOperator(int bitsPerSample) => this.factor = (1U << bitsPerSample) - 1U;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Invoke(float value, in IntegerEncodingOperator state) => (int)MathF.Round(ColorNumerics.ClampToFinite(value, 0F, 1F) * state.factor);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<int> Invoke(Vector128<float> value, in IntegerEncodingOperator state)
        {
            // Integer samples use the unsigned interval [0,1]. Bound extended RGB before scaling so all carriers
            // fit the declared precision. Round to nearest with ties to even, as the scalar operation does.
            value = ColorNumerics.ClampToFinite(value, Vector128<float>.Zero, Vector128<float>.One);
            Vector128<float> scaled = value * Vector128.Create(state.factor);

            return Vector128_.ConvertToInt32RoundToEven(scaled);
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<int> Invoke(Vector256<float> value, in IntegerEncodingOperator state)
        {
            // The bounds and the rounding rule match the scalar and four-lane operations.
            value = ColorNumerics.ClampToFinite(value, Vector256<float>.Zero, Vector256<float>.One);
            Vector256<float> scaled = value * Vector256.Create(state.factor);

            return Vector256_.ConvertToInt32RoundToEven(scaled);
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<int> Invoke(Vector512<float> value, in IntegerEncodingOperator state)
        {
            // The bounds and the rounding rule match the scalar and narrower operations.
            value = ColorNumerics.ClampToFinite(value, Vector512<float>.Zero, Vector512<float>.One);
            Vector512<float> scaled = value * Vector512.Create(state.factor);

            return Vector512_.ConvertToInt32RoundToEven(scaled);
        }
    }

    /// <summary>
    /// Quantizes integer samples with native double-precision scaling from 23 through 31 declared bits.
    /// </summary>
    public readonly struct AccurateIntegerEncodingOperator : IConversionOperator<float, int, AccurateIntegerEncodingOperator>
    {
        /// <summary>
        /// The exact largest unsigned sample code at the declared precision.
        /// </summary>
        private readonly double factor;

        /// <summary>
        /// Initializes a new instance of the <see cref="AccurateIntegerEncodingOperator"/> struct.
        /// </summary>
        /// <param name="bitsPerSample">The validated integer precision from 23 through 31 bits.</param>
        public AccurateIntegerEncodingOperator(int bitsPerSample) => this.factor = (1U << bitsPerSample) - 1U;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Invoke(float value, in AccurateIntegerEncodingOperator state)
            => (int)Math.Round(ColorNumerics.ClampToFinite(value, 0F, 1F) * state.factor);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<int> Invoke(Vector128<float> value, in AccurateIntegerEncodingOperator state)
        {
            // Widen both halves before multiplication. The 31-bit maximum remains 2147483647 in double;
            // scaling in float would round that endpoint to 2147483648 before the integer conversion.
            value = ColorNumerics.ClampToFinite(value, Vector128<float>.Zero, Vector128<float>.One);
            (Vector128<double> lower, Vector128<double> upper) = Vector128.Widen(value);
            Vector128<double> multiplier = Vector128.Create(state.factor);
            lower = Vector128.Round(lower * multiplier);
            upper = Vector128.Round(upper * multiplier);

            // Round rounds to nearest with ties to even, as the scalar operation does. Bounded inputs give whole unsigned
            // sample codes, so the Int64 conversion is exact, and narrowing rejoins the original lane order.
            return Vector128.Narrow(Vector128.ConvertToInt64(lower), Vector128.ConvertToInt64(upper));
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<int> Invoke(Vector256<float> value, in AccurateIntegerEncodingOperator state)
        {
            // Widen both halves before multiplication. The 31-bit maximum remains 2147483647 in double;
            // scaling in float would round that endpoint to 2147483648 before the integer conversion.
            value = ColorNumerics.ClampToFinite(value, Vector256<float>.Zero, Vector256<float>.One);
            (Vector256<double> lower, Vector256<double> upper) = Vector256.Widen(value);
            Vector256<double> multiplier = Vector256.Create(state.factor);
            lower = Vector256.Round(lower * multiplier);
            upper = Vector256.Round(upper * multiplier);

            // Bounded inputs keep the rounded codes in int range. Narrowing retains the original lane order.
            return Vector256.Narrow(Vector256.ConvertToInt64(lower), Vector256.ConvertToInt64(upper));
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<int> Invoke(Vector512<float> value, in AccurateIntegerEncodingOperator state)
        {
            // Widen both halves before multiplication. The 31-bit maximum remains 2147483647 in double;
            // scaling in float would round that endpoint to 2147483648 before the integer conversion.
            value = ColorNumerics.ClampToFinite(value, Vector512<float>.Zero, Vector512<float>.One);
            (Vector512<double> lower, Vector512<double> upper) = Vector512.Widen(value);
            Vector512<double> multiplier = Vector512.Create(state.factor);
            lower = Vector512.Round(lower * multiplier);
            upper = Vector512.Round(upper * multiplier);

            // Bounded inputs keep the rounded codes in int range. Narrowing retains the original lane order.
            return Vector512.Narrow(Vector512.ConvertToInt64(lower), Vector512.ConvertToInt64(upper));
        }
    }

    /// <summary>
    /// Packs the IEEE binary16 layout through the existing half-precision storage API.
    /// </summary>
    public readonly struct HalfEncodingOperator : IConversionOperator<float, int, EmptyState>
    {
        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Invoke(float value, in EmptyState state) => HalfTypeHelper.Pack(value);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<int> Invoke(Vector128<float> value, in EmptyState state)
        {
            // Pack applies the shared binary16 rounding and special-value rules. The lower half contains
            // these input lanes. Widen only that half back to the modular int carriers in their original order.
            Vector128<ushort> packed = HalfTypeHelper.Pack(value, Vector128<float>.Zero);

            return Vector128.WidenLower(packed).AsInt32();
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<int> Invoke(Vector256<float> value, in EmptyState state)
        {
            // Pack applies the shared binary16 rounding and special-value rules. The lower half contains
            // these input lanes. Widen only that half back to the modular int carriers in their original order.
            Vector256<ushort> packed = HalfTypeHelper.Pack(value, Vector256<float>.Zero);

            return Vector256.WidenLower(packed).AsInt32();
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<int> Invoke(Vector512<float> value, in EmptyState state)
        {
            // Pack applies the shared binary16 rounding and special-value rules. The lower half contains
            // these input lanes. Widen only that half back to the modular int carriers in their original order.
            Vector512<ushort> packed = HalfTypeHelper.Pack(value, Vector512<float>.Zero);

            return Vector512.WidenLower(packed).AsInt32();
        }
    }

    /// <summary>
    /// Rounds to a shortened IEEE exponent-eight layout without changing its exponent bias or subnormal scale.
    /// </summary>
    public readonly struct Exponent8EncodingOperator : IConversionOperator<float, int, Exponent8EncodingOperator>
    {
        /// <summary>
        /// The number of low binary32 mantissa bits omitted by the declared layout.
        /// </summary>
        private readonly int mantissaShift;

        /// <summary>
        /// The sign-bit position in the declared carrier.
        /// </summary>
        private readonly int signShift;

        /// <summary>
        /// One less than half a unit in the retained mantissa's lowest bit position.
        /// </summary>
        private readonly uint roundingBias;

        /// <summary>
        /// The declared layout's positive-infinity magnitude.
        /// </summary>
        private readonly uint infinity;

        /// <summary>
        /// Initializes a new instance of the <see cref="Exponent8EncodingOperator"/> struct.
        /// </summary>
        /// <param name="bitsPerSample">The validated total width with eight exponent bits and fewer than 32 total bits.</param>
        public Exponent8EncodingOperator(int bitsPerSample)
        {
            this.mantissaShift = 32 - bitsPerSample;
            this.signShift = bitsPerSample - 1;
            this.roundingBias = (1U << (this.mantissaShift - 1)) - 1U;
            this.infinity = 0x7F800000U >> this.mantissaShift;
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Invoke(float value, in Exponent8EncodingOperator state)
        {
            uint source = BitConverter.SingleToUInt32Bits(value);
            uint magnitude = source & 0x7FFFFFFFU;
            uint packed = magnitude >> state.mantissaShift;

            if (magnitude < 0x7F800000U)
            {
                // Add half an omitted unit minus one, then the retained low bit. This rounds to nearest,
                // with an exact midpoint rounded to even. A mantissa carry advances the exponent or produces infinity.
                packed = (magnitude + state.roundingBias + (packed & 1U)) >> state.mantissaShift;
            }
            else if (magnitude > 0x7F800000U && packed == state.infinity)
            {
                // Keep a nonzero NaN payload when precision reduction removes all original payload bits.
                packed |= 1U;
            }

            return (int)(packed | ((source >> 31) << state.signShift));
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<int> Invoke(Vector128<float> value, in Exponent8EncodingOperator state)
        {
            // Each lane holds one source bit pattern. Round finite magnitudes before moving their sign bits.
            // Special encodings retain their truncated payload, with a nonzero payload for every NaN.
            Vector128<uint> source = value.AsUInt32();
            Vector128<uint> magnitude = source & Vector128.Create(0x7FFFFFFFU);
            Vector128<uint> packed = magnitude >> state.mantissaShift;
            Vector128<uint> finite = Vector128.LessThan(magnitude, Vector128.Create(0x7F800000U));
            Vector128<uint> rounded = magnitude + Vector128.Create(state.roundingBias) + (packed & Vector128.Create(1U));
            packed = Vector128.ConditionalSelect(finite, rounded >> state.mantissaShift, packed);
            Vector128<uint> nan = Vector128.GreaterThan(magnitude, Vector128.Create(0x7F800000U));
            Vector128<uint> emptyPayload = Vector128.Equals(packed, Vector128.Create(state.infinity));
            packed |= nan & emptyPayload & Vector128.Create(1U);

            return (packed | ((source >> 31) << state.signShift)).AsInt32();
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<int> Invoke(Vector256<float> value, in Exponent8EncodingOperator state)
        {
            // Each lane holds one source bit pattern. Round finite magnitudes before moving their sign bits.
            // Special encodings retain their truncated payload, with a nonzero payload for every NaN.
            Vector256<uint> source = value.AsUInt32();
            Vector256<uint> magnitude = source & Vector256.Create(0x7FFFFFFFU);
            Vector256<uint> packed = magnitude >> state.mantissaShift;
            Vector256<uint> finite = Vector256.LessThan(magnitude, Vector256.Create(0x7F800000U));
            Vector256<uint> rounded = magnitude + Vector256.Create(state.roundingBias) + (packed & Vector256.Create(1U));
            packed = Vector256.ConditionalSelect(finite, rounded >> state.mantissaShift, packed);
            Vector256<uint> nan = Vector256.GreaterThan(magnitude, Vector256.Create(0x7F800000U));
            Vector256<uint> emptyPayload = Vector256.Equals(packed, Vector256.Create(state.infinity));
            packed |= nan & emptyPayload & Vector256.Create(1U);

            return (packed | ((source >> 31) << state.signShift)).AsInt32();
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<int> Invoke(Vector512<float> value, in Exponent8EncodingOperator state)
        {
            // Each lane holds one source bit pattern. Round finite magnitudes before moving their sign bits.
            // Special encodings retain their truncated payload, with a nonzero payload for every NaN.
            Vector512<uint> source = value.AsUInt32();
            Vector512<uint> magnitude = source & Vector512.Create(0x7FFFFFFFU);
            Vector512<uint> packed = magnitude >> state.mantissaShift;
            Vector512<uint> finite = Vector512.LessThan(magnitude, Vector512.Create(0x7F800000U));
            Vector512<uint> rounded = magnitude + Vector512.Create(state.roundingBias) + (packed & Vector512.Create(1U));
            packed = Vector512.ConditionalSelect(finite, rounded >> state.mantissaShift, packed);
            Vector512<uint> nan = Vector512.GreaterThan(magnitude, Vector512.Create(0x7F800000U));
            Vector512<uint> emptyPayload = Vector512.Equals(packed, Vector512.Create(state.infinity));
            packed |= nan & emptyPayload & Vector512.Create(1U);

            return (packed | ((source >> 31) << state.signShift)).AsInt32();
        }
    }

    /// <summary>
    /// Rounds floating-point layouts with a two- through seven-bit exponent and an explicit custom mantissa width.
    /// </summary>
    public readonly struct CustomFloatEncodingOperator : IConversionOperator<float, int, CustomFloatEncodingOperator>
    {
        /// <summary>
        /// The sign-bit position in the declared carrier.
        /// </summary>
        private readonly int signShift;

        /// <summary>
        /// The declared mantissa width in bits.
        /// </summary>
        private readonly int mantissaBits;

        /// <summary>
        /// The low binary32 mantissa width omitted by the declared layout.
        /// </summary>
        private readonly int mantissaShift;

        /// <summary>
        /// The custom exponent bias minus the binary32 bias.
        /// </summary>
        private readonly int exponentOffset;

        /// <summary>
        /// The exponent bias difference shifted to its declared carrier position.
        /// </summary>
        private readonly uint exponentAdjustment;

        /// <summary>
        /// One less than half an omitted mantissa unit, or zero when the full mantissa fits.
        /// </summary>
        private readonly uint roundingBias;

        /// <summary>
        /// One for a reduced mantissa, or zero when rounding must retain the full mantissa unchanged.
        /// </summary>
        private readonly uint roundingTieMask;

        /// <summary>
        /// The declared layout's positive-infinity magnitude.
        /// </summary>
        private readonly uint infinity;

        /// <summary>
        /// The power-of-two scale from a custom subnormal value to its integer mantissa.
        /// </summary>
        private readonly float subnormalScale;

        /// <summary>
        /// Initializes a new instance of the <see cref="CustomFloatEncodingOperator"/> struct.
        /// </summary>
        /// <param name="bitDepth">The validated floating-point layout with fewer than eight exponent bits.</param>
        public CustomFloatEncodingOperator(JxlBitDepth bitDepth)
        {
            int exponentBias = (1 << (bitDepth.ExponentBits - 1)) - 1;
            this.signShift = bitDepth.BitsPerSample - 1;
            this.mantissaBits = bitDepth.BitsPerSample - bitDepth.ExponentBits - 1;
            this.mantissaShift = 23 - this.mantissaBits;
            this.exponentOffset = exponentBias - 127;
            this.exponentAdjustment = (uint)this.exponentOffset << this.mantissaBits;
            this.roundingBias = this.mantissaShift == 0 ? 0U : (1U << (this.mantissaShift - 1)) - 1U;
            this.roundingTieMask = this.mantissaShift == 0 ? 0U : 1U;
            this.infinity = (uint)((1 << bitDepth.ExponentBits) - 1) << this.mantissaBits;

            // A subnormal equals mantissa * 2^(1-bias-mantissaBits). Its inverse power-of-two scale is exact.
            // Bias<=63 and mantissaBits<=23 bound the scale to 2^85 and the subnormal product to at most 2^23.
            this.subnormalScale = MathF.ScaleB(1F, exponentBias + this.mantissaBits - 1);
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Invoke(float value, in CustomFloatEncodingOperator state)
        {
            uint source = BitConverter.SingleToUInt32Bits(value);
            uint magnitude = source & 0x7FFFFFFFU;
            uint sign = (source >> 31) << state.signShift;

            if (magnitude >= 0x7F800000U)
            {
                uint mantissa = magnitude & 0x007FFFFFU;
                uint payload = mantissa >> state.mantissaShift;
                payload |= mantissa != 0 && payload == 0 ? 1U : 0U;

                return (int)(sign | state.infinity | payload);
            }

            int exponent = (int)(magnitude >> 23) + state.exponentOffset;

            if (exponent <= 0)
            {
                // Subnormals have no implicit leading one. Scale to mantissa units and round to nearest even.
                // Underflow becomes signed zero. A carry into bit mantissaBits becomes the smallest normal value.
                float scaled = MathF.Abs(value) * state.subnormalScale;

                return (int)(sign | (uint)MathF.Round(scaled, MidpointRounding.ToEven));
            }

            // Round the binary32 magnitude before changing its exponent bias. Keep the carry into the exponent.
            // Finite overflow becomes infinity. Adding the shifted negative bias uses unsigned modular arithmetic.
            uint rounded = magnitude + state.roundingBias + ((magnitude >> state.mantissaShift) & state.roundingTieMask);
            uint packed = (rounded >> state.mantissaShift) + state.exponentAdjustment;

            return (int)(sign | Math.Min(packed, state.infinity));
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<int> Invoke(Vector128<float> value, in CustomFloatEncodingOperator state)
        {
            // Each lane rounds one independent sample. Round normal magnitudes before changing the exponent bias,
            // so a mantissa carry advances the exponent. Clamp only the packed magnitude at the infinity encoding.
            Vector128<uint> source = value.AsUInt32();
            Vector128<uint> magnitude = source & Vector128.Create(0x7FFFFFFFU);
            Vector128<uint> mantissa = magnitude & Vector128.Create(0x007FFFFFU);
            Vector128<uint> zero = Vector128.Equals(magnitude, Vector128<uint>.Zero);
            Vector128<uint> special = Vector128.GreaterThanOrEqual(magnitude, Vector128.Create(0x7F800000U));
            Vector128<int> exponent = (magnitude >> 23).AsInt32() + Vector128.Create(state.exponentOffset);
            Vector128<uint> subnormal = Vector128.LessThanOrEqual(exponent, Vector128<int>.Zero).AsUInt32() & ~zero & ~special;
            Vector128<uint> tie = (magnitude >> state.mantissaShift) & Vector128.Create(state.roundingTieMask);
            Vector128<uint> rounded = magnitude + Vector128.Create(state.roundingBias) + tie;
            Vector128<uint> packed = (rounded >> state.mantissaShift) + Vector128.Create(state.exponentAdjustment);
            packed = Vector128.Min(packed, Vector128.Create(state.infinity));

            if (!Vector128.EqualsAll(subnormal, Vector128<uint>.Zero))
            {
                // Only subnormal lanes use this power-of-two product. Their rounded mantissas fit in 24 bits.
                // Other lanes can overflow the temporary product, but the mask excludes their converted codes.
                Vector128<float> scaled = Vector128.Abs(value) * Vector128.Create(state.subnormalScale);
                Vector128<uint> subnormalCodes = Vector128_.ConvertToInt32RoundToEven(scaled).AsUInt32();
                packed = Vector128.ConditionalSelect(subnormal, subnormalCodes, packed);
            }

            // Zero retains its sign. Infinity and NaN retain their special exponent; a narrow NaN keeps a nonzero payload.
            Vector128<uint> payload = mantissa >> state.mantissaShift;
            Vector128<uint> emptyNan = Vector128.GreaterThan(mantissa, Vector128<uint>.Zero) & Vector128.Equals(payload, Vector128<uint>.Zero);
            payload |= emptyNan & Vector128.Create(1U);
            Vector128<uint> specialCodes = Vector128.Create(state.infinity) | payload;
            packed = Vector128.ConditionalSelect(special, specialCodes, packed);
            packed = Vector128.ConditionalSelect(zero, Vector128<uint>.Zero, packed);

            return (packed | ((source >> 31) << state.signShift)).AsInt32();
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<int> Invoke(Vector256<float> value, in CustomFloatEncodingOperator state)
        {
            // Each lane rounds one independent sample. Round normal magnitudes before changing the exponent bias,
            // so a mantissa carry advances the exponent. Clamp only the packed magnitude at the infinity encoding.
            Vector256<uint> source = value.AsUInt32();
            Vector256<uint> magnitude = source & Vector256.Create(0x7FFFFFFFU);
            Vector256<uint> mantissa = magnitude & Vector256.Create(0x007FFFFFU);
            Vector256<uint> zero = Vector256.Equals(magnitude, Vector256<uint>.Zero);
            Vector256<uint> special = Vector256.GreaterThanOrEqual(magnitude, Vector256.Create(0x7F800000U));
            Vector256<int> exponent = (magnitude >> 23).AsInt32() + Vector256.Create(state.exponentOffset);
            Vector256<uint> subnormal = Vector256.LessThanOrEqual(exponent, Vector256<int>.Zero).AsUInt32() & ~zero & ~special;
            Vector256<uint> tie = (magnitude >> state.mantissaShift) & Vector256.Create(state.roundingTieMask);
            Vector256<uint> rounded = magnitude + Vector256.Create(state.roundingBias) + tie;
            Vector256<uint> packed = (rounded >> state.mantissaShift) + Vector256.Create(state.exponentAdjustment);
            packed = Vector256.Min(packed, Vector256.Create(state.infinity));

            if (!Vector256.EqualsAll(subnormal, Vector256<uint>.Zero))
            {
                // Only subnormal lanes use this power-of-two product. Their rounded mantissas fit in 24 bits.
                // Other lanes can overflow the temporary product, but the mask excludes their converted codes.
                Vector256<float> scaled = Vector256.Abs(value) * Vector256.Create(state.subnormalScale);
                Vector256<uint> subnormalCodes = Vector256_.ConvertToInt32RoundToEven(scaled).AsUInt32();
                packed = Vector256.ConditionalSelect(subnormal, subnormalCodes, packed);
            }

            // Zero retains its sign. Infinity and NaN retain their special exponent; a narrow NaN keeps a nonzero payload.
            Vector256<uint> payload = mantissa >> state.mantissaShift;
            Vector256<uint> emptyNan = Vector256.GreaterThan(mantissa, Vector256<uint>.Zero) & Vector256.Equals(payload, Vector256<uint>.Zero);
            payload |= emptyNan & Vector256.Create(1U);
            Vector256<uint> specialCodes = Vector256.Create(state.infinity) | payload;
            packed = Vector256.ConditionalSelect(special, specialCodes, packed);
            packed = Vector256.ConditionalSelect(zero, Vector256<uint>.Zero, packed);

            return (packed | ((source >> 31) << state.signShift)).AsInt32();
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<int> Invoke(Vector512<float> value, in CustomFloatEncodingOperator state)
        {
            // Each lane rounds one independent sample. Round normal magnitudes before changing the exponent bias,
            // so a mantissa carry advances the exponent. Clamp only the packed magnitude at the infinity encoding.
            Vector512<uint> source = value.AsUInt32();
            Vector512<uint> magnitude = source & Vector512.Create(0x7FFFFFFFU);
            Vector512<uint> mantissa = magnitude & Vector512.Create(0x007FFFFFU);
            Vector512<uint> zero = Vector512.Equals(magnitude, Vector512<uint>.Zero);
            Vector512<uint> special = Vector512.GreaterThanOrEqual(magnitude, Vector512.Create(0x7F800000U));
            Vector512<int> exponent = (magnitude >> 23).AsInt32() + Vector512.Create(state.exponentOffset);
            Vector512<uint> subnormal = Vector512.LessThanOrEqual(exponent, Vector512<int>.Zero).AsUInt32() & ~zero & ~special;
            Vector512<uint> tie = (magnitude >> state.mantissaShift) & Vector512.Create(state.roundingTieMask);
            Vector512<uint> rounded = magnitude + Vector512.Create(state.roundingBias) + tie;
            Vector512<uint> packed = (rounded >> state.mantissaShift) + Vector512.Create(state.exponentAdjustment);
            packed = Vector512.Min(packed, Vector512.Create(state.infinity));

            if (!Vector512.EqualsAll(subnormal, Vector512<uint>.Zero))
            {
                // Only subnormal lanes use this power-of-two product. Their rounded mantissas fit in 24 bits.
                // Other lanes can overflow the temporary product, but the mask excludes their converted codes.
                Vector512<float> scaled = Vector512.Abs(value) * Vector512.Create(state.subnormalScale);
                Vector512<uint> subnormalCodes = Vector512_.ConvertToInt32RoundToEven(scaled).AsUInt32();
                packed = Vector512.ConditionalSelect(subnormal, subnormalCodes, packed);
            }

            // Zero retains its sign. Infinity and NaN retain their special exponent; a narrow NaN keeps a nonzero payload.
            Vector512<uint> payload = mantissa >> state.mantissaShift;
            Vector512<uint> emptyNan = Vector512.GreaterThan(mantissa, Vector512<uint>.Zero) & Vector512.Equals(payload, Vector512<uint>.Zero);
            payload |= emptyNan & Vector512.Create(1U);
            Vector512<uint> specialCodes = Vector512.Create(state.infinity) | payload;
            packed = Vector512.ConditionalSelect(special, specialCodes, packed);
            packed = Vector512.ConditionalSelect(zero, Vector512<uint>.Zero, packed);

            return (packed | ((source >> 31) << state.signShift)).AsInt32();
        }
    }

    /// <summary>
    /// Widens signed 16-bit modular storage before applying an existing 32-bit carrier conversion.
    /// </summary>
    /// <typeparam name="TOperator">The existing integer normalization or floating-point carrier operation.</typeparam>
    /// <typeparam name="TState">The type of the prepared state of <typeparamref name="TOperator"/>.</typeparam>
    /// <remarks>
    /// The structure has no fields. Each member widens the short lanes and passes the state of the 32-bit operation through unchanged.
    /// </remarks>
    public readonly struct Int16Operator<TOperator, TState> : IConversionOperator<short, float, TState>
        where TOperator : struct, IConversionOperator<int, float, TState>
    {
        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Invoke(short value, in TState state) => TOperator.Invoke(value, in state);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Invoke(Vector128<short> value, in TState state) => TOperator.Invoke(Vector128.WidenLower(value), in state);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Invoke(Vector256<short> value, in TState state) => TOperator.Invoke(Vector256.WidenLower(value), in state);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Invoke(Vector512<short> value, in TState state) => TOperator.Invoke(Vector512.WidenLower(value), in state);
    }

    /// <summary>
    /// Retains already-restored float samples without changing their bits or applying pixel bounds.
    /// </summary>
    public readonly struct IdentityOperator : IConversionOperator<float, float, EmptyState>
    {
        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Invoke(float value, in EmptyState state) => value;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Invoke(Vector128<float> value, in EmptyState state) => value;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Invoke(Vector256<float> value, in EmptyState state) => value;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Invoke(Vector512<float> value, in EmptyState state) => value;
    }

    /// <summary>
    /// Normalizes integer samples by the largest code when the main image has fewer than 23 bits per sample.
    /// </summary>
    /// <remarks>
    /// Each sample converts to float first. The scalar form then divides by the largest code as a float. The vector forms use the
    /// two-part reciprocal of the same float. For every channel depth from 1 through 31 bits, both forms give the same float.
    /// </remarks>
    public readonly struct IntegerOperator : IConversionOperator<int, float, IntegerOperator>
    {
        /// <summary>
        /// The largest unsigned sample code at the declared precision.
        /// </summary>
        private readonly float maximum;

        /// <summary>
        /// The high part of the reciprocal of <see cref="maximum"/>.
        /// </summary>
        private readonly float high;

        /// <summary>
        /// The low part of the reciprocal of <see cref="maximum"/>.
        /// </summary>
        private readonly float low;

        /// <summary>
        /// Initializes a new instance of the <see cref="IntegerOperator"/> struct.
        /// </summary>
        /// <param name="bitsPerSample">The channel's validated integer precision from 1 through 31 bits.</param>
        public IntegerOperator(int bitsPerSample)
        {
            this.maximum = (1 << bitsPerSample) - 1;
            Numerics.GetReciprocalParts(this.maximum, out this.high, out this.low);
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Invoke(int value, in IntegerOperator state) => value / state.maximum;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Invoke(Vector128<int> value, in IntegerOperator state)
            => Vector128_.DivideByReciprocalParts(
                Vector128.ConvertToSingle(value),
                Vector128.Create(state.maximum),
                Vector128.Create(state.high),
                Vector128.Create(state.low));

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Invoke(Vector256<int> value, in IntegerOperator state)
            => Vector256_.DivideByReciprocalParts(
                Vector256.ConvertToSingle(value),
                Vector256.Create(state.maximum),
                Vector256.Create(state.high),
                Vector256.Create(state.low));

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Invoke(Vector512<int> value, in IntegerOperator state)
            => Vector512_.DivideByReciprocalParts(
                Vector512.ConvertToSingle(value),
                Vector512.Create(state.high),
                Vector512.Create(state.low));
    }

    /// <summary>
    /// Normalizes integer samples with one final rounding to float when the main image has at least 23 bits per sample.
    /// </summary>
    public readonly struct AccurateIntegerOperator : IConversionOperator<int, float, AccurateIntegerOperator>
    {
        /// <summary>
        /// The double-precision reciprocal of the largest unsigned sample code at the declared precision.
        /// </summary>
        private readonly double factor;

        /// <summary>
        /// Initializes a new instance of the <see cref="AccurateIntegerOperator"/> struct.
        /// </summary>
        /// <param name="bitsPerSample">The channel's validated integer precision from 1 through 31 bits.</param>
        public AccurateIntegerOperator(int bitsPerSample) => this.factor = 1D / ((1U << bitsPerSample) - 1U);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Invoke(int value, in AccurateIntegerOperator state) => (float)(value * state.factor);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Invoke(Vector128<int> value, in AccurateIntegerOperator state)
        {
            // Both halves widen exactly. Narrow rejoins the products in their original lane order
            // and rounds once, matching the scalar native high-precision reconstruction boundary.
            (Vector128<long> lower, Vector128<long> upper) = Vector128.Widen(value);
            Vector128<double> multiplier = Vector128.Create(state.factor);
            return Vector128.Narrow(Vector128.ConvertToDouble(lower) * multiplier, Vector128.ConvertToDouble(upper) * multiplier);
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Invoke(Vector256<int> value, in AccurateIntegerOperator state)
        {
            // Both halves widen exactly. Narrow rejoins the products in their original lane order
            // and rounds once, matching the scalar native high-precision reconstruction boundary.
            (Vector256<long> lower, Vector256<long> upper) = Vector256.Widen(value);
            Vector256<double> multiplier = Vector256.Create(state.factor);
            return Vector256.Narrow(Vector256.ConvertToDouble(lower) * multiplier, Vector256.ConvertToDouble(upper) * multiplier);
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Invoke(Vector512<int> value, in AccurateIntegerOperator state)
        {
            // Both halves widen exactly. Narrow rejoins the products in their original lane order
            // and rounds once, matching the scalar native high-precision reconstruction boundary.
            (Vector512<long> lower, Vector512<long> upper) = Vector512.Widen(value);
            Vector512<double> multiplier = Vector512.Create(state.factor);
            return Vector512.Narrow(Vector512.ConvertToDouble(lower) * multiplier, Vector512.ConvertToDouble(upper) * multiplier);
        }
    }

    /// <summary>
    /// Reinterprets complete IEEE single-precision bit patterns in either direction without arithmetic or NaN canonicalization.
    /// </summary>
    public readonly struct Binary32Operator : IConversionOperator<int, float, EmptyState>, IConversionOperator<float, int, EmptyState>
    {
        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Invoke(int value, in EmptyState state) => BitConverter.Int32BitsToSingle(value);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Invoke(Vector128<int> value, in EmptyState state) => value.AsSingle();

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Invoke(Vector256<int> value, in EmptyState state) => value.AsSingle();

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Invoke(Vector512<int> value, in EmptyState state) => value.AsSingle();

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Invoke(float value, in EmptyState state) => BitConverter.SingleToInt32Bits(value);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<int> Invoke(Vector128<float> value, in EmptyState state) => value.AsInt32();

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<int> Invoke(Vector256<float> value, in EmptyState state) => value.AsInt32();

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<int> Invoke(Vector512<float> value, in EmptyState state) => value.AsInt32();
    }

    /// <summary>
    /// Expands the mantissa of a floating-point sample that already has the IEEE eight-bit exponent and its bias.
    /// </summary>
    public readonly struct Exponent8Operator : IConversionOperator<int, float, Exponent8Operator>
    {
        /// <summary>
        /// The exponent and mantissa bits of the declared layout. A carrier above this mask has a negative sign.
        /// </summary>
        private readonly uint magnitudeMask;

        /// <summary>
        /// The number of low binary32 mantissa bits omitted by the declared layout.
        /// </summary>
        private readonly int mantissaShift;

        /// <summary>
        /// Initializes a new instance of the <see cref="Exponent8Operator"/> struct.
        /// </summary>
        /// <param name="bitsPerSample">The validated total floating precision with an eight-bit exponent.</param>
        public Exponent8Operator(int bitsPerSample)
        {
            // One sign bit and eight exponent bits leave 2..22 mantissa bits in this shortened layout.
            // The magnitude mask excludes the sign and all higher carrier bits. Shifts are bounded to 1..21.
            this.magnitudeMask = (1U << (bitsPerSample - 1)) - 1U;
            this.mantissaShift = 32 - bitsPerSample;
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Invoke(int value, in Exponent8Operator state)
        {
            uint carrier = (uint)value;
            uint sign = carrier > state.magnitudeMask ? 0x80000000U : 0U;
            return BitConverter.UInt32BitsToSingle(((carrier & state.magnitudeMask) << state.mantissaShift) | sign);
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Invoke(Vector128<int> value, in Exponent8Operator state)
        {
            // Exponent, subnormal and NaN encodings retain their IEEE meaning. Move the complete magnitude
            // to its binary32 position and attach the sign. Native treats any high carrier bits as a negative sign.
            Vector128<uint> carrier = value.AsUInt32();
            Vector128<uint> mask = Vector128.Create(state.magnitudeMask);
            Vector128<uint> sign = Vector128.GreaterThan(carrier, mask) & Vector128.Create(0x80000000U);
            return (((carrier & mask) << state.mantissaShift) | sign).AsSingle();
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Invoke(Vector256<int> value, in Exponent8Operator state)
        {
            // Exponent, subnormal and NaN encodings retain their IEEE meaning. Move the complete magnitude
            // to its binary32 position and attach the sign. Native treats any high carrier bits as a negative sign.
            Vector256<uint> carrier = value.AsUInt32();
            Vector256<uint> mask = Vector256.Create(state.magnitudeMask);
            Vector256<uint> sign = Vector256.GreaterThan(carrier, mask) & Vector256.Create(0x80000000U);
            return (((carrier & mask) << state.mantissaShift) | sign).AsSingle();
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Invoke(Vector512<int> value, in Exponent8Operator state)
        {
            // Exponent, subnormal and NaN encodings retain their IEEE meaning. Move the complete magnitude
            // to its binary32 position and attach the sign. Native treats any high carrier bits as a negative sign.
            Vector512<uint> carrier = value.AsUInt32();
            Vector512<uint> mask = Vector512.Create(state.magnitudeMask);
            Vector512<uint> sign = Vector512.GreaterThan(carrier, mask) & Vector512.Create(0x80000000U);
            return (((carrier & mask) << state.mantissaShift) | sign).AsSingle();
        }
    }

    /// <summary>
    /// Expands floating-point samples with a two- through seven-bit exponent and a custom exponent bias.
    /// </summary>
    public readonly struct CustomFloatOperator : IConversionOperator<int, float, CustomFloatOperator>
    {
        /// <summary>
        /// The exponent and mantissa bits of the declared layout. A carrier above this mask has a negative sign.
        /// </summary>
        private readonly uint magnitudeMask;

        /// <summary>
        /// The mantissa bits of the declared layout.
        /// </summary>
        private readonly uint mantissaMask;

        /// <summary>
        /// The exponent bits of the declared layout, at their declared position.
        /// </summary>
        private readonly uint exponentMask;

        /// <summary>
        /// The difference between the binary32 bias and the declared bias, at the binary32 exponent position.
        /// Adding it to a shifted normal magnitude gives the binary32 exponent.
        /// </summary>
        private readonly uint exponentOffset;

        /// <summary>
        /// The number of low binary32 mantissa bits omitted by the declared layout.
        /// </summary>
        private readonly int mantissaShift;

        /// <summary>
        /// The power of two that scales an integer subnormal mantissa to its binary32 value.
        /// </summary>
        private readonly float subnormalScale;

        /// <summary>
        /// Initializes a new instance of the <see cref="CustomFloatOperator"/> struct.
        /// </summary>
        /// <param name="bitDepth">The validated floating-point layout with fewer than eight exponent bits.</param>
        public CustomFloatOperator(JxlBitDepth bitDepth)
        {
            int exponentBits = bitDepth.ExponentBits;
            int mantissaBits = bitDepth.BitsPerSample - exponentBits - 1;
            int exponentBias = (1 << (exponentBits - 1)) - 1;

            // Mantissas contain 2..23 bits; the left shift is 0..21. The sign is at bit 4..30,
            // so all masks fit uint and neither a 32-bit shift nor signed mask overflow is possible.
            this.magnitudeMask = (1U << (bitDepth.BitsPerSample - 1)) - 1U;
            this.mantissaMask = (1U << mantissaBits) - 1U;
            this.exponentMask = this.magnitudeMask ^ this.mantissaMask;
            this.exponentOffset = (uint)(127 - exponentBias) << 23;
            this.mantissaShift = 23 - mantissaBits;

            // A subnormal is mantissa * 2^(1-bias-mantissaBits). The integer mantissa converts exactly.
            // Here bias <=63 and mantissaBits <=23: the minimum nonzero result is at least 2^-85,
            // which is normal in binary32. Power-of-two scaling adds no rounding or denormal-flush dependency.
            this.subnormalScale = MathF.ScaleB(1F, 1 - exponentBias - mantissaBits);
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Invoke(int value, in CustomFloatOperator state)
        {
            uint carrier = (uint)value;
            uint sign = carrier > state.magnitudeMask ? 0x80000000U : 0U;
            uint magnitude = carrier & state.magnitudeMask;
            uint exponent = magnitude & state.exponentMask;
            uint result = (magnitude << state.mantissaShift) + state.exponentOffset;
            if (exponent == state.exponentMask)
            {
                result = (magnitude << state.mantissaShift) | 0x7F800000U;
            }
            else if (exponent == 0)
            {
                result = BitConverter.SingleToUInt32Bits((magnitude & state.mantissaMask) * state.subnormalScale);
            }

            return BitConverter.UInt32BitsToSingle(result | sign);
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Invoke(Vector128<int> value, in CustomFloatOperator state)
        {
            // Bit assembly handles normal values and special exponent encodings. Two lane masks then select
            // the exact subnormal product or the original Inf/NaN mantissa. Attaching sign last retains negative zero.
            Vector128<uint> carrier = value.AsUInt32();
            Vector128<uint> magnitudeMask = Vector128.Create(state.magnitudeMask);
            Vector128<uint> sign = Vector128.GreaterThan(carrier, magnitudeMask) & Vector128.Create(0x80000000U);
            Vector128<uint> magnitude = carrier & magnitudeMask;
            Vector128<uint> exponentMask = Vector128.Create(state.exponentMask);
            Vector128<uint> exponent = magnitude & exponentMask;
            Vector128<uint> shifted = magnitude << state.mantissaShift;
            Vector128<uint> normal = shifted + Vector128.Create(state.exponentOffset);
            Vector128<uint> special = shifted | Vector128.Create(0x7F800000U);
            Vector128<float> subnormal = Vector128.ConvertToSingle(magnitude & Vector128.Create(state.mantissaMask))
                * Vector128.Create(state.subnormalScale);

            Vector128<uint> result = Vector128.ConditionalSelect(Vector128.Equals(exponent, exponentMask), special, normal);
            result = Vector128.ConditionalSelect(Vector128.Equals(exponent, Vector128<uint>.Zero), subnormal.AsUInt32(), result);
            return (result | sign).AsSingle();
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Invoke(Vector256<int> value, in CustomFloatOperator state)
        {
            // Bit assembly handles normal values and special exponent encodings. Two lane masks then select
            // the exact subnormal product or the original Inf/NaN mantissa. Attaching sign last retains negative zero.
            Vector256<uint> carrier = value.AsUInt32();
            Vector256<uint> magnitudeMask = Vector256.Create(state.magnitudeMask);
            Vector256<uint> sign = Vector256.GreaterThan(carrier, magnitudeMask) & Vector256.Create(0x80000000U);
            Vector256<uint> magnitude = carrier & magnitudeMask;
            Vector256<uint> exponentMask = Vector256.Create(state.exponentMask);
            Vector256<uint> exponent = magnitude & exponentMask;
            Vector256<uint> shifted = magnitude << state.mantissaShift;
            Vector256<uint> normal = shifted + Vector256.Create(state.exponentOffset);
            Vector256<uint> special = shifted | Vector256.Create(0x7F800000U);
            Vector256<float> subnormal = Vector256.ConvertToSingle(magnitude & Vector256.Create(state.mantissaMask))
                * Vector256.Create(state.subnormalScale);

            Vector256<uint> result = Vector256.ConditionalSelect(Vector256.Equals(exponent, exponentMask), special, normal);
            result = Vector256.ConditionalSelect(Vector256.Equals(exponent, Vector256<uint>.Zero), subnormal.AsUInt32(), result);
            return (result | sign).AsSingle();
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Invoke(Vector512<int> value, in CustomFloatOperator state)
        {
            // Bit assembly handles normal values and special exponent encodings. Two lane masks then select
            // the exact subnormal product or the original Inf/NaN mantissa. Attaching sign last retains negative zero.
            Vector512<uint> carrier = value.AsUInt32();
            Vector512<uint> magnitudeMask = Vector512.Create(state.magnitudeMask);
            Vector512<uint> sign = Vector512.GreaterThan(carrier, magnitudeMask) & Vector512.Create(0x80000000U);
            Vector512<uint> magnitude = carrier & magnitudeMask;
            Vector512<uint> exponentMask = Vector512.Create(state.exponentMask);
            Vector512<uint> exponent = magnitude & exponentMask;
            Vector512<uint> shifted = magnitude << state.mantissaShift;
            Vector512<uint> normal = shifted + Vector512.Create(state.exponentOffset);
            Vector512<uint> special = shifted | Vector512.Create(0x7F800000U);
            Vector512<float> subnormal = Vector512.ConvertToSingle(magnitude & Vector512.Create(state.mantissaMask))
                * Vector512.Create(state.subnormalScale);

            Vector512<uint> result = Vector512.ConditionalSelect(Vector512.Equals(exponent, exponentMask), special, normal);
            result = Vector512.ConditionalSelect(Vector512.Equals(exponent, Vector512<uint>.Zero), subnormal.AsUInt32(), result);
            return (result | sign).AsSingle();
        }
    }
}
