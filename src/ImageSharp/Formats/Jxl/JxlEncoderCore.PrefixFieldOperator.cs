// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;

namespace SixLabors.ImageSharp.Formats.Jxl;

/// <content>
/// Contains the lane arithmetic that turns stream values into prefix-coded bit fields.
/// </content>
internal sealed partial class JxlEncoderCore
{
    /// <summary>
    /// Builds the bit fields of literal values: the prefix code of the 4/2/0 token of each value, then the extra bits of the value.
    /// </summary>
    /// <remarks>
    /// The symbol table holds one entry for each symbol: the code, least-significant bit first, in the low 16 bits and the code length
    /// in the high 16 bits. The vector overloads give the same bits as the scalar overload. They join the fields of two adjacent values
    /// into one 64-bit field, the earlier value in the low bits, because the stream is least-significant bit first.
    /// </remarks>
    private static class PrefixFieldOperator
    {
        /// <summary>
        /// The longest field of one value that the vector overloads join. Two such fields fill one 64-bit lane.
        /// </summary>
        private const int MaximumLaneBits = 32;

        /// <summary>
        /// Gets the bit field of one literal value.
        /// </summary>
        /// <param name="value">The value.</param>
        /// <param name="table">The first entry of the symbol table.</param>
        /// <param name="fieldBits">The number of bits of the field: at most 15 code bits and 29 extra bits.</param>
        /// <returns>The field, with all bits above <paramref name="fieldBits"/> clear.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ulong GetField(uint value, ref int table, out int fieldBits)
        {
            JxlHybridUint.Encode420(value, out uint token, out int bitCount, out uint extraBits);
            int entry = Unsafe.Add(ref table, token);
            int codeLength = entry >> 16;
            fieldBits = codeLength + bitCount;
            return (uint)(entry & 0xFFFF) | ((ulong)extraBits << codeLength);
        }

        /// <summary>
        /// Gets the bit fields of four literal values as two joined 64-bit fields.
        /// </summary>
        /// <param name="values">The values.</param>
        /// <param name="table">The first entry of the symbol table. Each token of the values must be inside the table.</param>
        /// <param name="fields">The joined fields of values 0 and 1, and of values 2 and 3.</param>
        /// <param name="fieldBits">The number of bits of each joined field.</param>
        /// <returns><see langword="true"/> when the field of each value has at most 32 bits; otherwise <see langword="false"/> with zero outputs.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGetFields(Vector128<uint> values, ref int table, out Vector128<ulong> fields, out Vector128<ulong> fieldBits)
        {
            JxlHybridUint.Encode420(values, out Vector128<uint> token, out Vector128<uint> bitCount, out Vector128<uint> extraBits);
            Vector128<uint> entry = Vector128_.Gather(ref table, token.AsInt32()).AsUInt32();
            Vector128<uint> codeLength = entry >>> 16;
            Vector128<uint> laneBits = codeLength + bitCount;

            // A value of 2^20 or more has at least 18 extra bits and can need more than 32 bits. Then the caller writes the values one by one.
            if (Vector128.GreaterThanAny(laneBits.AsInt32(), Vector128.Create(MaximumLaneBits)))
            {
                fields = default;
                fieldBits = default;
                return false;
            }

            // Lane field: the code, then the extra bits above it. Each field has at most 32 bits, so the shift does not overflow.
            Vector128<uint> laneFields = (entry & Vector128.Create(0xFFFFU)) | Vector128_.ShiftLeftLogicalVariable(extraBits, codeLength);

            // Each 64-bit lane holds the fields of an even value in its low half and of the next odd value in its high half. The odd field
            // moves up by the bit count of the even field, so the two fields become one field of at most 64 bits in stream order.
            Vector128<ulong> pairs = laneFields.AsUInt64();
            Vector128<ulong> pairBits = laneBits.AsUInt64();
            Vector128<ulong> lowBits = pairBits & Vector128.Create((ulong)uint.MaxValue);
            fields = (pairs & Vector128.Create((ulong)uint.MaxValue)) | Vector128_.ShiftLeftLogicalVariable(pairs >>> 32, lowBits);
            fieldBits = lowBits + (pairBits >>> 32);
            return true;
        }

        /// <summary>
        /// Gets the bit fields of eight literal values as four joined 64-bit fields.
        /// </summary>
        /// <param name="values">The values.</param>
        /// <param name="table">The first entry of the symbol table. Each token of the values must be inside the table.</param>
        /// <param name="fields">The joined fields of the value pairs, in stream order.</param>
        /// <param name="fieldBits">The number of bits of each joined field.</param>
        /// <returns><see langword="true"/> when the field of each value has at most 32 bits; otherwise <see langword="false"/> with zero outputs.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGetFields(Vector256<uint> values, ref int table, out Vector256<ulong> fields, out Vector256<ulong> fieldBits)
        {
            JxlHybridUint.Encode420(values, out Vector256<uint> token, out Vector256<uint> bitCount, out Vector256<uint> extraBits);
            Vector256<uint> entry = Vector256_.Gather(ref table, token.AsInt32()).AsUInt32();
            Vector256<uint> codeLength = entry >>> 16;
            Vector256<uint> laneBits = codeLength + bitCount;

            // The steps are the same as in the 128-bit overload.
            if (Vector256.GreaterThanAny(laneBits.AsInt32(), Vector256.Create(MaximumLaneBits)))
            {
                fields = default;
                fieldBits = default;
                return false;
            }

            Vector256<uint> laneFields = (entry & Vector256.Create(0xFFFFU)) | Vector256_.ShiftLeftLogicalVariable(extraBits, codeLength);
            Vector256<ulong> pairs = laneFields.AsUInt64();
            Vector256<ulong> pairBits = laneBits.AsUInt64();
            Vector256<ulong> lowBits = pairBits & Vector256.Create((ulong)uint.MaxValue);
            fields = (pairs & Vector256.Create((ulong)uint.MaxValue)) | Vector256_.ShiftLeftLogicalVariable(pairs >>> 32, lowBits);
            fieldBits = lowBits + (pairBits >>> 32);
            return true;
        }

        /// <summary>
        /// Gets the bit fields of sixteen literal values as eight joined 64-bit fields.
        /// </summary>
        /// <param name="values">The values.</param>
        /// <param name="table">The first entry of the symbol table. Each token of the values must be inside the table.</param>
        /// <param name="fields">The joined fields of the value pairs, in stream order.</param>
        /// <param name="fieldBits">The number of bits of each joined field.</param>
        /// <returns><see langword="true"/> when the field of each value has at most 32 bits; otherwise <see langword="false"/> with zero outputs.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGetFields(Vector512<uint> values, ref int table, out Vector512<ulong> fields, out Vector512<ulong> fieldBits)
        {
            JxlHybridUint.Encode420(values, out Vector512<uint> token, out Vector512<uint> bitCount, out Vector512<uint> extraBits);
            Vector512<uint> entry = Vector512_.Gather(ref table, token.AsInt32()).AsUInt32();
            Vector512<uint> codeLength = entry >>> 16;
            Vector512<uint> laneBits = codeLength + bitCount;

            // The steps are the same as in the 128-bit overload.
            if (Vector512.GreaterThanAny(laneBits.AsInt32(), Vector512.Create(MaximumLaneBits)))
            {
                fields = default;
                fieldBits = default;
                return false;
            }

            Vector512<uint> laneFields = (entry & Vector512.Create(0xFFFFU)) | Vector512_.ShiftLeftLogicalVariable(extraBits, codeLength);
            Vector512<ulong> pairs = laneFields.AsUInt64();
            Vector512<ulong> pairBits = laneBits.AsUInt64();
            Vector512<ulong> lowBits = pairBits & Vector512.Create((ulong)uint.MaxValue);
            fields = (pairs & Vector512.Create((ulong)uint.MaxValue)) | Vector512_.ShiftLeftLogicalVariable(pairs >>> 32, lowBits);
            fieldBits = lowBits + (pairBits >>> 32);
            return true;
        }
    }
}
