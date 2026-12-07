// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Formats.Jxl.Components.Decoder;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;

/// <summary>
/// Splits an unsigned integer between an entropy token and following literal bits.
/// </summary>
/// <remarks>
/// Read validates all configurations used by general expansion. Default values are retained only for absent LZ77
/// copy-length data or ignored fixed-width operator arguments; they do not represent a parsed configuration.
/// </remarks>
internal readonly struct JxlHybridUint
{
    // Prefix alphabets have at most 15 bits; ANS alphabets and copy-length configurations have at most eight.
    // Read bounds each width by that alphabet before construction. Three byte widths and a cached uint token
    // occupy eight bytes with natural alignment. Cache the split once rather than shifting for every decoded value.

    /// <summary>
    /// The smallest token that has extra bits. It is 2 to the power of the split exponent.
    /// </summary>
    private readonly uint splitToken;

    /// <summary>
    /// The threshold exponent. A value below 2 to this power is its own token.
    /// </summary>
    private readonly byte splitExponent;

    /// <summary>
    /// The number of leading bits of a value that the token keeps.
    /// </summary>
    private readonly byte highBits;

    /// <summary>
    /// The number of trailing bits of a value that the token keeps.
    /// </summary>
    private readonly byte lowBits;

    /// <summary>
    /// Initializes a new instance of the <see cref="JxlHybridUint"/> struct from validated field widths.
    /// </summary>
    /// <remarks>
    /// The decoder gives widths that <see cref="Read"/> validated. The encoder gives the widths of a configuration that it can write:
    /// the split exponent is at most the alphabet width, so at most 15, and the leading and trailing widths add up to at most the split
    /// exponent (ISO/IEC 18181-1, annex C, the hybrid integer configuration).
    /// </remarks>
    /// <param name="splitExponent">The threshold exponent, from 0 to 15.</param>
    /// <param name="highBits">The leading bits retained in the token.</param>
    /// <param name="lowBits">The trailing bits retained in the token.</param>
    public JxlHybridUint(int splitExponent, int highBits, int lowBits)
    {
        this.splitToken = 1U << splitExponent;
        this.splitExponent = (byte)splitExponent;
        this.highBits = (byte)highBits;
        this.lowBits = (byte)lowBits;
    }

    /// <summary>
    /// Gets the configuration that stores zero directly and splits larger values at their leading bit.
    /// </summary>
    public static JxlHybridUint Zero { get; } = new(0, 0, 0);

    /// <summary>
    /// Gets the configuration that stores the values below 16 directly and splits larger values at their leading bit, with no value bits
    /// in the token: the configuration 4/0/0.
    /// </summary>
    public static JxlHybridUint Split400 { get; } = new(4, 0, 0);

    /// <summary>
    /// Gets the configuration that stores the values below 16 directly and keeps two leading value bits in the token, with no trailing
    /// value bits: the configuration 4/2/0. It is the libjxl default.
    /// </summary>
    public static JxlHybridUint Split420 { get; } = new(4, 2, 0);

    /// <summary>
    /// Gets the threshold exponent. A value below 2 to this power is its own token.
    /// </summary>
    public int SplitExponent => this.splitExponent;

    /// <summary>
    /// Gets the number of leading value bits below the leading one that the token keeps.
    /// </summary>
    public int HighBits => this.highBits;

    /// <summary>
    /// Gets the number of trailing value bits that the token keeps.
    /// </summary>
    public int LowBits => this.lowBits;

    /// <summary>
    /// Gets a value indicating whether this configuration uses a four-bit split, two leading token bits and no trailing token bits.
    /// </summary>
    public bool Is420 => this.splitExponent == 4 && this.highBits == 2 && this.lowBits == 0;

    /// <summary>
    /// Splits one value with the configuration 4/2/0: a four-bit split, two leading token bits and no trailing token bits. It is the
    /// libjxl default. The constant configuration gives the encoder loops a short path for the values below 16.
    /// </summary>
    /// <param name="value">The unsigned value to encode.</param>
    /// <param name="token">The entropy-coded token, less than 128.</param>
    /// <param name="bitCount">The number of following literal bits.</param>
    /// <param name="extraBits">The literal bits below the two leading bits, with all higher bits clear.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Encode420(uint value, out uint token, out int bitCount, out uint extraBits)
    {
        if (value < 16)
        {
            token = value;
            bitCount = 0;
            extraBits = 0;
            return;
        }

        // The token holds the position of the leading one after the split and the two bits below it. The rest follow the token.
        int exponent = BitOperations.Log2(value);
        token = 16 + ((uint)(exponent - 4) << 2) + ((value >> (exponent - 2)) & 3);
        bitCount = exponent - 2;
        extraBits = value & ((1U << bitCount) - 1);
    }

    /// <summary>
    /// Splits four values with the configuration 4/2/0, one value in each lane. Each lane gives the same result as the scalar overload.
    /// </summary>
    /// <param name="value">The unsigned values to encode.</param>
    /// <param name="token">The entropy-coded tokens, each less than 128.</param>
    /// <param name="bitCount">The numbers of following literal bits.</param>
    /// <param name="extraBits">The literal bits below the two leading bits, with all higher bits clear.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Encode420(Vector128<uint> value, out Vector128<uint> token, out Vector128<uint> bitCount, out Vector128<uint> extraBits)
    {
        // The float conversion gives the position of the leading one and the bits below it without a lane-wise bit scan. Half of the
        // value fits a signed lane. A positive int below 2^24 converts exactly. From 2^24, half has its leading one at bit 24 to 30, so
        // clearing the low 7 bits leaves at most 24 significant bits. Then the conversion is exact and keeps the leading three bits.
        Vector128<int> half = (value >>> 1).AsInt32();
        Vector128<int> exact = Vector128.AndNot(half, Vector128.GreaterThan(half, Vector128.Create(0xFFFFFF)) & Vector128.Create(0x7F));
        Vector128<uint> floatBits = Vector128.ConvertToSingle(exact).AsUInt32();

        // For a value of 16 or more with the leading one at bit e, the float of half has the biased exponent e - 1 + 127 and the two
        // mantissa bits below the leading one. So floatBits >> 21 is 4 * (e + 126) plus those two bits, and the token
        // 16 + 4 * (e - 4) plus the two bits is that minus 504. The bit count e - 2 is the biased exponent minus 128.
        Vector128<uint> small = Vector128.LessThan(half, Vector128.Create(8)).AsUInt32();
        token = Vector128.ConditionalSelect(small, value, (floatBits >>> 21) - Vector128.Create(504U));
        bitCount = Vector128.AndNot((floatBits >>> 23) - Vector128.Create(128U), small);

        // The float 2^(e - 2) has the biased exponent of half minus 1. It converts exactly to an int because e - 2 is at most 29.
        // Minus one, it is the mask of the extra bits.
        Vector128<int> power = Vector128.ConvertToInt32Native(((floatBits & Vector128.Create(0x7F800000U)) - Vector128.Create(0x00800000U)).AsSingle());
        extraBits = Vector128.AndNot(value & (power - Vector128<int>.One).AsUInt32(), small);
    }

    /// <summary>
    /// Splits eight values with the configuration 4/2/0, one value in each lane. Each lane gives the same result as the scalar overload.
    /// </summary>
    /// <param name="value">The unsigned values to encode.</param>
    /// <param name="token">The entropy-coded tokens, each less than 128.</param>
    /// <param name="bitCount">The numbers of following literal bits.</param>
    /// <param name="extraBits">The literal bits below the two leading bits, with all higher bits clear.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Encode420(Vector256<uint> value, out Vector256<uint> token, out Vector256<uint> bitCount, out Vector256<uint> extraBits)
    {
        // The float conversion gives the position of the leading one and the bits below it without a lane-wise bit scan. Half of the
        // value fits a signed lane. A positive int below 2^24 converts exactly. From 2^24, half has its leading one at bit 24 to 30, so
        // clearing the low 7 bits leaves at most 24 significant bits. Then the conversion is exact and keeps the leading three bits.
        Vector256<int> half = (value >>> 1).AsInt32();
        Vector256<int> exact = Vector256.AndNot(half, Vector256.GreaterThan(half, Vector256.Create(0xFFFFFF)) & Vector256.Create(0x7F));
        Vector256<uint> floatBits = Vector256.ConvertToSingle(exact).AsUInt32();

        // For a value of 16 or more with the leading one at bit e, the float of half has the biased exponent e - 1 + 127 and the two
        // mantissa bits below the leading one. So floatBits >> 21 is 4 * (e + 126) plus those two bits, and the token
        // 16 + 4 * (e - 4) plus the two bits is that minus 504. The bit count e - 2 is the biased exponent minus 128.
        Vector256<uint> small = Vector256.LessThan(half, Vector256.Create(8)).AsUInt32();
        token = Vector256.ConditionalSelect(small, value, (floatBits >>> 21) - Vector256.Create(504U));
        bitCount = Vector256.AndNot((floatBits >>> 23) - Vector256.Create(128U), small);

        // The float 2^(e - 2) has the biased exponent of half minus 1. It converts exactly to an int because e - 2 is at most 29.
        // Minus one, it is the mask of the extra bits.
        Vector256<int> power = Vector256.ConvertToInt32Native(((floatBits & Vector256.Create(0x7F800000U)) - Vector256.Create(0x00800000U)).AsSingle());
        extraBits = Vector256.AndNot(value & (power - Vector256<int>.One).AsUInt32(), small);
    }

    /// <summary>
    /// Splits sixteen values with the configuration 4/2/0, one value in each lane. Each lane gives the same result as the scalar overload.
    /// </summary>
    /// <param name="value">The unsigned values to encode.</param>
    /// <param name="token">The entropy-coded tokens, each less than 128.</param>
    /// <param name="bitCount">The numbers of following literal bits.</param>
    /// <param name="extraBits">The literal bits below the two leading bits, with all higher bits clear.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Encode420(Vector512<uint> value, out Vector512<uint> token, out Vector512<uint> bitCount, out Vector512<uint> extraBits)
    {
        // The float conversion gives the position of the leading one and the bits below it without a lane-wise bit scan. Half of the
        // value fits a signed lane. A positive int below 2^24 converts exactly. From 2^24, half has its leading one at bit 24 to 30, so
        // clearing the low 7 bits leaves at most 24 significant bits. Then the conversion is exact and keeps the leading three bits.
        Vector512<int> half = (value >>> 1).AsInt32();
        Vector512<int> exact = Vector512.AndNot(half, Vector512.GreaterThan(half, Vector512.Create(0xFFFFFF)) & Vector512.Create(0x7F));
        Vector512<uint> floatBits = Vector512.ConvertToSingle(exact).AsUInt32();

        // For a value of 16 or more with the leading one at bit e, the float of half has the biased exponent e - 1 + 127 and the two
        // mantissa bits below the leading one. So floatBits >> 21 is 4 * (e + 126) plus those two bits, and the token
        // 16 + 4 * (e - 4) plus the two bits is that minus 504. The bit count e - 2 is the biased exponent minus 128.
        Vector512<uint> small = Vector512.LessThan(half, Vector512.Create(8)).AsUInt32();
        token = Vector512.ConditionalSelect(small, value, (floatBits >>> 21) - Vector512.Create(504U));
        bitCount = Vector512.AndNot((floatBits >>> 23) - Vector512.Create(128U), small);

        // The float 2^(e - 2) has the biased exponent of half minus 1. It converts exactly to an int because e - 2 is at most 29.
        // Minus one, it is the mask of the extra bits.
        Vector512<int> power = Vector512.ConvertToInt32Native(((floatBits & Vector512.Create(0x7F800000U)) - Vector512.Create(0x00800000U)).AsSingle());
        extraBits = Vector512.AndNot(value & (power - Vector512<int>.One).AsUInt32(), small);
    }

    /// <summary>
    /// Splits four values with the configuration 0/0/0, one value in each lane. Each lane gives the result of <see cref="Zero"/>.
    /// </summary>
    /// <param name="value">The unsigned values to encode.</param>
    /// <param name="token">The entropy-coded tokens: 0 for 0, else the bit length of the value.</param>
    /// <param name="bitCount">The numbers of following literal bits: the bit length minus one, and 0 for 0.</param>
    /// <param name="extraBits">The literal bits below the leading one, with all higher bits clear.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Encode000(Vector128<uint> value, out Vector128<uint> token, out Vector128<uint> bitCount, out Vector128<uint> extraBits)
    {
        // The float conversion gives the position of the leading one without a lane-wise bit scan, as in Encode420. Half of the value
        // fits a signed lane, and the low bits that a conversion from 2^24 can round are clear, so the exponent is exact.
        Vector128<int> half = (value >>> 1).AsInt32();
        Vector128<int> exact = Vector128.AndNot(half, Vector128.GreaterThan(half, Vector128.Create(0xFFFFFF)) & Vector128.Create(0x7F));
        Vector128<uint> exponent = Vector128.ConvertToSingle(exact).AsUInt32() >>> 23;

        // For a value of 2 or more with the leading one at bit e, half has the biased exponent e - 1 + 127. The token e + 1 is that
        // minus 125, and the bit count e is that minus 126. The values 0 and 1 are their own tokens and have no extra bits.
        Vector128<uint> small = Vector128.Equals(half, Vector128<int>.Zero).AsUInt32();
        token = Vector128.ConditionalSelect(small, value, exponent - Vector128.Create(125U));
        bitCount = Vector128.AndNot(exponent - Vector128.Create(126U), small);
        extraBits = value & (Vector128_.ShiftLeftLogicalVariable(Vector128<uint>.One, bitCount) - Vector128<uint>.One);
    }

    /// <summary>
    /// Splits eight values with the configuration 0/0/0, one value in each lane. Each lane gives the result of <see cref="Zero"/>.
    /// </summary>
    /// <param name="value">The unsigned values to encode.</param>
    /// <param name="token">The entropy-coded tokens: 0 for 0, else the bit length of the value.</param>
    /// <param name="bitCount">The numbers of following literal bits: the bit length minus one, and 0 for 0.</param>
    /// <param name="extraBits">The literal bits below the leading one, with all higher bits clear.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Encode000(Vector256<uint> value, out Vector256<uint> token, out Vector256<uint> bitCount, out Vector256<uint> extraBits)
    {
        // The steps are the same as in the 128-bit overload.
        Vector256<int> half = (value >>> 1).AsInt32();
        Vector256<int> exact = Vector256.AndNot(half, Vector256.GreaterThan(half, Vector256.Create(0xFFFFFF)) & Vector256.Create(0x7F));
        Vector256<uint> exponent = Vector256.ConvertToSingle(exact).AsUInt32() >>> 23;
        Vector256<uint> small = Vector256.Equals(half, Vector256<int>.Zero).AsUInt32();
        token = Vector256.ConditionalSelect(small, value, exponent - Vector256.Create(125U));
        bitCount = Vector256.AndNot(exponent - Vector256.Create(126U), small);
        extraBits = value & (Vector256_.ShiftLeftLogicalVariable(Vector256<uint>.One, bitCount) - Vector256<uint>.One);
    }

    /// <summary>
    /// Splits sixteen values with the configuration 0/0/0, one value in each lane. Each lane gives the result of <see cref="Zero"/>.
    /// </summary>
    /// <param name="value">The unsigned values to encode.</param>
    /// <param name="token">The entropy-coded tokens: 0 for 0, else the bit length of the value.</param>
    /// <param name="bitCount">The numbers of following literal bits: the bit length minus one, and 0 for 0.</param>
    /// <param name="extraBits">The literal bits below the leading one, with all higher bits clear.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Encode000(Vector512<uint> value, out Vector512<uint> token, out Vector512<uint> bitCount, out Vector512<uint> extraBits)
    {
        // The steps are the same as in the 128-bit overload.
        Vector512<int> half = (value >>> 1).AsInt32();
        Vector512<int> exact = Vector512.AndNot(half, Vector512.GreaterThan(half, Vector512.Create(0xFFFFFF)) & Vector512.Create(0x7F));
        Vector512<uint> exponent = Vector512.ConvertToSingle(exact).AsUInt32() >>> 23;
        Vector512<uint> small = Vector512.Equals(half, Vector512<int>.Zero).AsUInt32();
        token = Vector512.ConditionalSelect(small, value, exponent - Vector512.Create(125U));
        bitCount = Vector512.AndNot(exponent - Vector512.Create(126U), small);
        extraBits = value & (Vector512_.ShiftLeftLogicalVariable(Vector512<uint>.One, bitCount) - Vector512<uint>.One);
    }

    /// <summary>
    /// Gets the conservative output width represented by an entropy token without consuming its middle bits.
    /// </summary>
    /// <param name="token">The validated table symbol, adjusted for copy-length syntax when required.</param>
    /// <returns>The configured split width for a direct token, or the reconstructed width for an expanded token.</returns>
    public int GetBitCount(uint token)
    {
        return token < this.splitToken
            ? this.splitExponent
            : this.splitExponent + 1 + (int)((token - this.splitToken) >> (this.highBits + this.lowBits));
    }

    /// <summary>
    /// Gets the number of literal bits that follow a token. It is the bit count that <see cref="Encode(uint, out uint, out int, out uint)"/>
    /// gives for every value of that token.
    /// </summary>
    /// <param name="token">The entropy-coded token.</param>
    /// <returns>0 for a direct token, else the position of the leading one less the leading and trailing token bits.</returns>
    public int GetExtraBitCount(uint token)
    {
        // A token from the split stores the leading-one position e as the split exponent plus the token offset shifted down by the
        // retained bits. The literal bits are the e bits below the leading one less the retained bits.
        int tokenBits = this.highBits + this.lowBits;
        return token < this.splitToken ? 0 : this.splitExponent - tokenBits + (int)((token - this.splitToken) >> tokenBits);
    }

    /// <summary>
    /// Reads and validates one hybrid integer configuration.
    /// </summary>
    /// <param name="reader">The bounded bit reader.</param>
    /// <param name="alphabetBits">The entropy alphabet's maximum bit width.</param>
    /// <returns>The validated configuration.</returns>
    public static JxlHybridUint Read(ref JxlBitReader reader, int alphabetBits)
    {
        // A split at the alphabet width encodes values directly. Smaller splits also describe
        // leading and trailing token bits; their combined width cannot exceed the split exponent.
        int split = (int)reader.ReadBits(32 - BitOperations.LeadingZeroCount((uint)alphabetBits));
        if (split > alphabetBits)
        {
            throw new InvalidImageContentException("The JPEG XL hybrid integer split exceeds its alphabet.");
        }

        int high = 0;
        int low = 0;
        if (split != alphabetBits)
        {
            high = (int)reader.ReadBits(32 - BitOperations.LeadingZeroCount((uint)split));
            if (high > split)
            {
                throw new InvalidImageContentException("The JPEG XL hybrid integer leading width is invalid.");
            }

            low = (int)reader.ReadBits(32 - BitOperations.LeadingZeroCount((uint)(split - high)));
            if (high + low > split)
            {
                throw new InvalidImageContentException("The JPEG XL hybrid integer trailing width is invalid.");
            }
        }

        return new JxlHybridUint(split, high, low);
    }

    /// <summary>
    /// Gets the stored fields of this configuration as one bit field, in the order that <see cref="Read"/> reads them.
    /// </summary>
    /// <remarks>
    /// The fields are the split exponent with the bits of the alphabet width, then the leading width with the bits of the split
    /// exponent, then the trailing width with the bits of the split exponent less the leading width. A split equal to the alphabet width
    /// has no leading and trailing widths (ISO/IEC 18181-1, annex C, the hybrid integer configuration). Each field has at most 4 bits, so
    /// the whole configuration has at most 12 bits. The stream is least-significant bit first, so each field goes above the fields before
    /// it, and one write of the result gives the same bits as three writes of the fields.
    /// </remarks>
    /// <param name="alphabetBits">The entropy alphabet's maximum bit width: 15 for prefix codes, 5 to 8 for ANS.</param>
    /// <param name="bitCount">The number of bits of the configuration.</param>
    /// <returns>The fields, the first field in the least-significant bits.</returns>
    public uint GetConfigurationBits(int alphabetBits, out int bitCount)
    {
        bitCount = 32 - BitOperations.LeadingZeroCount((uint)alphabetBits);
        uint bits = this.splitExponent;
        if (this.splitExponent != alphabetBits)
        {
            bits |= (uint)this.highBits << bitCount;
            bitCount += 32 - BitOperations.LeadingZeroCount((uint)this.splitExponent);
            bits |= (uint)this.lowBits << bitCount;
            bitCount += 32 - BitOperations.LeadingZeroCount((uint)(this.splitExponent - this.highBits));
        }

        return bits;
    }

    /// <summary>
    /// Splits one unsigned value into an entropy token and following literal bits.
    /// </summary>
    /// <param name="value">The unsigned value to encode.</param>
    /// <param name="token">The entropy-coded token.</param>
    /// <param name="bitCount">The number of following literal bits.</param>
    /// <param name="extraBits">The literal middle bits, with all higher bits clear.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Encode(uint value, out uint token, out int bitCount, out uint extraBits)
    {
        if (this.splitExponent == 0)
        {
            // A zero split also has zero leading and trailing widths. Log2(0) is zero, so direct zero
            // and expanded values can share the same arithmetic. Only a nonzero value adds the implicit-one token.
            // This avoids a data-dependent zero branch for the encoder's fixed Zero configuration.
            bitCount = BitOperations.Log2(value);
            token = (uint)bitCount + (value == 0 ? 0U : 1U);
            extraBits = value & ((1U << bitCount) - 1);
            return;
        }

        if (value < this.splitToken)
        {
            token = value;
            bitCount = 0;
            extraBits = 0;
            return;
        }

        // Remove the implicit leading one. The token carries its position,
        // the configured leading value bits and the trailing value bits. Only the middle bits follow the token.
        // Parsed widths satisfy highBits + lowBits <= splitExponent, so every shift below is within 0..31.
        // Mask the shifted value to remove the leading one. A zero leading width then folds to zero
        // without subtracting and shifting a remainder for every encoded sample.
        int exponent = BitOperations.Log2(value);
        token = this.splitToken
            + ((uint)(exponent - this.splitExponent) << (this.highBits + this.lowBits))
            + (((value >> (exponent - this.highBits)) & ((1U << this.highBits) - 1)) << this.lowBits)
            + (value & ((1U << this.lowBits) - 1));

        bitCount = exponent - this.highBits - this.lowBits;
        extraBits = (value >> this.lowBits) & ((1U << bitCount) - 1);
    }

    /// <summary>
    /// Splits four values with this configuration, one value in each lane. Each lane gives the same result as the scalar overload.
    /// </summary>
    /// <param name="value">The unsigned values to encode.</param>
    /// <param name="token">The entropy-coded tokens.</param>
    /// <param name="bitCount">The numbers of following literal bits.</param>
    /// <param name="extraBits">The literal middle bits, with all higher bits clear.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Encode(Vector128<uint> value, out Vector128<uint> token, out Vector128<uint> bitCount, out Vector128<uint> extraBits)
    {
        // A zero split has zero leading and trailing widths, so it is the configuration 0/0/0. That form also handles the value 0,
        // which has no leading one.
        if (this.splitExponent == 0)
        {
            Encode000(value, out token, out bitCount, out extraBits);
            return;
        }

        // The float conversion gives the position e of the leading one and the bits below it without a lane-wise bit scan, as in
        // Encode420. Half of the value fits a signed lane. A positive int below 2^24 converts exactly. From 2^24, half has its leading
        // one at bit 24 to 30, so clearing the low 7 bits leaves at most 24 significant bits, and the conversion is exact. The cleared
        // bits are value bits 1 to 7. They are below the retained leading bits, because e is at least 25 there, and the split exponent
        // and so the leading width are at most 15.
        Vector128<int> half = (value >>> 1).AsInt32();
        Vector128<int> exact = Vector128.AndNot(half, Vector128.GreaterThan(half, Vector128.Create(0xFFFFFF)) & Vector128.Create(0x7F));
        Vector128<uint> floatBits = Vector128.ConvertToSingle(exact).AsUInt32();

        // A value below 2^split is its own token. Half is below 2^(split - 1) exactly then, and the signed compare is native.
        Vector128<uint> small = Vector128.LessThan(half, Vector128.Create(1 << (this.splitExponent - 1))).AsUInt32();

        // For a value of 2^split or more, the float of half has the biased exponent e - 1 + 127 and its mantissa starts with the value
        // bits below the leading one. So floatBits >> (23 - h) is (e + 126) * 2^h plus the h leading bits below the leading one, and
        // minus (126 + split) * 2^h it is (e - split) * 2^h plus those bits: the token field above the trailing bits.
        Vector128<uint> high = (floatBits >>> (23 - this.highBits)) - Vector128.Create((uint)(126 + this.splitExponent) << this.highBits);

        // Half has no bit 0 of the value. The leading bits reach bit 0 only when e equals h. That needs h equal to the split, and then
        // the value is below 2^(h + 1), so half is below 2^h. For other lanes the compare is false, or the lane is a direct token.
        high += value & Vector128.LessThan(half, Vector128.Create(1 << this.highBits)).AsUInt32() & Vector128<uint>.One;

        // The token is 2^split, plus the field above the trailing bits shifted over them, plus the trailing bits. The literal bit count
        // is e less the h leading and the l trailing bits: the biased exponent minus 126 + h + l.
        Vector128<uint> lowMask = Vector128.Create((1U << this.lowBits) - 1);
        token = Vector128.ConditionalSelect(small, value, Vector128.Create(this.splitToken) + (high << this.lowBits) + (value & lowMask));
        bitCount = Vector128.AndNot((floatBits >>> 23) - Vector128.Create((uint)(126 + this.highBits + this.lowBits)), small);

        // The literal bits are the value bits above the trailing bits, below the leading bits. The bit count is at most 31, so the
        // variable shift gives a valid mask. A direct token has a zero bit count, so its mask and its literal bits are 0.
        extraBits = (value >>> this.lowBits) & (Vector128_.ShiftLeftLogicalVariable(Vector128<uint>.One, bitCount) - Vector128<uint>.One);
    }

    /// <summary>
    /// Splits eight values with this configuration, one value in each lane. Each lane gives the same result as the scalar overload.
    /// </summary>
    /// <param name="value">The unsigned values to encode.</param>
    /// <param name="token">The entropy-coded tokens.</param>
    /// <param name="bitCount">The numbers of following literal bits.</param>
    /// <param name="extraBits">The literal middle bits, with all higher bits clear.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Encode(Vector256<uint> value, out Vector256<uint> token, out Vector256<uint> bitCount, out Vector256<uint> extraBits)
    {
        // The steps are the same as in the 128-bit overload.
        if (this.splitExponent == 0)
        {
            Encode000(value, out token, out bitCount, out extraBits);
            return;
        }

        Vector256<int> half = (value >>> 1).AsInt32();
        Vector256<int> exact = Vector256.AndNot(half, Vector256.GreaterThan(half, Vector256.Create(0xFFFFFF)) & Vector256.Create(0x7F));
        Vector256<uint> floatBits = Vector256.ConvertToSingle(exact).AsUInt32();
        Vector256<uint> small = Vector256.LessThan(half, Vector256.Create(1 << (this.splitExponent - 1))).AsUInt32();
        Vector256<uint> high = (floatBits >>> (23 - this.highBits)) - Vector256.Create((uint)(126 + this.splitExponent) << this.highBits);
        high += value & Vector256.LessThan(half, Vector256.Create(1 << this.highBits)).AsUInt32() & Vector256<uint>.One;
        Vector256<uint> lowMask = Vector256.Create((1U << this.lowBits) - 1);
        token = Vector256.ConditionalSelect(small, value, Vector256.Create(this.splitToken) + (high << this.lowBits) + (value & lowMask));
        bitCount = Vector256.AndNot((floatBits >>> 23) - Vector256.Create((uint)(126 + this.highBits + this.lowBits)), small);
        extraBits = (value >>> this.lowBits) & (Vector256_.ShiftLeftLogicalVariable(Vector256<uint>.One, bitCount) - Vector256<uint>.One);
    }

    /// <summary>
    /// Splits sixteen values with this configuration, one value in each lane. Each lane gives the same result as the scalar overload.
    /// </summary>
    /// <param name="value">The unsigned values to encode.</param>
    /// <param name="token">The entropy-coded tokens.</param>
    /// <param name="bitCount">The numbers of following literal bits.</param>
    /// <param name="extraBits">The literal middle bits, with all higher bits clear.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Encode(Vector512<uint> value, out Vector512<uint> token, out Vector512<uint> bitCount, out Vector512<uint> extraBits)
    {
        // The steps are the same as in the 128-bit overload.
        if (this.splitExponent == 0)
        {
            Encode000(value, out token, out bitCount, out extraBits);
            return;
        }

        Vector512<int> half = (value >>> 1).AsInt32();
        Vector512<int> exact = Vector512.AndNot(half, Vector512.GreaterThan(half, Vector512.Create(0xFFFFFF)) & Vector512.Create(0x7F));
        Vector512<uint> floatBits = Vector512.ConvertToSingle(exact).AsUInt32();
        Vector512<uint> small = Vector512.LessThan(half, Vector512.Create(1 << (this.splitExponent - 1))).AsUInt32();
        Vector512<uint> high = (floatBits >>> (23 - this.highBits)) - Vector512.Create((uint)(126 + this.splitExponent) << this.highBits);
        high += value & Vector512.LessThan(half, Vector512.Create(1 << this.highBits)).AsUInt32() & Vector512<uint>.One;
        Vector512<uint> lowMask = Vector512.Create((1U << this.lowBits) - 1);
        token = Vector512.ConditionalSelect(small, value, Vector512.Create(this.splitToken) + (high << this.lowBits) + (value & lowMask));
        bitCount = Vector512.AndNot((floatBits >>> 23) - Vector512.Create((uint)(126 + this.highBits + this.lowBits)), small);
        extraBits = (value >>> this.lowBits) & (Vector512_.ShiftLeftLogicalVariable(Vector512<uint>.One, bitCount) - Vector512<uint>.One);
    }

    /// <summary>
    /// Reconstructs one unsigned value without allowing malformed widths to wrap a machine shift.
    /// </summary>
    /// <param name="reader">The bounded bit reader.</param>
    /// <param name="token">The entropy-coded token.</param>
    /// <returns>The reconstructed unsigned value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint Expand(ref JxlBitReader reader, uint token)
    {
        if (token < this.splitToken)
        {
            return token;
        }

        // If the token is more than the direct-value range, it stores a length index and the leading and trailing value bits. The code inserts the implicit
        // leading one and reads only the middle bits from the stream. It checks the reconstructed width first, because C# masks an out-of-range shift count.
        // libjxl masks the width, which gives a wrong value with no error. This decoder rejects that width, as the fixed 4/2/0
        // path does.
        int tokenBits = this.highBits + this.lowBits;
        uint bits = (uint)(this.splitExponent - tokenBits) + ((token - this.splitToken) >> tokenBits);
        if (bits + (uint)tokenBits >= 32)
        {
            throw new InvalidImageContentException("The JPEG XL hybrid integer exceeds 32 bits.");
        }

        uint low = token & ((1U << this.lowBits) - 1);
        uint high = ((token >> this.lowBits) & ((1U << this.highBits) - 1)) | (1U << this.highBits);
        return (((high << (int)bits) | reader.ReadBits((int)bits)) << this.lowBits) | low;
    }
}
