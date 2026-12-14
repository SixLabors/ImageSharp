// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace SixLabors.ImageSharp.PublicApi.Tests;

/// <summary>
/// Verifies that <see cref="ComponentTransferFunction"/> can be subclassed and applied outside the ImageSharp assembly.
/// </summary>
public class ComponentTransferFunctionExtensibilityTests
{
    /// <summary>
    /// Verifies that an external scalar-only <see cref="ComponentTransferFunction"/> subclass executes via the base span loop.
    /// </summary>
    [Fact]
    public void ScalarComponentTransferFunctionCanBeSubclassedExternally()
    {
        ExternalScalarInvertFunction invert = new();
        using Image<Rgba32> image = new(2, 1, new Rgba32(51, 102, 204, 255));

        image.Mutate(x => x.ComponentTransfer(invert, null, null, null));

        Assert.True(invert.WasInvoked);
        Assert.Equal(new Rgba32(204, 102, 204, 255), image[0, 0]);
        Assert.Equal(new Rgba32(204, 102, 204, 255), image[1, 0]);
    }

    /// <summary>
    /// Verifies that an external <see cref="ComponentTransferFunction"/> subclass can override <see cref="ComponentTransferFunction.Apply(Span{float})"/>.
    /// </summary>
    [Fact]
    public void SpanComponentTransferFunctionCanBeSubclassedExternally()
    {
        ExternalSpanInvertFunction invert = new();
        using Image<Rgba32> image = new(2, 1, new Rgba32(51, 102, 204, 255));

        image.Mutate(x => x.ComponentTransfer(null, invert, null, null));

        Assert.True(invert.SpanOverrideInvoked);
        Assert.Equal(new Rgba32(51, 153, 204, 255), image[0, 0]);
        Assert.Equal(new Rgba32(51, 153, 204, 255), image[1, 0]);
    }

    /// <summary>
    /// External <see cref="ComponentTransferFunction"/> subclass overriding only scalar <see cref="Apply(float)"/>.
    /// </summary>
    private sealed class ExternalScalarInvertFunction : ComponentTransferFunction
    {
        /// <summary>
        /// Gets a value indicating whether <see cref="Apply(float)"/> was called.
        /// </summary>
        public bool WasInvoked { get; private set; }

        /// <inheritdoc />
        public override float Apply(float value)
        {
            this.WasInvoked = true;
            return 1F - value;
        }
    }

    /// <summary>
    /// External <see cref="ComponentTransferFunction"/> subclass overriding bulk <see cref="Apply(Span{float})"/>.
    /// </summary>
    private sealed class ExternalSpanInvertFunction : ComponentTransferFunction
    {
        /// <summary>
        /// Gets a value indicating whether <see cref="Apply(Span{float})"/> was called.
        /// </summary>
        public bool SpanOverrideInvoked { get; private set; }

        /// <inheritdoc />
        public override float Apply(float value) => 1F - value;

        /// <inheritdoc />
        public override void Apply(Span<float> values)
        {
            this.SpanOverrideInvoked = true;
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = 1F - values[i];
            }
        }
    }
}
