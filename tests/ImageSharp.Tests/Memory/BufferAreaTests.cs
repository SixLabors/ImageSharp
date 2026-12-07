// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.
using SixLabors.ImageSharp.Memory;

// ReSharper disable InconsistentNaming
namespace SixLabors.ImageSharp.Tests.Memory;

public class BufferAreaTests
{
    private readonly TestMemoryAllocator memoryAllocator = new();

    [Fact]
    public void Construct()
    {
        using Buffer2D<int> buffer = this.memoryAllocator.Allocate2D<int>(10, 20);
        Rectangle rectangle = new(3, 2, 5, 6);
        Buffer2DRegion<int> area = new(buffer, rectangle);

        Assert.Equal(buffer, area.Buffer);
        Assert.Equal(rectangle, area.Bounds);
    }

    private Buffer2D<int> CreateTestBuffer(int w, int h)
    {
        Buffer2D<int> buffer = this.memoryAllocator.Allocate2D<int>(w, h);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                buffer[x, y] = (y * 100) + x;
            }
        }

        return buffer;
    }

    [Theory]
    [InlineData(1000, 2, 3, 2, 2)]
    [InlineData(1000, 5, 4, 3, 2)]
    [InlineData(200, 2, 3, 2, 2)]
    [InlineData(200, 5, 4, 3, 2)]
    public void Indexer(int bufferCapacity, int rx, int ry, int x, int y)
    {
        this.memoryAllocator.BufferCapacityInBytes = sizeof(int) * bufferCapacity;
        using Buffer2D<int> buffer = this.CreateTestBuffer(20, 30);
        Rectangle r = new(rx, ry, 5, 6);

        Buffer2DRegion<int> region = buffer.GetRegion(r);

        int value = region[x, y];
        int expected = ((ry + y) * 100) + rx + x;
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData(1000, 2, 3, 2, 5, 6)]
    [InlineData(1000, 5, 4, 3, 6, 5)]
    [InlineData(200, 2, 3, 2, 5, 6)]
    [InlineData(200, 5, 4, 3, 6, 5)]
    public void GetRowSpan(int bufferCapacity, int rx, int ry, int y, int w, int h)
    {
        this.memoryAllocator.BufferCapacityInBytes = sizeof(int) * bufferCapacity;

        using Buffer2D<int> buffer = this.CreateTestBuffer(20, 30);
        Rectangle r = new(rx, ry, w, h);

        Buffer2DRegion<int> region = buffer.GetRegion(r);

        Span<int> span = region.DangerousGetRowSpan(y);

        Assert.Equal(w, span.Length);

        for (int i = 0; i < w; i++)
        {
            int expected = ((ry + y) * 100) + rx + i;
            int value = span[i];

            Assert.Equal(expected, value);
        }
    }

    [Fact]
    public void GetSubArea()
    {
        using Buffer2D<int> buffer = this.CreateTestBuffer(20, 30);
        Buffer2DRegion<int> area0 = buffer.GetRegion(6, 8, 10, 10);

        Buffer2DRegion<int> area1 = area0.GetSubRegion(4, 4, 5, 5);

        Rectangle expectedRect = new(10, 12, 5, 5);

        Assert.Equal(buffer, area1.Buffer);
        Assert.Equal(expectedRect, area1.Bounds);

        int value00 = (12 * 100) + 10;
        Assert.Equal(value00, area1[0, 0]);
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(40)]
    public void GetReferenceToOrigin(int bufferCapacity)
    {
        this.memoryAllocator.BufferCapacityInBytes = sizeof(int) * bufferCapacity;

        using Buffer2D<int> buffer = this.CreateTestBuffer(20, 30);
        Buffer2DRegion<int> area0 = buffer.GetRegion(6, 8, 10, 10);

        ref int r = ref area0.GetReferenceToOrigin();

        int expected = buffer[6, 8];
        Assert.Equal(expected, r);
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(70)]
    public void Clear_FullArea(int bufferCapacity)
    {
        this.memoryAllocator.BufferCapacityInBytes = sizeof(int) * bufferCapacity;

        using Buffer2D<int> buffer = this.CreateTestBuffer(22, 13);
        int[] emptyRow = new int[22];
        buffer.GetRegion().Clear();

        for (int y = 0; y < 13; y++)
        {
            Span<int> row = buffer.DangerousGetRowSpan(y);
            Assert.True(row.SequenceEqual(emptyRow));
        }
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(40)]
    public void Clear_SubArea(int bufferCapacity)
    {
        this.memoryAllocator.BufferCapacityInBytes = sizeof(int) * bufferCapacity;

        using Buffer2D<int> buffer = this.CreateTestBuffer(20, 30);
        Buffer2DRegion<int> region = buffer.GetRegion(5, 5, 10, 10);
        region.Clear();

        Assert.NotEqual(0, buffer[4, 4]);
        Assert.NotEqual(0, buffer[15, 15]);

        Assert.Equal(0, buffer[5, 5]);
        Assert.Equal(0, buffer[14, 14]);

        for (int y = region.Bounds.Y; y < region.Bounds.Bottom; y++)
        {
            Span<int> span = buffer.DangerousGetRowSpan(y).Slice(region.Bounds.X, region.Width);
            Assert.True(span.SequenceEqual(new int[region.Width]));
        }
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(40)]
    public void CopyTo_LargerDestination_CopiesToTopLeft(int bufferCapacity)
    {
        this.memoryAllocator.BufferCapacityInBytes = sizeof(int) * bufferCapacity;

        using Buffer2D<int> source = this.CreateTestBuffer(20, 30);
        using Buffer2D<int> destination = this.memoryAllocator.Allocate2D<int>(20, 30, AllocationOptions.Clean);
        source.GetRegion(5, 5, 10, 10).CopyTo(destination.GetRegion(2, 3, 12, 11));

        for (int y = 0; y < 30; y++)
        {
            for (int x = 0; x < 20; x++)
            {
                bool copied = x >= 2 && x < 12 && y >= 3 && y < 13;
                int expected = copied ? source[x + 3, y + 2] : 0;
                Assert.Equal(expected, destination[x, y]);
            }
        }
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(40)]
    public void CopyTo_FullAreaToLargerFullArea_CopiesToTopLeft(int bufferCapacity)
    {
        this.memoryAllocator.BufferCapacityInBytes = sizeof(int) * bufferCapacity;

        using Buffer2D<int> source = this.CreateTestBuffer(10, 12);
        using Buffer2D<int> destination = this.memoryAllocator.Allocate2D<int>(13, 14, AllocationOptions.Clean);
        source.GetRegion().CopyTo(destination.GetRegion());

        for (int y = 0; y < 14; y++)
        {
            for (int x = 0; x < 13; x++)
            {
                int expected = x < 10 && y < 12 ? source[x, y] : 0;
                Assert.Equal(expected, destination[x, y]);
            }
        }
    }

    [Theory]
    [InlineData(9, 10)]
    [InlineData(10, 9)]
    public void CopyTo_SmallerDestination_Throws(int width, int height)
    {
        using Buffer2D<int> source = this.CreateTestBuffer(20, 30);
        using Buffer2D<int> destination = this.memoryAllocator.Allocate2D<int>(20, 30);
        Assert.Throws<ArgumentOutOfRangeException>(() => source.GetRegion(5, 5, 10, 10).CopyTo(destination.GetRegion(0, 0, width, height)));
    }

    [Theory]
    [InlineData(1000, 0, 1)]
    [InlineData(1000, 0, -1)]
    [InlineData(1000, 2, 3)]
    [InlineData(1000, -2, -3)]
    [InlineData(1000, 3, 0)]
    [InlineData(1000, -3, 0)]
    [InlineData(40, 0, 1)]
    [InlineData(40, 2, 3)]
    [InlineData(40, -2, -3)]
    [InlineData(40, 3, 0)]
    [InlineData(40, -3, 0)]
    public void CopyTo_OverlappingRegions_CopiesSourceValues(int bufferCapacity, int offsetX, int offsetY)
    {
        this.memoryAllocator.BufferCapacityInBytes = sizeof(int) * bufferCapacity;

        // The test buffer holds (y * 100) + x, so the expected value comes from the source coordinates before the copy.
        // Elements outside the destination keep their own value.
        using Buffer2D<int> buffer = this.CreateTestBuffer(20, 30);
        Rectangle destination = new(5 + offsetX, 5 + offsetY, 10, 10);
        buffer.GetRegion(5, 5, 10, 10).CopyTo(buffer.GetRegion(destination));

        for (int y = 0; y < 30; y++)
        {
            for (int x = 0; x < 20; x++)
            {
                int expected = destination.Contains(x, y) ? ((y - offsetY) * 100) + x - offsetX : (y * 100) + x;
                Assert.Equal(expected, buffer[x, y]);
            }
        }
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 4)]
    [InlineData(4, 0)]
    public void CopyTo_EmptyRegion_DoesNotChangeDestination(int width, int height)
    {
        using Buffer2D<int> source = this.CreateTestBuffer(20, 30);
        using Buffer2D<int> destination = this.CreateTestBuffer(20, 30);
        default(Buffer2DRegion<int>).CopyTo(default);
        source.GetRegion(5, 5, width, height).CopyTo(destination.GetRegion(2, 3, width, height));
        default(Buffer2DRegion<int>).CopyTo(destination.GetRegion());

        for (int y = 0; y < 30; y++)
        {
            for (int x = 0; x < 20; x++)
            {
                Assert.Equal((y * 100) + x, destination[x, y]);
            }
        }
    }

    [Fact]
    public void CopyTo_StridedFullArea_CopiesToTopLeft()
    {
        // A stride of 23 leaves 3 padding elements after each row. The copy must skip them.
        const int stride = 23;
        int[] values = new int[(11 * stride) + 20];
        for (int y = 0; y < 12; y++)
        {
            for (int x = 0; x < stride && (y * stride) + x < values.Length; x++)
            {
                values[(y * stride) + x] = x < 20 ? (y * 100) + x : -1;
            }
        }

        using Buffer2D<int> source = Buffer2D<int>.WrapMemory(values, 20, 12, stride);
        using Buffer2D<int> destination = this.memoryAllocator.Allocate2D<int>(21, 13, AllocationOptions.Clean);
        source.GetRegion().CopyTo(destination.GetRegion());

        for (int y = 0; y < 13; y++)
        {
            for (int x = 0; x < 21; x++)
            {
                int expected = x < 20 && y < 12 ? (y * 100) + x : 0;
                Assert.Equal(expected, destination[x, y]);
            }
        }
    }
}
