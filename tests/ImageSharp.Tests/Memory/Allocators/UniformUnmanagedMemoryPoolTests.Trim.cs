// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using Microsoft.DotNet.RemoteExecutor;
using SixLabors.ImageSharp.Memory.Internals;

namespace SixLabors.ImageSharp.Tests.Memory.Allocators;

public partial class UniformUnmanagedMemoryPoolTests
{
    [Collection(nameof(NonParallelTests))]
    public class Trim
    {
        [CollectionDefinition(nameof(NonParallelTests), DisableParallelization = true)]
        public class NonParallelTests
        {
        }

        /// <summary>
        /// A high-pressure threshold rate that the machine memory load cannot reach.
        /// </summary>
        /// <remarks>
        /// When the memory load is at or above the GC high-load threshold times this rate, the pool frees all retained buffers.
        /// The pool does this check on each timer tick and after each gen 2 collection. The threshold times positive infinity is
        /// positive infinity, or NaN when the threshold is zero. No memory load is equal to or more than either value. The period
        /// tests use this rate, so that the memory load of the machine cannot change their result.
        /// <see cref="GC_Collect_OnHighLoad_TrimsEntirePool"/> tests the high-pressure trim.
        /// </remarks>
        private const float UnreachablePressureRate = float.PositiveInfinity;

        [Fact]
        public void TrimPeriodElapsed_TrimsHalfOfUnusedArrays()
        {
            RemoteExecutor.Invoke(RunTest).Dispose();
            static void RunTest()
            {
                UniformUnmanagedMemoryPool.TrimSettings trimSettings = new()
                {
                    TrimPeriodMilliseconds = 1_000,
                    HighPressureThresholdRate = UnreachablePressureRate
                };
                UniformUnmanagedMemoryPool pool = new(128, 256, trimSettings);

                UnmanagedMemoryHandle[] a = pool.Rent(64);
                UnmanagedMemoryHandle[] b = pool.Rent(64);
                pool.Return(a);
                Assert.Equal(128, UnmanagedMemoryHandle.TotalOutstandingHandles);

                // The pool retains the 64 returned buffers. Each trim frees half of the retained buffers: first 32, then 16.
                // After two trims, 128 - 32 - 16 = 80 handles remain.
                int handles = WaitForTrim(80);
                Assert.True(handles <= 80, $"UnmanagedMemoryHandle.TotalOutstandingHandles={handles} > 80");
                pool.Return(b);
            }
        }

        /// <summary>
        /// Waits until the trim timer releases enough retained handles, or until the time limit elapses.
        /// </summary>
        /// <remarks>
        /// Trimming runs on a timer. A poll ends the wait when the expected trims are done, so the test does not always wait for
        /// the worst case. The time limit is 15 s.
        /// </remarks>
        /// <param name="maximumHandles">The outstanding handle count that the trims must reach.</param>
        /// <returns>The last outstanding handle count.</returns>
        private static int WaitForTrim(int maximumHandles)
        {
            long deadline = Environment.TickCount64 + 15_000;
            int handles = UnmanagedMemoryHandle.TotalOutstandingHandles;

            while (handles > maximumHandles && Environment.TickCount64 < deadline)
            {
                Thread.Sleep(50);
                handles = UnmanagedMemoryHandle.TotalOutstandingHandles;
            }

            return handles;
        }

        // MultiplePoolInstances_TrimPeriodElapsed_AllAreTrimmed depends on timer periods. This collection runs it apart from
        // the other tests, so that a busy thread pool does not delay the timer callbacks.
        [CollectionDefinition(nameof(NonParallelCollection), DisableParallelization = true)]
        public class NonParallelCollection
        {
        }

        [Collection(nameof(NonParallelCollection))]
        public class NonParallel
        {
            [Fact]
            public void MultiplePoolInstances_TrimPeriodElapsed_AllAreTrimmed()
            {
                RemoteExecutor.Invoke(RunTest).Dispose();

                static void RunTest()
                {
                    UniformUnmanagedMemoryPool.TrimSettings trimSettings1 = new()
                    {
                        TrimPeriodMilliseconds = 6_000,
                        HighPressureThresholdRate = UnreachablePressureRate
                    };
                    UniformUnmanagedMemoryPool pool1 = new(128, 256, trimSettings1);

                    // All pools share one timer. Its tick is a quarter of the shortest trim period, here 1.5 s. Let the timer
                    // tick with this period before pool2 changes the tick to 0.75 s.
                    Thread.Sleep(8_000);
                    UniformUnmanagedMemoryPool.TrimSettings trimSettings2 = new()
                    {
                        TrimPeriodMilliseconds = 3_000,
                        HighPressureThresholdRate = UnreachablePressureRate
                    };
                    UniformUnmanagedMemoryPool pool2 = new(128, 256, trimSettings2);

                    pool1.Return(pool1.Rent(64));
                    pool2.Return(pool2.Rent(64));
                    Assert.Equal(128, UnmanagedMemoryHandle.TotalOutstandingHandles);

                    // The leaked pool is finalized, and its weak reference in the shared pool list becomes dead. The next timer
                    // tick must remove that reference and still trim the live pools. The live pools keep all their buffers here,
                    // because no trim period has elapsed.
                    LeakPoolInstance();
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    Assert.Equal(128, UnmanagedMemoryHandle.TotalOutstandingHandles);

                    // Each pool retains 64 buffers. A pool that does not trim keeps 64 handles, and in the wait time the other
                    // pool keeps at least one. Thus a total of 64 or fewer proves that both pools trimmed.
                    int handles = WaitForTrim(64);
                    Assert.True(handles <= 64, $"UnmanagedMemoryHandle.TotalOutstandingHandles={handles} > 64");
                    GC.KeepAlive(pool1);
                    GC.KeepAlive(pool2);
                }

                [MethodImpl(MethodImplOptions.NoInlining)]
                static void LeakPoolInstance()
                {
                    UniformUnmanagedMemoryPool.TrimSettings trimSettings = new()
                    {
                        TrimPeriodMilliseconds = 4_000,
                        HighPressureThresholdRate = UnreachablePressureRate
                    };
                    _ = new UniformUnmanagedMemoryPool(128, 256, trimSettings);
                }
            }
        }

        [Fact]
        public static void GC_Collect_OnHighLoad_TrimsEntirePool()
        {
            RemoteExecutor.Invoke(RunTest).Dispose();

            static void RunTest()
            {
                // The pool is under high pressure when the memory load is at or above the GC high-load threshold times this
                // rate. A rate of 0 makes every check high pressure, with any memory load and on every platform.
                UniformUnmanagedMemoryPool.TrimSettings trimSettings = new() { HighPressureThresholdRate = 0F };

                UniformUnmanagedMemoryPool pool = new(1 << 20, 16, trimSettings);
                pool.Return(pool.Rent(16));
                Assert.Equal(16, UnmanagedMemoryHandle.TotalOutstandingHandles);

                // A gen 2 collection makes the pool check the memory pressure. Under high pressure, the pool frees all
                // retained buffers.
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                GC.WaitForPendingFinalizers();

                Assert.Equal(0, UnmanagedMemoryHandle.TotalOutstandingHandles);

                // Keep the pool alive, so that its finalizer does not free the buffers instead.
                GC.KeepAlive(pool);
            }
        }
    }
}
