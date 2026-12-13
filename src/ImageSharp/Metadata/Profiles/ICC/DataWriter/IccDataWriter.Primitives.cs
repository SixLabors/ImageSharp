// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers.Binary;
using System.Text;

namespace SixLabors.ImageSharp.Metadata.Profiles.Icc;

/// <summary>
/// Provides methods to write ICC data types
/// </summary>
internal sealed partial class IccDataWriter
{
    /// <summary>
    /// Writes a byte
    /// </summary>
    /// <param name="value">The value to write</param>
    /// <returns>the number of bytes written</returns>
    public int WriteByte(byte value)
    {
        this.dataStream.WriteByte(value);
        return 1;
    }

    /// <summary>
    /// Writes an ushort
    /// </summary>
    /// <param name="value">The value to write</param>
    /// <returns>the number of bytes written</returns>
    public int WriteUInt16(ushort value)
    {
        Span<byte> buffer = stackalloc byte[sizeof(ushort)];
        BinaryPrimitives.WriteUInt16BigEndian(buffer, value);
        this.dataStream.Write(buffer);
        return sizeof(ushort);
    }

    /// <summary>
    /// Writes a short
    /// </summary>
    /// <param name="value">The value to write</param>
    /// <returns>the number of bytes written</returns>
    public int WriteInt16(short value)
    {
        Span<byte> buffer = stackalloc byte[sizeof(short)];
        BinaryPrimitives.WriteInt16BigEndian(buffer, value);
        this.dataStream.Write(buffer);
        return sizeof(short);
    }

    /// <summary>
    /// Writes an uint
    /// </summary>
    /// <param name="value">The value to write</param>
    /// <returns>the number of bytes written</returns>
    public int WriteUInt32(uint value)
    {
        Span<byte> buffer = stackalloc byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32BigEndian(buffer, value);
        this.dataStream.Write(buffer);
        return sizeof(uint);
    }

    /// <summary>
    /// Writes an int
    /// </summary>
    /// <param name="value">The value to write</param>
    /// <returns>the number of bytes written</returns>
    public int WriteInt32(int value)
    {
        Span<byte> buffer = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32BigEndian(buffer, value);
        this.dataStream.Write(buffer);
        return sizeof(int);
    }

    /// <summary>
    /// Writes an ulong
    /// </summary>
    /// <param name="value">The value to write</param>
    /// <returns>the number of bytes written</returns>
    public int WriteUInt64(ulong value)
    {
        Span<byte> buffer = stackalloc byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64BigEndian(buffer, value);
        this.dataStream.Write(buffer);
        return sizeof(ulong);
    }

    /// <summary>
    /// Writes a long
    /// </summary>
    /// <param name="value">The value to write</param>
    /// <returns>the number of bytes written</returns>
    public int WriteInt64(long value)
    {
        Span<byte> buffer = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(buffer, value);
        this.dataStream.Write(buffer);
        return sizeof(long);
    }

    /// <summary>
    /// Writes a float
    /// </summary>
    /// <param name="value">The value to write</param>
    /// <returns>the number of bytes written</returns>
    public int WriteSingle(float value)
    {
        Span<byte> buffer = stackalloc byte[sizeof(float)];
        BinaryPrimitives.WriteSingleBigEndian(buffer, value);
        this.dataStream.Write(buffer);
        return sizeof(float);
    }

    /// <summary>
    /// Writes a double
    /// </summary>
    /// <param name="value">The value to write</param>
    /// <returns>the number of bytes written</returns>
    public int WriteDouble(double value)
    {
        Span<byte> buffer = stackalloc byte[sizeof(double)];
        BinaryPrimitives.WriteDoubleBigEndian(buffer, value);
        this.dataStream.Write(buffer);
        return sizeof(double);
    }

    /// <summary>
    /// Writes a signed 32bit number with 1 sign bit, 15 value bits and 16 fractional bits
    /// </summary>
    /// <param name="value">The value to write</param>
    /// <returns>the number of bytes written</returns>
    public int WriteFix16(double value)
    {
        const double Max = short.MaxValue + (65535d / 65536d);
        const double Min = short.MinValue;

        value = ColorNumerics.ClampToFinite(value, Min, Max);
        value *= 65536d;

        return this.WriteInt32((int)Math.Round(value, MidpointRounding.AwayFromZero));
    }

    /// <summary>
    /// Writes an unsigned 32bit number with 16 value bits and 16 fractional bits
    /// </summary>
    /// <param name="value">The value to write</param>
    /// <returns>the number of bytes written</returns>
    public int WriteUFix16(double value)
    {
        const double Max = ushort.MaxValue + (65535d / 65536d);
        const double Min = ushort.MinValue;

        value = ColorNumerics.ClampToFinite(value, Min, Max);
        value *= 65536d;

        return this.WriteUInt32((uint)Math.Round(value, MidpointRounding.AwayFromZero));
    }

    /// <summary>
    /// Writes an unsigned 16bit number with 1 value bit and 15 fractional bits
    /// </summary>
    /// <param name="value">The value to write</param>
    /// <returns>the number of bytes written</returns>
    public int WriteU1Fix15(double value)
    {
        const double Max = 1 + (32767d / 32768d);
        const double Min = 0;

        value = ColorNumerics.ClampToFinite(value, Min, Max);
        value *= 32768d;

        return this.WriteUInt16((ushort)Math.Round(value, MidpointRounding.AwayFromZero));
    }

    /// <summary>
    /// Writes an unsigned 16bit number with 8 value bits and 8 fractional bits
    /// </summary>
    /// <param name="value">The value to write</param>
    /// <returns>the number of bytes written</returns>
    public int WriteUFix8(double value)
    {
        const double Max = byte.MaxValue + (255d / 256d);
        const double Min = byte.MinValue;

        value = ColorNumerics.ClampToFinite(value, Min, Max);
        value *= 256d;

        return this.WriteUInt16((ushort)Math.Round(value, MidpointRounding.AwayFromZero));
    }

    /// <summary>
    /// Writes an ASCII encoded string
    /// </summary>
    /// <param name="value">the string to write</param>
    /// <returns>the number of bytes written</returns>
    public int WriteAsciiString(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return 0;
        }

        byte[] data = Encoding.ASCII.GetBytes(value);
        this.dataStream.Write(data, 0, data.Length);
        return data.Length;
    }

    /// <summary>
    /// Writes an ASCII encoded string resizes it to the given length
    /// </summary>
    /// <param name="value">The string to write</param>
    /// <param name="length">The desired length of the string (including potential null terminator)</param>
    /// <param name="ensureNullTerminator">If True, there will be a \0 added at the end</param>
    /// <returns>the number of bytes written</returns>
    public int WriteAsciiString(string value, int length, bool ensureNullTerminator)
    {
        if (length == 0)
        {
            return 0;
        }

        Guard.MustBeGreaterThan(length, 0, nameof(length));

        if (value is null)
        {
            value = string.Empty;
        }

        byte paddingChar = (byte)' ';
        int lengthAdjust = 0;

        if (ensureNullTerminator)
        {
            paddingChar = 0;
            lengthAdjust = 1;
        }

        value = value[..Math.Min(length - lengthAdjust, value.Length)];

        byte[] textData = Encoding.ASCII.GetBytes(value);
        int actualLength = Math.Min(length - lengthAdjust, textData.Length);
        this.dataStream.Write(textData, 0, actualLength);
        for (int i = 0; i < length - actualLength; i++)
        {
            this.dataStream.WriteByte(paddingChar);
        }

        return length;
    }

    /// <summary>
    /// Writes an UTF-16 big-endian encoded string
    /// </summary>
    /// <param name="value">the string to write</param>
    /// <returns>the number of bytes written</returns>
    public int WriteUnicodeString(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return 0;
        }

        byte[] data = Encoding.BigEndianUnicode.GetBytes(value);
        this.dataStream.Write(data, 0, data.Length);
        return data.Length;
    }
}
