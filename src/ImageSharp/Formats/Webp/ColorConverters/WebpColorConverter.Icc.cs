// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Webp.ColorConverters;

internal abstract partial class WebpColorConverterBase
{
    private sealed partial class WebpColorConverter<TOperator>
    {
        /// <inheritdoc />
        public override void ConvertToRgb(
            ReadOnlySpan<byte> c0,
            ReadOnlySpan<byte> c1,
            ReadOnlySpan<byte> c2,
            ReadOnlySpan<byte> alpha,
            ColorProfileConverter converter,
            Span<Vector4> destination)
        {
            // Each vector lane carries one pixel through the operator. Interleave4 then writes [P0 P1 P2 A] for each pixel,
            // so the ICC transform reads the vectors with no other model conversion. A is 1 when the row has no alpha.
            IccColorSpaceType profileSpace = converter.Options.SourceIccProfile!.Header.DataColorSpace;
            ref byte s0 = ref MemoryMarshal.GetReference(c0);
            ref byte s1 = ref MemoryMarshal.GetReference(c1);
            ref byte s2 = ref MemoryMarshal.GetReference(c2);
            ref byte a = ref MemoryMarshal.GetReference(alpha);
            ref float packed = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(destination));
            bool hasAlpha = !alpha.IsEmpty;
            int length = c0.Length;
            int i = 0;

            if (Vector512.IsHardwareAccelerated)
            {
                Vector512<float> high = Vector512.Create(Numerics.ByteReciprocalHigh);
                Vector512<float> low = Vector512.Create(Numerics.ByteReciprocalLow);
                for (; i + 16 <= length; i += 16)
                {
                    TOperator.ConvertToProfile(
                        Load16(ref Unsafe.Add(ref s0, (uint)i)),
                        Load16(ref Unsafe.Add(ref s1, (uint)i)),
                        Load16(ref Unsafe.Add(ref s2, (uint)i)),
                        high,
                        low,
                        profileSpace,
                        out Vector512<float> p0,
                        out Vector512<float> p1,
                        out Vector512<float> p2);

                    Vector512<float> w = hasAlpha
                        ? Vector512_.DivideByReciprocalParts(Vector512.ConvertToSingle(Load16(ref Unsafe.Add(ref a, (uint)i))), high, low)
                        : Vector512<float>.One;

                    SimdUtils.Interleave4(p0, p1, p2, w, ref Unsafe.Add(ref packed, (nuint)(uint)i * 4));
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                Vector256<float> divisor = Vector256.Create(Numerics.ByteMaximum);
                Vector256<float> high = Vector256.Create(Numerics.ByteReciprocalHigh);
                Vector256<float> low = Vector256.Create(Numerics.ByteReciprocalLow);
                for (; i + 8 <= length; i += 8)
                {
                    TOperator.ConvertToProfile(
                        Load8(ref Unsafe.Add(ref s0, (uint)i)),
                        Load8(ref Unsafe.Add(ref s1, (uint)i)),
                        Load8(ref Unsafe.Add(ref s2, (uint)i)),
                        divisor,
                        high,
                        low,
                        profileSpace,
                        out Vector256<float> p0,
                        out Vector256<float> p1,
                        out Vector256<float> p2);

                    Vector256<float> w = hasAlpha
                        ? Vector256_.DivideByReciprocalParts(Vector256.ConvertToSingle(Load8(ref Unsafe.Add(ref a, (uint)i))), divisor, high, low)
                        : Vector256<float>.One;

                    SimdUtils.Interleave4(p0, p1, p2, w, ref Unsafe.Add(ref packed, (nuint)(uint)i * 4));
                }
            }

            if (Vector128.IsHardwareAccelerated)
            {
                Vector128<float> divisor = Vector128.Create(Numerics.ByteMaximum);
                Vector128<float> high = Vector128.Create(Numerics.ByteReciprocalHigh);
                Vector128<float> low = Vector128.Create(Numerics.ByteReciprocalLow);
                for (; i + 4 <= length; i += 4)
                {
                    TOperator.ConvertToProfile(
                        Load4(ref Unsafe.Add(ref s0, (uint)i)),
                        Load4(ref Unsafe.Add(ref s1, (uint)i)),
                        Load4(ref Unsafe.Add(ref s2, (uint)i)),
                        divisor,
                        high,
                        low,
                        profileSpace,
                        out Vector128<float> p0,
                        out Vector128<float> p1,
                        out Vector128<float> p2);

                    Vector128<float> w = hasAlpha
                        ? Vector128_.DivideByReciprocalParts(Vector128.ConvertToSingle(Load4(ref Unsafe.Add(ref a, (uint)i))), divisor, high, low)
                        : Vector128<float>.One;

                    SimdUtils.Interleave4(p0, p1, p2, w, ref Unsafe.Add(ref packed, (nuint)(uint)i * 4));
                }
            }

            // Finish a partial vector, or the whole row when hardware acceleration is unavailable.
            for (; i < length; i++)
            {
                TOperator.ConvertToProfile(
                    Unsafe.Add(ref s0, (uint)i),
                    Unsafe.Add(ref s1, (uint)i),
                    Unsafe.Add(ref s2, (uint)i),
                    byte.MaxValue,
                    profileSpace,
                    out float p0,
                    out float p1,
                    out float p2);

                destination[i] = new Vector4(p0, p1, p2, hasAlpha ? Unsafe.Add(ref a, (uint)i) / (float)byte.MaxValue : 1F);
            }

            // ICC transforms the profile components in place. W stays alpha.
            converter.Convert(destination);
        }

        /// <inheritdoc />
        public override void ConvertToRgb(ReadOnlySpan<Bgra32> source, ColorProfileConverter converter, Span<Vector4> destination)
        {
            // Each uint lane holds one BGRA pixel: B in bits 0..7, G in 8..15, R in 16..23 and A in 24..31.
            // The shifts and the mask give the native R, G, B components, and the operator gives the profile components.
            IccColorSpaceType profileSpace = converter.Options.SourceIccProfile!.Header.DataColorSpace;
            ref uint pixels = ref Unsafe.As<Bgra32, uint>(ref MemoryMarshal.GetReference(source));
            ref float packed = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(destination));
            int length = source.Length;
            int i = 0;

            if (Vector512.IsHardwareAccelerated)
            {
                Vector512<float> high = Vector512.Create(Numerics.ByteReciprocalHigh);
                Vector512<float> low = Vector512.Create(Numerics.ByteReciprocalLow);
                Vector512<uint> mask = Vector512.Create((uint)byte.MaxValue);
                for (; i + 16 <= length; i += 16)
                {
                    Vector512<uint> bgra = Vector512.LoadUnsafe(ref pixels, (nuint)(uint)i);
                    TOperator.ConvertToProfile(
                        ((bgra >> 16) & mask).AsInt32(),
                        ((bgra >> 8) & mask).AsInt32(),
                        (bgra & mask).AsInt32(),
                        high,
                        low,
                        profileSpace,
                        out Vector512<float> p0,
                        out Vector512<float> p1,
                        out Vector512<float> p2);

                    Vector512<float> w = Vector512_.DivideByReciprocalParts(Vector512.ConvertToSingle((bgra >> 24).AsInt32()), high, low);
                    SimdUtils.Interleave4(p0, p1, p2, w, ref Unsafe.Add(ref packed, (nuint)(uint)i * 4));
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                Vector256<float> divisor = Vector256.Create(Numerics.ByteMaximum);
                Vector256<float> high = Vector256.Create(Numerics.ByteReciprocalHigh);
                Vector256<float> low = Vector256.Create(Numerics.ByteReciprocalLow);
                Vector256<uint> mask = Vector256.Create((uint)byte.MaxValue);
                for (; i + 8 <= length; i += 8)
                {
                    Vector256<uint> bgra = Vector256.LoadUnsafe(ref pixels, (nuint)(uint)i);
                    TOperator.ConvertToProfile(
                        ((bgra >> 16) & mask).AsInt32(),
                        ((bgra >> 8) & mask).AsInt32(),
                        (bgra & mask).AsInt32(),
                        divisor,
                        high,
                        low,
                        profileSpace,
                        out Vector256<float> p0,
                        out Vector256<float> p1,
                        out Vector256<float> p2);

                    Vector256<float> w = Vector256_.DivideByReciprocalParts(Vector256.ConvertToSingle((bgra >> 24).AsInt32()), divisor, high, low);
                    SimdUtils.Interleave4(p0, p1, p2, w, ref Unsafe.Add(ref packed, (nuint)(uint)i * 4));
                }
            }

            if (Vector128.IsHardwareAccelerated)
            {
                Vector128<float> divisor = Vector128.Create(Numerics.ByteMaximum);
                Vector128<float> high = Vector128.Create(Numerics.ByteReciprocalHigh);
                Vector128<float> low = Vector128.Create(Numerics.ByteReciprocalLow);
                Vector128<uint> mask = Vector128.Create((uint)byte.MaxValue);
                for (; i + 4 <= length; i += 4)
                {
                    Vector128<uint> bgra = Vector128.LoadUnsafe(ref pixels, (nuint)(uint)i);
                    TOperator.ConvertToProfile(
                        ((bgra >> 16) & mask).AsInt32(),
                        ((bgra >> 8) & mask).AsInt32(),
                        (bgra & mask).AsInt32(),
                        divisor,
                        high,
                        low,
                        profileSpace,
                        out Vector128<float> p0,
                        out Vector128<float> p1,
                        out Vector128<float> p2);

                    Vector128<float> w = Vector128_.DivideByReciprocalParts(Vector128.ConvertToSingle((bgra >> 24).AsInt32()), divisor, high, low);
                    SimdUtils.Interleave4(p0, p1, p2, w, ref Unsafe.Add(ref packed, (nuint)(uint)i * 4));
                }
            }

            // Finish a partial vector, or the whole row when hardware acceleration is unavailable.
            for (; i < length; i++)
            {
                Bgra32 pixel = source[i];
                TOperator.ConvertToProfile(pixel.R, pixel.G, pixel.B, byte.MaxValue, profileSpace, out float p0, out float p1, out float p2);
                destination[i] = new Vector4(p0, p1, p2, pixel.A / (float)byte.MaxValue);
            }

            // ICC transforms the profile components in place. W stays alpha.
            converter.Convert(destination);
        }
    }
}
