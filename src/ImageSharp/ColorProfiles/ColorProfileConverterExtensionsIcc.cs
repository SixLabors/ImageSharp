// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.ColorProfiles.Conversion.Icc;
using SixLabors.ImageSharp.ColorProfiles.Icc;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;
using SixLabors.ImageSharp.Processing.Processors.Transforms.Linear;
using static SixLabors.ImageSharp.ColorProfiles.Icc.IccColorConverter;

namespace SixLabors.ImageSharp.ColorProfiles;

/// <summary>
/// Converts typed color profiles through the configured source and target ICC transforms.
/// </summary>
internal static class ColorProfileConverterExtensionsIcc
{
    /// <summary>
    /// Converts a color value from one ICC color profile to another using the specified color profile converter.
    /// </summary>
    /// <remarks>
    /// This method performs color conversion using ICC profiles, ensuring accurate color mapping
    /// between different color spaces. Both the source and target ICC profiles must be provided in the converter's
    /// options. The method supports perceptual adjustments when required by the profiles.
    /// </remarks>
    /// <typeparam name="TFrom">The type representing the source color profile. Must implement <see cref="IColorProfile{TFrom}"/>.</typeparam>
    /// <typeparam name="TTo">The type representing the destination color profile. Must implement <see cref="IColorProfile{TTo}"/>.</typeparam>
    /// <param name="converter">The color profile converter configured with source and target ICC profiles.</param>
    /// <param name="source">The color value to convert, defined in the source color profile.</param>
    /// <returns>
    /// A color value in the target color profile, resulting from the ICC profile-based conversion of the source value.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown if either the source or target ICC profile is missing from the converter options.
    /// </exception>
    public static TTo ConvertUsingIccProfile<TFrom, TTo>(this ColorProfileConverter converter, in TFrom source)
        where TFrom : struct, IColorProfile<TFrom>
        where TTo : struct, IColorProfile<TTo>
    {
        // TODO: Validation of ICC Profiles against color profile. Is this possible?
        if (converter.Options.SourceIccProfile is null)
        {
            throw new InvalidOperationException("Source ICC profile is missing.");
        }

        if (converter.Options.TargetIccProfile is null)
        {
            throw new InvalidOperationException("Target ICC profile is missing.");
        }

        // The transforms depend only on the converter's options, so they are built once per converter.
        IccTransform transform = converter.GetIccTransform();
        return TTo.FromScaledVector4(transform.Converter.Convert(source.ToScaledVector4()));
    }

    /// <summary>
    /// Converts a span of color values from a source color profile to a destination color profile using ICC profiles.
    /// </summary>
    /// <remarks>
    /// Both source and target ICC profiles must be set.
    /// The converter selects their transform tables and applies the PCS adjustments for the profile connection.
    /// </remarks>
    /// <typeparam name="TFrom">The type representing the source color profile. Must implement <see cref="IColorProfile{TFrom}"/>.</typeparam>
    /// <typeparam name="TTo">The type representing the destination color profile. Must implement <see cref="IColorProfile{TTo}"/>.</typeparam>
    /// <param name="converter">The color profile converter that provides conversion options and ICC profiles.</param>
    /// <param name="source">
    /// A read-only span containing the source color values to convert. The values must conform to the source color
    /// profile.
    /// </param>
    /// <param name="destination">
    /// A span to receive the converted color values in the destination color profile. Must be at least as large as the
    /// source span.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// Thrown if the source or target ICC profile is missing from the converter options.
    /// </exception>
    public static void ConvertUsingIccProfile<TFrom, TTo>(this ColorProfileConverter converter, ReadOnlySpan<TFrom> source, Span<TTo> destination)
        where TFrom : struct, IColorProfile<TFrom>
        where TTo : struct, IColorProfile<TTo>
    {
        // TODO: Validation of ICC Profiles against color profile. Is this possible?
        if (converter.Options.SourceIccProfile is null)
        {
            throw new InvalidOperationException("Source ICC profile is missing.");
        }

        if (converter.Options.TargetIccProfile is null)
        {
            throw new InvalidOperationException("Target ICC profile is missing.");
        }

        Guard.DestinationShouldNotBeTooShort(source, destination, nameof(destination));

        // The transforms depend only on the converter's options, so they are built once per converter.
        IccTransform transform = converter.GetIccTransform();

        // Model loading and packing depend on TFrom and TTo; the ICC loop depends only on the configured operator.
        // Keep them separate so Native AOT retains one bulk transform implementation for each operator.
        // One 1 KiB stack block holds four full Vector512 blocks or sixteen full Vector128 blocks.
        // Reuse it for the whole span, with several SIMD blocks per transform call and no row-sized allocation.
        // The model loader writes every component in the selected block before the transform reads it.
        // Do not clear the scratch storage again before that write.
        Unsafe.SkipInit(out InlineArray64<Vector4> storage);
        Span<Vector4> vectors = storage;

        while (!source.IsEmpty)
        {
            int length = Math.Min(source.Length, vectors.Length);
            Span<Vector4> block = vectors[..length];

            // The model APIs retain their existing component units and packing rules. The ICC loop transforms
            // this block in place, with SIMD traversal and profile stages in the same implementation.
            TFrom.ToScaledVector4(source[..length], block);
            transform.Converter.Convert(block, block, transform.ConvertsW);
            TTo.FromScaledVector4(block, destination[..length]);

            source = source[length..];
            destination = destination[length..];
        }
    }

    /// <summary>
    /// Checks if the profile describes a device that supports black point detection.
    /// </summary>
    /// <param name="profile">The external ICC profile.</param>
    /// <returns>Whether the profile supports black point detection.</returns>
    private static bool SupportsBlackPointCompensation(IccProfile profile)
        => profile.Header.DataColorSpace is IccColorSpaceType.Rgb or IccColorSpaceType.Gray or IccColorSpaceType.Cmyk
        && profile.Header.Class is IccProfileClass.InputDevice or IccProfileClass.DisplayDevice or IccProfileClass.OutputDevice or IccProfileClass.ColorSpace;

    /// <summary>
    /// Creates a transform that only black point detection uses.
    /// </summary>
    /// <param name="profile">The device profile.</param>
    /// <param name="toPcs">Whether the transform converts device values to the PCS.</param>
    /// <param name="intent">The rendering intent of the transform.</param>
    /// <param name="options">The interpolation and curve settings.</param>
    /// <returns>The transform, or null if the profile cannot supply it.</returns>
    private static ConversionParams? CreateBlackPointConversion(
        IccProfile profile,
        bool toPcs,
        IccRenderingIntent intent,
        ColorConversionOptions options)
    {
        if (!IccConverterBase.SupportsConversion(profile, toPcs, intent))
        {
            return null;
        }

        try
        {
            return new ConversionParams(profile, toPcs, intent, options.IccInterpolationMethod, options.UseSymmetricIccCurves);
        }
        catch (Exception ex) when (ex is InvalidIccProfileException or ArgumentException or NotSupportedException or NotImplementedException)
        {
            // The color conversion does not use this transform, so invalid data in its table must not stop the conversion.
            // The profile then supplies no black point.
            return null;
        }
    }

    /// <summary>
    /// Detects the neutral black point of an ICC device in D50 XYZ units.
    /// </summary>
    /// <param name="profile">The device profile.</param>
    /// <param name="intent">The rendering intent of the connection.</param>
    /// <param name="options">The interpolation and curve settings.</param>
    /// <param name="pcsOptions">The D50 Lab and XYZ conversion settings.</param>
    /// <param name="existingForward">The device-to-PCS transform to reuse, or null to create one.</param>
    /// <param name="black">The black point, or zero if the profile cannot provide it.</param>
    /// <returns>Whether the profile supplies a black point. The result follows Little CMS cmsDetectBlackPoint.</returns>
    private static bool TryDetectBlackPoint(
        IccProfile profile,
        IccRenderingIntent intent,
        ColorConversionOptions options,
        ColorConversionOptions pcsOptions,
        ConversionParams? existingForward,
        out Vector3 black)
    {
        if (profile.Header.Version.Major >= 4
            && intent is IccRenderingIntent.Perceptual or IccRenderingIntent.Saturation)
        {
            if (!IccConverterBase.IsMatrixShaper(profile))
            {
                // ICC v4 tables use the reference-medium black point for these intents.
                black = new Vector3(.00336F, .0034731F, .00287F);
                return true;
            }

            // Matrix profiles use their relative colorimetric black point for these intents.
            intent = IccRenderingIntent.MediaRelativeColorimetric;
            existingForward = null;
        }

        bool cmykRoundTrip = intent == IccRenderingIntent.MediaRelativeColorimetric
            && profile.Header.Class == IccProfileClass.OutputDevice && profile.Header.DataColorSpace == IccColorSpaceType.Cmyk;

        CieLab lab;

        if (cmykRoundTrip)
        {
            if (!IccConverterBase.SupportsBlackPointIntent(profile, IccRenderingIntent.Perceptual))
            {
                // The profile has no perceptual input transform. In this case, Little CMS reports success with a black point of zero.
                black = Vector3.Zero;
                return true;
            }

            // Maximum ink can exceed the profile's ink limit. Use the perceptual reverse table to get printable black.
            // The relative forward table measures that black in the connection space.
            ConversionParams? reverse = CreateBlackPointConversion(profile, false, IccRenderingIntent.Perceptual, options);
            ConversionParams? forward = reverse is null ? null : existingForward ?? CreateBlackPointConversion(profile, true, intent, options);

            if (reverse is null || forward is null)
            {
                black = Vector3.Zero;
                return false;
            }

            Vector4 blackPcs = reverse.PcsType == IccColorSpaceType.CieLab ? default(CieLab).ToScaledVector4() : Vector4.Zero;

            if (profile.Header.Version.Major >= 4)
            {
                // The perceptual table of an ICC v4 profile uses the reference-medium black point, not zero.
                // Little CMS 2.19 maps PCS black to that black point before this table. This code does the same.
                CieXyz perceptualBlack = new(.00336F, .0034731F, .00287F);
                blackPcs = reverse.PcsType == IccColorSpaceType.CieLab
                    ? CieLab.FromProfileConnectingSpace(pcsOptions, in perceptualBlack).ToScaledVector4()
                    : perceptualBlack.ToScaledVector4();
            }

            if (reverse.Is16BitLutEntry && reverse.PcsType == IccColorSpaceType.CieLab)
            {
                // Legacy Lab tables encode L*=100 as 0xFF00.
                blackPcs *= 65280F / 65535F;
            }

            Vector4 deviceBlack = reverse.Converter.Convert(blackPcs);
            lab = DecodeBlackPointPcs(forward.Converter.Convert(deviceBlack), forward, pcsOptions);

            // ISO 18619, 4.2.3: an L* above 50 becomes 50, and a* and b* become zero.
            lab = new CieLab(MathF.Min(lab.L, 50F), 0F, 0F);
        }
        else
        {
            // The transform can fall back to AToB0. Black point detection needs a table for the selected intent or matrix and curve tags.
            if (!IccConverterBase.SupportsBlackPointIntent(profile, intent))
            {
                black = Vector3.Zero;
                return false;
            }

            ConversionParams? forward = existingForward ?? CreateBlackPointConversion(profile, true, intent, options);

            if (forward is null)
            {
                black = Vector3.Zero;
                return false;
            }

            Vector4 endpoint = profile.Header.DataColorSpace == IccColorSpaceType.Cmyk ? Vector4.One : Vector4.Zero;
            lab = DecodeBlackPointPcs(forward.Converter.Convert(endpoint), forward, pcsOptions);

            // ISO 18619, 4.2.3: an L* above 50 becomes 50, and a* and b* become zero.
            // ISO 18619 does not give the two other limits. Little CMS 2.19 has them.
            // This code keeps them so that the result is the same: an L* above 95 or below 0 becomes 0.
            lab = new CieLab(lab.L is < 0F or > 95F ? 0F : MathF.Min(lab.L, 50F), 0F, 0F);
        }

        black = lab.ToProfileConnectingSpace(pcsOptions).ToVector3();
        return true;
    }

    /// <summary>
    /// Detects the neutral black point of an ICC target device in D50 XYZ units.
    /// </summary>
    /// <remarks>
    /// The procedure is section 4.2.5 of ISO 18619, "Image technology colour management - Black point compensation".
    /// The section numbers in this file are from the ICC version of that standard (2013).
    /// </remarks>
    /// <param name="profile">The target device profile.</param>
    /// <param name="intent">The rendering intent of the connection.</param>
    /// <param name="reverse">The PCS-to-device transform of the connection.</param>
    /// <param name="options">The interpolation and curve settings.</param>
    /// <param name="pcsOptions">The D50 Lab and XYZ conversion settings.</param>
    /// <returns>The black point, or zero if the profile cannot provide it.</returns>
    private static Vector3 DetectDestinationBlackPoint(
        IccProfile profile,
        IccRenderingIntent intent,
        ConversionParams reverse,
        ColorConversionOptions options,
        ColorConversionOptions pcsOptions)
    {
        // ISO 18619, 4.2.4: a target that is not LUT-based uses the procedure for a source profile.
        // ICC v4 perceptual and saturation intents have a fixed black point. ISO 18619 does not include this case.
        // The procedure for a source profile supplies that fixed black point.
        if ((profile.Header.Version.Major >= 4 && intent is IccRenderingIntent.Perceptual or IccRenderingIntent.Saturation)
            || !IccConverterBase.HasIntentTable(profile, false, intent))
        {
            _ = TryDetectBlackPoint(profile, intent, options, pcsOptions, null, out Vector3 sourceBlack);
            return sourceBlack;
        }

        // ISO 18619, 4.2.5.2.1: relative colorimetric intent starts from the black point that the source procedure gives.
        // Perceptual and saturation intents start from Lab zero.
        CieLab initial = default;
        if (intent == IccRenderingIntent.MediaRelativeColorimetric)
        {
            if (!TryDetectBlackPoint(profile, intent, options, pcsOptions, null, out Vector3 initialBlack))
            {
                return Vector3.Zero;
            }

            CieXyz initialXyz = new(initialBlack);
            initial = CieLab.FromProfileConnectingSpace(pcsOptions, in initialXyz);
        }

        // ISO 18619, 4.2.5.2.3: the round trip converts PCS to device with the selected intent,
        // then device to PCS with relative colorimetric intent.
        ConversionParams? forward = CreateBlackPointConversion(profile, true, IccRenderingIntent.MediaRelativeColorimetric, options);

        if (forward is null)
        {
            return Vector3.Zero;
        }

        // ISO 18619, 4.2.5.2.2 and 4.2.5.2.3: send 256 values at equal steps from L*=0 to L*=100 through the round trip.
        // Keep the L* of each result. The a* and b* inputs have the limits -50 and 50.
        // This code runs one time for each connection, so a stack buffer is sufficient.
        Span<double> ramp = stackalloc double[256];
        float a = Math.Clamp(initial.A, -50F, 50F);
        float b = Math.Clamp(initial.B, -50F, 50F);
        for (int i = 0; i < ramp.Length; i++)
        {
            ramp[i] = RoundTripBlackPoint(new CieLab(i * (100F / 255F), a, b), reverse, forward, pcsOptions).L;
        }

        // ISO 18619, 4.2.5.2.3: make the ramp monotonic. Start at the white end.
        // Each value becomes the minimum of that value and the value after it.
        // The first value and the last value do not change.
        for (int i = 254; i > 0; i--)
        {
            ramp[i] = Math.Min(ramp[i], ramp[i + 1]);
        }

        // ISO 18619, 4.2.5.3: the ramp is not valid if the first value is not less than the last value.
        // Then the black point is zero.
        double minimum = ramp[0];
        double maximum = ramp[255];
        if (minimum >= maximum)
        {
            return Vector3.Zero;
        }

        if (intent == IccRenderingIntent.MediaRelativeColorimetric)
        {
            // ISO 18619, 4.2.5.4: ignore each input value that is in the lowest 20% of the output range.
            // The mid range is not straight if one of the other input values differs from its output value by 4 L* or more.
            // If the mid range is straight, the initial black point is the destination black point.
            bool straight = true;
            for (int i = 0; i < ramp.Length; i++)
            {
                double input = i * (100D / 255D);
                straight &= input <= minimum + (.2D * (maximum - minimum)) || Math.Abs(input - ramp[i]) < 4D;
            }

            if (straight)
            {
                return initial.ToProfileConnectingSpace(pcsOptions).ToVector3();
            }
        }

        // ISO 18619, 4.2.5.5: fit a quadratic curve to the shadow points of the normalized ramp.
        // The shadow points have 0.1 <= y < 0.5 for relative colorimetric intent,
        // and 0.03 <= y < 0.25 for perceptual and saturation intents.
        double low = intent == IccRenderingIntent.MediaRelativeColorimetric ? .1D : .03D;
        double high = intent == IccRenderingIntent.MediaRelativeColorimetric ? .5D : .25D;
        double lightness = FitBlackPointLightness(ramp, minimum, maximum, low, high);
        CieLab black = new((float)lightness, initial.A, initial.B);
        return black.ToProfileConnectingSpace(pcsOptions).ToVector3();
    }

    /// <summary>
    /// Converts a Lab value to device components and back to Lab, without black point compensation.
    /// </summary>
    /// <param name="lab">The input in L*, a*, b* units.</param>
    /// <param name="reverse">The PCS-to-device transform.</param>
    /// <param name="forward">The device-to-PCS transform.</param>
    /// <param name="options">The D50 conversion settings.</param>
    /// <returns>The Lab value after the round trip.</returns>
    private static CieLab RoundTripBlackPoint(CieLab lab, ConversionParams reverse, ConversionParams forward, ColorConversionOptions options)
    {
        Vector4 encoded;
        if (reverse.PcsType == IccColorSpaceType.CieLab)
        {
            encoded = lab.ToScaledVector4();
            if (reverse.Is16BitLutEntry)
            {
                // Legacy Lab tables encode L*=100 as 0xFF00.
                encoded *= 65280F / 65535F;
            }
        }
        else
        {
            encoded = lab.ToProfileConnectingSpace(options).ToScaledVector4();
        }

        return DecodeBlackPointPcs(forward.Converter.Convert(reverse.Converter.Convert(encoded)), forward, options);
    }

    /// <summary>
    /// Fits a quadratic curve to the shadow part of a round-trip ramp. Gets the input L* where the curve is zero.
    /// </summary>
    /// <remarks>
    /// The procedure is section 4.2.5.5 of ISO 18619.
    /// </remarks>
    /// <param name="ramp">The output L* values for 256 input values at equal steps from L*=0 to L*=100.</param>
    /// <param name="minimum">The output L* of the black end.</param>
    /// <param name="maximum">The output L* of the white end.</param>
    /// <param name="low">The included lower limit of the normalized output.</param>
    /// <param name="high">The excluded upper limit of the normalized output.</param>
    /// <returns>The L* of the black point, from 0 to 50. The value is zero if the fit has no root.</returns>
    private static double FitBlackPointLightness(ReadOnlySpan<double> ramp, double minimum, double maximum, double low, double high)
    {
        double sx = 0D;
        double sx2 = 0D;
        double sx3 = 0D;
        double sx4 = 0D;
        double sy = 0D;
        double syx = 0D;
        double syx2 = 0D;
        int count = 0;

        for (int i = 0; i < ramp.Length; i++)
        {
            double y = (ramp[i] - minimum) / (maximum - minimum);
            if (y >= low && y < high)
            {
                double x = i * (100D / 255D);
                double x2 = x * x;
                sx += x;
                sx2 += x2;
                sx3 += x2 * x;
                sx4 += x2 * x2;
                sy += y;
                syx += y * x;
                syx2 += y * x2;
                count++;
            }
        }

        // ISO 18619, 4.2.5.5 needs 3 points. Little CMS 2.19 needs 4, and this code keeps 4 so that the result is the same.
        if (count < 4)
        {
            return 0D;
        }

        // The matrix holds the normal equations of the least-squares fit. The coefficients are [constant, linear, quadratic].
        // The system always has a solution: the points have four or more different input values.
        double[][] matrix = [[count, sx, sx2], [sx, sx2, sx3], [sx2, sx3, sx4]];
        double[] coefficients = [sy, syx, syx2];
        GaussianEliminationSolver.Solve(matrix, coefficients);

        double qa = coefficients[2];
        double qb = coefficients[1];
        double qc = coefficients[0];

        if (Math.Abs(qa) < 1E-10D)
        {
            // ISO 18619, 4.2.5.5: the quadratic coefficient is zero, so the fit is a line. Use the point where the line is zero.
            return Math.Abs(qb) < 1E-10D ? 0D : Math.Clamp(-qc / qb, 0D, 50D);
        }

        // ISO 18619, 4.2.5.5: use the root with the positive gradient. The limits of the result are 0 and 50.
        double discriminant = (qb * qb) - (4D * qa * qc);
        return discriminant <= 0D ? 0D : Math.Clamp((-qb + Math.Sqrt(discriminant)) / (2D * qa), 0D, 50D);
    }

    /// <summary>
    /// Converts encoded Lab or XYZ values to Lab.
    /// </summary>
    /// <param name="encoded">The encoded PCS value.</param>
    /// <param name="profile">The profile transform that supplies the PCS encoding.</param>
    /// <param name="options">The D50 conversion settings.</param>
    /// <returns>The output in ordinary Lab units.</returns>
    private static CieLab DecodeBlackPointPcs(Vector4 encoded, ConversionParams profile, ColorConversionOptions options)
    {
        if (profile.PcsType == IccColorSpaceType.CieLab)
        {
            return CieLab.FromScaledVector4(profile.Is16BitLutEntry ? encoded * (65535F / 65280F) : encoded);
        }

        CieXyz xyz = CieXyz.FromScaledVector4(encoded);
        return CieLab.FromProfileConnectingSpace(options, in xyz);
    }

    /// <summary>
    /// The immutable source-to-target ICC connection of a converter.
    /// </summary>
    internal sealed class IccTransform
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="IccTransform"/> class.
        /// </summary>
        /// <param name="options">The conversion options carrying both ICC profiles.</param>
        public IccTransform(ColorConversionOptions options)
        {
            IccProfile sourceProfile = options.SourceIccProfile!;
            IccProfile targetProfile = options.TargetIccProfile!;

            // Select one intent for both transform tables and PCS adjustment. A curve-only working profile
            // must not select a different table when the same table-based profile becomes the destination.
            IccRenderingIntent renderingIntent = IccConverterBase.GetRenderingIntent(sourceProfile, targetProfile);
            ConversionParams source = new(sourceProfile, toPcs: true, renderingIntent, options.IccInterpolationMethod, options.UseSymmetricIccCurves);
            ConversionParams target = new(targetProfile, toPcs: false, renderingIntent, options.IccInterpolationMethod, options.UseSymmetricIccCurves);
            ColorConversionOptions pcsOptions = new()
            {
                MemoryAllocator = options.MemoryAllocator,
                SourceWhitePoint = KnownIlluminants.D50Icc,
                TargetWhitePoint = KnownIlluminants.D50Icc
            };

            bool compensateBlack = options.UseBlackPointCompensation
                && renderingIntent != IccRenderingIntent.AbsoluteColorimetric
                && SupportsBlackPointCompensation(sourceProfile) && SupportsBlackPointCompensation(targetProfile);

            Vector3 blackScale = Vector3.One;
            Vector3 blackOffset = Vector3.Zero;

            if (compensateBlack)
            {
                // ISO 18619, 4.2.6: each XYZ scale is the target black-to-white range divided by the source range.
                // The offset keeps D50 white fixed. The connection keeps the two values for pixel conversion.
                // ISO 18619, 4.2.3 gives the source black point. Sections 4.2.4 and 4.2.5 give the target black point.
                _ = TryDetectBlackPoint(sourceProfile, renderingIntent, options, pcsOptions, source, out Vector3 sourceBlack);
                Vector3 targetBlack = DetectDestinationBlackPoint(targetProfile, renderingIntent, target, options, pcsOptions);
                Vector3 white = KnownIlluminants.D50Icc.ToVector3();
                blackScale = (targetBlack - white) / (sourceBlack - white);
                blackOffset = -white * (targetBlack - sourceBlack) / (sourceBlack - white);

                // Little CMS 2.19 does not apply an adjustment that is almost the identity. This code does the same.
                // The measure is the sum of the scale differences from 1 and the offsets in the 1.15 fixed-point XYZ encoding.
                Vector3 difference = Vector3.Abs(blackScale - Vector3.One) + Vector3.Abs(blackOffset / (1F + (32767F / 32768F)));
                if (difference.X + difference.Y + difference.Z < .002F)
                {
                    blackScale = Vector3.One;
                    blackOffset = Vector3.Zero;
                }
            }

            PcsOperator pcs = new(source, target, pcsOptions, compensateBlack, blackScale, blackOffset);
            this.Converter = source.Converter.Connect(target.Converter, pcs);

            // ICC operators read or write W only for a four-channel device space. For every other space, W is not color data.
            this.ConvertsW = HasFourChannels(sourceProfile.Header.DataColorSpace) || HasFourChannels(targetProfile.Header.DataColorSpace);
        }

        /// <summary>
        /// Gets the complete source-to-target connection.
        /// </summary>
        public IIccColorConverter Converter { get; }

        /// <summary>
        /// Gets a value indicating whether W is a color component of the source or target profile.
        /// Callers give this value to <see cref="IIccColorConverter.Convert(ReadOnlySpan{Vector4}, Span{Vector4}, bool)"/>.
        /// </summary>
        public bool ConvertsW { get; }

        /// <summary>
        /// Gets a value indicating whether a profile device space has four channels, so that W holds its fourth component.
        /// </summary>
        /// <param name="colorSpace">The profile device space.</param>
        /// <returns><see langword="true"/> for CMYK and other four-channel spaces; otherwise, <see langword="false"/>.</returns>
        private static bool HasFourChannels(IccColorSpaceType colorSpace)
            => colorSpace is IccColorSpaceType.Cmyk or IccColorSpaceType.Color4;
    }

    /// <summary>
    /// Holds one profile's selected transform, intent and PCS encoding for connection setup.
    /// </summary>
    internal sealed class ConversionParams
    {
        private readonly IccProfile profile;

        /// <summary>
        /// Initializes a new instance of the <see cref="ConversionParams"/> class.
        /// </summary>
        /// <param name="profile">The profile used by this transform.</param>
        /// <param name="toPcs">Whether this transform converts device values to the PCS.</param>
        /// <param name="renderingIntent">The rendering intent shared by both profiles.</param>
        /// <param name="interpolationMethod">The interpolation method used for color lookup tables.</param>
        /// <param name="symmetricCurves">Whether gamma and parametric curves use the input magnitude and restore its negative sign.</param>
        public ConversionParams(
            IccProfile profile,
            bool toPcs,
            IccRenderingIntent renderingIntent,
            IccInterpolationMethod interpolationMethod,
            bool symmetricCurves)
        {
            this.profile = profile;
            this.Intent = renderingIntent;
            this.Converter = toPcs
                ? new IccDataToPcsConverter(profile, renderingIntent, interpolationMethod, symmetricCurves)
                : new IccPcsToDataConverter(profile, renderingIntent, interpolationMethod, symmetricCurves);
        }

        /// <summary>
        /// Gets the selected device-to-PCS or PCS-to-device transform.
        /// </summary>
        public IccConverterBase Converter { get; }

        /// <summary>
        /// Gets the profile header that defines the data and PCS encodings.
        /// </summary>
        public IccProfileHeader Header => this.profile.Header;

        /// <summary>
        /// Gets the rendering intent selected for this profile connection.
        /// </summary>
        public IccRenderingIntent Intent { get; }

        /// <summary>
        /// Gets the profile connection space declared by the profile header.
        /// </summary>
        public IccColorSpaceType PcsType => this.Header.ProfileConnectionSpace;

        /// <summary>
        /// Gets the ICC version declared by the profile header.
        /// </summary>
        public IccVersion Version => this.Header.Version;

        /// <summary>
        /// Gets a value indicating whether a v2 perceptual table uses the legacy black point. Curve-only profiles have no perceptual table;
        /// treating them as v2 tables can omit the source adjustment while still applying its inverse at the target.
        /// </summary>
        public bool HasV2PerceptualHandling => this.Intent == IccRenderingIntent.Perceptual && this.Version.Major == 2 && !this.Converter.IsTrc;

        /// <summary>
        /// Gets a value indicating whether perceptual intent uses channel curves without a perceptual lookup table.
        /// </summary>
        public bool HasNoPerceptualHandling => this.Intent == IccRenderingIntent.Perceptual && this.Converter.IsTrc;

        /// <summary>
        /// Gets a value indicating whether the selected transform uses the legacy 16-bit LUT encoding.
        /// </summary>
        public bool Is16BitLutEntry => this.Converter.Is16BitLutEntry;
    }
}
