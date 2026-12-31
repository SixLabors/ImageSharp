// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Bmp;

/// <summary>
/// Writes decoded RLE runs straight into the image rows, in the order of the stored rows.
/// </summary>
/// <remarks>
/// <para>
/// An RLE bitmap is one sequence of pixels: the stored rows one after the other, each <c>width</c> pixels. A run
/// can continue past the end of a row into the next row. The writer keeps the position in that sequence, and splits
/// each run at the row ends. Thus the decoder needs no buffer for the full image.
/// </para>
/// <para>
/// An end of line ends the row in which the line started, also when the runs of the line hold more pixels than that row.
/// Some encoders write such lines. ImageMagick, for example, also compresses the padding of each row. Thus the position moves
/// back to the start of the next row, and the next line replaces the extra pixels.
/// </para>
/// <para>
/// A run writes each pixel, or an end of line, a delta or an end of bitmap writes it with the skipped pixel color. When the
/// last line writes the last pixel, the image is complete. A run or a skip that continues past the last pixel has nothing more
/// to change, so the writer discards the rest of it.
/// </para>
/// <para>
/// The writer keeps the span of the current image row, so a run inside a row writes with no row lookup.
/// </para>
/// </remarks>
/// <typeparam name="TPixel">The pixel format.</typeparam>
internal ref partial struct BmpRleWriter<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private readonly Buffer2D<TPixel> pixels;
    private readonly int width;
    private readonly int height;
    private readonly bool inverted;
    private readonly TPixel skipped;

    // The position: pixel x of stored row y. Stored row 0 is the bottom image row unless the bitmap is inverted.
    private int x;
    private int y;

    // The stored row in which the current line started. A run past the end of that row moves y, but not lineY.
    private int lineY;

    // The image row of stored row y. It is empty when the position is past the last pixel.
    private Span<TPixel> row;

    /// <summary>
    /// Initializes a new instance of the <see cref="BmpRleWriter{TPixel}"/> struct.
    /// </summary>
    /// <param name="pixels">The image pixels.</param>
    /// <param name="inverted">Whether the first stored row is the top image row.</param>
    /// <param name="skipped">The color of the pixels that the data skips.</param>
    public BmpRleWriter(Buffer2D<TPixel> pixels, bool inverted, TPixel skipped)
    {
        this.pixels = pixels;
        this.width = pixels.Width;
        this.height = pixels.Height;
        this.inverted = inverted;
        this.skipped = skipped;
        this.row = this.RowOf(0);
    }

    /// <summary>
    /// Gets a value indicating whether each pixel of the image has its final color.
    /// </summary>
    /// <remarks>
    /// Before the last line, an end of line can still move the position back into the image.
    /// </remarks>
    public readonly bool IsComplete => this.IsPastEnd && this.lineY >= this.height - 1;

    /// <summary>
    /// Gets a value indicating whether the position is past the last pixel.
    /// </summary>
    private readonly bool IsPastEnd => this.y >= this.height;

    /// <summary>
    /// Writes <paramref name="count"/> pixels of one color.
    /// </summary>
    /// <param name="value">The color.</param>
    /// <param name="count">The pixel count.</param>
    public void Fill(TPixel value, long count)
    {
        while (count > 0 && !this.IsPastEnd)
        {
            Span<TPixel> span = this.Take(count);
            span.Fill(value);
            count -= span.Length;
        }
    }

    /// <summary>
    /// Writes <paramref name="count"/> pixels that alternate between two colors, <paramref name="first"/> first.
    /// </summary>
    /// <remarks>
    /// Pixel i of the run is <paramref name="first"/> for an even i and <paramref name="second"/> for an odd i.
    /// A row end can split the run after an odd pixel count. The next part then starts with an odd i. Thus the two
    /// colors swap for that part, and the even and odd rule holds again from its first pixel.
    /// </remarks>
    /// <param name="first">The color of the even pixels.</param>
    /// <param name="second">The color of the odd pixels.</param>
    /// <param name="count">The pixel count.</param>
    public void FillPair(TPixel first, TPixel second, int count)
    {
        while (count > 0 && !this.IsPastEnd)
        {
            Span<TPixel> span = this.Take(count);
            ref TPixel destination = ref MemoryMarshal.GetReference(span);
            int length = span.Length;
            int i = 0;

            // Bounds: i + 1 < length keeps both stores of a pair inside the span.
            for (; i + 1 < length; i += 2)
            {
                Unsafe.Add(ref destination, (uint)i) = first;
                Unsafe.Add(ref destination, (uint)(i + 1)) = second;
            }

            if (i < length)
            {
                Unsafe.Add(ref destination, (uint)i) = first;
                (first, second) = (second, first);
            }

            count -= length;
        }
    }

    /// <summary>
    /// Writes one pixel for each 8-bit palette index.
    /// </summary>
    /// <param name="indices">The palette indices, one byte for each pixel.</param>
    /// <param name="palette">The palette, converted to <typeparamref name="TPixel"/>, with 256 entries.</param>
    public void Write(scoped ReadOnlySpan<byte> indices, scoped ReadOnlySpan<TPixel> palette)
    {
        while (indices.Length > 0 && !this.IsPastEnd)
        {
            Span<TPixel> span = this.Take(indices.Length);
            PaletteExpander.Expand<TPixel, PaletteExpander.Index8Operator>(indices[..span.Length], palette, span);
            indices = indices[span.Length..];
        }
    }

    /// <summary>
    /// Writes one pixel for each 4-bit palette index of packed data: two indices in each byte, high nibble first.
    /// </summary>
    /// <remarks>
    /// Pixel i of the run is in byte i / 2: the high nibble for an even i, the low nibble for an odd i. Each part of
    /// the run inside one row expands in one pass with the 4-bit index operator. A row end can split the run after an
    /// odd pixel count. The next part then starts on a low nibble. Thus that part writes its first pixel alone, and
    /// the rest of the part starts on a high nibble again.
    /// </remarks>
    /// <param name="packed">The packed indices. It holds at least (count + 1) / 2 bytes.</param>
    /// <param name="count">The pixel count.</param>
    /// <param name="palette">The palette, converted to <typeparamref name="TPixel"/>, with 256 entries.</param>
    public void Write4(scoped ReadOnlySpan<byte> packed, int count, scoped ReadOnlySpan<TPixel> palette)
    {
        // 'first' is the run index of the next pixel to write.
        int first = 0;
        while (first < count && !this.IsPastEnd)
        {
            Span<TPixel> span = this.Take(count - first);
            int i = 0;

            if ((first & 1) != 0)
            {
                // The part starts on the low nibble of byte first / 2. AND 0xF keeps the low nibble.
                span[0] = palette[packed[first >> 1] & 0xF];
                i = 1;
            }

            // Pixel first + i is even, so it is the high nibble of byte (first + i) / 2.
            PaletteExpander.Expand<TPixel, PaletteExpander.Index4Operator>(packed[((first + i) >> 1)..], palette, span[i..]);
            first += span.Length;
        }
    }

    /// <summary>
    /// Writes one pixel for each stored B, G, R triplet.
    /// </summary>
    /// <param name="configuration">The configuration of the bulk pixel conversion.</param>
    /// <param name="bgr">The triplets.</param>
    public void WriteBgr24(Configuration configuration, scoped ReadOnlySpan<byte> bgr)
    {
        int count = bgr.Length / 3;
        while (count > 0 && !this.IsPastEnd)
        {
            Span<TPixel> span = this.Take(count);
            PixelOperations<TPixel>.Instance.From(configuration, MemoryMarshal.Cast<byte, Bgr24>(bgr)[..span.Length], span);
            bgr = bgr[(span.Length * 3)..];
            count -= span.Length;
        }
    }

    /// <summary>
    /// Writes <paramref name="count"/> pixels with the skipped pixel color.
    /// </summary>
    /// <param name="count">The pixel count.</param>
    public void Skip(long count) => this.Fill(this.skipped, count);

    /// <summary>
    /// Moves the position <paramref name="rows"/> rows down and <paramref name="columns"/> pixels right, and skips the pixels
    /// between the two positions.
    /// </summary>
    /// <param name="columns">The column count.</param>
    /// <param name="rows">The row count.</param>
    public void Delta(int columns, int rows)
    {
        // In the pixel sequence, the move is rows * width + columns pixels. The current line continues in the new row.
        this.Skip(((long)rows * this.width) + columns);
        this.lineY += rows;
    }

    /// <summary>
    /// Ends the current line. The position moves to the start of the row after the row in which the line started.
    /// </summary>
    public void EndOfLine()
    {
        // When y is not lineY, the line has filled its row, and there is nothing to skip.
        if (this.y == this.lineY)
        {
            this.Skip(this.width - this.x);
        }

        this.lineY++;
        this.x = 0;
        this.y = this.lineY;
        this.row = this.RowOf(this.y);
    }

    /// <summary>
    /// Skips all pixels that are not written.
    /// </summary>
    public void EndOfBitmap()
    {
        while (!this.IsPastEnd)
        {
            this.Skip(this.width - this.x);
        }

        // No line follows.
        this.lineY = this.height;
    }

    /// <summary>
    /// Takes the next pixels of the current row, at most <paramref name="count"/>, and moves the position past them.
    /// </summary>
    /// <remarks>
    /// The callers take pixels only while <see cref="IsPastEnd"/> is false, so the position is inside the image.
    /// </remarks>
    /// <param name="count">The pixel count that the caller has to write. It is more than 0.</param>
    /// <returns>The pixels to write. The span has at least one pixel.</returns>
    private Span<TPixel> Take(long count)
    {
        int length = (int)Math.Min(count, this.width - this.x);
        Span<TPixel> span = this.row.Slice(this.x, length);

        this.x += length;
        if (this.x == this.width)
        {
            this.x = 0;
            this.y++;
            this.row = this.RowOf(this.y);
        }

        return span;
    }

    /// <summary>
    /// Gets the image row of a stored row.
    /// </summary>
    /// <param name="storedRow">The stored row index.</param>
    /// <returns>The image row, or an empty span when <paramref name="storedRow"/> is past the last row.</returns>
    private readonly Span<TPixel> RowOf(int storedRow)
    {
        if (storedRow >= this.height)
        {
            return default;
        }

        // Stored row 0 is the bottom image row, unless the bitmap is inverted (stored top down).
        int imageRow = this.inverted ? storedRow : this.height - storedRow - 1;
        return this.pixels.DangerousGetRowSpan(imageRow);
    }
}
