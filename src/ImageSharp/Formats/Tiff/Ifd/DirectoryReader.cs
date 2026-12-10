// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Formats.Tiff.Constants;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;

namespace SixLabors.ImageSharp.Formats.Tiff;

/// <summary>
/// The TIFF IFD reader class.
/// </summary>
internal class DirectoryReader
{
    private const int DirectoryMax = 65534;

    private readonly Stream stream;

    private readonly MemoryAllocator allocator;

    private ulong nextIfdOffset;

    public DirectoryReader(Stream stream, MemoryAllocator allocator)
    {
        this.stream = stream;
        this.allocator = allocator;
    }

    /// <summary>
    /// Gets the byte order.
    /// </summary>
    public ByteOrder ByteOrder { get; private set; }

    public bool IsBigTiff { get; private set; }

    /// <summary>
    /// Reads image file directories.
    /// </summary>
    /// <returns>Image file directories.</returns>
    public IList<ExifProfile> Read()
    {
        this.ByteOrder = ReadByteOrder(this.stream);
        HeaderReader headerReader = new(this.stream, this.ByteOrder);
        headerReader.ReadFileHeader();

        this.nextIfdOffset = headerReader.FirstIfdOffset;
        this.IsBigTiff = headerReader.IsBigTiff;

        return this.ReadIfds(headerReader.IsBigTiff);
    }

    private static ByteOrder ReadByteOrder(Stream stream)
    {
        Span<byte> headerBytes = stackalloc byte[2];

        if (stream.Read(headerBytes) != 2)
        {
            throw TiffThrowHelper.ThrowInvalidHeader();
        }

        if (headerBytes[0] == TiffConstants.ByteOrderLittleEndian && headerBytes[1] == TiffConstants.ByteOrderLittleEndian)
        {
            return ByteOrder.LittleEndian;
        }

        if (headerBytes[0] == TiffConstants.ByteOrderBigEndian && headerBytes[1] == TiffConstants.ByteOrderBigEndian)
        {
            return ByteOrder.BigEndian;
        }

        throw TiffThrowHelper.ThrowInvalidHeader();
    }

    private List<ExifProfile> ReadIfds(bool isBigTiff)
    {
        List<EntryReader> readers = [];

        // TIFF allows directories at any offset, so a chain that goes backwards in the file is valid.
        // Only a directory offset that has already been read means the chain loops.
        HashSet<ulong> visitedOffsets = new(4);
        ulong bigValueBytes = 0;
        while (this.nextIfdOffset != 0 && this.nextIfdOffset < (ulong)this.stream.Length)
        {
            if (!visitedOffsets.Add(this.nextIfdOffset))
            {
                TiffThrowHelper.ThrowImageFormatException("TIFF image contains circular directory offsets");
            }

            EntryReader reader = new(this.stream, this.ByteOrder, this.allocator);
            reader.ReadTags(isBigTiff, this.nextIfdOffset);

            // Each out-of-line value becomes a managed array that its profile keeps, and the allocator limits do not count
            // these arrays. Each value is in the stream, but many directories can point to the same bytes. So the sum of
            // the value sizes is checked against the stream length before the values are read. A stream cannot hold
            // more separate value bytes than its own length. The sum never exceeds the stream length, so the subtraction
            // cannot underflow and the addition cannot overflow.
            ulong streamLength = (ulong)this.stream.Length;
            foreach ((ulong Offset, ExifDataType DataType, ulong NumberOfComponents, ExifValue Exif) value in reader.BigValues)
            {
                ulong size = value.NumberOfComponents * ExifDataTypes.GetSize(value.DataType);
                if (size > streamLength - bigValueBytes)
                {
                    TiffThrowHelper.ThrowInvalidImageContentException("The TIFF directory values exceed the length of the stream.");
                }

                bigValueBytes += size;
            }

            if (reader.BigValues.Count > 0)
            {
                reader.BigValues.Sort((t1, t2) => t1.Offset.CompareTo(t2.Offset));

                // this means that most likely all elements are placed  before next IFD
                if (reader.BigValues[0].Offset < reader.NextIfdOffset)
                {
                    reader.ReadBigValues();
                }
            }

            this.nextIfdOffset = reader.NextIfdOffset;
            readers.Add(reader);

            if (readers.Count >= DirectoryMax)
            {
                TiffThrowHelper.ThrowImageFormatException("TIFF image contains too many directories");
            }
        }

        List<ExifProfile> list = new(readers.Count);
        foreach (EntryReader reader in readers)
        {
            reader.ReadBigValues();
            ExifProfile profile = new(reader.Values, reader.InvalidTags);
            list.Add(profile);
        }

        return list;
    }
}
