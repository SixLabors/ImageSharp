// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Extension and utility methods for <see cref="PixelConversionModifiers"/>.
/// </summary>
internal static class PixelConversionModifiersExtensions
{
    /// <summary>
    /// Selects the vector range, alpha representation and transfer curve for a row delegate.
    /// </summary>
    /// <param name="modifiers">The requested conversions.</param>
    /// <param name="configuration">The effective processor configuration.</param>
    /// <param name="storage">The alpha representation of the stored pixel.</param>
    /// <param name="compand">Whether to expand RGB before the delegate and compress it afterwards.</param>
    /// <returns>The vector representation for both conversions.</returns>
    public static PixelVectorRepresentation Resolve(
        this PixelConversionModifiers modifiers,
        Configuration configuration,
        PixelAlphaRepresentation storage,
        out bool compand)
    {
        // A request to keep encoded values overrides both ways to enable the curve.
        compand = !modifiers.IsDefined(PixelConversionModifiers.SkipCompanding) &&
            (modifiers.IsDefined(PixelConversionModifiers.SRgbCompand) || configuration.Compand);

        // If both flags are set, Premultiply takes precedence. If neither flag is set,
        // retain the alpha representation of the stored pixel.
        bool associated = modifiers.IsDefined(PixelConversionModifiers.Premultiply) ||
            (!modifiers.IsDefined(PixelConversionModifiers.UnPremultiply) && storage == PixelAlphaRepresentation.Associated);

        if (modifiers.IsDefined(PixelConversionModifiers.Normalize))
        {
            return associated ? PixelVectorRepresentation.AssociatedNormalized : PixelVectorRepresentation.UnassociatedNormalized;
        }

        return associated ? PixelVectorRepresentation.Associated : PixelVectorRepresentation.Unassociated;
    }

    /// <summary>
    /// Determines whether all requested conversion flags are present.
    /// </summary>
    /// <param name="modifiers">The active conversion flags.</param>
    /// <param name="expected">The flags to find.</param>
    /// <returns>True if every requested flag is present.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsDefined(this PixelConversionModifiers modifiers, PixelConversionModifiers expected) =>
        (modifiers & expected) == expected;
}
