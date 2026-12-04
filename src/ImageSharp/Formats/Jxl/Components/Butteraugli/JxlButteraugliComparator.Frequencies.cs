// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Butteraugli;

/// <content>
/// Splits the opsin dynamics image into the frequency bands.
/// </content>
internal sealed partial class JxlButteraugliComparator
{
    /// <summary>
    /// The multiplier of the low-frequency X value.
    /// </summary>
    private const float LowFrequencyMultiplierX = 33.832837186260F;

    /// <summary>
    /// The multiplier of the low-frequency Y value.
    /// </summary>
    private const float LowFrequencyMultiplierY = 14.458268100570F;

    /// <summary>
    /// The multiplier of the low-frequency B value, after the Y correction.
    /// </summary>
    private const float LowFrequencyMultiplierB = 49.87984651440F;

    /// <summary>
    /// The multiplier of the low-frequency Y value that is added to the low-frequency B value.
    /// </summary>
    private const float LowFrequencyYToB = -0.362267051518F;

    /// <summary>
    /// The range around zero that the medium-frequency X band drops.
    /// </summary>
    private const float MediumFrequencyRemoveRange = 0.29F;

    /// <summary>
    /// The range around zero that the medium-frequency Y band doubles.
    /// </summary>
    private const float MediumFrequencyAddRange = 0.1F;

    /// <summary>
    /// The suppression constant of the high-frequency X band by the high-frequency Y band.
    /// </summary>
    private const float SuppressWeight = 46F;

    /// <summary>
    /// The smallest scale of the high-frequency X band after the suppression.
    /// </summary>
    private const float SuppressScale = 0.653020556257F;

    /// <summary>
    /// The part of the high-frequency X band that the suppression can remove. The subtraction is in double precision.
    /// </summary>
    private const float SuppressRange = (float)(1D - 0.653020556257D);

    /// <summary>
    /// The range around zero that the high-frequency X band drops.
    /// </summary>
    private const float HighFrequencyRemoveRange = 1.5F;

    /// <summary>
    /// The range around zero that the high-frequency Y band doubles.
    /// </summary>
    private const float HighFrequencyAddRange = 0.132F;

    /// <summary>
    /// The range around zero that the ultra-high-frequency X band drops.
    /// </summary>
    private const float UltraHighFrequencyRemoveRange = 0.04F;

    /// <summary>
    /// The soft clamp limit of the high-frequency Y band.
    /// </summary>
    private const float HighFrequencyClamp = 28.4691806922F;

    /// <summary>
    /// The soft clamp limit of the ultra-high-frequency Y band.
    /// </summary>
    private const float UltraHighFrequencyClamp = 5.19175294647F;

    /// <summary>
    /// The multiplier of the high-frequency Y band.
    /// </summary>
    private const float HighFrequencyMultiplierY = 2.155F;

    /// <summary>
    /// The multiplier of the ultra-high-frequency Y band.
    /// </summary>
    private const float UltraHighFrequencyMultiplierY = 2.69313763794F;

    /// <summary>
    /// The slope of the soft clamp beyond its limit.
    /// </summary>
    private const float ClampSlope = 0.724216145665F;

    /// <summary>
    /// Drops a range around zero: values in [-range, range] become zero, and other values move toward zero by the range.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="range">The range.</param>
    /// <returns>The result.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float RemoveRangeAroundZero(float value, float range)
    {
        if (value > range)
        {
            return value - range;
        }

        return value < -range ? value + range : 0F;
    }

    /// <summary>
    /// Drops a range around zero for each lane with the scalar formula.
    /// </summary>
    /// <param name="value">The values.</param>
    /// <param name="range">The range.</param>
    /// <returns>The results.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> RemoveRangeAroundZero(Vector128<float> value, float range)
    {
        Vector128<float> limit = Vector128.Create(range);
        Vector128<float> below = Vector128.ConditionalSelect(Vector128.LessThan(value, -limit), value + limit, Vector128<float>.Zero);
        return Vector128.ConditionalSelect(Vector128.GreaterThan(value, limit), value - limit, below);
    }

    /// <inheritdoc cref="RemoveRangeAroundZero(Vector128{float}, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> RemoveRangeAroundZero(Vector256<float> value, float range)
    {
        Vector256<float> limit = Vector256.Create(range);
        Vector256<float> below = Vector256.ConditionalSelect(Vector256.LessThan(value, -limit), value + limit, Vector256<float>.Zero);
        return Vector256.ConditionalSelect(Vector256.GreaterThan(value, limit), value - limit, below);
    }

    /// <inheritdoc cref="RemoveRangeAroundZero(Vector128{float}, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> RemoveRangeAroundZero(Vector512<float> value, float range)
    {
        Vector512<float> limit = Vector512.Create(range);
        Vector512<float> below = Vector512.ConditionalSelect(Vector512.LessThan(value, -limit), value + limit, Vector512<float>.Zero);
        return Vector512.ConditionalSelect(Vector512.GreaterThan(value, limit), value - limit, below);
    }

    /// <summary>
    /// Doubles a range around zero: values in [-range, range] double, and other values move away from zero by the range.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="range">The range.</param>
    /// <returns>The result.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float AmplifyRangeAroundZero(float value, float range)
    {
        if (value > range)
        {
            return value + range;
        }

        return value < -range ? value - range : value + value;
    }

    /// <summary>
    /// Doubles a range around zero for each lane with the scalar formula.
    /// </summary>
    /// <param name="value">The values.</param>
    /// <param name="range">The range.</param>
    /// <returns>The results.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> AmplifyRangeAroundZero(Vector128<float> value, float range)
    {
        Vector128<float> limit = Vector128.Create(range);
        Vector128<float> below = Vector128.ConditionalSelect(Vector128.LessThan(value, -limit), value - limit, value + value);
        return Vector128.ConditionalSelect(Vector128.GreaterThan(value, limit), value + limit, below);
    }

    /// <inheritdoc cref="AmplifyRangeAroundZero(Vector128{float}, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> AmplifyRangeAroundZero(Vector256<float> value, float range)
    {
        Vector256<float> limit = Vector256.Create(range);
        Vector256<float> below = Vector256.ConditionalSelect(Vector256.LessThan(value, -limit), value - limit, value + value);
        return Vector256.ConditionalSelect(Vector256.GreaterThan(value, limit), value + limit, below);
    }

    /// <inheritdoc cref="AmplifyRangeAroundZero(Vector128{float}, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> AmplifyRangeAroundZero(Vector512<float> value, float range)
    {
        Vector512<float> limit = Vector512.Create(range);
        Vector512<float> below = Vector512.ConditionalSelect(Vector512.LessThan(value, -limit), value - limit, value + value);
        return Vector512.ConditionalSelect(Vector512.GreaterThan(value, limit), value + limit, below);
    }

    /// <summary>
    /// Applies a soft clamp: beyond the limit on either side, the distance to the limit shrinks by <see cref="ClampSlope"/>.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="limit">The positive limit.</param>
    /// <returns>The result.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float MaximumClamp(float value, float limit)
    {
        if (value < -limit)
        {
            return float.MultiplyAddEstimate(value + limit, ClampSlope, -limit);
        }

        return value >= limit ? float.MultiplyAddEstimate(value - limit, ClampSlope, limit) : value;
    }

    /// <summary>
    /// Applies a soft clamp to each lane with the scalar formula.
    /// </summary>
    /// <param name="value">The values.</param>
    /// <param name="limit">The positive limit.</param>
    /// <returns>The results.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> MaximumClamp(Vector128<float> value, float limit)
    {
        Vector128<float> maximum = Vector128.Create(limit);
        Vector128<float> slope = Vector128.Create(ClampSlope);
        Vector128<float> above = Vector128.MultiplyAddEstimate(value - maximum, slope, maximum);
        Vector128<float> below = Vector128.MultiplyAddEstimate(value + maximum, slope, -maximum);
        Vector128<float> clamped = Vector128.ConditionalSelect(Vector128.GreaterThanOrEqual(value, maximum), above, value);
        return Vector128.ConditionalSelect(Vector128.LessThan(value, -maximum), below, clamped);
    }

    /// <inheritdoc cref="MaximumClamp(Vector128{float}, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> MaximumClamp(Vector256<float> value, float limit)
    {
        Vector256<float> maximum = Vector256.Create(limit);
        Vector256<float> slope = Vector256.Create(ClampSlope);
        Vector256<float> above = Vector256.MultiplyAddEstimate(value - maximum, slope, maximum);
        Vector256<float> below = Vector256.MultiplyAddEstimate(value + maximum, slope, -maximum);
        Vector256<float> clamped = Vector256.ConditionalSelect(Vector256.GreaterThanOrEqual(value, maximum), above, value);
        return Vector256.ConditionalSelect(Vector256.LessThan(value, -maximum), below, clamped);
    }

    /// <inheritdoc cref="MaximumClamp(Vector128{float}, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> MaximumClamp(Vector512<float> value, float limit)
    {
        Vector512<float> maximum = Vector512.Create(limit);
        Vector512<float> slope = Vector512.Create(ClampSlope);
        Vector512<float> above = Vector512.MultiplyAddEstimate(value - maximum, slope, maximum);
        Vector512<float> below = Vector512.MultiplyAddEstimate(value + maximum, slope, -maximum);
        Vector512<float> clamped = Vector512.ConditionalSelect(Vector512.GreaterThanOrEqual(value, maximum), above, value);
        return Vector512.ConditionalSelect(Vector512.LessThan(value, -maximum), below, clamped);
    }

    /// <summary>
    /// Separates the low frequencies of X or Y: the residual plane keeps XYB minus the blur, and the blur moves to the scaled value
    /// space of the low-frequency difference.
    /// </summary>
    /// <remarks>
    /// The driver input is the blurred plane. The targets are the XYB plane, which becomes the residual, and the blurred plane.
    /// </remarks>
    private readonly struct SeparateLowFrequencyOperator : IPlanePairOperator<SeparateLowFrequencyOperator>
    {
        /// <summary>
        /// The multiplier of the blurred value.
        /// </summary>
        private readonly float multiplier;

        /// <summary>
        /// Initializes a new instance of the <see cref="SeparateLowFrequencyOperator"/> struct.
        /// </summary>
        /// <param name="multiplier">The multiplier of the blurred value.</param>
        public SeparateLowFrequencyOperator(float multiplier) => this.multiplier = multiplier;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(float source, ref float first, ref float second, in SeparateLowFrequencyOperator state)
        {
            first -= source;
            second = source * state.multiplier;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector128<float> source, ref Vector128<float> first, ref Vector128<float> second, in SeparateLowFrequencyOperator state)
        {
            first -= source;
            second = source * Vector128.Create(state.multiplier);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector256<float> source, ref Vector256<float> first, ref Vector256<float> second, in SeparateLowFrequencyOperator state)
        {
            first -= source;
            second = source * Vector256.Create(state.multiplier);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector512<float> source, ref Vector512<float> first, ref Vector512<float> second, in SeparateLowFrequencyOperator state)
        {
            first -= source;
            second = source * Vector512.Create(state.multiplier);
        }
    }

    /// <summary>
    /// Separates the low frequencies of B: the residual plane keeps XYB minus the blur, and the blur gains a multiple of the blurred Y
    /// value before the scale.
    /// </summary>
    /// <remarks>
    /// The driver input is the blurred Y plane before its own scale. The targets are the B plane, which becomes the residual,
    /// and the blurred B plane.
    /// </remarks>
    private readonly struct SeparateLowFrequencyBOperator : IPlanePairOperator<EmptyState>
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(float source, ref float first, ref float second, in EmptyState state)
        {
            first -= second;
            second = float.MultiplyAddEstimate(LowFrequencyYToB, source, second) * LowFrequencyMultiplierB;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector128<float> source, ref Vector128<float> first, ref Vector128<float> second, in EmptyState state)
        {
            first -= second;
            second = Vector128.MultiplyAddEstimate(Vector128.Create(LowFrequencyYToB), source, second) * Vector128.Create(LowFrequencyMultiplierB);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector256<float> source, ref Vector256<float> first, ref Vector256<float> second, in EmptyState state)
        {
            first -= second;
            second = Vector256.MultiplyAddEstimate(Vector256.Create(LowFrequencyYToB), source, second) * Vector256.Create(LowFrequencyMultiplierB);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector512<float> source, ref Vector512<float> first, ref Vector512<float> second, in EmptyState state)
        {
            first -= second;
            second = Vector512.MultiplyAddEstimate(Vector512.Create(LowFrequencyYToB), source, second) * Vector512.Create(LowFrequencyMultiplierB);
        }
    }

    /// <summary>
    /// Separates the medium frequencies of X: the high band keeps the residual minus the blur, and the medium band drops a range
    /// around zero.
    /// </summary>
    /// <remarks>
    /// The driver input is the blurred residual. The targets are the high band (the residual on input) and the medium band
    /// (the blurred residual on input).
    /// </remarks>
    private readonly struct SeparateMediumFrequencyXOperator : IPlanePairOperator<EmptyState>
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(float source, ref float first, ref float second, in EmptyState state)
        {
            first -= source;
            second = RemoveRangeAroundZero(source, MediumFrequencyRemoveRange);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector128<float> source, ref Vector128<float> first, ref Vector128<float> second, in EmptyState state)
        {
            first -= source;
            second = RemoveRangeAroundZero(source, MediumFrequencyRemoveRange);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector256<float> source, ref Vector256<float> first, ref Vector256<float> second, in EmptyState state)
        {
            first -= source;
            second = RemoveRangeAroundZero(source, MediumFrequencyRemoveRange);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector512<float> source, ref Vector512<float> first, ref Vector512<float> second, in EmptyState state)
        {
            first -= source;
            second = RemoveRangeAroundZero(source, MediumFrequencyRemoveRange);
        }
    }

    /// <summary>
    /// Computes the high-frequency Y band as the residual minus the blur, and lets it suppress the high-frequency X band.
    /// </summary>
    /// <remarks>
    /// The driver input is the blurred Y residual. The targets are the high Y band (the Y residual on input) and the high X band.
    /// The suppression scale goes from SuppressScale + SuppressRange at Y = 0 down to SuppressScale for a large Y:
    /// scale = (SuppressWeight / (Y * Y + SuppressWeight)) * SuppressRange + SuppressScale.
    /// <see cref="AmplifyMediumFrequencyOperator"/> then changes the medium Y band, which still holds the blurred residual.
    /// </remarks>
    private readonly struct SeparateMediumFrequencyYOperator : IPlanePairOperator<EmptyState>
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(float source, ref float first, ref float second, in EmptyState state)
        {
            float y = first - source;
            first = y;
            second = float.MultiplyAddEstimate(SuppressWeight / float.MultiplyAddEstimate(y, y, SuppressWeight), SuppressRange, SuppressScale) * second;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector128<float> source, ref Vector128<float> first, ref Vector128<float> second, in EmptyState state)
        {
            Vector128<float> y = first - source;
            Vector128<float> weight = Vector128.Create(SuppressWeight);
            Vector128<float> ratio = weight / Vector128.MultiplyAddEstimate(y, y, weight);
            first = y;
            second = Vector128.MultiplyAddEstimate(ratio, Vector128.Create(SuppressRange), Vector128.Create(SuppressScale)) * second;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector256<float> source, ref Vector256<float> first, ref Vector256<float> second, in EmptyState state)
        {
            Vector256<float> y = first - source;
            Vector256<float> weight = Vector256.Create(SuppressWeight);
            Vector256<float> ratio = weight / Vector256.MultiplyAddEstimate(y, y, weight);
            first = y;
            second = Vector256.MultiplyAddEstimate(ratio, Vector256.Create(SuppressRange), Vector256.Create(SuppressScale)) * second;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector512<float> source, ref Vector512<float> first, ref Vector512<float> second, in EmptyState state)
        {
            Vector512<float> y = first - source;
            Vector512<float> weight = Vector512.Create(SuppressWeight);
            Vector512<float> ratio = weight / Vector512.MultiplyAddEstimate(y, y, weight);
            first = y;
            second = Vector512.MultiplyAddEstimate(ratio, Vector512.Create(SuppressRange), Vector512.Create(SuppressScale)) * second;
        }
    }

    /// <summary>
    /// Doubles the range around zero of the medium-frequency Y band.
    /// </summary>
    private readonly struct AmplifyMediumFrequencyOperator : TensorPrimitives_.IUnaryOperator<EmptyState>
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Invoke(float value, in EmptyState state) => AmplifyRangeAroundZero(value, MediumFrequencyAddRange);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Invoke(Vector128<float> value, in EmptyState state) => AmplifyRangeAroundZero(value, MediumFrequencyAddRange);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Invoke(Vector256<float> value, in EmptyState state) => AmplifyRangeAroundZero(value, MediumFrequencyAddRange);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Invoke(Vector512<float> value, in EmptyState state) => AmplifyRangeAroundZero(value, MediumFrequencyAddRange);
    }

    /// <summary>
    /// Separates the high frequencies of X: the ultra-high band keeps the residual minus the blur, and both bands drop a range around zero.
    /// </summary>
    /// <remarks>
    /// The driver input is the blurred residual, which is also the first target. The second target is the residual.
    /// </remarks>
    private readonly struct SeparateHighFrequencyXOperator : IPlanePairOperator<EmptyState>
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(float source, ref float first, ref float second, in EmptyState state)
        {
            second = RemoveRangeAroundZero(second - source, UltraHighFrequencyRemoveRange);
            first = RemoveRangeAroundZero(source, HighFrequencyRemoveRange);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector128<float> source, ref Vector128<float> first, ref Vector128<float> second, in EmptyState state)
        {
            second = RemoveRangeAroundZero(second - source, UltraHighFrequencyRemoveRange);
            first = RemoveRangeAroundZero(source, HighFrequencyRemoveRange);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector256<float> source, ref Vector256<float> first, ref Vector256<float> second, in EmptyState state)
        {
            second = RemoveRangeAroundZero(second - source, UltraHighFrequencyRemoveRange);
            first = RemoveRangeAroundZero(source, HighFrequencyRemoveRange);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector512<float> source, ref Vector512<float> first, ref Vector512<float> second, in EmptyState state)
        {
            second = RemoveRangeAroundZero(second - source, UltraHighFrequencyRemoveRange);
            first = RemoveRangeAroundZero(source, HighFrequencyRemoveRange);
        }
    }

    /// <summary>
    /// Separates the high frequencies of Y: the blur gets a soft clamp, the ultra-high band keeps the residual minus the clamped blur
    /// with its own soft clamp, both bands are scaled, and the high band then doubles a range around zero.
    /// </summary>
    /// <remarks>
    /// The driver input is the blurred residual, which is also the first target. The second target is the residual.
    /// </remarks>
    private readonly struct SeparateHighFrequencyYOperator : IPlanePairOperator<EmptyState>
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(float source, ref float first, ref float second, in EmptyState state)
        {
            float blurred = MaximumClamp(source, HighFrequencyClamp);
            second = MaximumClamp(second - blurred, UltraHighFrequencyClamp) * UltraHighFrequencyMultiplierY;
            first = AmplifyRangeAroundZero(blurred * HighFrequencyMultiplierY, HighFrequencyAddRange);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector128<float> source, ref Vector128<float> first, ref Vector128<float> second, in EmptyState state)
        {
            Vector128<float> blurred = MaximumClamp(source, HighFrequencyClamp);
            second = MaximumClamp(second - blurred, UltraHighFrequencyClamp) * Vector128.Create(UltraHighFrequencyMultiplierY);
            first = AmplifyRangeAroundZero(blurred * Vector128.Create(HighFrequencyMultiplierY), HighFrequencyAddRange);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector256<float> source, ref Vector256<float> first, ref Vector256<float> second, in EmptyState state)
        {
            Vector256<float> blurred = MaximumClamp(source, HighFrequencyClamp);
            second = MaximumClamp(second - blurred, UltraHighFrequencyClamp) * Vector256.Create(UltraHighFrequencyMultiplierY);
            first = AmplifyRangeAroundZero(blurred * Vector256.Create(HighFrequencyMultiplierY), HighFrequencyAddRange);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector512<float> source, ref Vector512<float> first, ref Vector512<float> second, in EmptyState state)
        {
            Vector512<float> blurred = MaximumClamp(source, HighFrequencyClamp);
            second = MaximumClamp(second - blurred, UltraHighFrequencyClamp) * Vector512.Create(UltraHighFrequencyMultiplierY);
            first = AmplifyRangeAroundZero(blurred * Vector512.Create(HighFrequencyMultiplierY), HighFrequencyAddRange);
        }
    }
}
