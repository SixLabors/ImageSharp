// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers.Binary;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;

/// <summary>
/// Provides the ICC prediction rules shared by JPEG XL encoding and decoding (ISO/IEC 18181-1, ICC profile coding).
/// </summary>
/// <remarks>
/// The ICC stream is a size, a command length, the commands and the data. The commands describe the tag directory and the tag
/// contents. They tell the decoder where to insert literal bytes, which type signatures to restore, and where to undo byte shuffles
/// and integer prediction. The encoder makes the same commands from a profile.
/// </remarks>
internal static class JxlIccPrediction
{
    /// <summary>
    /// The fixed ICC header length, in bytes.
    /// </summary>
    public const int HeaderSize = 128;

    /// <summary>
    /// The signature of the kXYZ tag. The shared ICC enums do not name it, but the tag list of the format includes it.
    /// </summary>
    public const uint BlackMatrixColumnSignature = 0x6B58595A;

    /// <summary>
    /// The signature of the gbd tag type. The shared ICC enums do not name it, but the type list of the format includes it.
    /// </summary>
    public const uint GamutBoundaryDescriptionSignature = 0x67626420;

    /// <summary>
    /// The content command that inserts literal bytes.
    /// </summary>
    public const byte InsertCommand = 1;

    /// <summary>
    /// The content command that inserts bytes stored as two byte planes.
    /// </summary>
    public const byte Shuffle2Command = 2;

    /// <summary>
    /// The content command that inserts bytes stored as four byte planes.
    /// </summary>
    public const byte Shuffle4Command = 3;

    /// <summary>
    /// The content command that inserts predicted integers. A flags byte gives the width, the order and the stride flag.
    /// </summary>
    public const byte PredictCommand = 4;

    /// <summary>
    /// The content command that restores an XYZ type header and inserts its 12 data bytes.
    /// </summary>
    public const byte XyzCommand = 10;

    /// <summary>
    /// The first content command that restores a type header from <see cref="TypeSignatures"/>.
    /// </summary>
    public const byte TypeStartCommand = 16;

    /// <summary>
    /// The tag command for a tag signature that the data stores.
    /// </summary>
    public const byte UnknownTagCode = 1;

    /// <summary>
    /// The tag command for the rTRC, gTRC and bTRC entries that share one curve.
    /// </summary>
    public const byte TrcTagCode = 2;

    /// <summary>
    /// The tag command for the rXYZ, gXYZ and bXYZ entries of three consecutive 20-byte values.
    /// </summary>
    public const byte XyzTagCode = 3;

    /// <summary>
    /// The first tag command that names a tag from <see cref="TagSignatures"/>.
    /// </summary>
    public const byte TagStringCode = 4;

    /// <summary>
    /// The tag command flag that tells that the command stores the tag offset.
    /// </summary>
    public const byte OffsetFlag = 64;

    /// <summary>
    /// The tag command flag that tells that the command stores the tag size.
    /// </summary>
    public const byte SizeFlag = 128;

    /// <summary>
    /// The tag size limit of the encoder rules. A tag that is not smaller is not a real tag, so its content is not predicted.
    /// </summary>
    private const long TagSizeLimit = uint.MaxValue >> 2;

    /// <summary>
    /// The limit of the byte count of a predicted curve or color lookup table in the encoder rules. A larger count is not a real
    /// table, so its bytes are not predicted.
    /// </summary>
    private const int PredictionCountLimit = 1 << 28;

    /// <summary>
    /// The signature of the vcgt tag type. The shared ICC enums do not name it.
    /// </summary>
    private const uint VideoCardGammaSignature = 0x76636774;

    /// <summary>
    /// The largest number of content commands that one step of the encoder writes after its literal insert. A curve in an A-to-B
    /// or B-to-A tag writes 7 bytes: the command, the flags and a 5-byte count. The color lookup table in the same step writes
    /// 12 bytes: the command, the flags, a 5-byte stride and a 5-byte count. Each other step writes fewer bytes.
    /// </summary>
    private const int MaximumStepCommandLength = 19;

    /// <summary>
    /// Gets the tag signatures of the tag commands from <see cref="TagStringCode"/>, in command order.
    /// </summary>
    public static ReadOnlySpan<uint> TagSignatures =>
    [
        (uint)IccProfileTag.Copyright, (uint)IccProfileTag.MediaWhitePoint, (uint)IccProfileTag.MediaBlackPoint,
        (uint)IccProfileTag.RedMatrixColumn, (uint)IccProfileTag.GreenMatrixColumn, (uint)IccProfileTag.BlueMatrixColumn,
        BlackMatrixColumnSignature, (uint)IccProfileTag.RedTrc, (uint)IccProfileTag.GreenTrc, (uint)IccProfileTag.BlueTrc,
        (uint)IccProfileTag.GrayTrc, (uint)IccProfileTag.ChromaticAdaptation, (uint)IccProfileTag.ProfileDescription,
        (uint)IccProfileTag.Chromaticity, (uint)IccProfileTag.DeviceManufacturerDescription,
        (uint)IccProfileTag.DeviceModelDescription, (uint)IccProfileTag.Luminance
    ];

    /// <summary>
    /// Gets the type signatures of the content commands from <see cref="TypeStartCommand"/>, in command order.
    /// </summary>
    public static ReadOnlySpan<uint> TypeSignatures =>
    [
        (uint)IccTypeSignature.Xyz, (uint)IccTypeSignature.TextDescription, (uint)IccTypeSignature.Text,
        (uint)IccTypeSignature.MultiLocalizedUnicode, (uint)IccTypeSignature.ParametricCurve, (uint)IccTypeSignature.Curve,
        (uint)IccTypeSignature.S15Fixed16Array, GamutBoundaryDescriptionSignature
    ];

    /// <summary>
    /// Predicts one header byte from the profile length and preceding profile bytes.
    /// </summary>
    /// <param name="output">The original or reconstructed profile. Bytes before <paramref name="index"/> must be available.</param>
    /// <param name="outputLength">The complete profile length in bytes.</param>
    /// <param name="index">The byte position within the 128-byte header.</param>
    /// <returns>The predicted byte before the residual is added or subtracted modulo 256.</returns>
    public static byte GetHeaderPrediction(ReadOnlySpan<byte> output, int outputLength, int index)
    {
        // These are the default bytes and prior-byte rules of ICC header prediction.
        // Read only earlier profile bytes so the decoder can fill its final array in place and the encoder can borrow original data.
        return index switch
        {
            <= 3 => (byte)(outputLength >> (24 - (8 * index))),
            8 => 4,
            >= 12 and < 24 => "mntrRGB XYZ "u8[index - 12],
            >= 36 and < 40 => "acsp"u8[index - 36],
            41 or 42 when output[40] == (byte)'A' => (byte)'P',
            43 when output[40] == (byte)'A' => (byte)'L',
            41 when output[40] == (byte)'M' => (byte)'S',
            42 when output[40] == (byte)'M' => (byte)'F',
            43 when output[40] == (byte)'M' => (byte)'T',
            42 when output[40] == (byte)'S' && output[41] == (byte)'G' => (byte)'I',
            43 when output[40] == (byte)'S' && output[41] == (byte)'G' => (byte)' ',
            42 when output[40] == (byte)'S' && output[41] == (byte)'U' => (byte)'N',
            43 when output[40] == (byte)'S' && output[41] == (byte)'U' => (byte)'W',
            70 => 246,
            71 => 214,
            73 => 1,
            78 => 211,
            79 => 45,
            >= 80 and < 84 => output[index - 76],
            _ => 0
        };
    }

    /// <summary>
    /// Gets whether the size prediction of a tag entry is 20 bytes, the size of one XYZ value, in place of the previous tag size.
    /// </summary>
    /// <param name="tag">The tag signature.</param>
    /// <returns><see langword="true"/> for the XYZ tags; otherwise <see langword="false"/>.</returns>
    public static bool HasXyzSize(uint tag)
        => tag is (uint)IccProfileTag.RedMatrixColumn or (uint)IccProfileTag.GreenMatrixColumn or (uint)IccProfileTag.BlueMatrixColumn
            or BlackMatrixColumnSignature or (uint)IccProfileTag.MediaWhitePoint or (uint)IccProfileTag.MediaBlackPoint
            or (uint)IccProfileTag.Luminance;

    /// <summary>
    /// Predicts one big-endian integer of a predict command from the three integers at one, two and three strides before it.
    /// </summary>
    /// <remarks>
    /// The command validation keeps four strides of history before the command, so all three reads are in the profile. The
    /// arithmetic wraps modulo 2^32. Each residual byte uses only its own byte of the prediction, so the wrap gives the same bytes as
    /// arithmetic at the integer width.
    /// </remarks>
    /// <param name="profile">The original or reconstructed profile. The bytes before <paramref name="position"/> are final.</param>
    /// <param name="position">The first byte of the integer.</param>
    /// <param name="width">The integer width: 1, 2 or 4 bytes.</param>
    /// <param name="stride">The byte distance between two predicted integers.</param>
    /// <param name="order">0 for the previous integer, 1 for the linear prediction, or 2 for the quadratic prediction.</param>
    /// <returns>The predicted integer.</returns>
    public static uint PredictSample(ReadOnlySpan<byte> profile, int position, int width, int stride, int order)
    {
        uint first = ReadSample(profile, position - stride, width);
        uint second = ReadSample(profile, position - (2 * stride), width);
        uint third = ReadSample(profile, position - (3 * stride), width);
        return order switch
        {
            0 => first,
            1 => (2 * first) - second,
            _ => (3 * first) - (3 * second) + third
        };
    }

    /// <summary>
    /// Gets the entropy context of a byte of the ICC stream. The bytes of the header and the first byte after it use context 0. Each
    /// later byte uses one of 40 contexts from the kinds of the two bytes before it (ISO/IEC 18181-1).
    /// </summary>
    /// <param name="index">The position of the byte in the stream.</param>
    /// <param name="bytes">The stream bytes before the byte, or more. The method reads the two bytes before <paramref name="index"/>.</param>
    /// <returns>The context, from 0 to 40.</returns>
    public static int GetContext(int index, ReadOnlySpan<byte> bytes)
        => index <= HeaderSize ? 0 : 1 + ByteKind1(bytes[index - 1]) + (8 * ByteKind2(bytes[index - 2]));

    /// <summary>
    /// Gets the capacity of the stream buffer that <see cref="Predict"/> needs for a profile.
    /// </summary>
    /// <remarks>
    /// The capacity is 10 preamble bytes, <c>2 * length + 16</c> command bytes and <c>length</c> data bytes. Each profile byte goes
    /// into the data at most one time, and the 4-byte signature of an unknown tag comes from the 12 bytes of its directory entry. A
    /// directory entry writes at most 11 command bytes. A content step writes at most 6 insert bytes and 19 command bytes. Only the
    /// gbd step writes more command bytes than the bytes that it uses, and each gbd step needs its own directory entry. So the
    /// commands are less than 2 bytes for each profile byte, plus 16 bytes for the tag count, the end of the directory and the last
    /// insert.
    /// </remarks>
    /// <param name="length">The profile length.</param>
    /// <returns>The capacity, in bytes.</returns>
    public static int GetStreamCapacity(int length) => (3 * length) + 26;

    /// <summary>
    /// Writes the ICC stream of a profile: the profile size, the command length, the commands and the data.
    /// </summary>
    /// <remarks>
    /// The commands follow the encoder rules of the format. Each rule only changes the size of the stream, never the profile that a
    /// decoder makes from it. Any byte sequence gives a valid stream.
    /// </remarks>
    /// <param name="profile">The profile. It has at least <see cref="HeaderSize"/> bytes.</param>
    /// <param name="stream">The destination, with at least <see cref="GetStreamCapacity"/> bytes.</param>
    /// <param name="tagEntries">
    /// Cleared scratch of one value for each profile byte. The method stores the directory entry offset of each tag at the offset of
    /// the tag.
    /// </param>
    /// <returns>The stream length.</returns>
    public static int Predict(ReadOnlySpan<byte> profile, Span<byte> stream, Span<uint> tagEntries)
    {
        int size = profile.Length;

        // The commands and the data go to separate regions of the stream buffer. The preamble size depends on the command length,
        // so the regions move into place at the end. The command region starts after the largest preamble.
        Span<byte> commands = stream.Slice(10, (2 * size) + 16);
        Span<byte> data = stream[((2 * size) + 26)..];
        int commandLength = 0;
        int dataLength = 0;

        for (int i = 0; i < HeaderSize; i++)
        {
            data[dataLength++] = (byte)(profile[i] - GetHeaderPrediction(profile, size, i));
        }

        if (size > HeaderSize)
        {
            int position = WriteTagDirectory(profile, commands, ref commandLength, data, ref dataLength, tagEntries);
            WriteContent(profile, position, commands, ref commandLength, data, ref dataLength, tagEntries);
        }

        int preambleLength = WriteVarUInt((uint)size, stream);
        preambleLength += WriteVarUInt((uint)commandLength, stream[preambleLength..]);

        // The regions only move toward the start, and span copies handle overlap.
        commands[..commandLength].CopyTo(stream[preambleLength..]);
        data[..dataLength].CopyTo(stream[(preambleLength + commandLength)..]);
        return preambleLength + commandLength + dataLength;
    }

    /// <summary>
    /// Writes the tag directory commands. Each entry gives a tag command and the offset and size when they differ from the
    /// prediction: the offset after the previous tag, and the previous size or 20 bytes for the XYZ tags.
    /// </summary>
    /// <param name="profile">The profile.</param>
    /// <param name="commands">The command region.</param>
    /// <param name="commandLength">The number of command bytes.</param>
    /// <param name="data">The data region.</param>
    /// <param name="dataLength">The number of data bytes.</param>
    /// <param name="tagEntries">The cleared tag map. The method stores the entry offset of each tag at the tag offset.</param>
    /// <returns>The profile position after the directory.</returns>
    private static int WriteTagDirectory(
        ReadOnlySpan<byte> profile, Span<byte> commands, ref int commandLength, Span<byte> data, ref int dataLength, Span<uint> tagEntries)
    {
        int size = profile.Length;
        int position = HeaderSize;
        if (position + 4 <= size)
        {
            uint tagCount = ReadUInt32(profile, position);
            position += 4;

            // The count is stored plus one, because zero tells that the stream has no directory commands.
            commandLength += WriteVarUInt((ulong)tagCount + 1, commands[commandLength..]);

            // The offset prediction of the first tag is the end of the directory.
            ulong previousStart = HeaderSize + ((ulong)tagCount * 12);
            ulong previousSize = 0;
            for (ulong i = 0; i < tagCount; i++)
            {
                if (position + 12 > size)
                {
                    break;
                }

                uint tag = ReadUInt32(profile, position);
                uint tagStart = ReadUInt32(profile, position + 4);
                uint tagSize = ReadUInt32(profile, position + 8);

                // A later entry with the same offset replaces an earlier one. The content rules use only tags whose signature is
                // in the profile.
                if ((long)tagStart + 4 <= size)
                {
                    tagEntries[(int)tagStart] = (uint)position;
                }

                position += 12;

                int stringIndex = TagSignatures.IndexOf(tag);
                byte tagCode = stringIndex < 0 ? UnknownTagCode : (byte)(stringIndex + TagStringCode);

                // rTRC, gTRC and bTRC with the same offset and size are one command.
                if (tag == (uint)IccProfileTag.RedTrc && position + 24 < size
                    && ReadUInt32(profile, position) == (uint)IccProfileTag.GreenTrc
                    && ReadUInt32(profile, position + 12) == (uint)IccProfileTag.BlueTrc
                    && profile.Slice(position - 8, 8).SequenceEqual(profile.Slice(position + 4, 8))
                    && profile.Slice(position - 8, 8).SequenceEqual(profile.Slice(position + 16, 8)))
                {
                    tagCode = TrcTagCode;
                    position += 24;
                    i += 2;
                }

                // rXYZ, gXYZ and bXYZ of 20 bytes each, one after the other, are one command. The offset sums use 64 bits. The
                // decoders reject offsets that do not fit 32 bits, so a 32-bit wrap must not select this command.
                if (tag == (uint)IccProfileTag.RedMatrixColumn && position + 24 < size
                    && ReadUInt32(profile, position) == (uint)IccProfileTag.GreenMatrixColumn
                    && ReadUInt32(profile, position + 12) == (uint)IccProfileTag.BlueMatrixColumn
                    && tagSize == 20 && ReadUInt32(profile, position + 8) == 20 && ReadUInt32(profile, position + 20) == 20
                    && ReadUInt32(profile, position + 4) == (ulong)tagStart + 20
                    && ReadUInt32(profile, position + 16) == (ulong)tagStart + 40)
                {
                    tagCode = XyzTagCode;
                    position += 24;
                    i += 2;
                }

                byte command = tagCode;
                if (previousStart + previousSize != tagStart)
                {
                    command |= OffsetFlag;
                }

                ulong predictedSize = HasXyzSize(tag) ? 20 : previousSize;
                if (predictedSize != tagSize)
                {
                    command |= SizeFlag;
                }

                commands[commandLength++] = command;
                if (tagCode == UnknownTagCode)
                {
                    BinaryPrimitives.WriteUInt32BigEndian(data[dataLength..], tag);
                    dataLength += 4;
                }

                if ((command & OffsetFlag) != 0)
                {
                    commandLength += WriteVarUInt(tagStart, commands[commandLength..]);
                }

                if ((command & SizeFlag) != 0)
                {
                    commandLength += WriteVarUInt(tagSize, commands[commandLength..]);
                }

                previousStart = tagStart;
                previousSize = tagSize;
            }
        }

        // The end of the directory commands, or a zero tag count when the profile has no room for the count.
        commands[commandLength++] = 0;
        return position;
    }

    /// <summary>
    /// Writes the content commands. Each step looks at one profile position. A step that knows the bytes at the position writes a
    /// command for them. The bytes between two such steps go into one literal insert.
    /// </summary>
    /// <remarks>
    /// The known bytes are type headers, XYZ values, mluc text in two byte planes, curves and color lookup tables as predicted
    /// integers, and gbd values as predicted 4-byte integers. The data of a step goes directly to its final place, after the
    /// literal bytes that the step can insert before it.
    /// </remarks>
    /// <param name="profile">The profile.</param>
    /// <param name="position">The profile position after the tag directory.</param>
    /// <param name="commands">The command region.</param>
    /// <param name="commandLength">The number of command bytes.</param>
    /// <param name="data">The data region.</param>
    /// <param name="dataLength">The number of data bytes.</param>
    /// <param name="tagEntries">The tag map from <see cref="WriteTagDirectory"/>.</param>
    private static void WriteContent(
        ReadOnlySpan<byte> profile,
        int position,
        Span<byte> commands,
        ref int commandLength,
        Span<byte> data,
        ref int dataLength,
        ReadOnlySpan<uint> tagEntries)
    {
        int size = profile.Length;
        InlineArray19<byte> stepStorage = default;
        Span<byte> stepCommands = stepStorage;

        // The tag that contains the position. Zero is no tag. The clut offset of an A-to-B or B-to-A tag stays after the tag, as
        // the encoder rules keep it.
        uint tag = 0;
        long tagStart = 0;
        long tagSize = 0;
        long clutStart = 0;
        int insertStart = position;
        while (position <= size)
        {
            int insertEnd = position;
            int stepCommandLength = 0;
            int stepDataLength = 0;

            // A position after the end of the tag leaves the tag. A tag size that is not real never ends.
            if (position > tagStart + tagSize && tagSize < TagSizeLimit)
            {
                tag = 0;
            }

            if (position + 4 <= size && tagEntries[position] != 0)
            {
                tag = ReadUInt32(profile, position);
                tagStart = position;
                tagSize = ReadUInt32(profile, (int)tagEntries[position] + 8);
                bool real = tagSize > 8 && tagSize < TagSizeLimit;

                // mluc text is mostly UTF-16 with zero high bytes. Two byte planes put the zeros together.
                if (tag == (uint)IccTypeSignature.MultiLocalizedUnicode && real && position + tagSize <= size && ReadUInt32(profile, position + 4) == 0)
                {
                    int count = (int)tagSize - 8;
                    stepCommands[stepCommandLength++] = TypeStartCommand + 3;
                    stepCommands[stepCommandLength++] = Shuffle2Command;
                    stepCommandLength += WriteVarUInt((uint)count, stepCommands[stepCommandLength..]);
                    position += 8;
                    Span<byte> destination = data.Slice(dataLength + (insertEnd - insertStart), count);
                    PredictAndShuffle(profile, position, 2, 2, -1, destination);
                    stepDataLength += count;
                    position += count;
                }

                // A curv tag is a table of 16-bit values. A linear prediction of each value from the two values before it leaves
                // small residuals.
                if (tag == (uint)IccTypeSignature.Curve && real && position + tagSize <= size && ReadUInt32(profile, position + 4) == 0)
                {
                    int count = (int)tagSize - 8;
                    if (count is > 16 and < PredictionCountLimit && position + count <= size)
                    {
                        stepCommands[stepCommandLength++] = TypeStartCommand + 5;
                        position += 8;
                        stepCommands[stepCommandLength++] = PredictCommand;
                        stepCommands[stepCommandLength++] = (1 << 2) | (2 - 1);
                        stepCommandLength += WriteVarUInt((uint)count, stepCommands[stepCommandLength..]);
                        Span<byte> destination = data.Slice(dataLength + (insertEnd - insertStart), count);
                        PredictAndShuffle(profile, position, 2, 2, 1, destination);
                        stepDataLength += count;
                        position += count;
                    }
                }
            }

            if (tag is (uint)IccTypeSignature.LutAToB or (uint)IccTypeSignature.LutBToA)
            {
                // A curve inside the tag: its 12-byte header goes into the literal insert, and its values are predicted as above.
                // The value count is a 32-bit product, as the encoder rules compute it.
                if (position + 12 < size && ReadUInt32(profile, position) is (uint)IccTypeSignature.Curve or VideoCardGammaSignature
                    && ReadUInt32(profile, position + 4) == 0)
                {
                    uint count = ReadUInt32(profile, position + 8) * 2;
                    if (count is > 16 and < PredictionCountLimit && position + 12 + count <= size)
                    {
                        position += 12;
                        insertEnd = position;
                        stepCommands[stepCommandLength++] = PredictCommand;
                        stepCommands[stepCommandLength++] = (1 << 2) | (2 - 1);
                        stepCommandLength += WriteVarUInt(count, stepCommands[stepCommandLength..]);
                        Span<byte> destination = data.Slice(dataLength + (insertEnd - insertStart) + stepDataLength, (int)count);
                        PredictAndShuffle(profile, position, 2, 2, 1, destination);
                        stepDataLength += (int)count;
                        position += (int)count;
                    }
                }

                // The clut offset is at byte 24 of the tag.
                if (position == tagStart + 24 && position + 4 < size)
                {
                    clutStart = tagStart + ReadUInt32(profile, position);
                }

                // The color lookup table: one sample of 1 or 2 bytes for each output channel at each grid point. The prediction
                // stride is one grid point. The sample count is a 64-bit product of the grid sizes that wraps, as the encoder rules
                // compute it.
                if (position == clutStart && clutStart + 16 < size)
                {
                    int inputCount = profile[(int)tagStart + 8];
                    int outputCount = profile[(int)tagStart + 9];
                    int width = profile[(int)clutStart + 16];
                    ulong stride = (ulong)width * (ulong)outputCount;
                    ulong count = stride;
                    for (int i = 0; i < inputCount && clutStart + i < size; i++)
                    {
                        count *= profile[(int)clutStart + i];
                    }

                    if (width is 1 or 2 && count is > 64 and < PredictionCountLimit && (ulong)position + count <= (ulong)size && (ulong)position > stride * 4)
                    {
                        byte flags = (byte)((1 << 2) | (width - 1) | (stride == (ulong)width ? 0 : 16));
                        stepCommands[stepCommandLength++] = PredictCommand;
                        stepCommands[stepCommandLength++] = flags;
                        if ((flags & 16) != 0)
                        {
                            stepCommandLength += WriteVarUInt(stride, stepCommands[stepCommandLength..]);
                        }

                        stepCommandLength += WriteVarUInt(count, stepCommands[stepCommandLength..]);
                        Span<byte> destination = data.Slice(dataLength + (insertEnd - insertStart) + stepDataLength, (int)count);
                        PredictAndShuffle(profile, position, width, (int)stride, 1, destination);
                        stepDataLength += (int)count;
                        position += (int)count;
                    }
                }
            }

            // gbd values are 4-byte integers. Each value is predicted from the value before it.
            if (stepCommandLength == 0 && stepDataLength == 0 && tag == GamutBoundaryDescriptionSignature && tagSize > 8 && tagSize < TagSizeLimit
                && position == tagStart + 8 && position + tagSize - 8 <= size && position > 16)
            {
                int count = (int)tagSize - 8;
                stepCommands[stepCommandLength++] = PredictCommand;
                stepCommands[stepCommandLength++] = (0 << 2) | (4 - 1);
                stepCommandLength += WriteVarUInt((uint)count, stepCommands[stepCommandLength..]);
                Span<byte> destination = data.Slice(dataLength + (insertEnd - insertStart), count);
                PredictAndShuffle(profile, position, 4, 4, 0, destination);
                stepDataLength += count;
                position += count;
            }

            // An XYZ value: the command restores the type header, and the data stores the 12 value bytes.
            if (stepCommandLength == 0 && stepDataLength == 0 && position + 20 <= size
                && ReadUInt32(profile, position) == (uint)IccTypeSignature.Xyz && ReadUInt32(profile, position + 4) == 0)
            {
                stepCommands[stepCommandLength++] = XyzCommand;
                position += 8;
                profile.Slice(position, 12).CopyTo(data[(dataLength + (insertEnd - insertStart))..]);
                stepDataLength += 12;
                position += 12;
            }

            // A known type header: the signature and four zero bytes.
            if (stepCommandLength == 0 && stepDataLength == 0 && position + 8 <= size && ReadUInt32(profile, position + 4) == 0)
            {
                int typeIndex = TypeSignatures.IndexOf(ReadUInt32(profile, position));
                if (typeIndex >= 0)
                {
                    stepCommands[stepCommandLength++] = (byte)(TypeStartCommand + typeIndex);
                    position += 8;
                }
            }

            bool empty = stepCommandLength == 0 && stepDataLength == 0;
            if (!empty || position == size)
            {
                // The literal bytes before the step, then the step. The step data is already after the literal bytes.
                if (insertStart < insertEnd)
                {
                    commands[commandLength++] = InsertCommand;
                    commandLength += WriteVarUInt((uint)(insertEnd - insertStart), commands[commandLength..]);
                    profile[insertStart..insertEnd].CopyTo(data[dataLength..]);
                    dataLength += insertEnd - insertStart;
                }

                stepCommands[..stepCommandLength].CopyTo(commands[commandLength..]);
                commandLength += stepCommandLength;
                dataLength += stepDataLength;
                insertStart = position;
            }

            if (empty)
            {
                position++;
            }
        }
    }

    /// <summary>
    /// Writes the residuals of a run of integers in byte-plane order: all first bytes, then all second bytes, and so on.
    /// </summary>
    /// <remarks>
    /// Byte <c>i</c> of the run is in row <c>i / width</c> and column <c>i % width</c> of a matrix with
    /// <c>ceil(count / width)</c> rows. The output is the transposed matrix in row order. The last row can be short. Its missing
    /// places are skipped, so the output index steps by the row count and moves to the next plane when it passes the end. This is
    /// the inverse of the decoder unshuffle. The loop is scalar because the planes of a short last row do not have a fixed stride,
    /// and an ICC profile is a few kilobytes that the encoder writes one time for each image.
    /// </remarks>
    /// <param name="profile">The profile.</param>
    /// <param name="position">The first byte of the run.</param>
    /// <param name="width">The integer width: 1, 2 or 4 bytes.</param>
    /// <param name="stride">The byte distance between two predicted integers.</param>
    /// <param name="order">The prediction order, or -1 for the bytes without prediction.</param>
    /// <param name="destination">The residuals. Its length is the run length.</param>
    private static void PredictAndShuffle(ReadOnlySpan<byte> profile, int position, int width, int stride, int order, Span<byte> destination)
    {
        int count = destination.Length;
        int height = (count + width - 1) / width;
        int plane = 0;
        int output = 0;
        for (int i = 0; i < count; i += width)
        {
            uint prediction = order < 0 ? 0 : PredictSample(profile, position + i, width, stride, order);
            int byteCount = Math.Min(width, count - i);
            for (int j = 0; j < byteCount; j++)
            {
                // Each byte subtracts its own big-endian byte of the prediction, so no borrow moves between the bytes.
                destination[output] = (byte)(profile[position + i + j] - (byte)(prediction >> ((width - j - 1) * 8)));
                output += height;
                if (output >= count)
                {
                    output = ++plane;
                }
            }
        }
    }

    /// <summary>
    /// Reads one big-endian integer of 1, 2 or 4 bytes.
    /// </summary>
    /// <param name="profile">The profile.</param>
    /// <param name="position">The first byte of the integer.</param>
    /// <param name="width">The integer width.</param>
    /// <returns>The integer.</returns>
    private static uint ReadSample(ReadOnlySpan<byte> profile, int position, int width) => width switch
    {
        1 => profile[position],
        2 => BinaryPrimitives.ReadUInt16BigEndian(profile[position..]),
        _ => BinaryPrimitives.ReadUInt32BigEndian(profile[position..])
    };

    /// <summary>
    /// Reads one big-endian 32-bit field of the profile.
    /// </summary>
    /// <param name="profile">The profile.</param>
    /// <param name="position">The first byte of the field. The field is in the profile.</param>
    /// <returns>The field value.</returns>
    private static uint ReadUInt32(ReadOnlySpan<byte> profile, int position) => BinaryPrimitives.ReadUInt32BigEndian(profile[position..]);

    /// <summary>
    /// Writes an unsigned base-128 integer: 7 bits in each byte, low bits first, with the high bit set on each byte except the last.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="destination">The destination, with room for the complete integer: at most 10 bytes.</param>
    /// <returns>The number of bytes written.</returns>
    private static int WriteVarUInt(ulong value, Span<byte> destination)
    {
        int count = 0;
        while (value > 127)
        {
            destination[count++] = (byte)((value & 127) | 128);
            value >>= 7;
        }

        destination[count++] = (byte)value;
        return count;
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
