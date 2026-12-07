// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Jxl;
using SixLabors.ImageSharp.Formats.Jxl.Components.Decoder;
using SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;
using SixLabors.ImageSharp.IO;

namespace SixLabors.ImageSharp.Tests.Formats.Jxl;

[Trait("Format", "Jxl")]
public class JxlHybridUintTests
{
    /// <summary>
    /// Verifies that the scalar overload and each vector overload of the 4/2/0 split give, for each value, the result of the general split
    /// with the configuration 4/2/0 that a stream header declares.
    /// </summary>
    [Fact]
    public void Encode420VectorLanesMatchScalar()
    {
        JxlHybridUint configuration = Read420Configuration();
        uint[] lanes = GetSplitValues();
        uint[] tokens = new uint[16];
        uint[] bitCounts = new uint[16];
        uint[] extras = new uint[16];
        for (int i = 0; i < lanes.Length; i += 16)
        {
            JxlHybridUint.Encode420(Vector512.Create(lanes.AsSpan(i, 16)), out Vector512<uint> token, out Vector512<uint> bits, out Vector512<uint> extra);
            token.CopyTo(tokens);
            bits.CopyTo(bitCounts);
            extra.CopyTo(extras);
            AssertLanes(configuration, lanes.AsSpan(i, 16), tokens, bitCounts, extras);
        }

        for (int i = 0; i < lanes.Length; i += 8)
        {
            JxlHybridUint.Encode420(Vector256.Create(lanes.AsSpan(i, 8)), out Vector256<uint> token, out Vector256<uint> bits, out Vector256<uint> extra);
            token.CopyTo(tokens);
            bits.CopyTo(bitCounts);
            extra.CopyTo(extras);
            AssertLanes(configuration, lanes.AsSpan(i, 8), tokens, bitCounts, extras);
        }

        for (int i = 0; i < lanes.Length; i += 4)
        {
            JxlHybridUint.Encode420(Vector128.Create(lanes.AsSpan(i, 4)), out Vector128<uint> token, out Vector128<uint> bits, out Vector128<uint> extra);
            token.CopyTo(tokens);
            bits.CopyTo(bitCounts);
            extra.CopyTo(extras);
            AssertLanes(configuration, lanes.AsSpan(i, 4), tokens, bitCounts, extras);
        }
    }

    /// <summary>
    /// Verifies that each vector overload of the 0/0/0 split gives, for each value, the result of the general split with the
    /// configuration 0/0/0.
    /// </summary>
    [Fact]
    public void Encode000VectorLanesMatchZeroConfiguration()
    {
        uint[] lanes = GetSplitValues();
        uint[] tokens = new uint[16];
        uint[] bitCounts = new uint[16];
        uint[] extras = new uint[16];
        for (int i = 0; i < lanes.Length; i += 16)
        {
            JxlHybridUint.Encode000(Vector512.Create(lanes.AsSpan(i, 16)), out Vector512<uint> token, out Vector512<uint> bits, out Vector512<uint> extra);
            token.CopyTo(tokens);
            bits.CopyTo(bitCounts);
            extra.CopyTo(extras);
            AssertZeroLanes(lanes.AsSpan(i, 16), tokens, bitCounts, extras);
        }

        for (int i = 0; i < lanes.Length; i += 8)
        {
            JxlHybridUint.Encode000(Vector256.Create(lanes.AsSpan(i, 8)), out Vector256<uint> token, out Vector256<uint> bits, out Vector256<uint> extra);
            token.CopyTo(tokens);
            bits.CopyTo(bitCounts);
            extra.CopyTo(extras);
            AssertZeroLanes(lanes.AsSpan(i, 8), tokens, bitCounts, extras);
        }

        for (int i = 0; i < lanes.Length; i += 4)
        {
            JxlHybridUint.Encode000(Vector128.Create(lanes.AsSpan(i, 4)), out Vector128<uint> token, out Vector128<uint> bits, out Vector128<uint> extra);
            token.CopyTo(tokens);
            bits.CopyTo(bitCounts);
            extra.CopyTo(extras);
            AssertZeroLanes(lanes.AsSpan(i, 4), tokens, bitCounts, extras);
        }
    }

    /// <summary>
    /// Gets the values of the split tests: all values below 2^17, and for each leading bit from 17 to 31 the values around its power of
    /// two, with each of the four two-bit patterns below the leading one, and with all low bits set. The values from 2^24 test the clear
    /// of the low bits before the float conversion. The largest value fills the last vector of sixteen lanes.
    /// </summary>
    /// <returns>The values, a multiple of sixteen.</returns>
    private static uint[] GetSplitValues()
    {
        List<uint> values = [];
        for (uint value = 0; value < 1U << 17; value++)
        {
            values.Add(value);
        }

        for (int exponent = 17; exponent < 32; exponent++)
        {
            uint power = 1U << exponent;
            for (uint pattern = 0; pattern < 4; pattern++)
            {
                uint top = power | (pattern << (exponent - 2));
                values.Add(top);
                values.Add(top + 1);
                values.Add(top | ((1U << (exponent - 2)) - 1));
            }

            values.Add(power - 1);
        }

        while (values.Count % 16 != 0)
        {
            values.Add(uint.MaxValue);
        }

        return [.. values];
    }

    /// <summary>
    /// Compares the lanes of one vector 0/0/0 split with the general split of each value.
    /// </summary>
    /// <param name="values">The values of the lanes.</param>
    /// <param name="tokens">The vector tokens, at least one for each value.</param>
    /// <param name="bitCounts">The vector bit counts, at least one for each value.</param>
    /// <param name="extraBits">The vector extra bits, at least one for each value.</param>
    private static void AssertZeroLanes(ReadOnlySpan<uint> values, ReadOnlySpan<uint> tokens, ReadOnlySpan<uint> bitCounts, ReadOnlySpan<uint> extraBits)
    {
        for (int lane = 0; lane < values.Length; lane++)
        {
            JxlHybridUint.Zero.Encode(values[lane], out uint token, out int bitCount, out uint extra);
            Assert.Equal(token, tokens[lane]);
            Assert.Equal((uint)bitCount, bitCounts[lane]);
            Assert.Equal(extra, extraBits[lane]);
        }
    }

    /// <summary>
    /// Reads the configuration 4/2/0 of a prefix-coded stream from its header bits, as the decoder reads it.
    /// </summary>
    /// <returns>The configuration.</returns>
    private static JxlHybridUint Read420Configuration()
    {
        // The codestream signature, then the configuration least-significant bit first: a split exponent of 4 in 4 bits, 2 leading
        // token bits in 3 bits and 0 trailing token bits in 2 bits. The zero bytes after them pad the stream.
        byte[] data = [0xFF, 0x0A, 0x24, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
        using MemoryStream stream = new(data, false);
        using BufferedReadStream buffered = new(Configuration.Default, stream);
        JxlBitReader reader = new(new JxlCodestreamReader(buffered, SegmentIntegrityHandling.Strict));
        Assert.Equal(0x0AFFU, reader.ReadBits(16));
        JxlHybridUint configuration = JxlHybridUint.Read(ref reader, 15);
        Assert.True(configuration.Is420);
        return configuration;
    }

    /// <summary>
    /// Compares the lanes of one vector split, and the scalar split of each value, with the general split of each value.
    /// </summary>
    /// <param name="configuration">The configuration 4/2/0 of the general split.</param>
    /// <param name="values">The values of the lanes.</param>
    /// <param name="tokens">The vector tokens, at least one for each value.</param>
    /// <param name="bitCounts">The vector bit counts, at least one for each value.</param>
    /// <param name="extraBits">The vector extra bits, at least one for each value.</param>
    private static void AssertLanes(
        JxlHybridUint configuration,
        ReadOnlySpan<uint> values,
        ReadOnlySpan<uint> tokens,
        ReadOnlySpan<uint> bitCounts,
        ReadOnlySpan<uint> extraBits)
    {
        for (int lane = 0; lane < values.Length; lane++)
        {
            configuration.Encode(values[lane], out uint token, out int bitCount, out uint extra);
            JxlHybridUint.Encode420(values[lane], out uint scalarToken, out int scalarBitCount, out uint scalarExtra);
            Assert.Equal(token, scalarToken);
            Assert.Equal(bitCount, scalarBitCount);
            Assert.Equal(extra, scalarExtra);
            Assert.Equal(token, tokens[lane]);
            Assert.Equal((uint)bitCount, bitCounts[lane]);
            Assert.Equal(extra, extraBits[lane]);
        }
    }
}
