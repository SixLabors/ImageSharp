// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Tests;

/// <summary>
/// A test pixel format that stores associated scaled components as 32-bit floating-point values.
/// </summary>
/// <remarks>
/// The native vector range differs from the scaled range. This lets processor tests detect a missing
/// range conversion without rounding components to integers.
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
internal struct ScaledRgbaVectorP : IPixel<ScaledRgbaVectorP>
{
    private Vector4 scaled;

    public ScaledRgbaVectorP(Vector4 scaled) => this.scaled = ColorNumerics.ClampToFinite(scaled, Vector4.Zero, Vector4.One);

    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<ScaledRgbaVectorP>(
            PixelComponentInfo.Create<ScaledRgbaVectorP>(
                (PixelColorType.Red, 32),
                (PixelColorType.Green, 32),
                (PixelColorType.Blue, 32),
                (PixelColorType.Alpha, 32)),
            PixelColorType.RGB | PixelColorType.Alpha,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.Associated);

    public static PixelOperations<ScaledRgbaVectorP> CreatePixelOperations() => new ScaledPixelOperations();

    public override readonly bool Equals(object obj) => obj is ScaledRgbaVectorP other && this.Equals(other);

    public readonly bool Equals(ScaledRgbaVectorP other) => this.scaled.Equals(other.scaled);

    public override readonly int GetHashCode() => this.scaled.GetHashCode();

    /// <summary>
    /// Provides representation-aware bulk operations for the floating-point test pixel.
    /// </summary>
    private sealed class ScaledPixelOperations : PixelOperations<ScaledRgbaVectorP>
    {
        /// <inheritdoc />
        protected override Vector4 Unpack(ScaledRgbaVectorP source)
            => Numerics.UnPremultiply(source.scaled.AsVector128()).AsVector4();

        /// <inheritdoc />
        protected override ScaledRgbaVectorP Pack(Vector4 source)
        {
            Vector4 bounded = ColorNumerics.ClampToFinite(source, Vector4.Zero, Vector4.One);
            return new ScaledRgbaVectorP { scaled = Numerics.Premultiply(bounded.AsVector128()).AsVector4() };
        }

        /// <inheritdoc />
        protected internal override Vector4 ToVector4Core(
            Configuration configuration,
            ScaledRgbaVectorP source,
            PixelVectorRepresentation representation,
            bool compand)
        {
            // Read associated values directly to keep the stored RGB at zero opacity.
            bool associated = representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized;
            Vector4 value = associated && !compand
                ? source.scaled
                : base.ToVector4Core(configuration, source, representation, compand);

            return representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.Unassociated
                ? (value * 2F) - Vector4.One
                : value;
        }

        /// <inheritdoc />
        protected internal override ScaledRgbaVectorP FromVector4Core(
            Configuration configuration,
            Vector4 source,
            PixelVectorRepresentation representation,
            bool compand)
        {
            if (representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.Unassociated)
            {
                source = (source + Vector4.One) * 0.5F;
            }

            bool associated = representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized;
            return associated && !compand
                ? new ScaledRgbaVectorP(source)
                : base.FromVector4Core(configuration, source, representation, compand);
        }
    }
}
