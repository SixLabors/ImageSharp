// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Drawing;
using SixLabors.ImageSharp.Tests.Processing;

namespace SixLabors.ImageSharp.Tests.Drawing;

public class DrawImageExtensionsTests : BaseImageOperationsExtensionTest
{
    [Fact]
    public void DrawImage_OpacityOnly_VerifyGraphicOptionsTakenFromContext()
    {
        // non-default values as we cant easily defect usage otherwise
        this.options.AlphaCompositionMode = PixelAlphaCompositionMode.Xor;
        this.options.ColorBlendingMode = PixelColorBlendingMode.Screen;

        using Image<Rgba32> image = new(Configuration.Default, 1, 1);
        this.operations.DrawImage(image, 0.5f);
        DrawImageProcessor dip = this.Verify<DrawImageProcessor>();

        Assert.Equal(0.5, dip.Opacity);
        Assert.Equal(this.options.AlphaCompositionMode, dip.AlphaCompositionMode);
        Assert.Equal(this.options.ColorBlendingMode, dip.ColorBlendingMode);
    }

    [Fact]
    public void DrawImage_OpacityAndBlending_VerifyGraphicOptionsTakenFromContext()
    {
        // non-default values as we cant easily defect usage otherwise
        this.options.AlphaCompositionMode = PixelAlphaCompositionMode.Xor;
        this.options.ColorBlendingMode = PixelColorBlendingMode.Screen;

        using Image<Rgba32> image = new(Configuration.Default, 1, 1);
        this.operations.DrawImage(image, PixelColorBlendingMode.Multiply, 0.5f);
        DrawImageProcessor dip = this.Verify<DrawImageProcessor>();

        Assert.Equal(0.5, dip.Opacity);
        Assert.Equal(this.options.AlphaCompositionMode, dip.AlphaCompositionMode);
        Assert.Equal(PixelColorBlendingMode.Multiply, dip.ColorBlendingMode);
    }

    [Fact]
    public void DrawImage_LocationAndOpacity_VerifyGraphicOptionsTakenFromContext()
    {
        // non-default values as we cant easily defect usage otherwise
        this.options.AlphaCompositionMode = PixelAlphaCompositionMode.Xor;
        this.options.ColorBlendingMode = PixelColorBlendingMode.Screen;

        using Image<Rgba32> image = new(Configuration.Default, 1, 1);
        this.operations.DrawImage(image, Point.Empty, 0.5f);
        DrawImageProcessor dip = this.Verify<DrawImageProcessor>();

        Assert.Equal(0.5, dip.Opacity);
        Assert.Equal(this.options.AlphaCompositionMode, dip.AlphaCompositionMode);
        Assert.Equal(this.options.ColorBlendingMode, dip.ColorBlendingMode);
    }

    [Fact]
    public void DrawImage_LocationAndOpacityAndBlending_VerifyGraphicOptionsTakenFromContext()
    {
        // non-default values as we cant easily defect usage otherwise
        this.options.AlphaCompositionMode = PixelAlphaCompositionMode.Xor;
        this.options.ColorBlendingMode = PixelColorBlendingMode.Screen;

        using Image<Rgba32> image = new(Configuration.Default, 1, 1);
        this.operations.DrawImage(image, Point.Empty, PixelColorBlendingMode.Multiply, 0.5f);
        DrawImageProcessor dip = this.Verify<DrawImageProcessor>();

        Assert.Equal(0.5, dip.Opacity);
        Assert.Equal(this.options.AlphaCompositionMode, dip.AlphaCompositionMode);
        Assert.Equal(PixelColorBlendingMode.Multiply, dip.ColorBlendingMode);
    }

    [Fact]
    public void ArithmeticBlend_EqualityAndToString()
    {
        ArithmeticBlend a = new(0.5F, 0.25F, 0.75F, 0.1F);
        ArithmeticBlend b = new(0.5F, 0.25F, 0.75F, 0.1F);
        ArithmeticBlend negZero = new(-0F, -0F, -0F, -0F);
        ArithmeticBlend posZero = new(0F, 0F, 0F, 0F);

        Assert.Equal(a, b);
        Assert.True(a == b);
        Assert.False(a != b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.True(a.Equals((object)b));
        Assert.False(a.Equals("not a blend"));
        Assert.False(a.Equals(null));

        Assert.NotEqual(a, new ArithmeticBlend(0.6F, 0.25F, 0.75F, 0.1F));
        Assert.NotEqual(a, new ArithmeticBlend(0.5F, 0.35F, 0.75F, 0.1F));
        Assert.NotEqual(a, new ArithmeticBlend(0.5F, 0.25F, 0.85F, 0.1F));
        Assert.NotEqual(a, new ArithmeticBlend(0.5F, 0.25F, 0.75F, 0.2F));
        Assert.True(a != new ArithmeticBlend(0.5F, 0.25F, 0.75F, 0.2F));

        Assert.Equal("ArithmeticBlend(0.5, 0.25, 0.75, 0.1)", a.ToString());
        Assert.Equal(posZero, negZero);
        Assert.Equal(posZero.GetHashCode(), negZero.GetHashCode());
        Assert.Equal("ArithmeticBlend(0, 0, 0, 0)", negZero.ToString());
    }

    [Theory]
    [InlineData(float.NaN, 0F, 0F, 0F)]
    [InlineData(0F, float.PositiveInfinity, 0F, 0F)]
    [InlineData(0F, 0F, float.NegativeInfinity, 0F)]
    [InlineData(0F, 0F, 0F, float.NaN)]
    public void ArithmeticBlend_NonFiniteCoefficients_Throws(float k1, float k2, float k3, float k4)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ArithmeticBlend(k1, k2, k3, k4));
        Assert.Throws<ArgumentOutOfRangeException>(() => PixelBlenders<Rgba32>.GetArithmeticPixelBlender(k1, k2, k3, k4));
    }

    [Fact]
    public void GraphicsOptions_ArithmeticBlend_DefaultNullAndDeepClonePreserved()
    {
        GraphicsOptions graphicsOptions = new();
        Assert.Null(graphicsOptions.ArithmeticBlend);

        ArithmeticBlend blend = new(0.5F, 0.5F, 0.5F, 0.1F);
        graphicsOptions.ArithmeticBlend = blend;

        GraphicsOptions clone = graphicsOptions.DeepClone();
        Assert.Equal(blend, clone.ArithmeticBlend);

        clone.ArithmeticBlend = new ArithmeticBlend(0F, 1F, 0F, 0F);
        Assert.Equal(blend, graphicsOptions.ArithmeticBlend);

        PixelBlender<Rgba32> fromOptions = PixelBlenders<Rgba32>.GetPixelBlender(graphicsOptions);
        PixelBlender<Rgba32> fromBlend = PixelBlenders<Rgba32>.GetPixelBlender(blend);
        Rgba32 expected = fromBlend.Blend(new Rgba32(80, 120, 160, 255), new Rgba32(160, 80, 40, 255), 0.75F);
        Rgba32 actual = fromOptions.Blend(new Rgba32(80, 120, 160, 255), new Rgba32(160, 80, 40, 255), 0.75F);
        Assert.Equal(expected, actual);

        graphicsOptions.ArithmeticBlend = null;
        graphicsOptions.ColorBlendingMode = PixelColorBlendingMode.Multiply;
        PixelBlender<Rgba32> fallback = PixelBlenders<Rgba32>.GetPixelBlender(graphicsOptions);
        PixelBlender<Rgba32> multiply = PixelBlenders<Rgba32>.GetPixelBlender(PixelColorBlendingMode.Multiply, PixelAlphaCompositionMode.SrcOver);
        Assert.Equal(
            multiply.Blend(new Rgba32(128, 200, 64, 255), new Rgba32(200, 128, 100, 255), 1F),
            fallback.Blend(new Rgba32(128, 200, 64, 255), new Rgba32(200, 128, 100, 255), 1F));

        Assert.Throws<ArgumentNullException>(() => PixelBlenders<Rgba32>.GetPixelBlender(null));
    }

    [Fact]
    public void DrawImage_ContextGraphicsOptionsArithmeticBlend_IsPreserved()
    {
        ArithmeticBlend blend = new(1F, 0.5F, 0.25F, 0.1F);
        this.options.ArithmeticBlend = blend;

        using Image<Rgba32> image = new(Configuration.Default, 1, 1);
        this.operations.DrawImage(image, 0.5F);
        DrawImageProcessor dip = this.Verify<DrawImageProcessor>();

        Assert.Equal(0.5F, dip.Opacity);
        Assert.Equal(blend, dip.ArithmeticBlend);
    }

    [Fact]
    public void DrawImage_ExplicitBlendModeOverload_OverridesContextArithmeticBlend()
    {
        this.options.ArithmeticBlend = new ArithmeticBlend(0F, 1F, 1F, 0F);

        using Image<Rgba32> image = new(Configuration.Default, 1, 1);
        this.operations.DrawImage(image, PixelColorBlendingMode.Multiply, 0.5F);
        DrawImageProcessor dip = this.Verify<DrawImageProcessor>();

        Assert.Null(dip.ArithmeticBlend);
        Assert.Equal(PixelColorBlendingMode.Multiply, dip.ColorBlendingMode);
        Assert.Equal(0.5F, dip.Opacity);
    }

    [Fact]
    public void DrawImage_ExplicitGraphicsOptionsArithmeticBlend_IsPreserved()
    {
        ArithmeticBlend blend = new(0F, 1F, 1F, 0F);
        GraphicsOptions explicitOptions = new()
        {
            BlendPercentage = 0.75F,
            ArithmeticBlend = blend
        };

        using Image<Rgba32> image = new(Configuration.Default, 1, 1);
        this.operations.DrawImage(image, explicitOptions);
        DrawImageProcessor dip = this.Verify<DrawImageProcessor>();

        Assert.Equal(0.75F, dip.Opacity);
        Assert.Equal(blend, dip.ArithmeticBlend);
    }

    [Fact]
    public void DrawImage_ArithmeticBlendOverload_BlendsPixelsWithOpacityEndToEnd()
    {
        // Formula: k1 * (fg * opacity) * bg + k2 * (fg * opacity) + k3 * bg + k4 in associated space.
        // fg = (0.5, 0.2, 0.4, 1.0), opacity = 0.5 => scaled fg = (0.25, 0.1, 0.2, 0.5).
        // bg = (0.4, 0.5, 0.2, 1.0), k = (1, 0.5, 0.5, 0.1):
        // Associated out: R = 0.1 + 0.125 + 0.2 + 0.1 = 0.525, G = 0.05 + 0.05 + 0.25 + 0.1 = 0.45,
        // B = 0.04 + 0.1 + 0.1 + 0.1 = 0.34, A = clamp(0.5 + 0.25 + 0.5 + 0.1) = 1.0.
        ArithmeticBlend blend = new(1F, 0.5F, 0.5F, 0.1F);
        using Image<RgbaVector> bg = new(4, 4, new RgbaVector { R = 0.4F, G = 0.5F, B = 0.2F, A = 1F });
        using Image<RgbaVector> fg = new(4, 4, new RgbaVector { R = 0.5F, G = 0.2F, B = 0.4F, A = 1F });

        bg.Mutate(x => x.DrawImage(fg, blend, 0.5F));

        RgbaVector actual = bg[2, 2];
        Assert.InRange(actual.R, 0.515F, 0.535F);
        Assert.InRange(actual.G, 0.44F, 0.46F);
        Assert.InRange(actual.B, 0.33F, 0.35F);
        Assert.InRange(actual.A, 0.99F, 1.01F);
    }

    [Fact]
    public void DrawImage_ArithmeticBlendWithLocationAndForegroundRectangle_CrossPixelFormat()
    {
        // Decoy outer pixels ensure foregroundRectangle (1, 1, 2, 2) is actually sampled.
        // Semi-transparent associated Rgba32P(100, 80, 20, 128) proves premultiplied cross-format conversion.
        // bg = Rgba32(40, 80, 120, 255), k = (0, 0.5, 0.5, 0):
        // Associated out = (70, 80, 70, 191.5) / 255; unpremultiplied = (93, 106, 93, 192).
        ArithmeticBlend blend = new(0F, 0.5F, 0.5F, 0F);
        using Image<Rgba32> bg = new(6, 6, new Rgba32(40, 80, 120, 255));
        using Image<Rgba32P> fg = new(4, 4, new Rgba32P(255, 0, 255, 255));

        for (int y = 1; y < 3; y++)
        {
            for (int x = 1; x < 3; x++)
            {
                fg[x, y] = new Rgba32P(100, 80, 20, 128);
            }
        }

        bg.Mutate(x => x.DrawImage(fg, new Point(2, 2), new Rectangle(1, 1, 2, 2), blend, 1F));

        // Untouched outside [2..4, 2..4].
        Rgba32 background = new(40, 80, 120, 255);
        Assert.Equal(background, bg[0, 0]);
        Assert.Equal(background, bg[1, 1]);
        Assert.Equal(background, bg[4, 4]);

        // Blended inside [2..4, 2..4].
        foreach (Rgba32 inside in new[] { bg[2, 2], bg[3, 3] })
        {
            Assert.InRange(inside.R, 92, 95);
            Assert.InRange(inside.G, 105, 108);
            Assert.InRange(inside.B, 92, 95);
            Assert.InRange(inside.A, 191, 193);
        }
    }

    [Fact]
    public void DrawImage_ArithmeticBlendWithK4OnTransparent_ProducesConstantColor()
    {
        ArithmeticBlend blend = new(0F, 0F, 0F, 0.5F);
        using Image<RgbaVector> bg = new(4, 4, new RgbaVector { R = 0F, G = 0F, B = 0F, A = 0F });
        using Image<RgbaVector> fg = new(4, 4, new RgbaVector { R = 0F, G = 0F, B = 0F, A = 0F });

        bg.Mutate(x => x.DrawImage(fg, new GraphicsOptions { ArithmeticBlend = blend }));

        // Associated (0.5, 0.5, 0.5, 0.5) unpremultiplies to straight (1, 1, 1, 0.5) in RgbaVector.
        RgbaVector actual = bg[1, 1];
        Assert.InRange(actual.R, 0.99F, 1.01F);
        Assert.InRange(actual.G, 0.99F, 1.01F);
        Assert.InRange(actual.B, 0.99F, 1.01F);
        Assert.InRange(actual.A, 0.49F, 0.51F);
    }

    [Fact]
    public void DrawImage_ArithmeticBlend_InvalidArguments_Throw()
    {
        ArithmeticBlend blend = new(0F, 1F, 1F, 0F);
        using Image<Rgba32> bg = new(2, 2);
        using Image<Rgba32> fg = new(2, 2);

        Assert.Throws<ArgumentNullException>(() => bg.Mutate(x => x.DrawImage(null, blend)));
        Assert.Throws<ArgumentNullException>(() => bg.Mutate(x => x.DrawImage(fg, Point.Empty, null)));
        Assert.Throws<ArgumentNullException>(() => bg.Mutate(x => x.DrawImage(fg, Point.Empty, fg.Bounds, null)));
        Assert.Throws<ArgumentOutOfRangeException>(() => bg.Mutate(x => x.DrawImage(fg, blend, -0.1F)));
        Assert.Throws<ArgumentOutOfRangeException>(() => bg.Mutate(x => x.DrawImage(fg, blend, 1.1F)));
        Assert.Throws<ArgumentOutOfRangeException>(() => bg.Mutate(x => x.DrawImage(fg, blend, float.NaN)));
        Assert.Throws<ArgumentOutOfRangeException>(() => bg.Mutate(x => x.DrawImage(fg, Point.Empty, blend, 1F, -1)));
    }
}
