// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Decoder;

/// <summary>
/// Reconstructs embedded ICC bytes from JPEG XL's entropy-coded prediction commands.
/// </summary>
/// <remarks>
/// Scratch storage uses the decoder allocator. The final array belongs to the shared ICC profile.
/// </remarks>
internal static class JxlIccReader
{
    /// <summary>
    /// The fixed ICC header length, in bytes.
    /// </summary>
    private const int HeaderSize = JxlIccPrediction.HeaderSize;

    // libjxl rejects a prediction stream more than 65536 bytes larger than its reconstructed profile, so this decoder rejects it too.
    // Combine that bound with the shared profile-size limit before allocating scratch.

    /// <summary>
    /// The largest number of bytes by which the prediction stream can be larger than the reconstructed profile.
    /// </summary>
    private const int MaximumPredictionOverhead = 65536;

    // JPEG XL's prediction dictionary includes kXYZ and gbd keywords even though the shared ICC enums do not name them.

    /// <summary>
    /// The signature of the kXYZ tag type.
    /// </summary>
    private const uint BlackMatrixColumnSignature = 0x6B58595A;

    /// <summary>
    /// The signature of the gbd tag type.
    /// </summary>
    private const uint GamutBoundaryDescriptionSignature = 0x67626420;

    /// <summary>
    /// The number of entropy-decoded bytes between two bounds checks. It is a power of two, so a mask selects each check.
    /// </summary>
    private const int CheckpointInterval = 1024;

    /// <summary>
    /// The error for a command or a literal range that passes the end of its prediction stream.
    /// </summary>
    private const string StreamExceeded = "The JPEG XL ICC command exceeds its prediction stream.";

    /// <summary>
    /// The error for a base-128 integer that is wider than 64 bits, has no terminator, or passes the end of its stream.
    /// </summary>
    private const string InvalidInteger = "The JPEG XL ICC integer is invalid.";

    /// <summary>
    /// Reads and reconstructs one embedded profile without changing its sample tables or numeric precision.
    /// </summary>
    /// <param name="reader">The bit reader positioned at the compressed profile length.</param>
    /// <param name="allocator">The decoder's scratch allocator.</param>
    /// <param name="handling">The policy for prediction errors after the complete entropy stream has been validated.</param>
    /// <param name="cancellationToken">The token checked before and after entropy expansion and between reconstruction commands.</param>
    /// <returns>The shared profile owning the reconstructed bytes, or null when an optional prediction error is ignored.</returns>
    public static IccProfile? Read(
        ref JxlBitReader reader, MemoryAllocator allocator, SegmentIntegrityHandling handling, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ulong size = reader.ReadU64();
        if (size > IccProfile.MaxProfileSize + MaximumPredictionOverhead || size < 2)
        {
            throw new InvalidImageContentException("The JPEG XL encoded ICC length is invalid.");
        }

        using JxlEntropyDecoder codes = JxlEntropyDecoder.Read(ref reader, allocator, JxlConstants.IccContextCount, true);
        JxlEntropyDecoder.Reader symbols = codes.CreateReader(ref reader);

        // The declared prediction length is bounded above before renting. Retain the bytes as LZ77 history
        // until entropy decoding finishes. A malformed prediction preamble must not abandon that stream halfway through.
        using IMemoryOwner<byte> storage = allocator.Allocate<byte>((int)size);
        Span<byte> encoded = storage.Memory.Span;
        for (int i = 0; i < encoded.Length; i++)
        {
            // Reads past the end return zeros. The loop stops at the first checkpoint after an overread.
            // Thus a truncated stream does not decode the complete declared size from zeros.
            if ((i & (CheckpointInterval - 1)) == 0 && !reader.AllReadsWithinBounds)
            {
                break;
            }

            // The first 129 bytes use context zero. Later contexts classify the two preceding bytes;
            // the stored output also supplies LZ77 history, without an additional one-megavalue buffer.
            int context = i <= HeaderSize ? 0 : 1 + ByteKind1(encoded[i - 1]) + (8 * ByteKind2(encoded[i - 2]));
            encoded[i] = symbols.ReadByte(ref reader, context, encoded[..i]);
        }

        // A truncated ICC stream is a truncated image header, not a damaged optional profile. It throws in each mode.
        if (!reader.AllReadsWithinBounds)
        {
            throw new InvalidImageContentException("The JPEG XL ICC stream is truncated.");
        }

        symbols.CheckFinalState();
        cancellationToken.ThrowIfCancellationRequested();

        // At this point, the next header field is reachable without the predicted ICC contents. The method checks the sizes before it allocates the final
        // profile. The entropy errors above stay fatal in each mode. The prediction checks below return their error to this one report site, which applies the
        // ancillary policy. The header permits that policy only for the suggested output profile of XYB. A required native component profile uses Strict, also
        // if the mode ignores other ancillary metadata errors.
        ReadOnlySpan<byte> preamble = encoded;
        string? error;
        byte[] profile = [];
        if (!TryReadVarUInt(ref preamble, out ulong outputLength) || !TryReadVarUInt(ref preamble, out ulong commandLength))
        {
            error = InvalidInteger;
        }
        else if (outputLength < HeaderSize || outputLength >= IccProfile.MaxProfileSize
            || commandLength > size - (uint)(encoded.Length - preamble.Length) || outputLength + MaximumPredictionOverhead < size)
        {
            error = "The JPEG XL ICC prediction preamble is invalid.";
        }
        else
        {
            error = Reconstruct(encoded, (int)outputLength, (int)commandLength, encoded.Length - preamble.Length, out profile, cancellationToken);
        }

        if (error is not null)
        {
            handling.ThrowOrIgnoreAncillaryError(error);
            return null;
        }

        try
        {
            return IccReader.ToProfile(profile, handling.IgnoresAncillaryErrors());
        }
        catch (InvalidIccProfileException ex)
        {
            // The shared ICC parser reports an invalid profile with this exception. This typed catch is the boundary to that parser.
            handling.ThrowOrIgnoreAncillaryError("Invalid JPEG XL ICC profile.", ex);
            return null;
        }
    }

    /// <summary>
    /// Reconstructs the profile into one final array. The prediction and the byte shuffles write directly to that array.
    /// </summary>
    /// <param name="encoded">The complete entropy-decoded prediction stream.</param>
    /// <param name="outputLength">The checked profile size.</param>
    /// <param name="commandLength">The checked command-stream size.</param>
    /// <param name="preambleSize">The number of bytes that the two size fields use.</param>
    /// <param name="profile">The owned profile bytes. Use them only if the method returns null.</param>
    /// <param name="cancellationToken">The token that the method checks between complete reconstruction commands.</param>
    /// <returns>Null for a valid prediction stream, or the error message for the one ancillary report site.</returns>
    private static string? Reconstruct(
        ReadOnlySpan<byte> encoded, int outputLength, int commandLength, int preambleSize, out byte[] profile, CancellationToken cancellationToken)
    {
        ReadOnlySpan<byte> commands = encoded.Slice(preambleSize, commandLength);
        ReadOnlySpan<byte> data = encoded[(preambleSize + commandLength)..];
        profile = new byte[outputLength];
        Span<byte> output = profile;
        if (!TryTake(ref data, HeaderSize, out ReadOnlySpan<byte> headerData))
        {
            return StreamExceeded;
        }

        // Predict common ICC header bytes in file order. Some predictions depend on earlier reconstructed
        // bytes, such as the platform signature. Residual addition is modulo 256 for each byte independently.
        for (int i = 0; i < HeaderSize; i++)
        {
            byte prediction = JxlIccPrediction.GetHeaderPrediction(output, outputLength, i);
            output[i] = (byte)(prediction + headerData[i]);
        }

        int written = HeaderSize;
        if (written < output.Length)
        {
            string? tagError = ReadTags(ref commands, ref data, output, ref written, cancellationToken);
            if (tagError is not null)
            {
                return tagError;
            }
        }

        ReadOnlySpan<uint> types =
        [
            (uint)IccTypeSignature.Xyz, (uint)IccTypeSignature.TextDescription, (uint)IccTypeSignature.Text,
            (uint)IccTypeSignature.MultiLocalizedUnicode, (uint)IccTypeSignature.ParametricCurve, (uint)IccTypeSignature.Curve,
            (uint)IccTypeSignature.S15Fixed16Array, GamutBoundaryDescriptionSignature
        ];

        while (!commands.IsEmpty)
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte command = commands[0];
            commands = commands[1..];
            if (command is >= 1 and <= 4)
            {
                // Insert and shuffle commands have no predictor. Predict commands additionally encode
                // integer width, finite-difference order and optional byte stride in their flags.
                int width = command == 2 ? 2 : command == 3 ? 4 : 1;
                int order = -1;
                int stride = width;
                if (command == 4)
                {
                    if (!TryTake(ref commands, 1, out ReadOnlySpan<byte> flagBytes))
                    {
                        return StreamExceeded;
                    }

                    byte flags = flagBytes[0];
                    width = (flags & 3) + 1;
                    order = (flags >> 2) & 3;
                    ulong encodedStride = (uint)width;
                    if ((flags & 16) != 0 && !TryReadVarUInt(ref commands, out encodedStride))
                    {
                        return InvalidInteger;
                    }

                    if (width == 3 || order == 3 || encodedStride < (uint)width || encodedStride > (uint)((written - 1) / 4))
                    {
                        return "The JPEG XL ICC predictor parameters are invalid.";
                    }

                    stride = (int)encodedStride;
                }

                if (!TryReadVarUInt(ref commands, out ulong count))
                {
                    return InvalidInteger;
                }

                if (count > (ulong)(output.Length - written))
                {
                    return "The JPEG XL ICC command exceeds the declared profile size.";
                }

                Span<byte> destination = output.Slice(written, (int)count);
                if (!TryTake(ref data, (int)count, out ReadOnlySpan<byte> residuals))
                {
                    return StreamExceeded;
                }

                // Restore residual byte order directly in the final profile array. Prediction then reads
                // earlier reconstructed samples from that same array; no intermediate shuffle buffer is needed.
                Unshuffle(residuals, destination, width);
                if (order >= 0)
                {
                    ApplyPrediction(output, written, (int)count, width, stride, order);
                }

                written += (int)count;
            }
            else if (command == 10 || command is >= 16 and < 24)
            {
                int count = command == 10 ? 20 : 8;
                if (count > output.Length - written)
                {
                    return "The JPEG XL ICC type command exceeds the profile size.";
                }

                uint signature = command == 10 ? (uint)IccTypeSignature.Xyz : types[command - 16];
                BinaryPrimitives.WriteUInt32BigEndian(output[written..], signature);
                output.Slice(written + 4, 4).Clear();
                if (command == 10)
                {
                    if (!TryTake(ref data, 12, out ReadOnlySpan<byte> xyz))
                    {
                        return StreamExceeded;
                    }

                    xyz.CopyTo(output[(written + 8)..]);
                }

                written += count;
            }
            else
            {
                return "The JPEG XL ICC prediction command is invalid.";
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (written != output.Length || !data.IsEmpty)
        {
            return "The JPEG XL ICC prediction stream does not match its declared size.";
        }

        return null;
    }

    /// <summary>
    /// Reconstructs the ICC tag directory, with the commands that describe all three matrix or curve tags at one time.
    /// </summary>
    /// <param name="commands">The remaining command bytes.</param>
    /// <param name="data">The remaining literal bytes.</param>
    /// <param name="output">The complete destination profile.</param>
    /// <param name="written">The current output position.</param>
    /// <param name="cancellationToken">The token that the method checks before it expands each tag command.</param>
    /// <returns>Null for a valid tag directory, or the error message for the one ancillary report site.</returns>
    private static string? ReadTags(
        ref ReadOnlySpan<byte> commands, ref ReadOnlySpan<byte> data, Span<byte> output, ref int written, CancellationToken cancellationToken)
    {
        if (!TryReadVarUInt(ref commands, out ulong count))
        {
            return InvalidInteger;
        }

        if (count == 0)
        {
            // Zero omits directory prediction. Later insert commands then reconstruct those bytes literally.
            return null;
        }

        count--;
        if (count > (ulong)((output.Length - HeaderSize) / 12) || output.Length - written < 4)
        {
            return "The JPEG XL ICC tag directory exceeds the profile size.";
        }

        BinaryPrimitives.WriteUInt32BigEndian(output[written..], (uint)count);
        written += 4;

        // The prediction dictionary starts its previous-offset state at 128 + 12 * tagCount.
        // This is its specified predictor base, not a claim that the actual ICC directory ends at that byte.
        ulong previousOffset = HeaderSize + (count * 12);
        ulong previousSize = 0;
        ReadOnlySpan<uint> tags =
        [
            (uint)IccProfileTag.Copyright, (uint)IccProfileTag.MediaWhitePoint, (uint)IccProfileTag.MediaBlackPoint,
            (uint)IccProfileTag.RedMatrixColumn, (uint)IccProfileTag.GreenMatrixColumn, (uint)IccProfileTag.BlueMatrixColumn,
            BlackMatrixColumnSignature, (uint)IccProfileTag.RedTrc, (uint)IccProfileTag.GreenTrc, (uint)IccProfileTag.BlueTrc,
            (uint)IccProfileTag.GrayTrc, (uint)IccProfileTag.ChromaticAdaptation, (uint)IccProfileTag.ProfileDescription,
            (uint)IccProfileTag.Chromaticity, (uint)IccProfileTag.DeviceManufacturerDescription,
            (uint)IccProfileTag.DeviceModelDescription, (uint)IccProfileTag.Luminance
        ];

        while (!commands.IsEmpty)
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte command = commands[0];
            commands = commands[1..];
            int code = command & 63;
            if (code == 0)
            {
                break;
            }

            if (code >= tags.Length + 4)
            {
                return "The JPEG XL ICC tag command is invalid.";
            }

            uint tag;
            if (code == 1)
            {
                if (!TryTake(ref data, 4, out ReadOnlySpan<byte> tagBytes))
                {
                    return StreamExceeded;
                }

                tag = BinaryPrimitives.ReadUInt32BigEndian(tagBytes);
            }
            else
            {
                tag = code switch
                {
                    2 => (uint)IccProfileTag.RedTrc,
                    3 => (uint)IccProfileTag.RedMatrixColumn,
                    _ => tags[code - 4]
                };
            }

            ulong offset = previousOffset + previousSize;
            if ((command & 64) != 0 && !TryReadVarUInt(ref commands, out offset))
            {
                return InvalidInteger;
            }

            bool xyz = tag is (uint)IccProfileTag.RedMatrixColumn or (uint)IccProfileTag.GreenMatrixColumn or (uint)IccProfileTag.BlueMatrixColumn
                or BlackMatrixColumnSignature or (uint)IccProfileTag.MediaWhitePoint or (uint)IccProfileTag.MediaBlackPoint or (uint)IccProfileTag.Luminance;

            ulong size = xyz ? 20UL : previousSize;
            if ((command & 128) != 0 && !TryReadVarUInt(ref commands, out size))
            {
                return InvalidInteger;
            }

            int entries = code is 2 or 3 ? 3 : 1;
            if (offset > uint.MaxValue || size > uint.MaxValue || (code == 3 && size > (uint.MaxValue - offset) / 2)
                || (12 * entries) > output.Length - written)
            {
                return "The JPEG XL ICC tag entry is out of range.";
            }

            WriteTag(output.Slice(written, 12), tag, (uint)offset, (uint)size);
            written += 12;
            if (entries == 3)
            {
                // The compact TRC command shares one payload among R/G/B tags. The XYZ command instead
                // describes three consecutive equally sized payloads. Both expand into ordinary ICC entries.
                uint green = code == 2 ? (uint)IccProfileTag.GreenTrc : (uint)IccProfileTag.GreenMatrixColumn;
                uint blue = code == 2 ? (uint)IccProfileTag.BlueTrc : (uint)IccProfileTag.BlueMatrixColumn;
                WriteTag(output.Slice(written, 12), green, (uint)(offset + (code == 3 ? size : 0)), (uint)size);
                WriteTag(output.Slice(written + 12, 12), blue, (uint)(offset + (code == 3 ? 2 * size : 0)), (uint)size);
                written += 24;
            }

            previousOffset = offset;
            previousSize = size;
        }

        return null;
    }

    /// <summary>
    /// Writes one big-endian ICC directory entry through the shared byte primitives.
    /// </summary>
    /// <param name="entry">The twelve-byte destination.</param>
    /// <param name="tag">The ICC tag signature.</param>
    /// <param name="offset">The tag's absolute byte offset.</param>
    /// <param name="size">The tag's byte length.</param>
    private static void WriteTag(Span<byte> entry, uint tag, uint offset, uint size)
    {
        BinaryPrimitives.WriteUInt32BigEndian(entry, tag);
        BinaryPrimitives.WriteUInt32BigEndian(entry[4..], offset);
        BinaryPrimitives.WriteUInt32BigEndian(entry[8..], size);
    }

    /// <summary>
    /// Restores byte order from the codec's planar predictor layout, including incomplete final columns.
    /// </summary>
    /// <param name="source">The residual byte planes.</param>
    /// <param name="destination">The interleaved residuals.</param>
    /// <param name="width">One, two or four bytes per predicted integer.</param>
    private static void Unshuffle(ReadOnlySpan<byte> source, Span<byte> destination, int width)
    {
        if (width == 1)
        {
            source.CopyTo(destination);
            return;
        }

        int height = (source.Length + width - 1) / width;
        int completeColumns = Math.Max(0, source.Length - ((width - 1) * height));
        int column = 0;
        ref byte first = ref MemoryMarshal.GetReference(source);
        ref byte output = ref MemoryMarshal.GetReference(destination);

        // Residual bytes arrive as width planes with a height-byte stride; final planes can be short or absent.
        // A SIMD block reads the same columns from every plane, then interleaves two or four bytes per output sample.
        // Unaligned loads are valid. CompleteColumns prevents every width from reading past a short final plane.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint blocks = (completeColumns - column).Vector512Count<byte>();
            for (nuint block = 0; block < blocks; block++, column += Vector512<byte>.Count)
            {
                Vector512<byte> x = Vector512.LoadUnsafe(ref first, (uint)column);
                Vector512<byte> y = Vector512.LoadUnsafe(ref first, (uint)(column + height));
                if (width == 2)
                {
                    SimdUtils.Interleave2(x, y, ref Unsafe.Add(ref output, column * width));
                }
                else
                {
                    Vector512<byte> z = Vector512.LoadUnsafe(ref first, (uint)(column + (2 * height)));
                    Vector512<byte> w = Vector512.LoadUnsafe(ref first, (uint)(column + (3 * height)));
                    SimdUtils.Interleave4(x, y, z, w, ref Unsafe.Add(ref output, column * width));
                }
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint blocks = (completeColumns - column).Vector256Count<byte>();
            for (nuint block = 0; block < blocks; block++, column += Vector256<byte>.Count)
            {
                Vector256<byte> x = Vector256.LoadUnsafe(ref first, (uint)column);
                Vector256<byte> y = Vector256.LoadUnsafe(ref first, (uint)(column + height));
                if (width == 2)
                {
                    SimdUtils.Interleave2(x, y, ref Unsafe.Add(ref output, column * width));
                }
                else
                {
                    Vector256<byte> z = Vector256.LoadUnsafe(ref first, (uint)(column + (2 * height)));
                    Vector256<byte> w = Vector256.LoadUnsafe(ref first, (uint)(column + (3 * height)));
                    SimdUtils.Interleave4(x, y, z, w, ref Unsafe.Add(ref output, column * width));
                }
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint blocks = (completeColumns - column).Vector128Count<byte>();
            for (nuint block = 0; block < blocks; block++, column += Vector128<byte>.Count)
            {
                Vector128<byte> x = Vector128.LoadUnsafe(ref first, (uint)column);
                Vector128<byte> y = Vector128.LoadUnsafe(ref first, (uint)(column + height));
                if (width == 2)
                {
                    SimdUtils.Interleave2(x, y, ref Unsafe.Add(ref output, column * width));
                }
                else
                {
                    Vector128<byte> z = Vector128.LoadUnsafe(ref first, (uint)(column + (2 * height)));
                    Vector128<byte> w = Vector128.LoadUnsafe(ref first, (uint)(column + (3 * height)));
                    SimdUtils.Interleave4(x, y, z, w, ref Unsafe.Add(ref output, column * width));
                }
            }
        }

        // Only complete columns enter SIMD. The format permits incomplete final columns, including
        // a command shorter than one four-byte sample. Continue its exact row-stride permutation here.
        int start = column;
        int index = column;
        for (int i = column * width; i < destination.Length; i++)
        {
            destination[i] = source[index];
            index += height;
            if (index >= source.Length)
            {
                index = ++start;
            }
        }
    }

    /// <summary>
    /// Adds first-, second- or third-sample finite-difference predictions modulo the encoded integer width.
    /// </summary>
    /// <param name="output">The complete output, including earlier reconstructed samples.</param>
    /// <param name="start">The beginning of this command's residuals.</param>
    /// <param name="count">The residual byte count.</param>
    /// <param name="width">The integer byte width.</param>
    /// <param name="stride">The byte distance between predicted samples.</param>
    /// <param name="order">Zero for the preceding value, one for linear prediction, or two for quadratic prediction.</param>
    private static void ApplyPrediction(Span<byte> output, int start, int count, int width, int stride, int order)
    {
        // Width and stride are fixed for this command. Their parser check reserves at least four prior
        // strides, so all three history reads below remain valid even for a partial final integer.
        for (int i = 0; i < count; i += width)
        {
            int position = start + i;
            uint first = ReadPredictionSample(output, position - stride, width);
            uint second = ReadPredictionSample(output, position - (2 * stride), width);
            uint third = ReadPredictionSample(output, position - (3 * stride), width);
            uint prediction = order switch
            {
                0 => first,
                1 => (2 * first) - second,
                _ => (3 * first) - (3 * second) + third
            };

            // Prediction works on big-endian integers, but residual addition works on individual bytes.
            // A carry from one residual byte must not change the next byte's predicted value.
            int bytes = Math.Min(width, count - i);
            for (int j = 0; j < bytes; j++)
            {
                int shift = (width - j - 1) * 8;
                output[position + j] = (byte)(output[position + j] + (byte)(prediction >> shift));
            }
        }
    }

    /// <summary>
    /// Reads one prior big-endian predictor sample. The command parser validates its stride and available history.
    /// </summary>
    /// <param name="output">The reconstructed profile.</param>
    /// <param name="position">The sample offset.</param>
    /// <param name="width">The integer byte width.</param>
    /// <returns>The unsigned sample value.</returns>
    private static uint ReadPredictionSample(ReadOnlySpan<byte> output, int position, int width) => width switch
    {
        1 => output[position],
        2 => BinaryPrimitives.ReadUInt16BigEndian(output[position..]),
        _ => BinaryPrimitives.ReadUInt32BigEndian(output[position..])
    };

    /// <summary>
    /// Reads one base-128 unsigned integer with an exact ten-byte limit.
    /// </summary>
    /// <param name="source">The remaining command or preamble bytes.</param>
    /// <param name="value">The decoded value.</param>
    /// <returns>
    /// Whether the integer is valid. False means that the integer is wider than 64 bits, has no terminator in ten bytes, or passes the end of its stream.
    /// </returns>
    private static bool TryReadVarUInt(ref ReadOnlySpan<byte> source, out ulong value)
    {
        value = 0;
        for (int i = 0; i < 10 && i < source.Length; i++)
        {
            byte next = source[i];
            if (i == 9 && next > 1)
            {
                return false;
            }

            value |= (ulong)(next & 127) << (i * 7);
            if ((next & 128) == 0)
            {
                source = source[(i + 1)..];
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Takes a bounded range from one prediction stream and moves the stream past that range. The method does not copy the bytes.
    /// </summary>
    /// <param name="source">The remaining bytes.</param>
    /// <param name="count">The nonnegative requested length.</param>
    /// <param name="result">The borrowed range, or an empty range if the stream is too short.</param>
    /// <returns>Whether the stream holds the complete range.</returns>
    private static bool TryTake(ref ReadOnlySpan<byte> source, int count, out ReadOnlySpan<byte> result)
    {
        if (count > source.Length)
        {
            result = [];
            return false;
        }

        result = source[..count];
        source = source[count..];
        return true;
    }

    /// <summary>
    /// Classifies the immediately preceding prediction byte into one of eight entropy contexts.
    /// </summary>
    /// <param name="value">The preceding byte.</param>
    /// <returns>The first context contribution.</returns>
    private static int ByteKind1(byte value) => value switch
    {
        >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z' => 0,
        >= (byte)'0' and <= (byte)'9' or (byte)'.' or (byte)',' => 1,
        0 => 2,
        1 => 3,
        < 16 => 4,
        255 => 6,
        > 240 => 5,
        _ => 7
    };

    /// <summary>
    /// Classifies the second preceding prediction byte into one of five entropy contexts.
    /// </summary>
    /// <param name="value">The second preceding byte.</param>
    /// <returns>The second context contribution.</returns>
    private static int ByteKind2(byte value) => value switch
    {
        >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z' => 0,
        >= (byte)'0' and <= (byte)'9' or (byte)'.' or (byte)',' => 1,
        < 16 => 2,
        > 240 => 3,
        _ => 4
    };
}
