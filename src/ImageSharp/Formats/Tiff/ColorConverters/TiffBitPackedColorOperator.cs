// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp.Formats.Tiff.ColorConverters;

/// <summary>
/// Normalizes interleaved raw bit-reader codes in bounded vector blocks.
/// </summary>
internal readonly struct TiffBitPackedColorOperator
{
    /// <summary>
    /// The largest code of each channel, in RGBA order. The alpha divisor is 1 for opaque RGB.
    /// </summary>
    private readonly Vector4 divisor;

    /// <summary>
    /// The high part of the reciprocal of each divisor, from <see cref="Numerics.GetReciprocalParts(float, out float, out float)"/>.
    /// </summary>
    private readonly Vector4 high;

    /// <summary>
    /// The low part of the reciprocal of each divisor, from <see cref="Numerics.GetReciprocalParts(float, out float, out float)"/>.
    /// </summary>
    private readonly Vector4 low;

    /// <summary>
    /// Initializes a new instance of the <see cref="TiffBitPackedColorOperator"/> struct.
    /// </summary>
    /// <param name="redBits">The red sample width.</param>
    /// <param name="greenBits">The green sample width.</param>
    /// <param name="blueBits">The blue sample width.</param>
    /// <param name="alphaBits">The alpha sample width, or zero for opaque RGB.</param>
    public TiffBitPackedColorOperator(int redBits, int greenBits, int blueBits, int alphaBits)
    {
        this.divisor = new Vector4((1 << redBits) - 1, (1 << greenBits) - 1, (1 << blueBits) - 1, alphaBits == 0 ? 1F : (1 << alphaBits) - 1);
        Numerics.GetReciprocalParts(this.divisor.X, out float redHigh, out float redLow);
        Numerics.GetReciprocalParts(this.divisor.Y, out float greenHigh, out float greenLow);
        Numerics.GetReciprocalParts(this.divisor.Z, out float blueHigh, out float blueLow);
        Numerics.GetReciprocalParts(this.divisor.W, out float alphaHigh, out float alphaLow);
        this.high = new Vector4(redHigh, greenHigh, blueHigh, alphaHigh);
        this.low = new Vector4(redLow, greenLow, blueLow, alphaLow);
    }

    /// <summary>
    /// Normalizes a bounded set of raw RGB or RGBA codes in place.
    /// </summary>
    /// <param name="samples">The raw codes, replaced by scaled components.</param>
    public void Convert(Span<Vector4> samples)
    {
        ReadOnlySpan<float> components = MemoryMarshal.Cast<Vector4, float>(samples);
        ref float words = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Vector4, float>(samples));
        int i = 0;

        // Each pixel occupies four adjacent float lanes. The divisor and its reciprocal parts repeat in RGBA order within every
        // register. Complete registers contain four pixels at 512 bits, two at 256 bits, and one at 128 bits.
        // The codes are integers, and each divisor is 2^n - 1 with n from 1 to 31. Thus, the two-part reciprocal gives the same float
        // as the scalar division.
        Vector128<float> divisor = this.divisor.AsVector128();
        Vector128<float> high = this.high.AsVector128();
        Vector128<float> low = this.low.AsVector128();

        if (Vector512.IsHardwareAccelerated)
        {
            nuint groups = components.Vector512Count<float>();
            Vector512<float> highs = Vector512.Create(Vector256.Create(high, high), Vector256.Create(high, high));
            Vector512<float> lows = Vector512.Create(Vector256.Create(low, low), Vector256.Create(low, low));

            for (nuint group = 0; group < groups; group++, i += 4)
            {
                ref float first = ref Unsafe.Add(ref words, i * 4);
                Vector512_.DivideByReciprocalParts(Vector512.LoadUnsafe(ref first), highs, lows).StoreUnsafe(ref first);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint groups = components[(i * 4)..].Vector256Count<float>();
            Vector256<float> divisors = Vector256.Create(divisor, divisor);
            Vector256<float> highs = Vector256.Create(high, high);
            Vector256<float> lows = Vector256.Create(low, low);

            for (nuint group = 0; group < groups; group++, i += 2)
            {
                ref float first = ref Unsafe.Add(ref words, i * 4);
                Vector256_.DivideByReciprocalParts(Vector256.LoadUnsafe(ref first), divisors, highs, lows).StoreUnsafe(ref first);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint groups = components[(i * 4)..].Vector128Count<float>();

            for (nuint group = 0; group < groups; group++, i++)
            {
                ref float first = ref Unsafe.Add(ref words, i * 4);
                Vector128_.DivideByReciprocalParts(Vector128.LoadUnsafe(ref first), divisor, high, low).StoreUnsafe(ref first);
            }
        }

        // Smaller registers consume the wide-register remainder. Without SIMD, normalize every pixel here.
        for (; i < samples.Length; i++)
        {
            samples[i] /= this.divisor;
        }
    }
}
