// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Jxl.Components.VarDct;

/// <summary>
/// Contains the fixed context tables of the VarDCT AC coefficient entropy coding, shared by the decoder and the encoder.
/// </summary>
/// <remarks>
/// The AC contexts of one histogram set are the nonzero-count contexts, <c>predictionBucket * blockContextCount + blockContext</c>, then
/// the coefficient-density contexts of each block context, <c>blockContextCount * 37 + blockContext * 458 + density</c>.
/// </remarks>
internal static class JxlAcContexts
{
    /// <summary>
    /// Gets the format's default block map. The large coefficient-order families share the same context.
    /// </summary>
    /// <remarks>
    /// The map index is <c>component * 13 + orderFamily</c>, with the components in Y, X, B order.
    /// </remarks>
    public static ReadOnlySpan<byte> DefaultBlockContextMap =>
    [
        0, 1, 2, 2, 3, 3, 4, 5, 6, 6, 6, 6, 6,
        7, 8, 9, 9, 10, 11, 12, 13, 14, 14, 14, 14, 14,
        7, 8, 9, 9, 10, 11, 12, 13, 14, 14, 14, 14, 14
    ];

    /// <summary>
    /// Gets the format's frequency-position buckets, already multiplied by two for the previous-symbol context bit.
    /// </summary>
    /// <remarks>
    /// The entries are 32-bit, so the vector AC tokenizer reads them with 32-bit gathers.
    /// </remarks>
    public static ReadOnlySpan<int> CoefficientFrequencyContexts =>
    [

        // These are the coefficient-frequency context buckets. Index zero is unused: AC scanning starts after the LLF prefix.
        0, 0, 2, 4, 6, 8, 10, 12, 14, 16, 18, 20, 22, 24, 26, 28,
        30, 30, 32, 32, 34, 34, 36, 36, 38, 38, 40, 40, 42, 42, 44, 44,
        46, 46, 46, 46, 48, 48, 48, 48, 50, 50, 50, 50, 52, 52, 52, 52,
        54, 54, 54, 54, 56, 56, 56, 56, 58, 58, 58, 58, 60, 60, 60, 60
    ];

    /// <summary>
    /// Gets the format's remaining-nonzero buckets, already multiplied by two for the previous-symbol context bit.
    /// </summary>
    /// <remarks>
    /// The entries are 32-bit, so the vector AC tokenizer reads them with 32-bit gathers.
    /// </remarks>
    public static ReadOnlySpan<int> CoefficientNonzeroContexts =>
    [
        0, 0, 62, 124, 124, 186, 186, 186, 186, 246, 246, 246, 246, 304, 304, 304,
        304, 304, 304, 304, 304, 360, 360, 360, 360, 360, 360, 360, 360, 360, 360, 360,
        360, 412, 412, 412, 412, 412, 412, 412, 412, 412, 412, 412, 412, 412, 412, 412,
        412, 412, 412, 412, 412, 412, 412, 412, 412, 412, 412, 412, 412, 412, 412, 412
    ];

    /// <summary>
    /// Gets the nonzero-count bucket of a predicted nonzero count: the count itself below 8, then one bucket for each two counts.
    /// </summary>
    /// <param name="predicted">The predicted nonzero count, from 0 to 64.</param>
    /// <returns>The bucket, from 0 to 36.</returns>
    public static int GetPredictionBucket(int predicted) => predicted < 8 ? predicted : 4 + (predicted / 2);
}
