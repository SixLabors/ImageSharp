// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.PixelFormats.PixelBlenders;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.PixelFormats.PixelBlenders;

public class PorterDuffFunctionsTestsTPixel
{
    private const int BulkBlendCount = 4;

    private static T[] CreateFilledArray<T>(T value)
    {
        T[] values = new T[BulkBlendCount];
        values.AsSpan().Fill(value);
        return values;
    }

    public static readonly TheoryData<TestPixel<Rgba32>, TestPixel<Rgba32>, float, TestPixel<Rgba32>> NormalBlendFunctionData = new()
    {
        { new TestPixel<Rgba32>(1, 1, 1, 1), new TestPixel<Rgba32>(1, 1, 1, 1), 1, new TestPixel<Rgba32>(1, 1, 1, 1) },
        { new TestPixel<Rgba32>(1, 1, 1, 1), new TestPixel<Rgba32>(0, 0, 0, .8f), .5f, new TestPixel<Rgba32>(0.6f, 0.6f, 0.6f, 1) }
    };

    private static Configuration Configuration => Configuration.Default;

    [Theory]
    [MemberData(nameof(NormalBlendFunctionData))]
    public void NormalBlendFunction<TPixel>(TestPixel<TPixel> back, TestPixel<TPixel> source, float amount, TestPixel<TPixel> expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel actual = DefaultPixelBlenders<TPixel>.NormalSrcOver.Blend(Configuration, back.AsPixel(), source.AsPixel(), amount);
        Assert.Equal(
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, expected.AsPixel(), PixelVectorRepresentation.Native),
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, actual, PixelVectorRepresentation.Native),
            ApproximateFloatComparer.FromPrecision(2));
    }

    [Theory]
    [MemberData(nameof(NormalBlendFunctionData))]
    public void NormalBlendFunctionBlender<TPixel>(TestPixel<TPixel> back, TestPixel<TPixel> source, float amount, TestPixel<TPixel> expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel actual = DefaultPixelBlenders<TPixel>.NormalSrcOver.Blend(back.AsPixel(), source.AsPixel(), amount);
        Assert.Equal(
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, expected.AsPixel(), PixelVectorRepresentation.Native),
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, actual, PixelVectorRepresentation.Native),
            ApproximateFloatComparer.FromPrecision(2));
    }

    [Theory]
    [MemberData(nameof(NormalBlendFunctionData))]
    public void NormalBlendFunctionBlenderBulk<TPixel>(TestPixel<TPixel> back, TestPixel<TPixel> source, float amount, TestPixel<TPixel> expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel[] dest = new TPixel[BulkBlendCount];
        DefaultPixelBlenders<TPixel>.NormalSrcOver
            .Blend(Configuration, dest, CreateFilledArray(back.AsPixel()), CreateFilledArray(source.AsPixel()), CreateFilledArray(amount));

        TPixel expectedPixel = expected.AsPixel();
        foreach (TPixel pixel in dest)
        {
            Assert.Equal(
                PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, expectedPixel, PixelVectorRepresentation.Native),
                PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Native),
                ApproximateFloatComparer.FromPrecision(2));
        }
    }

    public static readonly TheoryData<TestPixel<Rgba32>, TestPixel<Rgba32>, float, TestPixel<Rgba32>> MultiplyFunctionData = new()
    {
        { new TestPixel<Rgba32>(1, 1, 1, 1), new TestPixel<Rgba32>(1, 1, 1, 1), 1, new TestPixel<Rgba32>(1, 1, 1, 1) },
        { new TestPixel<Rgba32>(1, 1, 1, 1), new TestPixel<Rgba32>(0, 0, 0, .8f), .5f, new TestPixel<Rgba32>(0.6f, 0.6f, 0.6f, 1) },
        {
            new TestPixel<Rgba32>(0.9f, 0.9f, 0.9f, 0.9f),
            new TestPixel<Rgba32>(0.4f, 0.4f, 0.4f, 0.4f),
            .5f,
            new TestPixel<Rgba32>(0.7834783f, 0.7834783f, 0.7834783f, 0.92f)
        },
    };

    [Theory]
    [MemberData(nameof(MultiplyFunctionData))]
    public void MultiplyFunction<TPixel>(TestPixel<TPixel> back, TestPixel<TPixel> source, float amount, TestPixel<TPixel> expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel actual = DefaultPixelBlenders<TPixel>.MultiplySrcOver.Blend(Configuration, back.AsPixel(), source.AsPixel(), amount);
        Assert.Equal(
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, expected.AsPixel(), PixelVectorRepresentation.Native),
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, actual, PixelVectorRepresentation.Native),
            ApproximateFloatComparer.FromPrecision(2));
    }

    [Theory]
    [MemberData(nameof(MultiplyFunctionData))]
    public void MultiplyFunctionBlender<TPixel>(TestPixel<TPixel> back, TestPixel<TPixel> source, float amount, TestPixel<TPixel> expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel actual = DefaultPixelBlenders<TPixel>.MultiplySrcOver.Blend(back.AsPixel(), source.AsPixel(), amount);
        Assert.Equal(
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, expected.AsPixel(), PixelVectorRepresentation.Native),
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, actual, PixelVectorRepresentation.Native),
            ApproximateFloatComparer.FromPrecision(2));
    }

    [Theory]
    [MemberData(nameof(MultiplyFunctionData))]
    public void MultiplyFunctionBlenderBulk<TPixel>(TestPixel<TPixel> back, TestPixel<TPixel> source, float amount, TestPixel<TPixel> expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel[] dest = new TPixel[BulkBlendCount];
        DefaultPixelBlenders<TPixel>.MultiplySrcOver
            .Blend(Configuration, dest, CreateFilledArray(back.AsPixel()), CreateFilledArray(source.AsPixel()), CreateFilledArray(amount));

        TPixel expectedPixel = expected.AsPixel();
        foreach (TPixel pixel in dest)
        {
            Assert.Equal(
                PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, expectedPixel, PixelVectorRepresentation.Native),
                PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Native),
                ApproximateFloatComparer.FromPrecision(2));
        }
    }

    public static readonly TheoryData<TestPixel<Rgba32>, TestPixel<Rgba32>, float, TestPixel<Rgba32>> AddFunctionData = new()
    {
        {
            new TestPixel<Rgba32>(1, 1, 1, 1),
            new TestPixel<Rgba32>(1, 1, 1, 1),
            1,
            new TestPixel<Rgba32>(1, 1, 1, 1)
        },
        {
            new TestPixel<Rgba32>(1, 1, 1, 1),
            new TestPixel<Rgba32>(0, 0, 0, .8f),
            .5f,
            new TestPixel<Rgba32>(1f, 1f, 1f, 1f)
        },
        {
            new TestPixel<Rgba32>(0.2f, 0.2f, 0.2f, 0.3f),
            new TestPixel<Rgba32>(0.3f, 0.3f, 0.3f, 0.2f),
            .5f,
            new TestPixel<Rgba32>(.2431373f, .2431373f, .2431373f, .372549f)
        }
    };

    [Theory]
    [MemberData(nameof(AddFunctionData))]
    public void AddFunction<TPixel>(TestPixel<TPixel> back, TestPixel<TPixel> source, float amount, TestPixel<TPixel> expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel actual = DefaultPixelBlenders<TPixel>.AddSrcOver.Blend(Configuration, back.AsPixel(), source.AsPixel(), amount);
        Assert.Equal(
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, expected.AsPixel(), PixelVectorRepresentation.Native),
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, actual, PixelVectorRepresentation.Native),
            ApproximateFloatComparer.FromPrecision(2));
    }

    [Theory]
    [MemberData(nameof(AddFunctionData))]
    public void AddFunctionBlender<TPixel>(TestPixel<TPixel> back, TestPixel<TPixel> source, float amount, TestPixel<TPixel> expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel actual = DefaultPixelBlenders<TPixel>.AddSrcOver.Blend(back.AsPixel(), source.AsPixel(), amount);
        Assert.Equal(
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, expected.AsPixel(), PixelVectorRepresentation.Native),
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, actual, PixelVectorRepresentation.Native),
            ApproximateFloatComparer.FromPrecision(2));
    }

    [Theory]
    [MemberData(nameof(AddFunctionData))]
    public void AddFunctionBlenderBulk<TPixel>(TestPixel<TPixel> back, TestPixel<TPixel> source, float amount, TestPixel<TPixel> expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel[] dest = new TPixel[BulkBlendCount];
        DefaultPixelBlenders<TPixel>.AddSrcOver
            .Blend(Configuration, dest, CreateFilledArray(back.AsPixel()), CreateFilledArray(source.AsPixel()), CreateFilledArray(amount));

        TPixel expectedPixel = expected.AsPixel();
        foreach (TPixel pixel in dest)
        {
            Assert.Equal(
                PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, expectedPixel, PixelVectorRepresentation.Native),
                PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Native),
                ApproximateFloatComparer.FromPrecision(2));
        }
    }

    public static readonly TheoryData<TestPixel<Rgba32>, TestPixel<Rgba32>, float, TestPixel<Rgba32>> SubtractFunctionData = new()
    {
        { new TestPixel<Rgba32>(1, 1, 1, 1), new TestPixel<Rgba32>(1, 1, 1, 1), 1, new TestPixel<Rgba32>(0, 0, 0, 1) },
        { new TestPixel<Rgba32>(1, 1, 1, 1), new TestPixel<Rgba32>(0, 0, 0, .8f), .5f, new TestPixel<Rgba32>(1, 1, 1, 1f) },
        {
            new TestPixel<Rgba32>(0.2f, 0.2f, 0.2f, 0.3f),
            new TestPixel<Rgba32>(0.3f, 0.3f, 0.3f, 0.2f),
            .5f,
            new TestPixel<Rgba32>(.2027027f, .2027027f, .2027027f, .37f)
        },
    };

    [Theory]
    [MemberData(nameof(SubtractFunctionData))]
    public void SubtractFunction<TPixel>(TestPixel<TPixel> back, TestPixel<TPixel> source, float amount, TestPixel<TPixel> expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel actual = DefaultPixelBlenders<TPixel>.SubtractSrcOver.Blend(Configuration, back.AsPixel(), source.AsPixel(), amount);
        Assert.Equal(
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, expected.AsPixel(), PixelVectorRepresentation.Native),
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, actual, PixelVectorRepresentation.Native),
            ApproximateFloatComparer.FromPrecision(2));
    }

    [Theory]
    [MemberData(nameof(SubtractFunctionData))]
    public void SubtractFunctionBlender<TPixel>(TestPixel<TPixel> back, TestPixel<TPixel> source, float amount, TestPixel<TPixel> expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel actual = DefaultPixelBlenders<TPixel>.SubtractSrcOver.Blend(back.AsPixel(), source.AsPixel(), amount);
        Assert.Equal(
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, expected.AsPixel(), PixelVectorRepresentation.Native),
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, actual, PixelVectorRepresentation.Native),
            ApproximateFloatComparer.FromPrecision(2));
    }

    [Theory]
    [MemberData(nameof(SubtractFunctionData))]
    public void SubtractFunctionBlenderBulk<TPixel>(TestPixel<TPixel> back, TestPixel<TPixel> source, float amount, TestPixel<TPixel> expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel[] dest = new TPixel[BulkBlendCount];
        DefaultPixelBlenders<TPixel>.SubtractSrcOver
            .Blend(Configuration, dest, CreateFilledArray(back.AsPixel()), CreateFilledArray(source.AsPixel()), CreateFilledArray(amount));

        TPixel expectedPixel = expected.AsPixel();
        foreach (TPixel pixel in dest)
        {
            Assert.Equal(
                PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, expectedPixel, PixelVectorRepresentation.Native),
                PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Native),
                ApproximateFloatComparer.FromPrecision(2));
        }
    }

    public static readonly TheoryData<TestPixel<Rgba32>, TestPixel<Rgba32>, float, TestPixel<Rgba32>> ScreenFunctionData = new()
    {
        { new TestPixel<Rgba32>(1, 1, 1, 1), new TestPixel<Rgba32>(1, 1, 1, 1), 1, new TestPixel<Rgba32>(1, 1, 1, 1) },
        { new TestPixel<Rgba32>(1, 1, 1, 1), new TestPixel<Rgba32>(0, 0, 0, .8f), .5f, new TestPixel<Rgba32>(1, 1, 1, 1f) },
        {
            new TestPixel<Rgba32>(0.2f, 0.2f, 0.2f, 0.3f),
            new TestPixel<Rgba32>(0.3f, 0.3f, 0.3f, 0.2f),
            .5f,
            new TestPixel<Rgba32>(.2383784f, .2383784f, .2383784f, .37f)
        },
    };

    [Theory]
    [MemberData(nameof(ScreenFunctionData))]
    public void ScreenFunction<TPixel>(TestPixel<TPixel> back, TestPixel<TPixel> source, float amount, TestPixel<TPixel> expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel actual = DefaultPixelBlenders<TPixel>.ScreenSrcOver.Blend(Configuration, back.AsPixel(), source.AsPixel(), amount);
        Assert.Equal(
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, expected.AsPixel(), PixelVectorRepresentation.Native),
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, actual, PixelVectorRepresentation.Native),
            ApproximateFloatComparer.FromPrecision(2));
    }

    [Theory]
    [MemberData(nameof(ScreenFunctionData))]
    public void ScreenFunctionBlender<TPixel>(TestPixel<TPixel> back, TestPixel<TPixel> source, float amount, TestPixel<TPixel> expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel actual = DefaultPixelBlenders<TPixel>.ScreenSrcOver.Blend(back.AsPixel(), source.AsPixel(), amount);
        Assert.Equal(
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, expected.AsPixel(), PixelVectorRepresentation.Native),
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, actual, PixelVectorRepresentation.Native),
            ApproximateFloatComparer.FromPrecision(2));
    }

    [Theory]
    [MemberData(nameof(ScreenFunctionData))]
    public void ScreenFunctionBlenderBulk<TPixel>(TestPixel<TPixel> back, TestPixel<TPixel> source, float amount, TestPixel<TPixel> expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel[] dest = new TPixel[BulkBlendCount];
        DefaultPixelBlenders<TPixel>.ScreenSrcOver
            .Blend(Configuration, dest, CreateFilledArray(back.AsPixel()), CreateFilledArray(source.AsPixel()), CreateFilledArray(amount));

        TPixel expectedPixel = expected.AsPixel();
        foreach (TPixel pixel in dest)
        {
            Assert.Equal(
                PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, expectedPixel, PixelVectorRepresentation.Native),
                PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Native),
                ApproximateFloatComparer.FromPrecision(2));
        }
    }

    public static readonly TheoryData<TestPixel<Rgba32>, TestPixel<Rgba32>, float, TestPixel<Rgba32>> DarkenFunctionData = new()
    {
        { new TestPixel<Rgba32>(1, 1, 1, 1), new TestPixel<Rgba32>(1, 1, 1, 1), 1, new TestPixel<Rgba32>(1, 1, 1, 1) },
        { new TestPixel<Rgba32>(1, 1, 1, 1), new TestPixel<Rgba32>(0, 0, 0, .8f), .5f, new TestPixel<Rgba32>(.6f, .6f, .6f, 1f) },
        {
            new TestPixel<Rgba32>(0.2f, 0.2f, 0.2f, 0.3f),
            new TestPixel<Rgba32>(0.3f, 0.3f, 0.3f, 0.2f),
            .5f,
            new TestPixel<Rgba32>(.2189189f, .2189189f, .2189189f, .37f)
        },
    };

    [Theory]
    [MemberData(nameof(DarkenFunctionData))]
    public void DarkenFunction<TPixel>(TestPixel<TPixel> back, TestPixel<TPixel> source, float amount, TestPixel<TPixel> expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel actual = DefaultPixelBlenders<TPixel>.DarkenSrcOver.Blend(Configuration, back.AsPixel(), source.AsPixel(), amount);
        Assert.Equal(
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, expected.AsPixel(), PixelVectorRepresentation.Native),
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, actual, PixelVectorRepresentation.Native),
            ApproximateFloatComparer.FromPrecision(2));
    }

    [Theory]
    [MemberData(nameof(DarkenFunctionData))]
    public void DarkenFunctionBlender<TPixel>(TestPixel<TPixel> back, TestPixel<TPixel> source, float amount, TestPixel<TPixel> expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel actual = DefaultPixelBlenders<TPixel>.DarkenSrcOver.Blend(back.AsPixel(), source.AsPixel(), amount);
        Assert.Equal(
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, expected.AsPixel(), PixelVectorRepresentation.Native),
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, actual, PixelVectorRepresentation.Native),
            ApproximateFloatComparer.FromPrecision(2));
    }

    [Theory]
    [MemberData(nameof(DarkenFunctionData))]
    public void DarkenFunctionBlenderBulk<TPixel>(TestPixel<TPixel> back, TestPixel<TPixel> source, float amount, TestPixel<TPixel> expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel[] dest = new TPixel[BulkBlendCount];
        DefaultPixelBlenders<TPixel>.DarkenSrcOver
            .Blend(Configuration, dest, CreateFilledArray(back.AsPixel()), CreateFilledArray(source.AsPixel()), CreateFilledArray(amount));

        TPixel expectedPixel = expected.AsPixel();
        foreach (TPixel pixel in dest)
        {
            Assert.Equal(
                PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, expectedPixel, PixelVectorRepresentation.Native),
                PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Native),
                ApproximateFloatComparer.FromPrecision(2));
        }
    }

    public static readonly TheoryData<TestPixel<Rgba32>, TestPixel<Rgba32>, float, TestPixel<Rgba32>> LightenFunctionData = new()
    {
        { new TestPixel<Rgba32>(1, 1, 1, 1), new TestPixel<Rgba32>(1, 1, 1, 1), 1, new TestPixel<Rgba32>(1, 1, 1, 1) },
        { new TestPixel<Rgba32>(1, 1, 1, 1), new TestPixel<Rgba32>(0, 0, 0, .8f), .5f, new TestPixel<Rgba32>(1, 1, 1, 1f) },
        {
            new TestPixel<Rgba32>(0.2f, 0.2f, 0.2f, 0.3f),
            new TestPixel<Rgba32>(0.3f, 0.3f, 0.3f, 0.2f),
            .5f,
            new TestPixel<Rgba32>(.227027f, .227027f, .227027f, .37f)
        }
    };

    [Theory]
    [MemberData(nameof(LightenFunctionData))]
    public void LightenFunction<TPixel>(TestPixel<TPixel> back, TestPixel<TPixel> source, float amount, TestPixel<TPixel> expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel actual = DefaultPixelBlenders<TPixel>.LightenSrcOver.Blend(Configuration, back.AsPixel(), source.AsPixel(), amount);
        Assert.Equal(
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, expected.AsPixel(), PixelVectorRepresentation.Native),
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, actual, PixelVectorRepresentation.Native),
            ApproximateFloatComparer.FromPrecision(2));
    }

    [Theory]
    [MemberData(nameof(LightenFunctionData))]
    public void LightenFunctionBlender<TPixel>(TestPixel<TPixel> back, TestPixel<TPixel> source, float amount, TestPixel<TPixel> expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel actual = DefaultPixelBlenders<TPixel>.LightenSrcOver.Blend(back.AsPixel(), source.AsPixel(), amount);
        Assert.Equal(
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, expected.AsPixel(), PixelVectorRepresentation.Native),
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, actual, PixelVectorRepresentation.Native),
            ApproximateFloatComparer.FromPrecision(2));
    }

    [Theory]
    [MemberData(nameof(LightenFunctionData))]
    public void LightenFunctionBlenderBulk<TPixel>(TestPixel<TPixel> back, TestPixel<TPixel> source, float amount, TestPixel<TPixel> expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel[] dest = new TPixel[BulkBlendCount];
        DefaultPixelBlenders<TPixel>.LightenSrcOver
            .Blend(Configuration, dest, CreateFilledArray(back.AsPixel()), CreateFilledArray(source.AsPixel()), CreateFilledArray(amount));

        TPixel expectedPixel = expected.AsPixel();
        foreach (TPixel pixel in dest)
        {
            Assert.Equal(
                PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, expectedPixel, PixelVectorRepresentation.Native),
                PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Native),
                ApproximateFloatComparer.FromPrecision(2));
        }
    }

    public static readonly TheoryData<TestPixel<Rgba32>, TestPixel<Rgba32>, float, TestPixel<Rgba32>> OverlayFunctionData = new()
    {
        { new TestPixel<Rgba32>(1, 1, 1, 1), new TestPixel<Rgba32>(1, 1, 1, 1), 1, new TestPixel<Rgba32>(1, 1, 1, 1) },
        { new TestPixel<Rgba32>(1, 1, 1, 1), new TestPixel<Rgba32>(0, 0, 0, .8f), .5f, new TestPixel<Rgba32>(1, 1, 1, 1f) },
        {
            new TestPixel<Rgba32>(0.2f, 0.2f, 0.2f, 0.3f),
            new TestPixel<Rgba32>(0.3f, 0.3f, 0.3f, 0.2f),
            .5f,
            new TestPixel<Rgba32>(.2124324f, .2124324f, .2124324f, .37f)
        }
    };

    [Theory]
    [MemberData(nameof(OverlayFunctionData))]
    public void OverlayFunction<TPixel>(TestPixel<TPixel> back, TestPixel<TPixel> source, float amount, TestPixel<TPixel> expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel actual = DefaultPixelBlenders<TPixel>.OverlaySrcOver.Blend(Configuration, back.AsPixel(), source.AsPixel(), amount);
        Assert.Equal(
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, expected.AsPixel(), PixelVectorRepresentation.Native),
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, actual, PixelVectorRepresentation.Native),
            ApproximateFloatComparer.FromPrecision(2));
    }

    [Theory]
    [MemberData(nameof(OverlayFunctionData))]
    public void OverlayFunctionBlender<TPixel>(TestPixel<TPixel> back, TestPixel<TPixel> source, float amount, TestPixel<TPixel> expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel actual = DefaultPixelBlenders<TPixel>.OverlaySrcOver.Blend(back.AsPixel(), source.AsPixel(), amount);
        Assert.Equal(
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, expected.AsPixel(), PixelVectorRepresentation.Native),
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, actual, PixelVectorRepresentation.Native),
            ApproximateFloatComparer.FromPrecision(2));
    }

    [Theory]
    [MemberData(nameof(OverlayFunctionData))]
    public void OverlayFunctionBlenderBulk<TPixel>(TestPixel<TPixel> back, TestPixel<TPixel> source, float amount, TestPixel<TPixel> expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel[] dest = new TPixel[BulkBlendCount];
        DefaultPixelBlenders<TPixel>.OverlaySrcOver
            .Blend(Configuration, dest, CreateFilledArray(back.AsPixel()), CreateFilledArray(source.AsPixel()), CreateFilledArray(amount));

        TPixel expectedPixel = expected.AsPixel();
        foreach (TPixel pixel in dest)
        {
            Assert.Equal(
                PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, expectedPixel, PixelVectorRepresentation.Native),
                PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Native),
                ApproximateFloatComparer.FromPrecision(2));
        }
    }

    public static readonly TheoryData<TestPixel<Rgba32>, TestPixel<Rgba32>, float, TestPixel<Rgba32>> HardLightFunctionData = new()
    {
        { new TestPixel<Rgba32>(1, 1, 1, 1), new TestPixel<Rgba32>(1, 1, 1, 1), 1, new TestPixel<Rgba32>(1, 1, 1, 1) },
        { new TestPixel<Rgba32>(1, 1, 1, 1), new TestPixel<Rgba32>(0, 0, 0, .8f), .5f, new TestPixel<Rgba32>(0.6f, 0.6f, 0.6f, 1f) },
        {
            new TestPixel<Rgba32>(0.2f, 0.2f, 0.2f, 0.3f),
            new TestPixel<Rgba32>(0.3f, 0.3f, 0.3f, 0.2f),
            .5f,
            new TestPixel<Rgba32>(.2124324f, .2124324f, .2124324f, .37f)
        },
    };

    [Theory]
    [MemberData(nameof(HardLightFunctionData))]
    public void HardLightFunction<TPixel>(TestPixel<TPixel> back, TestPixel<TPixel> source, float amount, TestPixel<TPixel> expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel actual = DefaultPixelBlenders<TPixel>.HardLightSrcOver.Blend(Configuration, back.AsPixel(), source.AsPixel(), amount);
        Assert.Equal(
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, expected.AsPixel(), PixelVectorRepresentation.Native),
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, actual, PixelVectorRepresentation.Native),
            ApproximateFloatComparer.FromPrecision(2));
    }

    [Theory]
    [MemberData(nameof(HardLightFunctionData))]
    public void HardLightFunctionBlender<TPixel>(TestPixel<TPixel> back, TestPixel<TPixel> source, float amount, TestPixel<TPixel> expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel actual = DefaultPixelBlenders<TPixel>.HardLightSrcOver.Blend(back.AsPixel(), source.AsPixel(), amount);
        Assert.Equal(
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, expected.AsPixel(), PixelVectorRepresentation.Native),
            PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, actual, PixelVectorRepresentation.Native),
            ApproximateFloatComparer.FromPrecision(2));
    }

    [Theory]
    [MemberData(nameof(HardLightFunctionData))]
    public void HardLightFunctionBlenderBulk<TPixel>(TestPixel<TPixel> back, TestPixel<TPixel> source, float amount, TestPixel<TPixel> expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel[] dest = new TPixel[BulkBlendCount];
        DefaultPixelBlenders<TPixel>.HardLightSrcOver
            .Blend(Configuration, dest, CreateFilledArray(back.AsPixel()), CreateFilledArray(source.AsPixel()), CreateFilledArray(amount));

        TPixel expectedPixel = expected.AsPixel();
        foreach (TPixel pixel in dest)
        {
            Assert.Equal(
                PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, expectedPixel, PixelVectorRepresentation.Native),
                PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Native),
                ApproximateFloatComparer.FromPrecision(2));
        }
    }
}
