// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.Common;

public class Vector128UtilitiesTests
{
    /// <summary>
    /// Gets the values that the shift tests move: all bits set, the lowest bit, the lowest and highest bits, and a mixed pattern.
    /// </summary>
    private static ReadOnlySpan<ulong> ShiftValues => [ulong.MaxValue, 1, 0x8000000000000001, 0x123456789ABCDEF0];

    /// <summary>
    /// Verifies that each 32-bit lane shifts left by its own count, for every count from 0 to 31. The runs cover the AVX2 path, the
    /// SSE4.1 path without AVX2, and the scalar path without hardware intrinsics.
    /// </summary>
    [Fact]
    public void ShiftLeftLogicalVariableUInt32MatchesScalarShift()
    {
        static void RunTest()
        {
            foreach (ulong pattern in ShiftValues)
            {
                uint value = (uint)pattern;
                for (uint count = 0; count < 32; count += 4)
                {
                    Vector128<uint> counts = Vector128.Create(count, count + 1, count + 2, count + 3);
                    Vector128<uint> shifted = Vector128_.ShiftLeftLogicalVariable(Vector128.Create(value), counts);
                    for (int lane = 0; lane < 4; lane++)
                    {
                        Assert.Equal(value << (int)counts.GetElement(lane), shifted.GetElement(lane));
                    }
                }
            }
        }

        FeatureTestRunner.RunWithHwIntrinsicsFeature(
            RunTest,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX2 | HwIntrinsics.DisableHWIntrinsic);
    }

    /// <summary>
    /// Verifies that each 64-bit lane shifts left by its own count, for every count from 0 to 63. The runs cover the AVX2 path, the
    /// SSE2 path without AVX2, and the scalar path without hardware intrinsics.
    /// </summary>
    [Fact]
    public void ShiftLeftLogicalVariableUInt64MatchesScalarShift()
    {
        static void RunTest()
        {
            foreach (ulong value in ShiftValues)
            {
                for (ulong count = 0; count < 64; count += 2)
                {
                    Vector128<ulong> counts = Vector128.Create(count, 63 - count);
                    Vector128<ulong> shifted = Vector128_.ShiftLeftLogicalVariable(Vector128.Create(value), counts);
                    Assert.Equal(value << (int)count, shifted.GetElement(0));
                    Assert.Equal(value << (int)(63 - count), shifted.GetElement(1));
                }
            }
        }

        FeatureTestRunner.RunWithHwIntrinsicsFeature(
            RunTest,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX2 | HwIntrinsics.DisableHWIntrinsic);
    }
}
