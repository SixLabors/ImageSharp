// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Tests.TestDataIcc.Conversion;

internal class IccConversionDataLut
{
    private static readonly float[] LutEven = [0, 0.5f, 1];

    private static readonly float[] LutUneven = [0, 0.7f, 1];

    public static readonly TheoryData<float[], bool, float, float> LutConversionTestData = new()
    {
        { LutEven, false,  0.5f, 0.5f },
        { LutEven, false,  0.25f, 0.25f },
        { LutEven, false,  0.75f, 0.75f },
        { LutEven, true,  0.5f, 0.5f },
        { LutEven, true,  0.25f, 0.25f },
        { LutEven, true,  0.75f, 0.75f },
        { LutUneven, false, 0.1f, 0.14f },
        { LutUneven, false, 0.5f, 0.7f },
        { LutUneven, false, 0.75f, 0.85f },
        { LutUneven, true, 0.14f, 0.1f },
        { LutUneven, true, 0.7f, 0.5f },
        { LutUneven, true, 0.85f, 0.75f }
    };
}
