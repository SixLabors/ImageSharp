// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.Formats.Exr;
using SixLabors.ImageSharp.Formats.Exr.Constants;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Effects;
using SixLabors.ImageSharp.Tests.TestUtilities;
using SixLabors.ImageSharp.Tests.TestUtilities.ImageComparison;

namespace SixLabors.ImageSharp.Tests.Processing.Processors.Effects;

/// <summary>
/// Tests <see cref="LightingProcessor"/>, <see cref="LightSource"/>, and <see cref="LightingModel"/>.
/// </summary>
[Trait("Category", "Processors")]
[GroupOutput("Effects")]
public class LightingTest
{
    /// <summary>
    /// The pixel formats tested across straight, premultiplied, opaque, grayscale, 16-bit, and float representations.
    /// </summary>
    public const PixelTypes CommonPixelTypes =
        PixelTypes.Rgba32 |
        PixelTypes.Bgra32 |
        PixelTypes.Rgba32P |
        PixelTypes.Rgb24 |
        PixelTypes.L8 |
        PixelTypes.Rgba64 |
        PixelTypes.RgbaVector;

    /// <summary>
    /// The built-in light source presets tested against reference images.
    /// </summary>
    public static readonly TheoryData<string> LightKindNames =
    [
        "Distant",
        "Point",
        "Spot"
    ];

    private static readonly ApproximateFloatComparer FloatComparer = new(1e-4F);

    /// <summary>
    /// Checks half intensity in linear RGB for a light perpendicular to a flat surface.
    /// </summary>
    [Fact]
    public void CompandedLightingScalesLinearIntensity()
    {
        Color color = Color.FromPixel(new Rgba32(255, 128, 0, 255));

        // Half of linear white encodes as 188. Halving the linear intensity of sRGB 128 gives 92.
        Rgba32 expected = new(188, 92, 0, 255);
        Verify(new DiffuseLightingModel(color, 0.5F), expected);
        Verify(new OrenNayarLightingModel(color, 0.5F, 0F), expected);
        Verify(new BlinnPhongLightingModel(color, 0F, 0.25F, 0.25F, 1F), expected);

        // Specular light uses its brightest linear component as alpha.
        // At half opacity the straight RGB values match the original light.
        Verify(new SpecularLightingModel(color, 0.5F, 1F), new Rgba32(255, 128, 0, 128));

        static void Verify(LightingModel model, Rgba32 expected)
        {
            DistantLightSource light = new(Vector3.UnitZ);
            using Image<Rgba32> image = new(17, 3, new Rgba32(255, 255, 255, 255));
            image.Mutate(context => context
                .SetGraphicsOptions(options => options.Compand = true)
                .Light(light, model));

            Assert.Equal(expected, image[8, 1]);
            Assert.Equal(expected, image[16, 1]);
        }
    }

    /// <summary>
    /// Verifies diffuse lighting with distant, point, and spot lights against reference outputs.
    /// </summary>
    /// <typeparam name="TPixel">The target pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    /// <param name="lightKind">The light source preset name.</param>
    [Theory]
    [WithFile(TestImages.Png.CalliphoraPartial, nameof(LightKindNames), PixelTypes.Rgba32)]
    public void ApplyDiffuseLighting<TPixel>(TestImageProvider<TPixel> provider, string lightKind)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        LightSource light = CreateReferenceLight(lightKind);
        DiffuseLightingModel model = new(Color.FromPixel(new Rgba32(255, 224, 192, 255)), 1.2F);

        provider.RunValidatingProcessorTest(
            x => x.Light(light, model, 6F, PixelComponent.Red),
            testOutputDetails: lightKind,
            appendPixelTypeToFileName: false);
    }

    /// <summary>
    /// Verifies specular lighting with distant, point, and spot lights against reference outputs.
    /// </summary>
    /// <typeparam name="TPixel">The target pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    /// <param name="lightKind">The light source preset name.</param>
    [Theory]
    [WithFile(TestImages.Png.CalliphoraPartial, nameof(LightKindNames), PixelTypes.Rgba32)]
    public void ApplySpecularLighting<TPixel>(TestImageProvider<TPixel> provider, string lightKind)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        LightSource light = CreateReferenceLight(lightKind);
        SpecularLightingModel model = new(Color.FromPixel(new Rgba32(255, 210, 140, 255)), 1.5F, 12F);

        provider.RunValidatingProcessorTest(
            x => x.Light(light, model, 6F, PixelComponent.Red),
            testOutputDetails: lightKind,
            appendPixelTypeToFileName: false);
    }

    /// <summary>
    /// Verifies combined Blinn-Phong lighting with an attenuated point light against a reference output.
    /// </summary>
    /// <typeparam name="TPixel">The target pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithFile(TestImages.Png.CalliphoraPartial, PixelTypes.Rgba32)]
    public void ApplyBlinnPhongLighting<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        PointLightSource light = new(new Vector3(110F, 90F, 90F), 0.6F, 0.004F, 0.00004F);
        BlinnPhongLightingModel model = new(Color.FromPixel(new Rgba32(255, 232, 200, 255)), 0.15F, 0.9F, 0.85F, 16F);

        provider.RunValidatingProcessorTest(
            x => x.Light(light, model, 6F, PixelComponent.Red),
            appendPixelTypeToFileName: false);
    }

    /// <summary>
    /// Verifies Oren-Nayar diffuse lighting for rough surfaces against a reference output.
    /// </summary>
    /// <typeparam name="TPixel">The target pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithFile(TestImages.Png.CalliphoraPartial, PixelTypes.Rgba32)]
    public void ApplyOrenNayarLighting<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        DistantLightSource light = new(45F, 45F);
        OrenNayarLightingModel model = new(Color.FromPixel(new Rgba32(240, 224, 208, 255)), 1.1F, 1.0F);

        provider.RunValidatingProcessorTest(
            x => x.Light(light, model, 6F, PixelComponent.Red),
            appendPixelTypeToFileName: false);
    }

    /// <summary>
    /// Verifies default <see cref="PixelComponent.Alpha"/> height-map lighting against a reference output.
    /// </summary>
    /// <typeparam name="TPixel">The target pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithFile(TestImages.Png.Ducky, PixelTypes.Rgba32)]
    public void ApplyDiffuseLightingAlphaHeightMap<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        DistantLightSource light = new(45F, 50F);
        DiffuseLightingModel model = new(Color.White, 1F);

        provider.RunValidatingProcessorTest(
            x => x.Light(light, model, 10F),
            appendPixelTypeToFileName: false);
    }

    /// <summary>
    /// Verifies that <see cref="LightingExtensions.Light(IImageProcessingContext, LightSource, LightingModel, float, PixelComponent, Rectangle)"/>
    /// modifies only pixels inside the target rectangle.
    /// </summary>
    /// <typeparam name="TPixel">The target pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithFile(TestImages.Png.CalliphoraPartial, PixelTypes.Rgba32)]
    public void LightingInBox<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        DistantLightSource light = new(35F, 45F);
        DiffuseLightingModel model = new(Color.FromPixel(new Rgba32(220, 240, 255, 255)), 1.1F);

        provider.RunRectangleConstrainedValidatingProcessorTest(
            (x, rect) => x.Light(light, model, 6F, PixelComponent.Red, rect));
    }

    /// <summary>
    /// Verifies that <see cref="LightingProcessor"/> produces consistent results across straight,
    /// premultiplied, opaque RGB, grayscale, 16-bit, and floating-point pixel formats.
    /// </summary>
    /// <typeparam name="TPixel">The target pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithFile(TestImages.Png.CalliphoraPartial, CommonPixelTypes)]
    public void Lighting_IsNotBoundToSinglePixelType<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        DistantLightSource light = new(45F, 55F);
        DiffuseLightingModel model = new(Color.White, 1F);

        using Image<TPixel> image = provider.GetImage();
        image.Mutate(x => x.Light(light, model, 6F, PixelComponent.Red));

        if (typeof(TPixel) == typeof(Rgba64))
        {
            PngEncoder encoder = new()
            {
                BitDepth = PngBitDepth.Bit16,
                ColorType = PngColorType.RgbWithAlpha
            };

            image.DebugSave(provider, encoder: encoder);
            image.CompareToReferenceOutput(ImageComparer.Tolerant(), provider);
            return;
        }

        if (typeof(TPixel) == typeof(RgbaVector))
        {
            ExrEncoder encoder = new() { PixelType = ExrPixelType.Float };
            image.DebugSave(provider, extension: "exr", encoder: encoder);
            image.CompareToReferenceOutput(ImageComparer.Tolerant(), provider, extension: "exr");
            return;
        }

        image.DebugSave(provider);
        image.CompareToReferenceOutput(ImageComparer.Tolerant(), provider);
    }

    /// <summary>
    /// Verifies that <see cref="LightingProcessor"/> produces identical output on discontiguous buffers
    /// for both diffuse and specular lighting models.
    /// </summary>
    /// <typeparam name="TPixel">The target pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithFile(TestImages.Png.CalliphoraPartial, PixelTypes.Rgba32)]
    public void Lighting_WorksWithDiscontiguousBuffers<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        PointLightSource point = new(new Vector3(60F, 40F, 90F));
        DiffuseLightingModel diffuse = new(Color.White, 1F);
        SpecularLightingModel specular = new(Color.Gold, 1.2F, 8F);

        provider.RunBufferCapacityLimitProcessorTest(41, c => c.Light(point, diffuse, 5F, PixelComponent.Red));
        provider.RunBufferCapacityLimitProcessorTest(41, c => c.Light(point, specular, 5F, PixelComponent.Red));
    }

    /// <summary>
    /// Verifies all nine adaptive 3x3 Sobel normal positions (4 corners, 4 edges, and interior)
    /// against independent W3C Filter Effects formulas for both full-row and chunked execution.
    /// </summary>
    [Fact]
    public void SobelNormals_AllNineKernelPositionsMatchSpecification()
    {
        const int width = 5;
        const int height = 5;
        const float surfaceScale = 3.5F;
        float[,] heights = new float[height, width];

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                heights[y, x] = ((x * 0.13F) + (y * 0.17F) + (x * y * 0.03F)) % 1F;
            }
        }

        Vector3[] actualNormals = new Vector3[width];
        Vector3[] actualPositions = new Vector3[width];
        Vector3[] chunkedNormals = new Vector3[width];
        Vector3[] chunkedPositions = new Vector3[width];
        float[] rowAbove = new float[width];
        float[] rowCenter = new float[width];
        float[] rowBelow = new float[width];

        for (int y = 0; y < height; y++)
        {
            int top = Math.Max(y - 1, 0);
            int bottom = Math.Min(y + 1, height - 1);

            for (int x = 0; x < width; x++)
            {
                rowAbove[x] = heights[top, x];
                rowCenter[x] = heights[y, x];
                rowBelow[x] = heights[bottom, x];
            }

            LightingOperators.ComputeNormalsAndPositions(
                rowAbove,
                rowCenter,
                rowBelow,
                0,
                width,
                top < y,
                bottom > y,
                bottom - top,
                0,
                y + 0.5F,
                surfaceScale,
                actualNormals,
                actualPositions);

            // Split the same 5-column row into two chunks (2 + 3) to verify chunk-boundary normal parity.
            LightingOperators.ComputeNormalsAndPositions(
                rowAbove,
                rowCenter,
                rowBelow,
                0,
                2,
                top < y,
                bottom > y,
                bottom - top,
                0,
                y + 0.5F,
                surfaceScale,
                chunkedNormals.AsSpan(0, 2),
                chunkedPositions.AsSpan(0, 2));

            LightingOperators.ComputeNormalsAndPositions(
                rowAbove,
                rowCenter,
                rowBelow,
                2,
                3,
                top < y,
                bottom > y,
                bottom - top,
                0,
                y + 0.5F,
                surfaceScale,
                chunkedNormals.AsSpan(2, 3),
                chunkedPositions.AsSpan(2, 3));

            for (int x = 0; x < width; x++)
            {
                Vector3 expectedNormal = ComputeReferenceSobelNormal(heights, x, y, surfaceScale);
                Vector3 expectedPos = new(x + 0.5F, y + 0.5F, heights[y, x] * surfaceScale);

                Assert.Equal(expectedNormal.X, actualNormals[x].X, FloatComparer);
                Assert.Equal(expectedNormal.Y, actualNormals[x].Y, FloatComparer);
                Assert.Equal(expectedNormal.Z, actualNormals[x].Z, FloatComparer);
                Assert.Equal(expectedPos, actualPositions[x]);
                Assert.Equal(actualNormals[x], chunkedNormals[x]);
                Assert.Equal(actualPositions[x], chunkedPositions[x]);
            }
        }
    }

    /// <summary>
    /// Verifies all built-in light sources and lighting models against independent scalar reference equations.
    /// </summary>
    [Fact]
    public void DiffuseAndSpecular_MatchIndependentReferenceEquations()
    {
        const int width = 23;
        const int height = 11;
        const float surfaceScale = 4F;
        using Image<RgbaVector> heightImage = CreateHeightRampImage(width, height);

        LightSource[] lights =
        [
            new DistantLightSource(35F, 55F),
            new DistantLightSource(new Vector3(0.3F, -0.4F, 0.8F)),
            new DistantLightSource(Vector3.Zero),
            new PointLightSource(new Vector3(11.5F, 5.5F, 12F)),
            new PointLightSource(new Vector3(11.5F, 5.5F, 12F), 0.5F, 0.05F, 0.005F),
            new SpotLightSource(new Vector3(11.5F, 5.5F, 14F), new Vector3(11.5F, 5.5F, 0F), 3F),
            new SpotLightSource(new Vector3(11.5F, 5.5F, 14F), new Vector3(11.5F, 5.5F, 0F), 2F, 25F),
            new SpotLightSource(new Vector3(11.5F, 5.5F, 14F), new Vector3(11.5F, 5.5F, 0F), 2F, -25F),
            new SpotLightSource(new Vector3(11.5F, 5.5F, 14F), new Vector3(11.5F, 5.5F, 0F), 2F, 0F),
            new SpotLightSource(new Vector3(5F, 5F, 5F), new Vector3(5F, 5F, 5F), 2F, 30F),
        ];

        LightingModel[] models =
        [
            new DiffuseLightingModel(Color.FromPixel(new Rgba32(255, 192, 128, 64)), 1.3F),
            new SpecularLightingModel(Color.FromPixel(new Rgba32(255, 128, 64, 32)), 1.4F, 6F),
            new BlinnPhongLightingModel(Color.FromPixel(new Rgba32(255, 220, 180, 128)), 0.12F, 0.85F, 0.7F, 10F),
            new OrenNayarLightingModel(Color.FromPixel(new Rgba32(240, 200, 160, 200)), 1.2F, 0F),
            new OrenNayarLightingModel(Color.FromPixel(new Rgba32(240, 200, 160, 200)), 1.2F, 0.85F),
        ];

        foreach (LightSource light in lights)
        {
            foreach (LightingModel model in models)
            {
                using Image<RgbaVector> actual = heightImage.Clone();
                actual.Mutate(x => x.Light(light, model, surfaceScale, PixelComponent.Alpha));

                VerifyAgainstIndependentOracle(heightImage, actual, light, model, surfaceScale, PixelComponent.Alpha);
            }
        }
    }

    /// <summary>
    /// Verifies that <see cref="SpotLightSource"/> applies smooth linear anti-aliasing across the
    /// <c>0.016</c> cosine band inside <see cref="SpotLightSource.LimitingConeAngle"/> across SIMD widths.
    /// </summary>
    [Fact]
    public void SpotLight_ConeBoundarySmoothingMatchesContract()
    {
        const float coneAngle = 30F;
        float coneCosine = (float)double.CosPi(coneAngle / 180D);
        SpotLightSource spot = new(new Vector3(0F, 0F, 10F), new Vector3(0F, 0F, 0F), 1F, coneAngle);

        // Builds 20 points so Vector512 (16), Vector128 (4), and scalar paths all run.
        float[] testCosines =
        [
            coneCosine - 0.05F,
            coneCosine - 0.01F,
            coneCosine,
            coneCosine + 0.004F,
            coneCosine + 0.008F,
            coneCosine + 0.012F,
            coneCosine + 0.016F,
            coneCosine + 0.03F,
            coneCosine + 0.05F,
            coneCosine + 0.08F,
            coneCosine - 0.02F,
            coneCosine + 0.002F,
            coneCosine + 0.006F,
            coneCosine + 0.010F,
            coneCosine + 0.014F,
            coneCosine + 0.020F,
            coneCosine - 0.01F,
            coneCosine + 0.008F,
            coneCosine + 0.03F,
            0.99F,
        ];

        Vector3[] positions = new Vector3[testCosines.Length];
        for (int i = 0; i < testCosines.Length; i++)
        {
            float cos = testCosines[i];
            float sin = MathF.Sqrt(1F - (cos * cos));
            positions[i] = new Vector3(sin * 10F, 0F, 10F - (cos * 10F));
        }

        Vector4[] spanLights = new Vector4[positions.Length];
        spot.GetLight(positions, spanLights);

        for (int i = 0; i < testCosines.Length; i++)
        {
            float cos = testCosines[i];
            float expectedIntensity = EvaluateReferenceSpotFactor(cos, 1F, coneCosine);
            Vector4 scalarLight = spot.GetLight(positions[i]);

            Assert.Equal(expectedIntensity, scalarLight.W, FloatComparer);
            Assert.Equal(expectedIntensity, spanLights[i].W, FloatComparer);
        }

        // A point outside the cone must have zero intensity.
        Assert.Equal(0F, spanLights[1].W);

        // The midpoint of the 0.016 smoothing band receives 0.5x of its focus factor.
        Assert.Equal(testCosines[4] * 0.5F, spanLights[4].W, FloatComparer);

        // A point inside the cone receives the full focus factor.
        Assert.Equal(testCosines[7], spanLights[7].W, FloatComparer);
    }

    /// <summary>
    /// Verifies that <see cref="SpecularLightingModel"/> outputs associated alpha equal to
    /// <c>max(R, G, B)</c>, unassociates cleanly to straight RGBA, and returns transparent black
    /// when the light sits behind the surface or has zero direction.
    /// </summary>
    [Fact]
    public void SpecularLightingModel_ProducesAssociatedAlphaOfLargestChannelAndZeroForInvalidLight()
    {
        // Flat surface normal (0, 0, 1) with light at azimuth 0, elevation 45 degrees:
        // H = normalize((cos45, 0, sin45 + 1)), N.H = cos(22.5 deg) ~= 0.92388.
        // With ks = 1, exponent = 6, color = (1, 0.5, 0): R = (N.H)^6 ~= 0.622, G = 0.311, B = 0, A = R.
        // Straight Rgba32 unassociates (R, G, B) by A to (255, 128, 0, round(A * 255)).
        DistantLightSource light = new(0F, 45F);
        SpecularLightingModel model = new(Color.FromPixel(new Rgba32(255, 128, 0, 255)), 1F, 6F);
        using Image<Rgba32> straight = new(3, 3, new Rgba32(0, 0, 0, 255));
        straight.Mutate(x => x.Light(light, model));

        float halfCos = MathF.Cos(22.5F * (MathF.PI / 180F));
        float expectedAlpha = MathF.Pow(halfCos, 6F);
        byte expectedA = (byte)MathF.Round(expectedAlpha * 255F);

        Rgba32 center = straight[1, 1];
        Assert.Equal(255, center.R);
        Assert.InRange(center.G, 127, 129);
        Assert.Equal(0, center.B);
        Assert.InRange(center.A, (byte)(expectedA - 1), (byte)(expectedA + 1));

        // Light directly behind surface at (0, 0, -1): L + E = (0, 0, 0) produces zero output.
        DistantLightSource behind = new(new Vector3(0F, 0F, -1F));
        using Image<RgbaVector> behindImage = new(3, 3, new RgbaVector { R = 0F, G = 0F, B = 0F, A = 1F });
        behindImage.Mutate(x => x.Light(behind, model));
        Assert.Equal(Vector4.Zero, PixelOperations<RgbaVector>.Instance.ToVector4(Configuration.Default, behindImage[1, 1], PixelVectorRepresentation.Native));

        // Zero distant light and coincident point light must produce zero specular glare, even with forced intensity 1.
        DistantLightSource zeroDistant = new(Vector3.Zero);
        using Image<RgbaVector> zeroImage = new(19, 3, new RgbaVector { R = 0F, G = 0F, B = 0F, A = 1F });
        zeroImage.Mutate(x => x.Light(zeroDistant, model));
        Assert.Equal(Vector4.Zero, PixelOperations<RgbaVector>.Instance.ToVector4(Configuration.Default, zeroImage[9, 1], PixelVectorRepresentation.Native));

        PointLightSource coincidentPoint = new(new Vector3(1.5F, 1.5F, 1F));
        using Image<RgbaVector> coincidentImage = new(3, 3, new RgbaVector { R = 0F, G = 0F, B = 0F, A = 1F });
        coincidentImage.Mutate(x => x.Light(coincidentPoint, model));
        Assert.Equal(
            Vector4.Zero,
            PixelOperations<RgbaVector>.Instance.ToVector4(Configuration.Default, coincidentImage[1, 1], PixelVectorRepresentation.Native));

        // Direct model call with Vector3.Zero direction and intensity 1 must also return Vector4.Zero.
        Assert.Equal(Vector4.Zero, model.Shade(Vector3.UnitZ, new Vector4(0F, 0F, 0F, 1F)));

        Vector3[] normals = new Vector3[20];
        Vector4[] zeroDirLights = new Vector4[20];
        Vector4[] shaded = new Vector4[20];
        normals.AsSpan().Fill(Vector3.UnitZ);
        zeroDirLights.AsSpan().Fill(new Vector4(0F, 0F, 0F, 1F));
        model.Shade(normals, zeroDirLights, shaded);
        for (int i = 0; i < shaded.Length; i++)
        {
            Assert.Equal(Vector4.Zero, shaded[i]);
        }
    }

    /// <summary>
    /// Verifies that each <see cref="PixelComponent"/> extracts its own channel as the height map.
    /// </summary>
    /// <param name="component">The component to extract.</param>
    [Theory]
    [InlineData(PixelComponent.Red)]
    [InlineData(PixelComponent.Green)]
    [InlineData(PixelComponent.Blue)]
    [InlineData(PixelComponent.Alpha)]
    public void HeightComponent_SelectsRequestedChannel(PixelComponent component)
    {
        const int width = 19;
        const int height = 7;
        using Image<RgbaVector> image = new(width, height);

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                float nx = x / (float)(width - 1);
                float ny = y / (float)(height - 1);
                image[x, y] = new RgbaVector
                {
                    R = nx,
                    G = ny,
                    B = (nx + ny) * 0.5F,
                    A = 1F - nx
                };
            }
        }

        DistantLightSource light = new(20F, 40F);
        DiffuseLightingModel model = new(Color.White, 1F);
        using Image<RgbaVector> actual = image.Clone();
        actual.Mutate(x => x.Light(light, model, 5F, component));

        VerifyAgainstIndependentOracle(image, actual, light, model, 5F, component);
    }

    /// <summary>
    /// Verifies that degenerate surface dimensions (<c>1x1</c>, <c>1xN</c>, <c>Nx1</c>, <c>2x2</c>)
    /// and extreme <c>surfaceScale</c> values produce finite pixels that match the scalar oracle.
    /// </summary>
    [Fact]
    public void DegenerateDimensionsAndExtremeSurfaceScale_RemainFinite()
    {
        DistantLightSource light = new(45F, 45F);
        DiffuseLightingModel diffuse = new(Color.White, 1F);
        SpecularLightingModel specular = new(Color.White, 1F, 4F);

        (int Width, int Height)[] sizes = [(1, 1), (1, 5), (5, 1), (2, 2)];
        foreach ((int width, int height) in sizes)
        {
            using Image<RgbaVector> source = CreateHeightRampImage(width, height);
            using Image<RgbaVector> actualDiffuse = source.Clone();
            using Image<RgbaVector> actualSpecular = source.Clone();

            actualDiffuse.Mutate(x => x.Light(light, diffuse, 3F, PixelComponent.Alpha));
            actualSpecular.Mutate(x => x.Light(light, specular, 3F, PixelComponent.Alpha));

            VerifyAgainstIndependentOracle(source, actualDiffuse, light, diffuse, 3F, PixelComponent.Alpha);
            VerifyAgainstIndependentOracle(source, actualSpecular, light, specular, 3F, PixelComponent.Alpha);
        }

        // Oren-Nayar shading with a roughness of 0 must match Lambertian diffuse shading.
        // Extreme roughness must also produce finite pixels.
        using Image<RgbaVector> orenSource = CreateHeightRampImage(19, 5);
        using Image<RgbaVector> lambertActual = orenSource.Clone();
        using Image<RgbaVector> orenZeroActual = orenSource.Clone();
        using Image<RgbaVector> orenExtremeActual = orenSource.Clone();
        lambertActual.Mutate(x => x.Light(light, diffuse, 3F, PixelComponent.Alpha));
        orenZeroActual.Mutate(x => x.Light(light, new OrenNayarLightingModel(Color.White, 1F, 0F), 3F, PixelComponent.Alpha));
        orenExtremeActual.Mutate(x => x.Light(light, new OrenNayarLightingModel(Color.White, 1F, 1e30F), 3F, PixelComponent.Alpha));

        for (int y = 0; y < orenSource.Height; y++)
        {
            for (int x = 0; x < orenSource.Width; x++)
            {
                Vector4 l = PixelOperations<RgbaVector>.Instance.ToVector4(Configuration.Default, lambertActual[x, y], PixelVectorRepresentation.Native);
                Vector4 o0 = PixelOperations<RgbaVector>.Instance.ToVector4(Configuration.Default, orenZeroActual[x, y], PixelVectorRepresentation.Native);
                Assert.Equal(l.X, o0.X, FloatComparer);
                Assert.Equal(l.Y, o0.Y, FloatComparer);
                Assert.Equal(l.Z, o0.Z, FloatComparer);
                Assert.Equal(l.W, o0.W, FloatComparer);

                Vector4 oe = PixelOperations<RgbaVector>.Instance.ToVector4(Configuration.Default, orenExtremeActual[x, y], PixelVectorRepresentation.Native);
                Assert.True(float.IsFinite(oe.X) && float.IsFinite(oe.Y) && float.IsFinite(oe.Z) && float.IsFinite(oe.W));
            }
        }

        // Extreme surfaceScale overflows normal length. The processor must produce finite (0, 0, 0, 1) instead of NaN.
        using Image<RgbaVector> extreme = CreateHeightRampImage(19, 5);
        extreme.Mutate(x => x.Light(light, diffuse, 1e30F, PixelComponent.Alpha));

        for (int y = 0; y < extreme.Height; y++)
        {
            for (int x = 0; x < extreme.Width; x++)
            {
                Vector4 v = PixelOperations<RgbaVector>.Instance.ToVector4(Configuration.Default, extreme[x, y], PixelVectorRepresentation.Native);
                Assert.True(float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z) && float.IsFinite(v.W));
            }
        }
    }

    /// <summary>
    /// Verifies that <see cref="LightingProcessor"/> processes every frame of a multi-frame image.
    /// </summary>
    [Fact]
    public void MultiFrameImage_ProcessesAllFrames()
    {
        DistantLightSource light = new(30F, 45F);
        DiffuseLightingModel model = new(Color.White, 1F);

        using Image<Rgba32> image = new(8, 8, new Rgba32(0, 0, 0, 255));
        using Image<Rgba32> secondFrame = new(8, 8, new Rgba32(0, 0, 0, 255));
        for (int x = 0; x < 8; x++)
        {
            secondFrame[x, 4] = new Rgba32(0, 0, 0, (byte)(x * 32));
        }

        image.Frames.AddFrame(secondFrame.Frames.RootFrame);
        image.Mutate(x => x.Light(light, model, 6F));

        // Frame 0 is flat, so all pixels have uniform diffuse lighting. Frame 1 has a slope at row 4.
        Rgba32 flatExpected = image.Frames[0][0, 0];
        Assert.Equal(flatExpected, image.Frames[0][4, 4]);
        Assert.NotEqual(flatExpected, image.Frames[1][4, 4]);
    }

    /// <summary>
    /// Verifies that empty or disjoint rectangles do nothing and partial rectangles clip to image bounds
    /// and do not read exterior pixels.
    /// </summary>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithTestPatternImages(20, 12, PixelTypes.Rgba32)]
    public void OutOfBoundsAndDisjointRectangles_AreClippedOrNoOp(TestImageProvider<Rgba32> provider)
    {
        DistantLightSource light = new(40F, 50F);
        DiffuseLightingModel model = new(Color.White, 1F);
        using Image<Rgba32> source = provider.GetImage();

        using (Image<Rgba32> disjoint = source.Clone())
        {
            disjoint.Mutate(x => x.Light(light, model, 5F, PixelComponent.Red, new Rectangle(40, 40, 10, 10)));
            disjoint.Mutate(x => x.Light(light, model, 5F, PixelComponent.Red, Rectangle.Empty));
            ImageComparer.Exact.VerifySimilarity(source, disjoint);
        }

        using Image<Rgba32> clipped = source.Clone();
        using Image<Rgba32> expected = source.Clone();
        clipped.Mutate(x => x.Light(light, model, 5F, PixelComponent.Red, new Rectangle(-5, -3, 12, 8)));
        expected.Mutate(x => x.Light(light, model, 5F, PixelComponent.Red, new Rectangle(0, 0, 7, 5)));

        ImageComparer.Exact.VerifySimilarity(expected, clipped);
    }

    /// <summary>
    /// Verifies exact cardinal angles, double-precision normalization for extreme finite vectors,
    /// negative-zero normalization, value equality, and hash codes on all built-in lights and models.
    /// </summary>
    [Fact]
    public void LightsAndModels_PropertiesEqualityAndHashCodes()
    {
        DistantLightSource distantA = new(new Vector3(-0F, 0F, 2F));
        DistantLightSource distantB = new(0F, 90F);
        DistantLightSource distantZero = new(Vector3.Zero);
        Assert.Equal(Vector3.UnitZ, distantA.Direction);
        Assert.Equal(Vector3.UnitZ, distantB.Direction);
        Assert.Equal(Vector3.Zero, distantZero.Direction);
        Assert.Equal(distantA, distantB);
        Assert.Equal(distantA.GetHashCode(), distantB.GetHashCode());
        Assert.False(distantA.Equals(null));
        Assert.False(distantA.Equals(distantZero));

        // Cardinal azimuth and elevation angles produce exact unit axis vectors.
        Assert.Equal(Vector3.UnitX, new DistantLightSource(0F, 0F).Direction);
        Assert.Equal(Vector3.UnitY, new DistantLightSource(90F, 0F).Direction);
        Assert.Equal(-Vector3.UnitX, new DistantLightSource(180F, 0F).Direction);
        Assert.Equal(-Vector3.UnitY, new DistantLightSource(270F, 0F).Direction);
        Assert.Equal(Vector3.UnitX, new DistantLightSource(360F, 0F).Direction);

        // Extreme finite vectors normalize without float32 overflow or underflow.
        Assert.Equal(Vector3.UnitZ, new DistantLightSource(new Vector3(0F, 0F, 1e25F)).Direction);
        Assert.Equal(Vector3.UnitZ, new DistantLightSource(new Vector3(0F, 0F, 1e-25F)).Direction);

        PointLightSource pointA = new(new Vector3(1F, -0F, 3F));
        PointLightSource pointB = new(new Vector3(1F, 0F, 3F), 1F, -0F, -0F);
        PointLightSource pointAttenuated = new(new Vector3(1F, 0F, 3F), 0.5F, 0.01F, 0.001F);
        Assert.Equal(new Vector3(1F, 0F, 3F), pointA.Position);
        Assert.Equal(BitConverter.SingleToInt32Bits(0F), BitConverter.SingleToInt32Bits(pointA.Position.Y));
        Assert.Equal(BitConverter.SingleToInt32Bits(0F), BitConverter.SingleToInt32Bits(pointB.LinearAttenuation));
        Assert.Equal(BitConverter.SingleToInt32Bits(0F), BitConverter.SingleToInt32Bits(pointB.QuadraticAttenuation));
        Assert.Equal(1F, pointA.ConstantAttenuation);
        Assert.Equal(0F, pointA.LinearAttenuation);
        Assert.Equal(0F, pointA.QuadraticAttenuation);
        Assert.Equal(0.5F, pointAttenuated.ConstantAttenuation);
        Assert.Equal(0.01F, pointAttenuated.LinearAttenuation);
        Assert.Equal(0.001F, pointAttenuated.QuadraticAttenuation);
        Assert.Equal(pointA, pointB);
        Assert.Equal(pointA.GetHashCode(), pointB.GetHashCode());
        Assert.False(pointA.Equals(pointAttenuated));
        Assert.False(pointA.Equals(null));

        SpotLightSource spotA = new(new Vector3(-0F, 0F, 10F), new Vector3(0F, -0F, 0F), 2F, -0F);
        SpotLightSource spotB = new(new Vector3(0F, 0F, 10F), new Vector3(0F, 0F, 0F), 2F, 0F);
        SpotLightSource spotNoCone = new(new Vector3(0F, 0F, 10F), new Vector3(0F, 0F, 0F), 2F);
        SpotLightSource spotExtreme = new(new Vector3(0F, 0F, 1e38F), new Vector3(0F, 0F, -1e38F), 2F);
        Assert.Equal(new Vector3(0F, 0F, -1F), spotA.Axis);
        Assert.Equal(new Vector3(0F, 0F, -1F), spotExtreme.Axis);
        Assert.Equal(2F, spotA.FocusExponent);
        Assert.Equal(0F, spotA.LimitingConeAngle);
        Assert.Equal(BitConverter.SingleToInt32Bits(0F), BitConverter.SingleToInt32Bits(spotA.LimitingConeAngle.GetValueOrDefault()));
        Assert.Null(spotNoCone.LimitingConeAngle);
        Assert.Equal(spotA, spotB);
        Assert.Equal(spotA.GetHashCode(), spotB.GetHashCode());
        Assert.False(spotA.Equals(spotNoCone));
        Assert.False(spotA.Equals(null));

        DiffuseLightingModel diffuseA = new(Color.White, -0F);
        DiffuseLightingModel diffuseB = new(Color.White, 0F);
        DiffuseLightingModel diffuseDefault = new(Color.White);
        Assert.Equal(Color.White, diffuseA.LightColor);
        Assert.Equal(0F, diffuseA.DiffuseConstant);
        Assert.Equal(1F, diffuseDefault.DiffuseConstant);
        Assert.Equal(diffuseA, diffuseB);
        Assert.Equal(diffuseA.GetHashCode(), diffuseB.GetHashCode());
        Assert.False(diffuseA.Equals(diffuseDefault));
        Assert.False(diffuseA.Equals(null));

        SpecularLightingModel specularA = new(Color.Red, -0F, 4F);
        SpecularLightingModel specularB = new(Color.Red, 0F, 4F);
        Assert.Equal(Color.Red, specularA.LightColor);
        Assert.Equal(0F, specularA.SpecularConstant);
        Assert.Equal(4F, specularA.SpecularExponent);
        Assert.Equal(specularA, specularB);
        Assert.Equal(specularA.GetHashCode(), specularB.GetHashCode());
        Assert.False(specularA.Equals(null));

        BlinnPhongLightingModel blinnA = new(Color.White, -0F, 0.8F, -0F, 12F);
        BlinnPhongLightingModel blinnB = new(Color.White, 0F, 0.8F, 0F, 12F);
        BlinnPhongLightingModel blinnDiff = new(Color.White, 0.1F, 0.8F, 0F, 12F);
        Assert.Equal(Color.White, blinnA.LightColor);
        Assert.Equal(0F, blinnA.AmbientConstant);
        Assert.Equal(BitConverter.SingleToInt32Bits(0F), BitConverter.SingleToInt32Bits(blinnA.AmbientConstant));
        Assert.Equal(0.8F, blinnA.DiffuseConstant);
        Assert.Equal(0F, blinnA.SpecularConstant);
        Assert.Equal(BitConverter.SingleToInt32Bits(0F), BitConverter.SingleToInt32Bits(blinnA.SpecularConstant));
        Assert.Equal(12F, blinnA.SpecularExponent);
        Assert.Equal(blinnA, blinnB);
        Assert.Equal(blinnA.GetHashCode(), blinnB.GetHashCode());
        Assert.False(blinnA.Equals(blinnDiff));
        Assert.False(blinnA.Equals(null));

        OrenNayarLightingModel orenA = new(Color.Gold, -0F, -0F);
        OrenNayarLightingModel orenB = new(Color.Gold, 0F, 0F);
        OrenNayarLightingModel orenRough = new(Color.Gold, 0F, 0.75F);
        Assert.Equal(Color.Gold, orenA.LightColor);
        Assert.Equal(0F, orenA.DiffuseConstant);
        Assert.Equal(BitConverter.SingleToInt32Bits(0F), BitConverter.SingleToInt32Bits(orenA.DiffuseConstant));
        Assert.Equal(0F, orenA.Roughness);
        Assert.Equal(BitConverter.SingleToInt32Bits(0F), BitConverter.SingleToInt32Bits(orenA.Roughness));
        Assert.Equal(orenA, orenB);
        Assert.Equal(orenA.GetHashCode(), orenB.GetHashCode());
        Assert.False(orenA.Equals(orenRough));
        Assert.False(orenA.Equals(null));
    }

    /// <summary>
    /// Verifies argument validation on all lighting constructors and span evaluation methods.
    /// </summary>
    [Fact]
    public void Validation_RejectsInvalidArguments()
    {
        DistantLightSource validLight = new(Vector3.UnitZ);
        DiffuseLightingModel validModel = new(Color.White);

        Assert.Throws<ArgumentNullException>(() => new LightingProcessor(null, validModel));
        Assert.Throws<ArgumentNullException>(() => new LightingProcessor(validLight, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LightingProcessor(validLight, validModel, float.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LightingProcessor(validLight, validModel, float.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LightingProcessor(validLight, validModel, 1F, (PixelComponent)99));

        Assert.Throws<ArgumentOutOfRangeException>(() => new DistantLightSource(new Vector3(float.NaN, 0F, 1F)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DistantLightSource(float.PositiveInfinity, 45F));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DistantLightSource(45F, float.NaN));

        Assert.Throws<ArgumentOutOfRangeException>(() => new PointLightSource(new Vector3(0F, float.NegativeInfinity, 1F)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PointLightSource(Vector3.UnitZ, -1F, 0F, 0F));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PointLightSource(Vector3.UnitZ, 1F, -0.1F, 0F));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PointLightSource(Vector3.UnitZ, 1F, 0F, float.NaN));
        Assert.Throws<ArgumentException>(() => new PointLightSource(Vector3.UnitZ, 0F, 0F, 0F));

        Assert.Throws<ArgumentOutOfRangeException>(() => new SpotLightSource(new Vector3(float.NaN, 0F, 0F), Vector3.Zero, 1F));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpotLightSource(Vector3.UnitZ, new Vector3(0F, float.PositiveInfinity, 0F), 1F));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpotLightSource(Vector3.UnitZ, Vector3.Zero, 0F));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpotLightSource(Vector3.UnitZ, Vector3.Zero, -1F));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpotLightSource(Vector3.UnitZ, Vector3.Zero, float.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpotLightSource(Vector3.UnitZ, Vector3.Zero, 1F, float.PositiveInfinity));

        Assert.Throws<ArgumentOutOfRangeException>(() => new DiffuseLightingModel(Color.White, -0.1F));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DiffuseLightingModel(Color.White, float.NaN));

        Assert.Throws<ArgumentOutOfRangeException>(() => new SpecularLightingModel(Color.White, -0.1F, 2F));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpecularLightingModel(Color.White, float.PositiveInfinity, 2F));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpecularLightingModel(Color.White, 1F, 0F));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpecularLightingModel(Color.White, 1F, -2F));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpecularLightingModel(Color.White, 1F, float.NaN));

        Assert.Throws<ArgumentOutOfRangeException>(() => new BlinnPhongLightingModel(Color.White, -0.1F, 1F, 1F, 4F));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BlinnPhongLightingModel(Color.White, 0.1F, -1F, 1F, 4F));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BlinnPhongLightingModel(Color.White, 0.1F, 1F, float.PositiveInfinity, 4F));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BlinnPhongLightingModel(Color.White, 0.1F, 1F, 1F, 0F));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BlinnPhongLightingModel(Color.White, 0.1F, 1F, 1F, float.NaN));

        Assert.Throws<ArgumentOutOfRangeException>(() => new OrenNayarLightingModel(Color.White, -0.1F, 0.5F));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OrenNayarLightingModel(Color.White, 1F, -0.1F));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OrenNayarLightingModel(Color.White, 1F, float.NaN));

        Vector3[] positions = new Vector3[4];
        Vector4[] shortLights = new Vector4[2];
        Vector4[] validLights = new Vector4[4];
        Vector4[] shortDest = new Vector4[2];
        Assert.Throws<ArgumentException>(() => validLight.GetLight(positions, shortLights));
        Assert.Throws<ArgumentException>(() => new PointLightSource(Vector3.UnitZ).GetLight(positions, shortLights));
        Assert.Throws<ArgumentException>(() => new SpotLightSource(Vector3.UnitZ, Vector3.Zero, 2F).GetLight(positions, shortLights));
        Assert.Throws<ArgumentException>(() => validModel.Shade(positions, shortLights, validLights));
        Assert.Throws<ArgumentException>(() => validModel.Shade(positions, validLights, shortDest));
        Assert.Throws<ArgumentException>(() => new SpecularLightingModel(Color.White, 1F, 4F).Shade(positions, shortLights, validLights));
        Assert.Throws<ArgumentException>(() => new SpecularLightingModel(Color.White, 1F, 4F).Shade(positions, validLights, shortDest));
        Assert.Throws<ArgumentException>(() => new BlinnPhongLightingModel(Color.White, 0.1F, 1F, 1F, 4F).Shade(positions, shortLights, validLights));
        Assert.Throws<ArgumentException>(() => new BlinnPhongLightingModel(Color.White, 0.1F, 1F, 1F, 4F).Shade(positions, validLights, shortDest));
        Assert.Throws<ArgumentException>(() => new OrenNayarLightingModel(Color.White, 1F, 0.5F).Shade(positions, shortLights, validLights));
        Assert.Throws<ArgumentException>(() => new OrenNayarLightingModel(Color.White, 1F, 0.5F).Shade(positions, validLights, shortDest));
    }

    /// <summary>
    /// Verifies that all vectorized lighting kernels match the independent oracle across every hardware intrinsic feature set.
    /// </summary>
    [Fact]
    public void Lighting_MatchesScalarOracleAcrossSimdFeatureSets()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            CheckSimdFeatureSet,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Runs width-matrix, multi-chunk, and IEEE edge-input SIMD parity checks inside one <see cref="FeatureTestRunner"/> child process.
    /// </summary>
    private static void CheckSimdFeatureSet()
    {
        int[] widths = [1, 2, 3, 4, 17, 39, 137];
        const int height = 5;
        const float surfaceScale = 4.5F;

        LightSource[] lights =
        [
            new DistantLightSource(35F, 50F),
            new PointLightSource(new Vector3(12F, 2.5F, 14F)),
            new PointLightSource(new Vector3(12F, 2.5F, 14F), 0.5F, 0.04F, 0.004F),
            new SpotLightSource(new Vector3(12F, 2.5F, 16F), new Vector3(12F, 2.5F, 0F), 3F),
            new SpotLightSource(new Vector3(12F, 2.5F, 16F), new Vector3(12F, 2.5F, 0F), 2.5F, 35F),
        ];

        LightingModel[] models =
        [
            new DiffuseLightingModel(Color.FromPixel(new Rgba32(255, 200, 140, 255)), 1.25F),
            new SpecularLightingModel(Color.FromPixel(new Rgba32(200, 230, 255, 255)), 1.5F, 7F),
            new BlinnPhongLightingModel(Color.FromPixel(new Rgba32(255, 220, 190, 255)), 0.15F, 0.9F, 0.8F, 12F),
            new OrenNayarLightingModel(Color.FromPixel(new Rgba32(240, 210, 180, 255)), 1.1F, 0.9F),
        ];

        foreach (int width in widths)
        {
            using Image<RgbaVector> source = CreateHeightRampImage(width, height);

            foreach (LightSource light in lights)
            {
                foreach (LightingModel model in models)
                {
                    using Image<RgbaVector> actual = source.Clone();
                    actual.Mutate(x => x.Light(light, model, surfaceScale, PixelComponent.Alpha));

                    VerifyAgainstIndependentOracle(source, actual, light, model, surfaceScale, PixelComponent.Alpha);
                }
            }
        }

        // These assertions compare SIMD and scalar outputs on NaN, overflow, coincident, and high-exponent spot inputs.
        PointLightSource overflowPoint = new(new Vector3(1e38F, 0F, 10F));
        PointLightSource attenuatedPoint = new(Vector3.Zero, 0F, 0F, 1F);
        SpotLightSource overflowSpot = new(new Vector3(1e38F, 0F, 10F), new Vector3(1e38F, 0F, 0F), 1e9F, 45F);
        Vector3[] edgePositions = new Vector3[20];
        Vector3[] attPositions = new Vector3[20];
        for (int i = 0; i < edgePositions.Length; i++)
        {
            edgePositions[i] = (i % 5) switch
            {
                0 => new Vector3(-1e38F, 0F, 0F),
                1 => new Vector3(float.NaN, 0F, 0F),
                2 => new Vector3(1e38F, 0F, 10F),
                3 => new Vector3(1e38F, 0F, 0F),
                _ => new Vector3(1e38F, 1F, 0F),
            };

            attPositions[i] = (i % 5) switch
            {
                0 => new Vector3(1e-20F, 0F, 0F),
                1 => new Vector3(1e20F, 0F, 0F),
                2 => Vector3.Zero,
                3 => new Vector3(float.NaN, 0F, 0F),
                _ => new Vector3(2F, 0F, 0F),
            };
        }

        Vector4[] pointResults = new Vector4[edgePositions.Length];
        Vector4[] attResults = new Vector4[attPositions.Length];
        Vector4[] spotResults = new Vector4[edgePositions.Length];
        overflowPoint.GetLight(edgePositions, pointResults);
        attenuatedPoint.GetLight(attPositions, attResults);
        overflowSpot.GetLight(edgePositions, spotResults);

        for (int i = 0; i < edgePositions.Length; i++)
        {
            Vector4 scalarPoint = overflowPoint.GetLight(edgePositions[i]);
            Vector4 pointResult = pointResults[i];
            Assert.Equal(scalarPoint.X, pointResult.X, FloatComparer);
            Assert.Equal(scalarPoint.Y, pointResult.Y, FloatComparer);
            Assert.Equal(scalarPoint.Z, pointResult.Z, FloatComparer);
            Assert.Equal(scalarPoint.W, pointResult.W, FloatComparer);
            Assert.True(
                float.IsFinite(pointResult.X) &&
                float.IsFinite(pointResult.Y) &&
                float.IsFinite(pointResult.Z) &&
                float.IsFinite(pointResult.W));

            Vector4 scalarAtt = attenuatedPoint.GetLight(attPositions[i]);
            Assert.Equal(scalarAtt.X, attResults[i].X, FloatComparer);
            Assert.Equal(scalarAtt.Y, attResults[i].Y, FloatComparer);
            Assert.Equal(scalarAtt.Z, attResults[i].Z, FloatComparer);
            Assert.Equal(scalarAtt.W, attResults[i].W, FloatComparer);
            Assert.True(float.IsFinite(attResults[i].W));

            Vector4 scalarSpot = overflowSpot.GetLight(edgePositions[i]);
            Assert.Equal(scalarSpot.X, spotResults[i].X, FloatComparer);
            Assert.Equal(scalarSpot.Y, spotResults[i].Y, FloatComparer);
            Assert.Equal(scalarSpot.Z, spotResults[i].Z, FloatComparer);
            Assert.Equal(scalarSpot.W, spotResults[i].W, FloatComparer);
            Assert.InRange(spotResults[i].W, 0F, 1F);
        }

        // Verify SIMD and scalar parity on edge shading inputs for Blinn-Phong, Oren-Nayar, and Specular models.
        Vector3[] edgeNormals = new Vector3[20];
        Vector4[] edgeLights = new Vector4[20];
        Vector4[] shadedOut = new Vector4[20];
        for (int i = 0; i < edgeNormals.Length; i++)
        {
            (edgeNormals[i], edgeLights[i]) = (i % 5) switch
            {
                0 => (new Vector3(0F, 0F, -1F), new Vector4(0F, 0F, 1F, 1F)),
                1 => (Vector3.UnitZ, new Vector4(0F, 0F, -1F, 1F)),
                2 => (Vector3.UnitZ, new Vector4(0F, 0F, 0F, float.PositiveInfinity)),
                3 => (Vector3.UnitX, new Vector4(1F, 0F, 0F, float.PositiveInfinity)),
                _ => (new Vector3(float.NaN, 0F, 1F), new Vector4(0F, 0F, 1F, float.NaN)),
            };
        }

        LightingModel[] edgeModels =
        [
            new BlinnPhongLightingModel(Color.White, 0.25F, 0F, 0F, 4F),
            new BlinnPhongLightingModel(Color.White, 0.25F, 0.8F, 0F, 4F),
            new BlinnPhongLightingModel(Color.White, 0.25F, 0F, 0.8F, 8F),
            new BlinnPhongLightingModel(Color.White, 0.25F, 0.8F, 0.8F, 8F),
            new OrenNayarLightingModel(Color.White, 0F, 0.5F),
            new OrenNayarLightingModel(Color.White, 1F, 0F),
            new OrenNayarLightingModel(Color.White, 1F, float.MaxValue),
            new SpecularLightingModel(Color.White, 0F, 4F),
            new SpecularLightingModel(Color.White, 1F, 8F),
        ];

        foreach (LightingModel edgeModel in edgeModels)
        {
            edgeModel.Shade(edgeNormals, edgeLights, shadedOut);
            for (int i = 0; i < edgeNormals.Length; i++)
            {
                Vector4 expected = edgeModel.Shade(edgeNormals[i], edgeLights[i]);
                Assert.Equal(expected.X, shadedOut[i].X, FloatComparer);
                Assert.Equal(expected.Y, shadedOut[i].Y, FloatComparer);
                Assert.Equal(expected.Z, shadedOut[i].Z, FloatComparer);
                Assert.Equal(expected.W, shadedOut[i].W, FloatComparer);
            }
        }
    }

    /// <summary>
    /// Creates one of the three reference light presets for <see cref="TestImages.Png.CalliphoraPartial"/>.
    /// </summary>
    /// <param name="lightKind">The light preset name.</param>
    /// <returns>The created <see cref="LightSource"/>.</returns>
    private static LightSource CreateReferenceLight(string lightKind)
        => lightKind switch
        {
            "Distant" => new DistantLightSource(45F, 50F),
            "Point" => new PointLightSource(new Vector3(100F, 60F, 120F)),
            "Spot" => new SpotLightSource(new Vector3(40F, 30F, 180F), new Vector3(160F, 130F, 0F), 4F, 38F),
            _ => throw new ArgumentOutOfRangeException(nameof(lightKind)),
        };

    /// <summary>
    /// Creates a deterministic floating-point test image with non-uniform height gradients in every channel.
    /// </summary>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <returns>The created image.</returns>
    private static Image<RgbaVector> CreateHeightRampImage(int width, int height)
    {
        Image<RgbaVector> image = new(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                float h = (MathF.Sin((x * 0.35F) + (y * 0.25F)) * 0.5F) + 0.5F;
                float r = (x + 1F) / (width + 1F);
                float g = (y + 1F) / (height + 1F);
                float b = ((x + y) % 7) / 6F;
                image[x, y] = new RgbaVector { R = r, G = g, B = b, A = h };
            }
        }

        return image;
    }

    /// <summary>
    /// Compares <paramref name="actual"/> against an independent scalar reference.
    /// This method does not call <see cref="LightSource.GetLight(Vector3)"/> or <see cref="LightingModel.Shade(Vector3, Vector4)"/>.
    /// </summary>
    /// <param name="source">The source height-map image.</param>
    /// <param name="actual">The shaded output image.</param>
    /// <param name="light">The light source configuration.</param>
    /// <param name="model">The lighting model configuration.</param>
    /// <param name="surfaceScale">The surface height scale in pixels.</param>
    /// <param name="component">The height component.</param>
    private static void VerifyAgainstIndependentOracle(
        Image<RgbaVector> source,
        Image<RgbaVector> actual,
        LightSource light,
        LightingModel model,
        float surfaceScale,
        PixelComponent component)
    {
        float[,] heights = new float[source.Height, source.Width];
        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                Vector4 v = PixelOperations<RgbaVector>.Instance.ToVector4(Configuration.Default, source[x, y], PixelVectorRepresentation.Native);
                heights[y, x] = component switch
                {
                    PixelComponent.Red => v.X,
                    PixelComponent.Green => v.Y,
                    PixelComponent.Blue => v.Z,
                    _ => v.W,
                };
            }
        }

        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                Vector3 normal = ComputeReferenceSobelNormal(heights, x, y, surfaceScale);
                Vector3 position = new(x + 0.5F, y + 0.5F, heights[y, x] * surfaceScale);
                Vector3 lightDir = EvaluateReferenceLight(light, position, out float intensity);
                Vector4 expected = EvaluateReferenceShade(model, normal, lightDir, intensity);
                Vector4 actualPixel = PixelOperations<RgbaVector>.Instance.ToVector4(
                    Configuration.Default,
                    actual[x, y],
                    PixelVectorRepresentation.AssociatedNormalized);

                Assert.Equal(expected.X, actualPixel.X, FloatComparer);
                Assert.Equal(expected.Y, actualPixel.Y, FloatComparer);
                Assert.Equal(expected.Z, actualPixel.Z, FloatComparer);
                Assert.Equal(expected.W, actualPixel.W, FloatComparer);
            }
        }
    }

    /// <summary>
    /// Independently evaluates light direction and intensity from light parameters and does not call production methods.
    /// </summary>
    /// <param name="light">The light configuration.</param>
    /// <param name="surfacePosition">The 3D surface point.</param>
    /// <param name="intensity">Receives the reference light intensity factor.</param>
    /// <returns>The reference unit light direction vector.</returns>
    private static Vector3 EvaluateReferenceLight(LightSource light, Vector3 surfacePosition, out float intensity)
    {
        switch (light)
        {
            case DistantLightSource distant:
                intensity = distant.Direction == Vector3.Zero ? 0F : 1F;
                return distant.Direction;

            case PointLightSource point:
            {
                Vector3 diff = point.Position - surfacePosition;
                float len = diff.Length();
                if (len > 0F && float.IsFinite(len))
                {
                    float denom = point.ConstantAttenuation +
                        (point.LinearAttenuation * len) +
                        (point.QuadraticAttenuation * len * len);

                    intensity = denom > 0F ? MathF.Min(1F / denom, float.MaxValue) : float.MaxValue;
                    return diff / len;
                }

                intensity = 0F;
                return Vector3.Zero;
            }

            case SpotLightSource spot:
            {
                if (spot.Axis == Vector3.Zero)
                {
                    intensity = 0F;
                    return Vector3.Zero;
                }

                Vector3 diff = spot.Position - surfacePosition;
                float len = diff.Length();
                if (!(len > 0F) || !float.IsFinite(len))
                {
                    intensity = 0F;
                    return Vector3.Zero;
                }

                Vector3 dir = diff / len;
                float cos = -Vector3.Dot(dir, spot.Axis);
                float? coneCos = spot.LimitingConeAngle is float angle ? (float)double.CosPi(angle / 180D) : null;
                intensity = EvaluateReferenceSpotFactor(cos, spot.FocusExponent, coneCos);
                return dir;
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(light));
        }
    }

    /// <summary>
    /// Independently computes spot light beam falloff and cone anti-aliasing.
    /// </summary>
    /// <param name="cosine">The dot product <c>-L·Axis</c>.</param>
    /// <param name="focusExponent">The focus exponent.</param>
    /// <param name="coneCosine">The cosine of the optional limiting cone angle.</param>
    /// <returns>The intensity factor in <c>[0, 1]</c>.</returns>
    private static float EvaluateReferenceSpotFactor(float cosine, float focusExponent, float? coneCosine)
    {
        if (!(cosine > 0F))
        {
            return 0F;
        }

        float factor = MathF.Pow(MathF.Min(cosine, 1F), focusExponent);
        if (coneCosine is float cone)
        {
            float inside = cosine - cone;
            if (!(inside > 0F))
            {
                return 0F;
            }

            if (inside < 0.016F)
            {
                factor *= inside / 0.016F;
            }
        }

        return factor;
    }

    /// <summary>
    /// Independently computes associated RGBA shading for each built-in lighting model without calling production methods.
    /// </summary>
    /// <param name="model">The lighting model configuration.</param>
    /// <param name="normal">The unit surface normal.</param>
    /// <param name="lightDir">The unit light direction.</param>
    /// <param name="intensity">The light intensity factor.</param>
    /// <returns>The associated RGBA output in <c>[0, 1]</c>.</returns>
    private static Vector4 EvaluateReferenceShade(LightingModel model, Vector3 normal, Vector3 lightDir, float intensity)
    {
        switch (model)
        {
            case DiffuseLightingModel diffuse:
            {
                Vector4 rgb = diffuse.LightColor.ToNormalizedVector4(PixelAlphaRepresentation.Unassociated);
                float dot = MathF.Max(0F, Vector3.Dot(normal, lightDir));
                float factor = diffuse.DiffuseConstant * dot * intensity;
                return new Vector4(
                    Math.Clamp(factor * rgb.X, 0F, 1F),
                    Math.Clamp(factor * rgb.Y, 0F, 1F),
                    Math.Clamp(factor * rgb.Z, 0F, 1F),
                    1F);
            }

            case SpecularLightingModel specular:
            {
                if (lightDir == Vector3.Zero)
                {
                    return Vector4.Zero;
                }

                Vector3 half = lightDir + Vector3.UnitZ;
                float halfLen = half.Length();
                if (!(halfLen > 0F) || !float.IsFinite(halfLen))
                {
                    return Vector4.Zero;
                }

                float cos = Vector3.Dot(normal, half) / halfLen;
                if (!(cos > 0F))
                {
                    return Vector4.Zero;
                }

                Vector4 rgb = specular.LightColor.ToNormalizedVector4(PixelAlphaRepresentation.Unassociated);
                float factor = specular.SpecularConstant * MathF.Pow(MathF.Min(cos, 1F), specular.SpecularExponent) * intensity;
                float r = Math.Clamp(factor * rgb.X, 0F, 1F);
                float g = Math.Clamp(factor * rgb.Y, 0F, 1F);
                float b = Math.Clamp(factor * rgb.Z, 0F, 1F);
                return new Vector4(r, g, b, MathF.Max(r, MathF.Max(g, b)));
            }

            case BlinnPhongLightingModel blinn:
            {
                Vector4 rgb = blinn.LightColor.ToNormalizedVector4(PixelAlphaRepresentation.Unassociated);
                float factor = blinn.AmbientConstant;
                float nl = Vector3.Dot(normal, lightDir);
                if (nl > 0F && intensity > 0F)
                {
                    float direct = blinn.DiffuseConstant * nl;
                    Vector3 half = lightDir + Vector3.UnitZ;
                    float halfLen = half.Length();
                    if (halfLen > 0F && float.IsFinite(halfLen))
                    {
                        float specCos = Vector3.Dot(normal, half) / halfLen;
                        if (specCos > 0F)
                        {
                            direct += blinn.SpecularConstant * MathF.Pow(MathF.Min(specCos, 1F), blinn.SpecularExponent);
                        }
                    }

                    factor += direct * intensity;
                }

                return new Vector4(
                    Math.Clamp(factor * rgb.X, 0F, 1F),
                    Math.Clamp(factor * rgb.Y, 0F, 1F),
                    Math.Clamp(factor * rgb.Z, 0F, 1F),
                    1F);
            }

            case OrenNayarLightingModel oren:
            {
                // This reference evaluates Equation 30 of the Oren-Nayar paper with explicit polar and azimuthal angles.
                Vector4 rgb = oren.LightColor.ToNormalizedVector4(PixelAlphaRepresentation.Unassociated);
                float nl = Vector3.Dot(normal, lightDir);
                if (!(nl > 0F) || !(intensity > 0F))
                {
                    return new Vector4(0F, 0F, 0F, 1F);
                }

                float nv = Math.Clamp(normal.Z, 0F, 1F);
                float thetaI = MathF.Acos(Math.Clamp(nl, 0F, 1F));
                float thetaR = MathF.Acos(nv);
                float alpha = MathF.Max(thetaI, thetaR);
                float beta = MathF.Min(thetaI, thetaR);

                Vector3 lProj = lightDir - (nl * normal);
                Vector3 vProj = Vector3.UnitZ - (nv * normal);
                float projLen = lProj.Length() * vProj.Length();
                float cosPhi = projLen > 1e-7F ? MathF.Max(0F, Vector3.Dot(lProj, vProj) / projLen) : 0F;

                double s2 = (double)oren.Roughness * oren.Roughness;
                float a = (float)(1D - (0.5D * s2 / (s2 + 0.33D)));
                float b = (float)(0.45D * s2 / (s2 + 0.09D));
                float factor = oren.DiffuseConstant * nl * (a + (b * cosPhi * MathF.Sin(alpha) * MathF.Tan(beta))) * intensity;

                return new Vector4(
                    Math.Clamp(factor * rgb.X, 0F, 1F),
                    Math.Clamp(factor * rgb.Y, 0F, 1F),
                    Math.Clamp(factor * rgb.Z, 0F, 1F),
                    1F);
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(model));
        }
    }

    /// <summary>
    /// Independently computes one W3C Filter Effects adaptive 3x3 Sobel surface normal.
    /// </summary>
    /// <param name="heights">The 2D height grid indexed as <c>[y, x]</c>.</param>
    /// <param name="x">The column index.</param>
    /// <param name="y">The row index.</param>
    /// <param name="surfaceScale">The surface height scale in pixels.</param>
    /// <returns>The unit surface normal, or <see cref="Vector3.Zero"/> when non-finite.</returns>
    private static Vector3 ComputeReferenceSobelNormal(float[,] heights, int x, int y, float surfaceScale)
    {
        int height = heights.GetLength(0);
        int width = heights.GetLength(1);
        int left = Math.Max(x - 1, 0);
        int right = Math.Min(x + 1, width - 1);
        int top = Math.Max(y - 1, 0);
        int bottom = Math.Min(y + 1, height - 1);

        int colSpan = right - left;
        int rowSpan = bottom - top;
        float rowWeights = 2F + (top < y ? 1F : 0F) + (bottom > y ? 1F : 0F);
        float colWeights = 2F + (left < x ? 1F : 0F) + (right > x ? 1F : 0F);

        float dx = 0F;
        if (colSpan > 0)
        {
            if (top < y)
            {
                dx += heights[top, right] - heights[top, left];
            }

            dx += 2F * (heights[y, right] - heights[y, left]);

            if (bottom > y)
            {
                dx += heights[bottom, right] - heights[bottom, left];
            }
        }

        float dy = 0F;
        if (rowSpan > 0)
        {
            if (left < x)
            {
                dy += heights[bottom, left] - heights[top, left];
            }

            dy += 2F * (heights[bottom, x] - heights[top, x]);

            if (right > x)
            {
                dy += heights[bottom, right] - heights[top, right];
            }
        }

        float nx = colSpan > 0 ? -surfaceScale * (2F / (rowWeights * colSpan)) * dx : 0F;
        float ny = rowSpan > 0 ? -surfaceScale * (2F / (rowSpan * colWeights)) * dy : 0F;
        float len = MathF.Sqrt((nx * nx) + (ny * ny) + 1F);
        return float.IsFinite(len) ? new Vector3(nx / len, ny / len, 1F / len) : Vector3.Zero;
    }
}
