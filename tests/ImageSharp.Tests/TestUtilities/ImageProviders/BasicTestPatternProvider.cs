// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.PixelFormats;
using Xunit.Sdk;

namespace SixLabors.ImageSharp.Tests;

public abstract partial class TestImageProvider<TPixel> : IXunitSerializable
{
    public virtual TPixel GetExpectedBasicTestPatternPixelAt(int x, int y)
        => throw new NotSupportedException("GetExpectedBasicTestPatternPixelAt(x,y) only works with BasicTestPattern");

    private class BasicTestPatternProvider : BlankProvider
    {
        private static readonly TPixel TopLeftColor = Color.Red.ToPixel<TPixel>();
        private static readonly TPixel TopRightColor = Color.Green.ToPixel<TPixel>();
        private static readonly TPixel BottomLeftColor = Color.Blue.ToPixel<TPixel>();

        // Transparent purple:
        private static readonly TPixel BottomRightColor = GetBottomRightColor();

        public BasicTestPatternProvider(int width, int height)
            : base(width, height)
        {
        }

        // This parameterless constructor is needed for xUnit deserialization
        public BasicTestPatternProvider()
        {
        }

        public override string SourceFileOrDescription => TestUtils.AsInvariantString($"BasicTestPattern{this.Width}x{this.Height}");

        public override Image<TPixel> GetImage()
        {
            Image<TPixel> result = new(this.Configuration, this.Width, this.Height);
            result.ProcessPixelRows(accessor =>
            {
                int midY = this.Height / 2;
                int midX = this.Width / 2;

                for (int y = 0; y < midY; y++)
                {
                    Span<TPixel> row = accessor.GetRowSpan(y);

                    row[..midX].Fill(TopLeftColor);
                    row[midX..this.Width].Fill(TopRightColor);
                }

                for (int y = midY; y < this.Height; y++)
                {
                    Span<TPixel> row = accessor.GetRowSpan(y);

                    row[..midX].Fill(BottomLeftColor);
                    row[midX..this.Width].Fill(BottomRightColor);
                }
            });

            return result;
        }

        public override TPixel GetExpectedBasicTestPatternPixelAt(int x, int y)
        {
            int midY = this.Height / 2;
            int midX = this.Width / 2;

            if (y < midY)
            {
                return x < midX ? TopLeftColor : TopRightColor;
            }

            return x < midX ? BottomLeftColor : BottomRightColor;
        }

        /// <summary>
        /// Gets the color of the bottom right quarter of the test image.
        /// </summary>
        /// <returns>Magenta at half opacity in the test pixel format.</returns>
        private static TPixel GetBottomRightColor()
            => PixelOperations<TPixel>.Instance.FromVector4(
                Configuration.Default,
                new Vector4(1f, 0f, 1f, 0.5f),
                PixelVectorRepresentation.UnassociatedNormalized);
    }
}
