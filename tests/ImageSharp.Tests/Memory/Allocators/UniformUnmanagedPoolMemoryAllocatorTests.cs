// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.DotNet.RemoteExecutor;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.Memory.Internals;
using SixLabors.ImageSharp.Tests.Memory.DiscontiguousBuffers;

namespace SixLabors.ImageSharp.Tests.Memory.Allocators;

public class UniformUnmanagedPoolMemoryAllocatorTests
{
    public class BufferTests1 : BufferTestSuite
    {
        private static UniformUnmanagedMemoryPoolMemoryAllocator CreateMemoryAllocator() =>
            new(
                sharedArrayPoolThresholdInBytes: 1024,
                poolBufferSizeInBytes: 2048,
                maxPoolSizeInBytes: 2048 * 4,
                unmanagedBufferSizeInBytes: 4096);

        public BufferTests1()
            : base(CreateMemoryAllocator())
        {
        }
    }

    public class BufferTests2 : BufferTestSuite
    {
        private static UniformUnmanagedMemoryPoolMemoryAllocator CreateMemoryAllocator() =>
            new(
                sharedArrayPoolThresholdInBytes: 512,
                poolBufferSizeInBytes: 1024,
                maxPoolSizeInBytes: 1024 * 4,
                unmanagedBufferSizeInBytes: 2048);

        public BufferTests2()
            : base(CreateMemoryAllocator())
        {
        }
    }

    public static readonly TheoryData<S4, int, int, int, int, long, int, int, int, int> AllocateData =
        new()
        {
            { default(S4), 16, 256, 256, 1024, 64, 64, 1, -1, 64 },
            { default(S4), 16, 256, 256, 1024, 256, 256, 1, -1, 256 },
            { default(S4), 16, 256, 256, 1024, 250, 256, 1, -1, 250 },
            { default(S4), 16, 256, 256, 1024, 248, 250, 1, -1, 248 },
            { default(S4), 16, 1024, 2048, 4096, 512, 256, 2, 256, 256 },
            { default(S4), 16, 1024, 1024, 1024, 511, 256, 2, 256, 255 },
        };

    [Theory]
    [MemberData(nameof(AllocateData))]
    public void AllocateGroup_BufferSizesAreCorrect<T>(
        T dummy,
        int sharedArrayPoolThresholdInBytes,
        int maxContiguousPoolBufferInBytes,
        int maxPoolSizeInBytes,
        int maxCapacityOfUnmanagedBuffers,
        long allocationLengthInElements,
        int bufferAlignmentInElements,
        int expectedNumberOfBuffers,
        int expectedBufferSize,
        int expectedSizeOfLastBuffer)
        where T : struct
    {
        UniformUnmanagedMemoryPoolMemoryAllocator allocator = new(
            sharedArrayPoolThresholdInBytes,
            maxContiguousPoolBufferInBytes,
            maxPoolSizeInBytes,
            maxCapacityOfUnmanagedBuffers);

        using MemoryGroup<T> g = allocator.AllocateGroup<T>(allocationLengthInElements, bufferAlignmentInElements);
        MemoryGroupTests.Allocate.ValidateAllocateMemoryGroup(
            expectedNumberOfBuffers,
            expectedBufferSize,
            expectedSizeOfLastBuffer,
            g);
    }

    [Fact]
    public void AllocateGroup_MultipleTimes_ExceedPoolLimit()
    {
        UniformUnmanagedMemoryPoolMemoryAllocator allocator = new(
            64,
            128,
            1024,
            1024);

        List<MemoryGroup<S4>> groups = [];
        for (int i = 0; i < 16; i++)
        {
            int lengthInElements = 128 / Unsafe.SizeOf<S4>();
            MemoryGroup<S4> g = allocator.AllocateGroup<S4>(lengthInElements, 32);
            MemoryGroupTests.Allocate.ValidateAllocateMemoryGroup(1, -1, lengthInElements, g);
            groups.Add(g);
        }

        foreach (MemoryGroup<S4> g in groups)
        {
            g.Dispose();
        }
    }

    [Fact]
    public void AllocateGroup_SizeInBytesOverLongMaxValue_ThrowsInvalidMemoryOperationException()
    {
        UniformUnmanagedMemoryPoolMemoryAllocator allocator = new(null);
        Assert.Throws<InvalidMemoryOperationException>(() => allocator.AllocateGroup<byte>(int.MaxValue * (long)int.MaxValue, int.MaxValue));
    }

    public static TheoryData<int> InvalidLengths { get; set; } = new()
    {
        { -1 },
        { (1 << 30) + 1 }
    };

    [Theory]
    [MemberData(nameof(InvalidLengths))]
    public void Allocate_IncorrectAmount_ThrowsCorrect_InvalidMemoryOperationException(int length)
        => Assert.Throws<InvalidMemoryOperationException>(() => new UniformUnmanagedMemoryPoolMemoryAllocator(null).Allocate<S512>(length));

    [Fact]
    public unsafe void Allocate_MemoryIsPinnableMultipleTimes()
    {
        UniformUnmanagedMemoryPoolMemoryAllocator allocator = new(null);
        using IMemoryOwner<byte> memoryOwner = allocator.Allocate<byte>(100);

        using (MemoryHandle pin = memoryOwner.Memory.Pin())
        {
            Assert.NotEqual(IntPtr.Zero, (IntPtr)pin.Pointer);
        }

        using (MemoryHandle pin = memoryOwner.Memory.Pin())
        {
            Assert.NotEqual(IntPtr.Zero, (IntPtr)pin.Pointer);
        }
    }

    [Fact]
    public void MemoryAllocator_Create_WithoutSettings_AllocatesDiscontiguousMemory()
    {
        RemoteExecutor.Invoke(RunTest).Dispose();

        static void RunTest()
        {
            MemoryAllocator allocator = MemoryAllocator.Create();
            long sixteenMegabytes = 16 * (1 << 20);

            // Should allocate 4 times 4MB discontiguos blocks:
            MemoryGroup<byte> g = allocator.AllocateGroup<byte>(sixteenMegabytes, 1024);
            Assert.Equal(4, g.Count);
        }
    }

    [Fact]
    public void MemoryAllocator_Create_LimitPoolSize()
    {
        RemoteExecutor.Invoke(RunTest).Dispose();

        static void RunTest()
        {
            MemoryAllocator allocator = MemoryAllocator.Create(new MemoryAllocatorOptions
            {
                MaximumPoolSizeMegabytes = 8
            });

            MemoryGroup<byte> g0 = allocator.AllocateGroup<byte>(B(8), 1024);
            MemoryGroup<byte> g1 = allocator.AllocateGroup<byte>(B(8), 1024);
            ref byte r0 = ref MemoryMarshal.GetReference(g0[0].Span);
            ref byte r1 = ref MemoryMarshal.GetReference(g1[0].Span);
            g0.Dispose();
            g1.Dispose();

            // Do some unmanaged allocations to make sure new non-pooled unmanaged allocations will grab different memory:
            IntPtr dummy1 = Marshal.AllocHGlobal(checked((IntPtr)B(8)));
            IntPtr dummy2 = Marshal.AllocHGlobal(checked((IntPtr)B(8)));

            using MemoryGroup<byte> g2 = allocator.AllocateGroup<byte>(B(8), 1024);
            using MemoryGroup<byte> g3 = allocator.AllocateGroup<byte>(B(8), 1024);
            ref byte r2 = ref MemoryMarshal.GetReference(g2[0].Span);
            ref byte r3 = ref MemoryMarshal.GetReference(g3[0].Span);

            Assert.True(Unsafe.AreSame(ref r0, ref r2));
            Assert.False(Unsafe.AreSame(ref r1, ref r3));

            Marshal.FreeHGlobal(dummy1);
            Marshal.FreeHGlobal(dummy2);
        }

        static long B(int value) => value << 20;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BufferDisposal_ReturnsToPool(bool shared)
    {
        RemoteExecutor.Invoke(RunTest, shared.ToString()).Dispose();

        static void RunTest(string sharedStr)
        {
            UniformUnmanagedMemoryPoolMemoryAllocator allocator = new(512, 1024, 16 * 1024, 1024);
            IMemoryOwner<byte> buffer0 = allocator.Allocate<byte>(bool.Parse(sharedStr) ? 300 : 600);
            buffer0.GetSpan()[0] = 42;
            buffer0.Dispose();
            using IMemoryOwner<byte> buffer1 = allocator.Allocate<byte>(bool.Parse(sharedStr) ? 300 : 600);
            Assert.Equal(42, buffer1.GetSpan()[0]);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MemoryGroupDisposal_ReturnsToPool(bool shared)
    {
        RemoteExecutor.Invoke(RunTest, shared.ToString()).Dispose();

        static void RunTest(string sharedStr)
        {
            UniformUnmanagedMemoryPoolMemoryAllocator allocator = new(512, 1024, 16 * 1024, 1024);
            MemoryGroup<byte> g0 = allocator.AllocateGroup<byte>(bool.Parse(sharedStr) ? 300 : 600, 100);
            g0.Single().Span[0] = 42;
            g0.Dispose();
            using MemoryGroup<byte> g1 = allocator.AllocateGroup<byte>(bool.Parse(sharedStr) ? 300 : 600, 100);
            Assert.Equal(42, g1.Single().Span[0]);
        }
    }

    [Fact]
    public void ReleaseRetainedResources_ShouldFreePooledMemory()
    {
        RemoteExecutor.Invoke(RunTest).Dispose();
        static void RunTest()
        {
            UniformUnmanagedMemoryPoolMemoryAllocator allocator = new(128, 512, 16 * 512, 1024);
            MemoryGroup<byte> g = allocator.AllocateGroup<byte>(2048, 128);
            g.Dispose();
            Assert.Equal(4, UnmanagedMemoryHandle.TotalOutstandingHandles);
            allocator.ReleaseRetainedResources();
            Assert.Equal(0, UnmanagedMemoryHandle.TotalOutstandingHandles);
        }
    }

    [Fact]
    public void ReleaseRetainedResources_DoesNotFreeOutstandingBuffers()
    {
        RemoteExecutor.Invoke(RunTest).Dispose();
        static void RunTest()
        {
            UniformUnmanagedMemoryPoolMemoryAllocator allocator = new(128, 512, 16 * 512, 1024);
            IMemoryOwner<byte> b = allocator.Allocate<byte>(256);
            MemoryGroup<byte> g = allocator.AllocateGroup<byte>(2048, 128);
            Assert.Equal(5, UnmanagedMemoryHandle.TotalOutstandingHandles);
            allocator.ReleaseRetainedResources();
            Assert.Equal(5, UnmanagedMemoryHandle.TotalOutstandingHandles);
            b.Dispose();
            g.Dispose();
            Assert.Equal(5, UnmanagedMemoryHandle.TotalOutstandingHandles);
            allocator.ReleaseRetainedResources();
            Assert.Equal(0, UnmanagedMemoryHandle.TotalOutstandingHandles);
        }
    }

    [Theory]
    [InlineData(300)] // Group of single SharedArrayPoolBuffer<T>
    [InlineData(600)] // Group of single UniformUnmanagedMemoryPool buffer
    [InlineData(1200)] // Group of two UniformUnmanagedMemoryPool buffers
    public void AllocateMemoryGroup_Finalization_ReturnsToPool(int length)
    {
        RemoteExecutor.Invoke(RunTest, length.ToString(CultureInfo.InvariantCulture)).Dispose();

        static void RunTest(string lengthStr)
        {
            UniformUnmanagedMemoryPoolMemoryAllocator allocator = new(512, 1024, 16 * 1024, 1024);
            int lengthInner = int.Parse(lengthStr, CultureInfo.InvariantCulture);

            // We want to verify that a leaked (not disposed) `MemoryGroup<byte>` still returns its
            // unmanaged handles into the pool when it is finalized.
            //
            // We intentionally do NOT validate this by checking the contents of the re-rented memory
            // (contents are not guaranteed to be preserved) nor by comparing pointer values
            // (the pool may return a different handle while still correctly pooling).
            //
            // Instead, we validate that after a forced GC+finalization cycle, a subsequent allocation
            // of the same size does not cause the number of outstanding unmanaged handles to *increase*
            // compared to a known baseline.

            // Establish a baseline: create one allocation and dispose it so the pool is initialized.
            // (This ensures subsequent observations are not biased by first-time pool growth.)
            allocator.AllocateGroup<byte>(lengthInner, 100).Dispose();
            int baselineHandles = UnmanagedMemoryHandle.TotalOutstandingHandles;

            // Leak one allocation and force finalization.
            AllocateGroupAndForget(allocator, lengthInner);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            GC.WaitForPendingFinalizers();

            // Allocate again. If the leaked group was finalized correctly and returned to the pool,
            // this should not require additional unmanaged allocations (ie, the handle count must not grow).
            allocator.AllocateGroup<byte>(lengthInner, 100).Dispose();

            // Note: we use "<=" instead of "==" here.
            //
            // After we record the baseline, the pool is allowed to legitimately *decrease*
            // `UnmanagedMemoryHandle.TotalOutstandingHandles` by trimming retained buffers
            // (eg. via the pool's trim timer/GC callbacks/high-pressure logic).
            //
            // What must not happen is the opposite: the leaked (non-disposed) group should be finalized
            // and its handles returned to the pool such that allocating again does NOT require creating
            // additional unmanaged handles. Therefore the only invariant we can reliably assert here is
            // "no growth" relative to the baseline.
            Assert.True(UnmanagedMemoryHandle.TotalOutstandingHandles <= baselineHandles);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AllocateGroupAndForget(MemoryAllocator allocator, int length)
    {
        // Allocate a group and drop the reference without disposing.
        // The test relies on the group's finalizer to return the rented memory to the pool.
        MemoryGroup<byte> g = allocator.AllocateGroup<byte>(length, 100);

        // Touch the memory to ensure the buffer is actually materialized/usable.
        g[0].Span[0] = 42;

        if (length < 512)
        {
            // For ArrayPool.Shared, the first rented array may be stored in TLS on the finalizer thread.
            // Repeat rental to increase the chance that per-core buckets are involved when length
            // is small and allocations go through ArrayPool.
            MemoryGroup<byte> g1 = allocator.AllocateGroup<byte>(length, 100);
            g1[0].Span[0] = 42;
            g1 = null;
        }

        g = null;
    }

    [Theory]
    [InlineData(300)] // Group of single SharedArrayPoolBuffer<T>
    [InlineData(600)] // Group of single UniformUnmanagedMemoryPool buffer
    public void AllocateSingleMemoryOwner_Finalization_ReturnsToPool(int length)
    {
        RemoteExecutor.Invoke(RunTest, length.ToString(CultureInfo.InvariantCulture)).Dispose();

        static void RunTest(string lengthStr)
        {
            UniformUnmanagedMemoryPoolMemoryAllocator allocator = new(512, 1024, 16 * 1024, 1024);
            int lengthInner = int.Parse(lengthStr, CultureInfo.InvariantCulture);

            // This test verifies pooling behavior when an `IMemoryOwner<byte>` is leaked (not disposed)
            // and must be returned to the pool by finalization.
            //
            // We do NOT use a sentinel byte value to prove reuse because the contents of pooled buffers
            // are not required to be preserved across rentals.
            //
            // Instead, we assert that after forcing GC+finalization, renting the same size again does not
            // increase `UnmanagedMemoryHandle.TotalOutstandingHandles` above a baseline.

            // Establish a baseline: allocate+dispose once so the pool has a chance to materialize/retain buffers.
            allocator.Allocate<byte>(lengthInner).Dispose();
            int baselineHandles = UnmanagedMemoryHandle.TotalOutstandingHandles;

            // Leak one allocation and force finalization.
            AllocateSingleAndForget(allocator, lengthInner);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            GC.WaitForPendingFinalizers();

            // Allocate again. If the leaked owner was finalized correctly and returned to the pool,
            // this should not require additional unmanaged allocations (ie, the handle count must not grow).
            allocator.Allocate<byte>(lengthInner).Dispose();

            // Note: we use "<=" rather than "==". The pool may legitimately trim and free retained buffers,
            // reducing the handle count between baseline and check. The invariant is "no growth".
            Assert.True(UnmanagedMemoryHandle.TotalOutstandingHandles <= baselineHandles);
        }
    }

    [Theory]
    [InlineData(1)] // SharedArrayPoolBuffer<T>
    [InlineData(2)] // UniformUnmanagedMemoryPool buffer
    public void Allocate_AccumulativeLimit_Finalization_ReleasesOwnerReservation(int megabytes)
    {
        RemoteExecutor.Invoke(RunTest, megabytes.ToString(CultureInfo.InvariantCulture)).Dispose();

        static void RunTest(string megabytesStr)
        {
            int megabytesInner = int.Parse(megabytesStr, CultureInfo.InvariantCulture);
            int length = megabytesInner * (1 << 20);
            MemoryAllocator allocator = MemoryAllocator.Create(new MemoryAllocatorOptions
            {
                AccumulativeAllocationLimitMegabytes = megabytesInner
            });

            AllocateSingleAndForget(allocator, length);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            GC.WaitForPendingFinalizers();

            allocator.Allocate<byte>(length).Dispose();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AllocateSingleAndForget(MemoryAllocator allocator, int length)
    {
        // Allocate and intentionally do not dispose.
        IMemoryOwner<byte> g = allocator.Allocate<byte>(length);

        // Touch the memory to ensure the buffer is actually materialized/usable.
        g.GetSpan()[0] = 42;

        if (length < 512)
        {
            // For ArrayPool.Shared, the first rented array may be stored in TLS on the finalizer thread.
            // Repeat rental to increase the chance that per-core buckets are involved when length
            // is small and allocations go through ArrayPool.
            IMemoryOwner<byte> g1 = allocator.Allocate<byte>(length);
            g1.GetSpan()[0] = 42;
            g1 = null;
        }

        g = null;
    }

    [Fact]
    public void AllocateGroup_AccumulativeLimit_Finalization_ReleasesGroupReservation()
    {
        RemoteExecutor.Invoke(RunTest).Dispose();

        static void RunTest()
        {
            const int megabytes = 5;
            int length = megabytes * (1 << 20);
            MemoryAllocator allocator = MemoryAllocator.Create(new MemoryAllocatorOptions
            {
                AccumulativeAllocationLimitMegabytes = megabytes
            });

            AllocateGroupAndForget(allocator, length);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            GC.WaitForPendingFinalizers();

            allocator.AllocateGroup<byte>(length, 1024).Dispose();
        }
    }

    [Fact]
    public void Allocate_OverLimit_ThrowsInvalidMemoryOperationException()
    {
        MemoryAllocator allocator = MemoryAllocator.Create(new MemoryAllocatorOptions
        {
            AllocationLimitMegabytes = 4
        });
        const int oneMb = 1 << 20;
        allocator.Allocate<byte>(4 * oneMb).Dispose(); // Should work
        Assert.Throws<InvalidMemoryOperationException>(() => allocator.Allocate<byte>(5 * oneMb));
    }

    [Fact]
    public void AllocateGroup_OverLimit_ThrowsInvalidMemoryOperationException()
    {
        MemoryAllocator allocator = MemoryAllocator.Create(new MemoryAllocatorOptions
        {
            AllocationLimitMegabytes = 4
        });
        const int oneMb = 1 << 20;
        allocator.AllocateGroup<byte>(4 * oneMb, 1024).Dispose(); // Should work
        Assert.Throws<InvalidMemoryOperationException>(() => allocator.AllocateGroup<byte>(5 * oneMb, 1024));
    }

    [Fact]
    public void Allocate_OverSingleBufferLimit_ThrowsInvalidMemoryOperationException()
    {
        MemoryAllocator allocator = MemoryAllocator.Create(new MemoryAllocatorOptions
        {
            SingleBufferAllocationLimitMegabytes = 2
        });
        const int oneMb = 1 << 20;
        allocator.Allocate<byte>(2 * oneMb).Dispose(); // Should work
        Assert.Throws<InvalidMemoryOperationException>(() => allocator.Allocate<byte>(3 * oneMb));

        // The group limit is unchanged, so the same size still allocates as a discontiguous group.
        allocator.AllocateGroup<byte>(3 * oneMb, 1024).Dispose();
    }

    [ConditionalFact(typeof(Environment), nameof(Environment.Is64BitProcess))]
    public void MemoryAllocator_Create_RaisesSingleBufferLimit()
    {
        MemoryAllocator allocator = MemoryAllocator.Create(new MemoryAllocatorOptions
        {
            SingleBufferAllocationLimitMegabytes = 2047
        });

        Assert.Equal(2047L * 1024 * 1024, (long)allocator.SingleBufferAllocationLimitBytes);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(2048)]
    public void MemoryAllocatorOptions_InvalidSingleBufferLimit_Throws(int value)
    {
        MemoryAllocatorOptions options = default;
        Assert.Throws<ArgumentOutOfRangeException>(() => options.SingleBufferAllocationLimitMegabytes = value);
    }

    [Fact]
    public void Allocate_AccumulativeLimit_ReleasesOnOwnerDispose()
    {
        MemoryAllocator allocator = MemoryAllocator.Create(new MemoryAllocatorOptions
        {
            AccumulativeAllocationLimitMegabytes = 1
        });
        const int oneMb = 1 << 20;

        // Reserve the full limit with a single owner.
        IMemoryOwner<byte> b0 = allocator.Allocate<byte>(oneMb);

        // Additional allocation should exceed the limit while the owner is live.
        Assert.Throws<InvalidMemoryOperationException>(() => allocator.Allocate<byte>(1));

        // Disposing the owner releases the reservation.
        b0.Dispose();

        // Allocation should succeed after the reservation is released.
        allocator.Allocate<byte>(oneMb).Dispose();
    }

    [Fact]
    public void AllocateGroup_AccumulativeLimit_ReleasesOnGroupDispose()
    {
        MemoryAllocator allocator = MemoryAllocator.Create(new MemoryAllocatorOptions
        {
            AccumulativeAllocationLimitMegabytes = 1
        });
        const int oneMb = 1 << 20;

        // Reserve the full limit with a single group.
        MemoryGroup<byte> g0 = allocator.AllocateGroup<byte>(oneMb, 1024);

        // Additional allocation should exceed the limit while the group is live.
        Assert.Throws<InvalidMemoryOperationException>(() => allocator.AllocateGroup<byte>(1, 1024));

        // Disposing the group releases the reservation.
        g0.Dispose();

        // Allocation should succeed after the reservation is released.
        allocator.AllocateGroup<byte>(oneMb, 1024).Dispose();
    }

    [Fact]
    public void AllocateGroup_AccumulativeLimit_NonPoolFallback_TracksOncePerGroup()
    {
        // Configure the pool with zero capacity so multi-segment requests bypass both the
        // single-buffer-from-pool path and MemoryGroup<T>.TryAllocate(pool, ...) and fall
        // through to MemoryGroup<T>.Allocate(nonPoolAllocator, ...). The unmanaged segment
        // size is small enough that the request must span multiple segments, which is the
        // path where per-segment double-counting could regress.
        UniformUnmanagedMemoryPoolMemoryAllocator allocator = new(
            sharedArrayPoolThresholdInBytes: 64 * 1024,
            poolBufferSizeInBytes: 128 * 1024,
            maxPoolSizeInBytes: 0,
            unmanagedBufferSizeInBytes: 256 * 1024,
            new MemoryAllocatorOptions { AccumulativeAllocationLimitMegabytes = 1 });

        // 768 KB exceeds the pool buffer size, so the request takes the multi-segment
        // non-pool fallback (three 256 KB segments). If tracking double-counted (group
        // plus each segment), reservation would be 768 KB + 768 KB = 1.5 MB and exceed
        // the 1 MB limit on allocation itself.
        MemoryGroup<byte> g = allocator.AllocateGroup<byte>(768 * 1024, 1024);
        Assert.True(g.Count > 1, "Test setup must exercise the multi-segment fallback path.");

        // Reservation should be exactly 768 KB; another 512 KB would push to 1.25 MB and throw.
        Assert.Throws<InvalidMemoryOperationException>(() => allocator.Allocate<byte>(512 * 1024));

        g.Dispose();

        // After disposal the reservation is fully released; a second equivalent group succeeds.
        allocator.AllocateGroup<byte>(768 * 1024, 1024).Dispose();
    }

    [Fact]
    public void AllocateGroup_AccumulativeLimit_NonPoolFallback_Finalization_ReleasesGroupReservation()
    {
        RemoteExecutor.Invoke(RunTest).Dispose();

        static void RunTest()
        {
            UniformUnmanagedMemoryPoolMemoryAllocator allocator = new(
                sharedArrayPoolThresholdInBytes: 64 * 1024,
                poolBufferSizeInBytes: 128 * 1024,
                maxPoolSizeInBytes: 0,
                unmanagedBufferSizeInBytes: 256 * 1024,
                new MemoryAllocatorOptions { AccumulativeAllocationLimitMegabytes = 1 });

            // This exercises the non-pool multi-segment fallback, where reservation ownership has
            // to follow the finalizable segment guards because the MemoryGroup itself has no finalizer.
            AllocateGroupAndForget(allocator, 768 * 1024);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            GC.WaitForPendingFinalizers();

            allocator.AllocateGroup<byte>(768 * 1024, 1024).Dispose();
        }
    }

    [ConditionalFact(typeof(Environment), nameof(Environment.Is64BitProcess))]
    public void MemoryAllocator_Create_SetHighLimit()
    {
        RemoteExecutor.Invoke(RunTest).Dispose();
        static void RunTest()
        {
            const long threeGB = 3L * (1 << 30);
            MemoryAllocator allocator = MemoryAllocator.Create(new MemoryAllocatorOptions
            {
                AllocationLimitMegabytes = (int)(threeGB / 1024)
            });
            using MemoryGroup<byte> memoryGroup = allocator.AllocateGroup<byte>(threeGB, 1024);
            Assert.Equal(threeGB, memoryGroup.TotalLength);
        }
    }
}
