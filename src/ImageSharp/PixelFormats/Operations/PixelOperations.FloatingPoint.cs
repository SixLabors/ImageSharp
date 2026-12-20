// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.ColorProfiles.Companding;

namespace SixLabors.ImageSharp.PixelFormats.Operations;

/// <content>
/// Applies the transfer curve and alpha rules for floating-point components.
/// </content>
internal static partial class PixelOperations
{
    /// <summary>
    /// Reads a straight floating-point color. A native copy preserves the stored values.
    /// </summary>
    /// <param name="value">The stored components in RGBA order.</param>
    /// <param name="normalized">Whether to limit RGB to [-65504, 65504] and alpha to [0, 1].</param>
    /// <param name="associated">Whether to apply the same limits and multiply RGB by alpha.</param>
    /// <param name="compand">Whether to expand straight RGB before multiplication.</param>
    /// <returns>The components in the requested representation.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 ReadFloatingPoint(Vector4 value, bool normalized, bool associated, bool compand)
    {
        if (normalized || associated)
        {
            value = Apply<ClampOperator>(value);
        }

        if (compand)
        {
            value = SRgbCompanding.Expand(value);
        }

        return associated ? Apply<AssociatedAlphaOperator>(value) : value;
    }

    /// <summary>
    /// Converts a working vector to straight floating-point storage.
    /// </summary>
    /// <param name="source">The input components in RGBA order.</param>
    /// <param name="normalized">Whether to limit straight input to the normalized pixel range after any compression.</param>
    /// <param name="associated">Whether the input colors include the effect of alpha.</param>
    /// <param name="compand">Whether to compress straight RGB.</param>
    /// <returns>Straight RGB and alpha in storage units.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 WriteFloatingPoint(Vector4 source, bool normalized, bool associated, bool compand)
    {
        // Division uses the original positive alpha and bounds the result.
        Vector4 value = associated ? Apply<UnassociatedAlphaOperator>(source) : source;
        if (compand)
        {
            value = SRgbCompanding.Compress(value);
        }

        return normalized && !associated ? Apply<ClampOperator>(value) : value;
    }

    /// <summary>
    /// Converts one stored associated color to the requested representation.
    /// </summary>
    /// <param name="stored">The stored components in RGBA order.</param>
    /// <param name="representation">The requested representation.</param>
    /// <param name="compand">Whether to expand straight RGB.</param>
    /// <returns>The converted components.</returns>
    public static Vector4 ReadAssociatedFloatingPoint(Vector4 stored, PixelVectorRepresentation representation, bool compand)
    {
        bool associated = representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized;
        if (associated && !compand)
        {
            // A direct copy retains stored RGB even at zero alpha.
            // For normalized output, limit RGB to [-65504, 65504] and alpha to [0, 1].
            return representation == PixelVectorRepresentation.AssociatedNormalized ? Apply<ClampOperator>(stored) : stored;
        }

        // Divide by the original alpha before bounding it. The transfer curve acts on straight RGB.
        Vector4 value = Apply<UnassociatedAlphaOperator>(stored);
        if (compand)
        {
            value = SRgbCompanding.Expand(value);
        }

        return associated ? Apply<AssociatedAlphaOperator>(value) : value;
    }

    /// <summary>
    /// Converts one color to the associated values for storage.
    /// </summary>
    /// <typeparam name="TAssociate">The operation that uses the stored alpha to multiply RGB.</typeparam>
    /// <param name="source">The input components.</param>
    /// <param name="representation">The input representation.</param>
    /// <param name="compand">Whether to compress straight RGB.</param>
    /// <returns>The components for storage.</returns>
    public static Vector4 WriteAssociatedFloatingPoint<TAssociate>(Vector4 source, PixelVectorRepresentation representation, bool compand)
        where TAssociate : struct, IRgbaOperator
    {
        if (representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized)
        {
            if (!compand)
            {
                return representation == PixelVectorRepresentation.AssociatedNormalized ? Apply<ClampOperator>(source) : source;
            }

            source = Apply<UnassociatedAlphaOperator>(source);
        }

        return Apply<TAssociate>(compand ? SRgbCompanding.Compress(source) : source);
    }
}
