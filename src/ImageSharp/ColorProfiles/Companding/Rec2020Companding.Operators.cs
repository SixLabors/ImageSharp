// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.ColorProfiles.Companding;

/// <content>
/// Provides the coefficients for extended-range companding.
/// </content>
public static partial class Rec2020Companding
{
    /// <summary>
    /// The Rec. 2020 coefficients for the Rec. 709 curve shape.
    /// </summary>
    internal readonly struct Coefficients : CompandingUtilities.ITransferCoefficients
    {
        /// <inheritdoc/>
        public static float Scale => (float)Alpha;

        /// <inheritdoc/>
        public static float Offset => (float)AlphaMinusOne;

        /// <inheritdoc/>
        public static float NonlinearThreshold => (float)InverseBeta;

        /// <inheritdoc/>
        public static float LinearThreshold => (float)Beta;
    }
}
