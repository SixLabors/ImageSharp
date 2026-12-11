// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using Moq;

using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors;

namespace SixLabors.ImageSharp.Tests.Processing;

/// <summary>
/// Tests the configuration class.
/// </summary>
public class ImageOperationTests : IDisposable
{
    private readonly Image<Rgba32> image;
    private readonly FakeImageOperationsProvider provider;
    private readonly IImageProcessor processorDefinition;

    private static readonly string ExpectedExceptionMessage = GetExpectedExceptionText();

    public ImageOperationTests()
    {
        this.provider = new FakeImageOperationsProvider();

        Mock<IImageProcessor> processorMock = new();
        this.processorDefinition = processorMock.Object;

        this.image = new Image<Rgba32>(
            new Configuration
            {
                ImageOperationsProvider = this.provider
            },
            1,
            1);
    }

    [Fact]
    public void MutateCallsImageOperationsProvider_Func_OriginalImage()
    {
        this.image.Mutate(x => x.ApplyProcessor(this.processorDefinition));

        Assert.True(this.provider.HasCreated(this.image));
        Assert.Contains(
            this.processorDefinition,
            this.provider.AppliedOperations(this.image).Select(x => x.NonGenericProcessor));
    }

    [Fact]
    public void MutateCallsImageOperationsProvider_ListOfProcessors_OriginalImage()
    {
        this.image.Mutate(this.processorDefinition);

        Assert.True(this.provider.HasCreated(this.image));
        Assert.Contains(
            this.processorDefinition,
            this.provider.AppliedOperations(this.image).Select(x => x.NonGenericProcessor));
    }

    [Fact]
    public void CloneCallsImageOperationsProvider_Func_WithDuplicateImage()
    {
        Image<Rgba32> returned = this.image.Clone(x => x.ApplyProcessor(this.processorDefinition));

        Assert.True(this.provider.HasCreated(returned));
        Assert.Contains(
            this.processorDefinition,
            this.provider.AppliedOperations(returned).Select(x => x.NonGenericProcessor));
    }

    [Fact]
    public void CloneCallsImageOperationsProvider_ListOfProcessors_WithDuplicateImage()
    {
        Image<Rgba32> returned = this.image.Clone(this.processorDefinition);

        Assert.True(this.provider.HasCreated(returned));
        Assert.Contains(
            this.processorDefinition,
            this.provider.AppliedOperations(returned).Select(x => x.NonGenericProcessor));
    }

    [Fact]
    public void CloneCallsImageOperationsProvider_Func_NotOnOriginal()
    {
        this.image.Clone(x => x.ApplyProcessor(this.processorDefinition));
        Assert.False(this.provider.HasCreated(this.image));
        Assert.DoesNotContain(
            this.processorDefinition,
            this.provider.AppliedOperations(this.image).Select(x => x.NonGenericProcessor));
    }

    [Fact]
    public void CloneCallsImageOperationsProvider_ListOfProcessors_NotOnOriginal()
    {
        this.image.Clone(this.processorDefinition);
        Assert.False(this.provider.HasCreated(this.image));
        Assert.DoesNotContain(
            this.processorDefinition,
            this.provider.AppliedOperations(this.image).Select(x => x.NonGenericProcessor));
    }

    [Fact]
    public void ApplyProcessors_ListOfProcessors_AppliesAllProcessorsToOperation()
    {
        FakeImageOperationsProvider.FakeImageOperations<Rgba32> operations = new(Configuration.Default, null, false);
        operations.ApplyProcessors(this.processorDefinition);
        Assert.Contains(this.processorDefinition, operations.Applied.Select(x => x.NonGenericProcessor));
    }

    public void Dispose()
    {
        this.image.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void GenericMutate_WhenDisposed_Throws()
    {
        this.image.Dispose();

        CheckThrowsCorrectObjectDisposedException(
            () => this.image.Mutate(x => x.ApplyProcessor(this.processorDefinition)));
    }

    [Fact]
    public void GenericClone_WhenDisposed_Throws()
    {
        this.image.Dispose();

        CheckThrowsCorrectObjectDisposedException(
            () => this.image.Clone(x => x.ApplyProcessor(this.processorDefinition)));
    }

    [Fact]
    public void AgnosticMutate_WhenDisposed_Throws()
    {
        this.image.Dispose();
        Image img = this.image;

        CheckThrowsCorrectObjectDisposedException(
            () => img.Mutate(x => x.ApplyProcessor(this.processorDefinition)));
    }

    [Fact]
    public void AgnosticClone_WhenDisposed_Throws()
    {
        this.image.Dispose();
        Image img = this.image;

        CheckThrowsCorrectObjectDisposedException(
            () => img.Clone(x => x.ApplyProcessor(this.processorDefinition)));
    }

    [Fact]
    public void CloneAs_SamePixelType_Func_ClonesAndAppliesWithoutMutatingSource()
    {
        using Image<Rgba32> source = new(4, 4, Color.Red.ToPixel<Rgba32>());
        source[2, 2] = Color.Blue.ToPixel<Rgba32>();

        using Image<Rgba32> result = ((Image)source).CloneAs<Rgba32>(ctx => ctx.Crop(new Rectangle(2, 2, 2, 2)));

        Assert.Equal(new Size(4, 4), source.Size);
        Assert.Equal(new Size(2, 2), result.Size);
        Assert.Equal(new Rgba32(0, 0, 255, 255), result[0, 0]);
        Assert.Equal(new Rgba32(255, 0, 0, 255), result[1, 1]);
    }

    [Fact]
    public void CloneAs_DifferentPixelType_Func_ConvertsAndAppliesWithoutMutatingSource()
    {
        using Image<Rgb24> source = new(4, 4, Color.Green.ToPixel<Rgb24>());
        source[1, 2] = Color.Yellow.ToPixel<Rgb24>();

        using Image<Rgba32> result = ((Image)source).CloneAs<Rgba32>(ctx => ctx.Crop(new Rectangle(1, 2, 2, 2)));

        Assert.Equal(new Size(4, 4), source.Size);
        Assert.Equal(new Size(2, 2), result.Size);
        Assert.Equal(Color.Yellow.ToPixel<Rgba32>(), result[0, 0]);
        Assert.Equal(Color.Green.ToPixel<Rgba32>(), result[1, 1]);
    }

    [Fact]
    public void CloneAs_ListOfProcessors_AppliesToClonedFormat()
    {
        using Image<Rgb24> source = new(4, 4, Color.Blue.ToPixel<Rgb24>());
        IImageProcessor crop = new SixLabors.ImageSharp.Processing.Processors.Transforms.CropProcessor(new Rectangle(1, 1, 2, 3), source.Size);

        using Image<Bgra32> result = ((Image)source).CloneAs<Bgra32>(Configuration.Default, crop);

        Assert.Equal(new Size(4, 4), source.Size);
        Assert.Equal(new Size(2, 3), result.Size);
        Assert.Equal(Color.Blue.ToPixel<Bgra32>(), result[0, 0]);
    }

    [Fact]
    public void CloneAs_WhenNullSource_ThrowsArgumentNullException()
    {
        Image source = null;

        Assert.Throws<ArgumentNullException>(() => source.CloneAs<Rgba32>(ctx => { }));
        Assert.Throws<ArgumentNullException>(() => source.CloneAs<Rgba32>(this.processorDefinition));
    }

    [Fact]
    public void CloneAs_WhenDisposed_Throws()
    {
        this.image.Dispose();
        Image img = this.image;

        CheckThrowsCorrectObjectDisposedException(
            () => img.CloneAs<Bgra32>(x => x.ApplyProcessor(this.processorDefinition)));
    }

    private static string GetExpectedExceptionText()
    {
        try
        {
            Image<Rgba32> img = new(1, 1);
            img.Dispose();
            img.EnsureNotDisposed();
        }
        catch (ObjectDisposedException ex)
        {
            return ex.Message;
        }

        return "?";
    }

    private static void CheckThrowsCorrectObjectDisposedException(Action action)
    {
        ObjectDisposedException ex = Assert.Throws<ObjectDisposedException>(action);
        Assert.Equal(ExpectedExceptionMessage, ex.Message);
    }
}
