// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;

namespace SixLabors.ImageSharp.Formats.Jxl;

/// <content>
/// Contains the lane arithmetic that turns fast lossless residuals into prefix-coded bit fields.
/// </content>
internal sealed partial class JxlEncoderCore
{
    /// <summary>
    /// Builds the bit fields of fast lossless literals: the prefix code of the 0/0/0 token of each residual, then the extra bits.
    /// </summary>
    /// <remarks>
    /// The symbol table holds one entry for each literal symbol: the code, least-significant bit first, in the low 16 bits and the code
    /// length in the high 16 bits. A literal field has at most 26 bits: 8 code bits and 18 extra bits. The vector overloads join the
    /// fields of two adjacent residuals into one 64-bit field, the earlier residual in the low bits, because the stream is
    /// least-significant bit first.
    /// </remarks>
    private static class FastLosslessFieldOperator
    {
        /// <summary>
        /// Gets the bit field of one literal.
        /// </summary>
        /// <param name="value">The residual.</param>
        /// <param name="table">The first entry of the symbol table.</param>
        /// <param name="fieldBits">The number of bits of the field.</param>
        /// <returns>The field, with all bits above <paramref name="fieldBits"/> clear.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ulong GetField(uint value, ref int table, out int fieldBits)
        {
            JxlHybridUint.Zero.Encode(value, out uint token, out int bitCount, out uint extraBits);
            int entry = Unsafe.Add(ref table, token);
            int codeLength = entry >> 16;
            fieldBits = codeLength + bitCount;
            return (uint)(entry & 0xFFFF) | ((ulong)extraBits << codeLength);
        }

        /// <summary>
        /// Gets the mask of the zero residuals of one chunk. Bit i is set when residual i is zero.
        /// </summary>
        /// <param name="chunk">The first residual of the chunk of <see cref="FastChunkSize"/> residuals.</param>
        /// <returns>The zero mask.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint GetZeroMask(ref uint chunk)
        {
            if (Vector512.IsHardwareAccelerated)
            {
                return GetZeroMask(Vector512.LoadUnsafe(ref chunk)) | (GetZeroMask(Vector512.LoadUnsafe(ref chunk, 16)) << 16);
            }

            if (Vector256.IsHardwareAccelerated)
            {
                uint mask = 0;
                for (nuint i = 0; i < FastChunkSize; i += (uint)Vector256<uint>.Count)
                {
                    mask |= GetZeroMask(Vector256.LoadUnsafe(ref chunk, i)) << (int)i;
                }

                return mask;
            }

            if (Vector128.IsHardwareAccelerated)
            {
                uint mask = 0;
                for (nuint i = 0; i < FastChunkSize; i += (uint)Vector128<uint>.Count)
                {
                    mask |= GetZeroMask(Vector128.LoadUnsafe(ref chunk, i)) << (int)i;
                }

                return mask;
            }

            uint scalarMask = 0;
            for (nuint i = 0; i < FastChunkSize; i++)
            {
                scalarMask |= (Unsafe.Add(ref chunk, i) == 0 ? 1U : 0U) << (int)i;
            }

            return scalarMask;
        }

        /// <summary>
        /// Gets the mask of the zero lanes of four residuals. Bit i is set when lane i is zero.
        /// </summary>
        /// <param name="values">The residuals.</param>
        /// <returns>The zero mask.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint GetZeroMask(Vector128<uint> values) => Vector128.Equals(values, Vector128<uint>.Zero).ExtractMostSignificantBits();

        /// <summary>
        /// Gets the mask of the zero lanes of eight residuals. Bit i is set when lane i is zero.
        /// </summary>
        /// <param name="values">The residuals.</param>
        /// <returns>The zero mask.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint GetZeroMask(Vector256<uint> values) => Vector256.Equals(values, Vector256<uint>.Zero).ExtractMostSignificantBits();

        /// <summary>
        /// Gets the mask of the zero lanes of sixteen residuals. Bit i is set when lane i is zero.
        /// </summary>
        /// <param name="values">The residuals.</param>
        /// <returns>The zero mask.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint GetZeroMask(Vector512<uint> values) => (uint)Vector512.Equals(values, Vector512<uint>.Zero).ExtractMostSignificantBits();

        /// <summary>
        /// Gets the bit fields of four literals as two joined 64-bit fields.
        /// </summary>
        /// <param name="values">The residuals.</param>
        /// <param name="keep">All bits set in the lanes that are literals. The other lanes give empty fields.</param>
        /// <param name="table">The first entry of the symbol table. Each token of the residuals must be inside the table.</param>
        /// <param name="fields">The joined fields of residuals 0 and 1, and of residuals 2 and 3.</param>
        /// <param name="fieldBits">The number of bits of each joined field, at most 52.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void GetFields(Vector128<uint> values, Vector128<uint> keep, ref int table, out Vector128<ulong> fields, out Vector128<ulong> fieldBits)
        {
            JxlHybridUint.Encode000(values, out Vector128<uint> token, out Vector128<uint> bitCount, out Vector128<uint> extraBits);
            Vector128<uint> entry = Vector128_.Gather(ref table, token.AsInt32()).AsUInt32();
            Vector128<uint> codeLength = entry >>> 16;

            // Lane field: the code, then the extra bits above it. A field has at most 26 bits, so the shift does not overflow.
            Vector128<uint> laneBits = (codeLength + bitCount) & keep;
            Vector128<uint> laneFields = ((entry & Vector128.Create(0xFFFFU)) | Vector128_.ShiftLeftLogicalVariable(extraBits, codeLength)) & keep;

            // Each 64-bit lane holds the fields of an even residual in its low half and of the next odd residual in its high half. The odd
            // field moves up by the bit count of the even field, so the two fields become one field in stream order.
            Vector128<ulong> pairs = laneFields.AsUInt64();
            Vector128<ulong> pairBits = laneBits.AsUInt64();
            Vector128<ulong> lowBits = pairBits & Vector128.Create((ulong)uint.MaxValue);
            fields = (pairs & Vector128.Create((ulong)uint.MaxValue)) | Vector128_.ShiftLeftLogicalVariable(pairs >>> 32, lowBits);
            fieldBits = lowBits + (pairBits >>> 32);
        }

        /// <summary>
        /// Gets the bit fields of eight literals as four joined 64-bit fields.
        /// </summary>
        /// <param name="values">The residuals.</param>
        /// <param name="keep">All bits set in the lanes that are literals. The other lanes give empty fields.</param>
        /// <param name="table">The first entry of the symbol table. Each token of the residuals must be inside the table.</param>
        /// <param name="fields">The joined fields of the residual pairs, in stream order.</param>
        /// <param name="fieldBits">The number of bits of each joined field, at most 52.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void GetFields(Vector256<uint> values, Vector256<uint> keep, ref int table, out Vector256<ulong> fields, out Vector256<ulong> fieldBits)
        {
            // The steps are the same as in the 128-bit overload.
            JxlHybridUint.Encode000(values, out Vector256<uint> token, out Vector256<uint> bitCount, out Vector256<uint> extraBits);
            Vector256<uint> entry = Vector256_.Gather(ref table, token.AsInt32()).AsUInt32();
            Vector256<uint> codeLength = entry >>> 16;
            Vector256<uint> laneBits = (codeLength + bitCount) & keep;
            Vector256<uint> laneFields = ((entry & Vector256.Create(0xFFFFU)) | Vector256_.ShiftLeftLogicalVariable(extraBits, codeLength)) & keep;
            Vector256<ulong> pairs = laneFields.AsUInt64();
            Vector256<ulong> pairBits = laneBits.AsUInt64();
            Vector256<ulong> lowBits = pairBits & Vector256.Create((ulong)uint.MaxValue);
            fields = (pairs & Vector256.Create((ulong)uint.MaxValue)) | Vector256_.ShiftLeftLogicalVariable(pairs >>> 32, lowBits);
            fieldBits = lowBits + (pairBits >>> 32);
        }

        /// <summary>
        /// Gets the bit fields of sixteen literals as eight joined 64-bit fields.
        /// </summary>
        /// <param name="values">The residuals.</param>
        /// <param name="keep">All bits set in the lanes that are literals. The other lanes give empty fields.</param>
        /// <param name="table">The first entry of the symbol table. Each token of the residuals must be inside the table.</param>
        /// <param name="fields">The joined fields of the residual pairs, in stream order.</param>
        /// <param name="fieldBits">The number of bits of each joined field, at most 52.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void GetFields(Vector512<uint> values, Vector512<uint> keep, ref int table, out Vector512<ulong> fields, out Vector512<ulong> fieldBits)
        {
            // The steps are the same as in the 128-bit overload.
            JxlHybridUint.Encode000(values, out Vector512<uint> token, out Vector512<uint> bitCount, out Vector512<uint> extraBits);
            Vector512<uint> entry = Vector512_.Gather(ref table, token.AsInt32()).AsUInt32();
            Vector512<uint> codeLength = entry >>> 16;
            Vector512<uint> laneBits = (codeLength + bitCount) & keep;
            Vector512<uint> laneFields = ((entry & Vector512.Create(0xFFFFU)) | Vector512_.ShiftLeftLogicalVariable(extraBits, codeLength)) & keep;
            Vector512<ulong> pairs = laneFields.AsUInt64();
            Vector512<ulong> pairBits = laneBits.AsUInt64();
            Vector512<ulong> lowBits = pairBits & Vector512.Create((ulong)uint.MaxValue);
            fields = (pairs & Vector512.Create((ulong)uint.MaxValue)) | Vector512_.ShiftLeftLogicalVariable(pairs >>> 32, lowBits);
            fieldBits = lowBits + (pairBits >>> 32);
        }

        /// <summary>
        /// Joins the 64-bit fields of each even lane and the next odd lane into the even lane, the odd field above the even field. The odd
        /// lanes keep their values, and the caller ignores them.
        /// </summary>
        /// <param name="fields">The fields. Each pair of lanes has at most 64 bits in total.</param>
        /// <param name="fieldBits">The bit counts of the fields. Each count is at most 32.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void JoinPairs(ref Vector128<ulong> fields, ref Vector128<ulong> fieldBits)
        {
            // The shuffle moves each odd lane to the even lane below it.
            Vector128<ulong> swap = Vector128.Create(1UL, 0UL);
            fields |= Vector128_.ShiftLeftLogicalVariable(Vector128.Shuffle(fields, swap), fieldBits);
            fieldBits += Vector128.Shuffle(fieldBits, swap);
        }

        /// <summary>
        /// Joins the 64-bit fields of each even lane and the next odd lane into the even lane, the odd field above the even field. The odd
        /// lanes keep their values, and the caller ignores them.
        /// </summary>
        /// <param name="fields">The fields. Each pair of lanes has at most 64 bits in total.</param>
        /// <param name="fieldBits">The bit counts of the fields. Each count is at most 32.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void JoinPairs(ref Vector256<ulong> fields, ref Vector256<ulong> fieldBits)
        {
            Vector256<ulong> swap = Vector256.Create(1UL, 0UL, 3UL, 2UL);
            fields |= Vector256_.ShiftLeftLogicalVariable(Vector256.Shuffle(fields, swap), fieldBits);
            fieldBits += Vector256.Shuffle(fieldBits, swap);
        }

        /// <summary>
        /// Joins the 64-bit fields of each even lane and the next odd lane into the even lane, the odd field above the even field. The odd
        /// lanes keep their values, and the caller ignores them.
        /// </summary>
        /// <param name="fields">The fields. Each pair of lanes has at most 64 bits in total.</param>
        /// <param name="fieldBits">The bit counts of the fields. Each count is at most 32.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void JoinPairs(ref Vector512<ulong> fields, ref Vector512<ulong> fieldBits)
        {
            Vector512<ulong> swap = Vector512.Create(1UL, 0UL, 3UL, 2UL, 5UL, 4UL, 7UL, 6UL);
            fields |= Vector512_.ShiftLeftLogicalVariable(Vector512.Shuffle(fields, swap), fieldBits);
            fieldBits += Vector512.Shuffle(fieldBits, swap);
        }
    }
}
