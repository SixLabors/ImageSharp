// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Tiff.Utils;

/// <summary>
/// Helper methods for TIFF decoding.
/// </summary>
internal static class TiffUtilities
{
    private static readonly Vector128<byte> Reverse16BitByteIndices = Vector128.Create((byte)1, 0, 3, 2, 5, 4, 7, 6, 9, 8, 11, 10, 13, 12, 15, 14);

    /// <summary>
    /// Decodes the planar RGB ColorMap values for an indexed TIFF frame.
    /// </summary>
    /// <typeparam name="TPixel">The destination pixel format used when applying the ICC profile.</typeparam>
    /// <param name="colorMap">The encoded ColorMap tag values.</param>
    /// <param name="bitsPerSample">The frame's index sample layout.</param>
    /// <param name="profile">The source ICC profile, if present.</param>
    /// <param name="configuration">The caller's configuration for stored samples.</param>
    /// <returns>The decoded colors in index order, converted to sRGB when an applicable profile is present.</returns>
    public static Color[] DecodeColorMap<TPixel>(ushort[] colorMap, TiffBitsPerSample bitsPerSample, IccProfile? profile, Configuration configuration)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        int indexBits = bitsPerSample.Channel0;
        if (indexBits is < 1 or > 16)
        {
            TiffThrowHelper.ThrowNotSupported("The TIFF palette index depth is not supported.");
        }

        int colorCount = 1 << indexBits;
        if (colorMap.Length < 3 * colorCount)
        {
            throw TiffThrowHelper.ThrowInvalidImageContentException("The TIFF ColorMap is shorter than the declared index depth.");
        }

        // TIFF stores red, green, and blue in three planes of 16-bit entries.
        // For libtiff compatibility, treat the ColorMap as eight-bit when every entry is at most 255.
        // Multiplying each entry by 257 maps its 0..255 range across the full 0..65535 range.
        bool legacy8Bit = !colorMap.AsSpan().ContainsAnyExceptInRange((ushort)0, (ushort)255);
        Color[] colors = new Color[colorCount];

        for (int i = 0; i < colorCount; i++)
        {
            ushort r = colorMap[i];
            ushort g = colorMap[colorCount + i];
            ushort b = colorMap[(colorCount * 2) + i];

            Rgb48 source = legacy8Bit
                ? new Rgb48((ushort)(r * 257), (ushort)(g * 257), (ushort)(b * 257))
                : new Rgb48(r, g, b);

            colors[i] = Color.FromPixel(source);
        }

        if (IccProfile.TryGetIccProfileForColorConversion(profile, out IccProfile? convertibleProfile))
        {
            ColorProfileConverter? converter = ColorProfileConverter.CreateForDecoding(convertibleProfile, configuration.MemoryAllocator, false);
            converter?.Convert<TPixel>(configuration, colors);
        }

        return colors;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort ConvertToUShortBigEndian(ReadOnlySpan<byte> buffer) => BinaryPrimitives.ReadUInt16BigEndian(buffer);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort ConvertToUShortLittleEndian(ReadOnlySpan<byte> buffer) => BinaryPrimitives.ReadUInt16LittleEndian(buffer);

    /// <summary>
    /// Copies TIFF sixteen-bit samples into native-endian storage, optionally inverting white-is-zero samples.
    /// </summary>
    /// <param name="source">The encoded sample bytes.</param>
    /// <param name="destination">The decoded sample values.</param>
    /// <param name="bigEndian">Whether the encoded samples use big-endian byte order.</param>
    /// <param name="invert">Whether to complement the decoded samples.</param>
    // Callers with a fixed byte order and no inversion need only the row copy or swap.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void CopyUShorts(ReadOnlySpan<byte> source, Span<ushort> destination, bool bigEndian, bool invert)
    {
        bool reverse = bigEndian == BitConverter.IsLittleEndian;
        ReadOnlySpan<ushort> samples = MemoryMarshal.Cast<byte, ushort>(source)[..destination.Length];
        if (!invert)
        {
            // The runtime can copy or swap a complete row when no values need inversion.
            if (reverse)
            {
                BinaryPrimitives.ReverseEndianness(samples, destination);
            }
            else
            {
                samples.CopyTo(destination);
            }

            return;
        }

        // WhiteIsZero requires 65535 minus each sample. The complement gives this value for a 16-bit word.
        // The index counts samples. The source offset counts bytes, so each load starts at twice the index.
        ref byte sourceRef = ref MemoryMarshal.GetReference(source);
        ref ushort destinationRef = ref MemoryMarshal.GetReference(destination);
        int i = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            nuint groups = samples.Vector512Count();
            for (nuint group = 0; group < groups; group++, i += Vector512<ushort>.Count)
            {
                Vector512<byte> bytes = Vector512.LoadUnsafe(ref sourceRef, (nuint)(i * sizeof(ushort)));

                // Each adjacent byte pair is one sample. The per-lane shuffle uses the same pair-swap mask in each lane.
                if (reverse)
                {
                    bytes = Vector512_.ShufflePerLane(bytes, Reverse16BitByteIndices);
                }

                (~bytes.AsUInt16()).StoreUnsafe(ref destinationRef, (nuint)i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint groups = samples[i..].Vector256Count();
            for (nuint group = 0; group < groups; group++, i += Vector256<ushort>.Count)
            {
                Vector256<byte> bytes = Vector256.LoadUnsafe(ref sourceRef, (nuint)(i * sizeof(ushort)));

                // A pair never crosses a 128-bit lane, so both halves use the same local byte indices.
                if (reverse)
                {
                    bytes = Vector256_.ShufflePerLane(bytes, Reverse16BitByteIndices);
                }

                (~bytes.AsUInt16()).StoreUnsafe(ref destinationRef, (nuint)i);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            // Each narrower loop starts at the first sample that the wider loops did not consume.
            nuint groups = samples[i..].Vector128Count();
            for (nuint group = 0; group < groups; group++, i += Vector128<ushort>.Count)
            {
                Vector128<byte> bytes = Vector128.LoadUnsafe(ref sourceRef, (nuint)(i * 2));

                // Each pair of bytes belongs to one 16-bit sample.
                if (reverse)
                {
                    bytes = Vector128.ShuffleNative(bytes, Reverse16BitByteIndices);
                }

                (~bytes.AsUInt16()).StoreUnsafe(ref destinationRef, (nuint)i);
            }
        }

        // The scalar loop uses the same byte order and complement for the last samples or for the entire row without SIMD.
        for (; i < destination.Length; i++)
        {
            ushort value = samples[i];
            destination[i] = (ushort)~(reverse ? BinaryPrimitives.ReverseEndianness(value) : value);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ConvertToUIntBigEndian(ReadOnlySpan<byte> buffer) => BinaryPrimitives.ReadUInt32BigEndian(buffer);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ConvertToUIntLittleEndian(ReadOnlySpan<byte> buffer) => BinaryPrimitives.ReadUInt32LittleEndian(buffer);

    /// <summary>
    /// Reads one big-endian 24-bit sample using exactly its three encoded bytes.
    /// </summary>
    /// <param name="buffer">The three encoded bytes.</param>
    /// <returns>The unsigned 24-bit sample.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ConvertToUInt24BigEndian(ReadOnlySpan<byte> buffer) =>

        // A strip can end after this sample; three byte reads avoid a fourth padding byte.
        ((uint)buffer[0] << 16) | ((uint)buffer[1] << 8) | buffer[2];

    /// <summary>
    /// Reads one little-endian 24-bit sample using exactly its three encoded bytes.
    /// </summary>
    /// <param name="buffer">The three encoded bytes.</param>
    /// <returns>The unsigned 24-bit sample.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ConvertToUInt24LittleEndian(ReadOnlySpan<byte> buffer) =>

        // Assemble the stored bytes directly so the last sample needs no padding byte.
        buffer[0] | ((uint)buffer[1] << 8) | ((uint)buffer[2] << 16);

    /// <summary>
    /// Finds the padding needed to round 'valueToRoundUp' to the next integer multiple of subSampling value.
    /// </summary>
    /// <param name="valueToRoundUp">The width or height to round up.</param>
    /// <param name="subSampling">The sub sampling.</param>
    /// <returns>The padding.</returns>
    public static int PaddingToNextInteger(int valueToRoundUp, int subSampling)
    {
        if (valueToRoundUp % subSampling == 0)
        {
            return 0;
        }

        return subSampling - (valueToRoundUp % subSampling);
    }
}
