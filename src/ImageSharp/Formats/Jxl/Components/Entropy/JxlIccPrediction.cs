// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;

/// <summary>
/// Provides the ICC header predictions shared by JPEG XL encoding and decoding.
/// </summary>
internal static class JxlIccPrediction
{
    /// <summary>
    /// The fixed ICC header length, in bytes.
    /// </summary>
    public const int HeaderSize = 128;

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
    /// Gets the entropy context of a byte of the ICC stream. The bytes of the header and the first byte after it use context 0. Each
    /// later byte uses one of 40 contexts from the kinds of the two bytes before it (ISO/IEC 18181-1).
    /// </summary>
    /// <param name="index">The position of the byte in the stream.</param>
    /// <param name="bytes">The stream bytes before the byte, or more. The method reads the two bytes before <paramref name="index"/>.</param>
    /// <returns>The context, from 0 to 40.</returns>
    public static int GetContext(int index, ReadOnlySpan<byte> bytes)
        => index <= HeaderSize ? 0 : 1 + ByteKind1(bytes[index - 1]) + (8 * ByteKind2(bytes[index - 2]));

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
