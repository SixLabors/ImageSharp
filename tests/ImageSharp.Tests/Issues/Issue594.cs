// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.Issues;

public class Issue594
{
    [Fact]
    public void NormalizedByte4Test()
    {
        // Test PackedValue
        Assert.Equal(0x0U, TestPixel<NormalizedByte4>.FromNative(Vector4.Zero).PackedValue);
        Assert.Equal(0x7F7F7F7FU, TestPixel<NormalizedByte4>.FromNative(Vector4.One).PackedValue);
        Assert.Equal(0x81818181, TestPixel<NormalizedByte4>.FromNative(-Vector4.One).PackedValue);

        // Test ToVector4
        Assert.True(Equal(
            Vector4.One,
            PixelOperations<NormalizedByte4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<NormalizedByte4>.FromNative(Vector4.One),
                PixelVectorRepresentation.Native)));

        Assert.True(Equal(
            Vector4.Zero,
            PixelOperations<NormalizedByte4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<NormalizedByte4>.FromNative(Vector4.Zero),
                PixelVectorRepresentation.Native)));

        Assert.True(Equal(
            -Vector4.One,
            PixelOperations<NormalizedByte4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<NormalizedByte4>.FromNative(-Vector4.One),
                PixelVectorRepresentation.Native)));

        Assert.True(Equal(
            Vector4.One,
            PixelOperations<NormalizedByte4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<NormalizedByte4>.FromNative(Vector4.One * 1234.0f),
                PixelVectorRepresentation.Native)));

        Assert.True(Equal(
            -Vector4.One,
            PixelOperations<NormalizedByte4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<NormalizedByte4>.FromNative(Vector4.One * -1234.0f),
                PixelVectorRepresentation.Native)));

        // Test ToNormalizedVector4.
        Vector4 scaled = PixelOperations<NormalizedByte4>.Instance.ToVector4(
            Configuration.Default,
            TestPixel<NormalizedByte4>.FromNative(-Vector4.One),
            PixelVectorRepresentation.Normalized);

        Assert.Equal(0, scaled.X);
        Assert.Equal(0, scaled.Y);
        Assert.Equal(0, scaled.Z);
        Assert.Equal(0, scaled.W);

        // Test FromNormalizedVector4.
        NormalizedByte4 pixel = PixelOperations<NormalizedByte4>.Instance.FromVector4(Configuration.Default, scaled, PixelVectorRepresentation.Normalized);
        Assert.Equal(0x81818181, pixel.PackedValue);

        // Test Ordering
        const float x = 0.1f;
        const float y = -0.3f;
        const float z = 0.5f;
        const float w = -0.7f;

        pixel = TestPixel<NormalizedByte4>.FromNative(new Vector4(x, y, z, w));
        Assert.Equal(0xA740DA0D, pixel.PackedValue);
        NormalizedByte4 n = PixelOperations<NormalizedByte4>.Instance.From(
            Configuration.Default,
            PixelOperations<NormalizedByte4>.Instance.To<Rgba32>(Configuration.Default, pixel));

        Assert.Equal(0xA740DA0D, n.PackedValue);

        Assert.Equal(958796544U, TestPixel<NormalizedByte4>.FromNative(new Vector4(0.0008f, 0.15f, 0.30f, 0.45f)).PackedValue);
    }

    [Fact]
    public void NormalizedShort4Test()
    {
        // Test PackedValue
        Assert.Equal(0x0UL, TestPixel<NormalizedShort4>.FromNative(Vector4.Zero).PackedValue);
        Assert.Equal(0x7FFF7FFF7FFF7FFFUL, TestPixel<NormalizedShort4>.FromNative(Vector4.One).PackedValue);
        Assert.Equal(0x8001800180018001, TestPixel<NormalizedShort4>.FromNative(-Vector4.One).PackedValue);

        // Test ToVector4
        Assert.True(Equal(
            Vector4.One,
            PixelOperations<NormalizedShort4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<NormalizedShort4>.FromNative(Vector4.One),
                PixelVectorRepresentation.Native)));

        Assert.True(Equal(
            Vector4.Zero,
            PixelOperations<NormalizedShort4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<NormalizedShort4>.FromNative(Vector4.Zero),
                PixelVectorRepresentation.Native)));

        Assert.True(Equal(
            -Vector4.One,
            PixelOperations<NormalizedShort4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<NormalizedShort4>.FromNative(-Vector4.One),
                PixelVectorRepresentation.Native)));

        Assert.True(Equal(
            Vector4.One,
            PixelOperations<NormalizedShort4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<NormalizedShort4>.FromNative(Vector4.One * 1234.0f),
                PixelVectorRepresentation.Native)));

        Assert.True(Equal(
            -Vector4.One,
            PixelOperations<NormalizedShort4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<NormalizedShort4>.FromNative(Vector4.One * -1234.0f),
                PixelVectorRepresentation.Native)));

        // Test ToNormalizedVector4.
        Vector4 scaled = PixelOperations<NormalizedShort4>.Instance.ToVector4(
            Configuration.Default,
            TestPixel<NormalizedShort4>.FromNative(Vector4.One),
            PixelVectorRepresentation.Normalized);

        Assert.Equal(1, scaled.X);
        Assert.Equal(1, scaled.Y);
        Assert.Equal(1, scaled.Z);
        Assert.Equal(1, scaled.W);

        // Test FromNormalizedVector4.
        NormalizedShort4 pixel = PixelOperations<NormalizedShort4>.Instance.FromVector4(Configuration.Default, scaled, PixelVectorRepresentation.Normalized);
        Assert.Equal(0x7FFF7FFF7FFF7FFFUL, pixel.PackedValue);

        // Test Ordering
        const float x = 0.1f;
        const float y = -0.3f;
        const float z = 0.5f;
        const float w = -0.7f;
        Assert.Equal(0xa6674000d99a0ccd, TestPixel<NormalizedShort4>.FromNative(new Vector4(x, y, z, w)).PackedValue);
        Assert.Equal(4150390751449251866UL, TestPixel<NormalizedShort4>.FromNative(new Vector4(0.0008f, 0.15f, 0.30f, 0.45f)).PackedValue);
    }

    [Fact]
    public void Short4Test()
    {
        // Test the limits.
        Assert.Equal(0x0UL, TestPixel<Short4>.FromNative(Vector4.Zero).PackedValue);
        Assert.Equal(0x7FFF7FFF7FFF7FFFUL, TestPixel<Short4>.FromNative(Vector4.One * 0x7FFF).PackedValue);
        Assert.Equal(0x8000800080008000, TestPixel<Short4>.FromNative(Vector4.One * -0x8000).PackedValue);

        // Test ToVector4.
        Assert.Equal(
            Vector4.One * 0x7FFF,
            PixelOperations<Short4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Short4>.FromNative(Vector4.One * 0x7FFF),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.Zero,
            PixelOperations<Short4>.Instance.ToVector4(Configuration.Default, TestPixel<Short4>.FromNative(Vector4.Zero), PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.One * -0x8000,
            PixelOperations<Short4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Short4>.FromNative(Vector4.One * -0x8000),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.UnitX * 0x7FFF,
            PixelOperations<Short4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Short4>.FromNative(Vector4.UnitX * 0x7FFF),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.UnitY * 0x7FFF,
            PixelOperations<Short4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Short4>.FromNative(Vector4.UnitY * 0x7FFF),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.UnitZ * 0x7FFF,
            PixelOperations<Short4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Short4>.FromNative(Vector4.UnitZ * 0x7FFF),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.UnitW * 0x7FFF,
            PixelOperations<Short4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Short4>.FromNative(Vector4.UnitW * 0x7FFF),
                PixelVectorRepresentation.Native));

        // Test ToNormalizedVector4.
        Vector4 scaled = PixelOperations<Short4>.Instance.ToVector4(
            Configuration.Default,
            TestPixel<Short4>.FromNative(Vector4.One * 0x7FFF),
            PixelVectorRepresentation.Normalized);

        Assert.Equal(1, scaled.X);
        Assert.Equal(1, scaled.Y);
        Assert.Equal(1, scaled.Z);
        Assert.Equal(1, scaled.W);

        // Test FromNormalizedVector4.
        Short4 pixel = PixelOperations<Short4>.Instance.FromVector4(Configuration.Default, scaled, PixelVectorRepresentation.Normalized);
        Assert.Equal(0x7FFF7FFF7FFF7FFFUL, pixel.PackedValue);

        // Test clamping.
        Assert.Equal(
            Vector4.One * 0x7FFF,
            PixelOperations<Short4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Short4>.FromNative(Vector4.One * 1234567.0f),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.One * -0x8000,
            PixelOperations<Short4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Short4>.FromNative(Vector4.One * -1234567.0f),
                PixelVectorRepresentation.Native));

        // Test Ordering
        float x = 0.1f;
        float y = -0.3f;
        float z = 0.5f;
        float w = -0.7f;
        Assert.Equal(18446462598732840960, TestPixel<Short4>.FromNative(new Vector4(x, y, z, w)).PackedValue);

        x = 11547;
        y = 12653;
        z = 29623;
        w = 193;
        Assert.Equal(0x00c173b7316d2d1bUL, TestPixel<Short4>.FromNative(new Vector4(x, y, z, w)).PackedValue);
    }

    // TODO: Use tolerant comparer.
    // Comparison helpers with small tolerance to allow for floating point rounding during computations.
    public static bool Equal(float a, float b) => Math.Abs(a - b) < 1e-5;

    public static bool Equal(Vector4 a, Vector4 b) => Equal(a.X, b.X) && Equal(a.Y, b.Y) && Equal(a.Z, b.Z) && Equal(a.W, b.W);
}
