// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Compression;

/// <summary>
/// Receives the tokens that an LZ77 parse of <see cref="Lz77Parser"/> chooses.
/// </summary>
/// <remarks>
/// The parse calls the methods in stream order. Each token starts at the position after the end of the previous token, so the tokens
/// cover each position one time. Each codec implements its own token storage as a struct, so the parse calls it with no interface dispatch.
/// </remarks>
internal interface ILz77TokenWriter
{
    /// <summary>
    /// Writes the value at a position as a literal.
    /// </summary>
    /// <param name="position">The flat position of the value.</param>
    public void WriteLiteral(int position);

    /// <summary>
    /// Writes a copy of earlier values.
    /// </summary>
    /// <param name="position">The flat position of the first value of the copy.</param>
    /// <param name="length">The number of values of the copy. It is at least the shortest copy length of the parse.</param>
    /// <param name="distance">
    /// The backward distance in values. <see cref="Lz77DistanceCodes.GetSymbol"/> gives the distance symbol for the distance multiplier.
    /// </param>
    public void WriteCopy(int position, int length, int distance);
}
