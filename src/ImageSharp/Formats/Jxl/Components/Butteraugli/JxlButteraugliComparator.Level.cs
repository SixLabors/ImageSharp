// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Formats.Jxl.Components.VarDct;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Butteraugli;

/// <content>
/// Holds the analysis of one resolution level.
/// </content>
internal sealed partial class JxlButteraugliComparator
{
    /// <summary>
    /// Holds the analysis of one image size: the frequency bands of the reference image, the planes of the distorted image
    /// and the scratch planes. All planes have the image size and are reused by every comparison.
    /// </summary>
    private sealed class Level : IDisposable
    {
        /// <summary>
        /// The comparison settings.
        /// </summary>
        private readonly JxlButteraugliParameters parameters;

        /// <summary>
        /// The frequency bands of the reference image. They stay unchanged after the constructor.
        /// </summary>
        private readonly PsychoImage reference;

        /// <summary>
        /// The frequency bands of the distorted image. The difference stage then reuses these planes as scratch.
        /// </summary>
        private readonly PsychoImage test;

        /// <summary>
        /// The horizontal pass output of every separable blur.
        /// </summary>
        private readonly Buffer2D<float> blurTemp;

        /// <summary>
        /// The weighted pixel differences that the Malta filters read.
        /// </summary>
        private readonly Buffer2D<float> maltaDifferences;

        /// <summary>
        /// The accumulated AC (medium to ultra-high frequency) difference of the X channel.
        /// </summary>
        private readonly Buffer2D<float> acDifferenceX;

        /// <summary>
        /// The accumulated AC difference of the Y channel.
        /// </summary>
        private readonly Buffer2D<float> acDifferenceY;

        /// <summary>
        /// The accumulated AC difference of the B channel.
        /// </summary>
        private readonly Buffer2D<float> acDifferenceB;

        /// <summary>
        /// Initializes a new instance of the <see cref="Level"/> class and analyzes the reference image.
        /// </summary>
        /// <param name="allocator">The allocator of the working planes.</param>
        /// <param name="red">The red plane of the reference image, in linear sRGB. Both sides are at least eight pixels.</param>
        /// <param name="green">The green plane of the reference image, in linear sRGB.</param>
        /// <param name="blue">The blue plane of the reference image, in linear sRGB.</param>
        /// <param name="parameters">The comparison settings.</param>
        public Level(MemoryAllocator allocator, Buffer2D<float> red, Buffer2D<float> green, Buffer2D<float> blue, JxlButteraugliParameters parameters)
        {
            int width = red.Width;
            int height = red.Height;
            this.parameters = parameters;
            try
            {
                this.reference = new PsychoImage(allocator, width, height);
                this.test = new PsychoImage(allocator, width, height);
                this.blurTemp = allocator.Allocate2D<float>(width, height, true);
                this.maltaDifferences = allocator.Allocate2D<float>(width, height, true);
                this.acDifferenceX = allocator.Allocate2D<float>(width, height, true);
                this.acDifferenceY = allocator.Allocate2D<float>(width, height, true);
                this.acDifferenceB = allocator.Allocate2D<float>(width, height, true);
                this.ComputePsychoImage(red, green, blue, this.reference);
            }
            catch
            {
                // The caller gets no instance to dispose. Thus this constructor disposes the planes that it allocated before the failure.
                this.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Compares a distorted image of the level size with the reference image.
        /// </summary>
        /// <param name="red">The red plane of the distorted image, in linear sRGB.</param>
        /// <param name="green">The green plane of the distorted image, in linear sRGB.</param>
        /// <param name="blue">The blue plane of the distorted image, in linear sRGB.</param>
        /// <param name="diffmap">The difference map. Every value is written.</param>
        public void ComputeDiffmap(Buffer2D<float> red, Buffer2D<float> green, Buffer2D<float> blue, Buffer2D<float> diffmap)
        {
            this.ComputePsychoImage(red, green, blue, this.test);
            this.ComputeDifferences(diffmap);
        }

        /// <inheritdoc/>
        /// <remarks>
        /// A failed constructor also calls this method, so a member can be <see langword="null"/>.
        /// </remarks>
        public void Dispose()
        {
            this.reference?.Dispose();
            this.test?.Dispose();
            this.blurTemp?.Dispose();
            this.maltaDifferences?.Dispose();
            this.acDifferenceX?.Dispose();
            this.acDifferenceY?.Dispose();
            this.acDifferenceB?.Dispose();
        }

        /// <summary>
        /// Converts a linear sRGB image to the opsin dynamics XYB space and splits it into frequency bands.
        /// </summary>
        /// <param name="red">The red plane.</param>
        /// <param name="green">The green plane.</param>
        /// <param name="blue">The blue plane.</param>
        /// <param name="image">The frequency bands. Every plane is written.</param>
        private void ComputePsychoImage(Buffer2D<float> red, Buffer2D<float> green, Buffer2D<float> blue, PsychoImage image)
        {
            // Opsin dynamics. The low-frequency planes are free until the frequency separation, so they hold the blurred input.
            // The medium-frequency planes receive XYB.
            JxlSymmetricConvolution.Separable5(red, image.LowFrequencyX, this.blurTemp, OpsinWeights, CancellationToken.None);
            JxlSymmetricConvolution.Separable5(green, image.LowFrequencyY, this.blurTemp, OpsinWeights, CancellationToken.None);
            JxlSymmetricConvolution.Separable5(blue, image.LowFrequencyB, this.blurTemp, OpsinWeights, CancellationToken.None);
            ApplyOpsinDynamics(
                red,
                green,
                blue,
                image.LowFrequencyX,
                image.LowFrequencyY,
                image.LowFrequencyB,
                this.parameters.IntensityTarget,
                image.MediumFrequencyX,
                image.MediumFrequencyY,
                image.MediumFrequencyB);

            // Low frequencies: the large blur of XYB. The medium planes then keep the residual.
            Blur(image.MediumFrequencyX, LowFrequencyKernel, this.blurTemp, image.LowFrequencyX);
            Blur(image.MediumFrequencyY, LowFrequencyKernel, this.blurTemp, image.LowFrequencyY);
            Blur(image.MediumFrequencyB, LowFrequencyKernel, this.blurTemp, image.LowFrequencyB);

            // B goes first, because it reads the blurred Y value before the Y scale.
            Span<float> lowX = image.LowFrequencyX.DangerousGetSingleSpan();
            Span<float> lowY = image.LowFrequencyY.DangerousGetSingleSpan();
            ApplyPlanePairOperator<SeparateLowFrequencyBOperator, EmptyState>(
                lowY,
                image.MediumFrequencyB.DangerousGetSingleSpan(),
                image.LowFrequencyB.DangerousGetSingleSpan(),
                default);

            ApplyPlanePairOperator<SeparateLowFrequencyOperator, SeparateLowFrequencyOperator>(
                lowX,
                image.MediumFrequencyX.DangerousGetSingleSpan(),
                lowX,
                new SeparateLowFrequencyOperator(LowFrequencyMultiplierX));

            ApplyPlanePairOperator<SeparateLowFrequencyOperator, SeparateLowFrequencyOperator>(
                lowY,
                image.MediumFrequencyY.DangerousGetSingleSpan(),
                lowY,
                new SeparateLowFrequencyOperator(LowFrequencyMultiplierY));

            // Medium frequencies: the blur of the residual. The swap moves the residual to the high-frequency plane without a copy,
            // and the blur writes the medium frequencies to the free plane. The reference copies the residual instead.
            (image.HighFrequencyX, image.MediumFrequencyX) = (image.MediumFrequencyX, image.HighFrequencyX);
            Blur(image.HighFrequencyX, HighFrequencyKernel, this.blurTemp, image.MediumFrequencyX);
            Span<float> mediumX = image.MediumFrequencyX.DangerousGetSingleSpan();
            ApplyPlanePairOperator<SeparateMediumFrequencyXOperator, EmptyState>(mediumX, image.HighFrequencyX.DangerousGetSingleSpan(), mediumX, default);
            (image.HighFrequencyY, image.MediumFrequencyY) = (image.MediumFrequencyY, image.HighFrequencyY);
            Blur(image.HighFrequencyY, HighFrequencyKernel, this.blurTemp, image.MediumFrequencyY);
            Span<float> mediumY = image.MediumFrequencyY.DangerousGetSingleSpan();
            ApplyPlanePairOperator<SeparateMediumFrequencyYOperator, EmptyState>(
                mediumY,
                image.HighFrequencyY.DangerousGetSingleSpan(),
                image.HighFrequencyX.DangerousGetSingleSpan(),
                default);

            TensorPrimitives_.Invoke<AmplifyMediumFrequencyOperator, EmptyState>(mediumY, mediumY, default);
            Blur(image.MediumFrequencyB, HighFrequencyKernel, this.blurTemp, image.MediumFrequencyB);

            // High frequencies: the blur of the high-frequency residual, with the same swap. B has no high-frequency bands.
            (image.UltraHighFrequencyX, image.HighFrequencyX) = (image.HighFrequencyX, image.UltraHighFrequencyX);
            Blur(image.UltraHighFrequencyX, UltraHighFrequencyKernel, this.blurTemp, image.HighFrequencyX);
            Span<float> highX = image.HighFrequencyX.DangerousGetSingleSpan();
            ApplyPlanePairOperator<SeparateHighFrequencyXOperator, EmptyState>(highX, highX, image.UltraHighFrequencyX.DangerousGetSingleSpan(), default);
            (image.UltraHighFrequencyY, image.HighFrequencyY) = (image.HighFrequencyY, image.UltraHighFrequencyY);
            Blur(image.UltraHighFrequencyY, UltraHighFrequencyKernel, this.blurTemp, image.HighFrequencyY);
            Span<float> highY = image.HighFrequencyY.DangerousGetSingleSpan();
            ApplyPlanePairOperator<SeparateHighFrequencyYOperator, EmptyState>(highY, highY, image.UltraHighFrequencyY.DangerousGetSingleSpan(), default);
        }

        /// <summary>
        /// Computes the difference map between the reference bands and the distorted bands.
        /// </summary>
        /// <param name="diffmap">The difference map. Every value is written.</param>
        private void ComputeDifferences(Buffer2D<float> diffmap)
        {
            PsychoImage reference = this.reference;
            PsychoImage test = this.test;
            float asymmetry = this.parameters.HighFrequencyAsymmetry;
            float asymmetryRoot = MathF.Sqrt(asymmetry);
            Span<float> acX = this.acDifferenceX.DangerousGetSingleSpan();
            Span<float> acY = this.acDifferenceY.DangerousGetSingleSpan();
            Span<float> acB = this.acDifferenceB.DangerousGetSingleSpan();
            acX.Clear();
            acY.Clear();
            acB.Clear();

            // Malta line filters on the ultra-high, high and medium bands. The per-plane order of the additions is the reference order.
            AddMaltaDifference<HighFrequencyMaltaOperator>(
                reference.UltraHighFrequencyY,
                test.UltraHighFrequencyY,
                UltraHighFrequencyMaltaWeight * asymmetry,
                UltraHighFrequencyMaltaWeight / asymmetry,
                UltraHighFrequencyMaltaNorm,
                this.maltaDifferences,
                acY);

            AddMaltaDifference<HighFrequencyMaltaOperator>(
                reference.UltraHighFrequencyX,
                test.UltraHighFrequencyX,
                UltraHighFrequencyMaltaWeightX * asymmetry,
                UltraHighFrequencyMaltaWeightX / asymmetry,
                UltraHighFrequencyMaltaNormX,
                this.maltaDifferences,
                acX);

            AddMaltaDifference<LowFrequencyMaltaOperator>(
                reference.HighFrequencyY,
                test.HighFrequencyY,
                HighFrequencyMaltaWeight * asymmetryRoot,
                HighFrequencyMaltaWeight / asymmetryRoot,
                HighFrequencyMaltaNorm,
                this.maltaDifferences,
                acY);

            AddMaltaDifference<LowFrequencyMaltaOperator>(
                reference.HighFrequencyX,
                test.HighFrequencyX,
                HighFrequencyMaltaWeightX * asymmetryRoot,
                HighFrequencyMaltaWeightX / asymmetryRoot,
                HighFrequencyMaltaNormX,
                this.maltaDifferences,
                acX);

            AddMaltaDifference<LowFrequencyMaltaOperator>(
                reference.MediumFrequencyY,
                test.MediumFrequencyY,
                MediumFrequencyMaltaWeight,
                MediumFrequencyMaltaWeight,
                MediumFrequencyMaltaNorm,
                this.maltaDifferences,
                acY);

            AddMaltaDifference<LowFrequencyMaltaOperator>(
                reference.MediumFrequencyX,
                test.MediumFrequencyX,
                MediumFrequencyMaltaWeightX,
                MediumFrequencyMaltaWeightX,
                MediumFrequencyMaltaNormX,
                this.maltaDifferences,
                acX);

            // Squared differences, in the reference order per channel: high, medium, then low. The low-frequency planes of the
            // distorted image receive the DC differences in place.
            AsymmetricDifferenceOperator asymmetricX = new((float)(HighFrequencyWeightX * asymmetry), (float)(HighFrequencyWeightX / asymmetry));
            AsymmetricDifferenceOperator asymmetricY = new((float)(HighFrequencyWeightY * asymmetry), (float)(HighFrequencyWeightY / asymmetry));
            AddSquaredDifferenceOperator mediumX = new((float)MediumFrequencyWeightX);
            AddSquaredDifferenceOperator mediumY = new((float)MediumFrequencyWeightY);
            AddSquaredDifferenceOperator mediumB = new((float)MediumFrequencyWeightB);
            Span<float> lowX = test.LowFrequencyX.DangerousGetSingleSpan();
            Span<float> lowY = test.LowFrequencyY.DangerousGetSingleSpan();
            Span<float> lowB = test.LowFrequencyB.DangerousGetSingleSpan();
            ApplyPlaneOperator<AsymmetricDifferenceOperator, AsymmetricDifferenceOperator>(
                reference.HighFrequencyX.DangerousGetSingleSpan(),
                test.HighFrequencyX.DangerousGetSingleSpan(),
                acX,
                asymmetricX);

            ApplyPlaneOperator<AddSquaredDifferenceOperator, AddSquaredDifferenceOperator>(
                reference.MediumFrequencyX.DangerousGetSingleSpan(),
                test.MediumFrequencyX.DangerousGetSingleSpan(),
                acX,
                mediumX);

            ApplyPlaneOperator<SetSquaredDifferenceOperator, SetSquaredDifferenceOperator>(
                reference.LowFrequencyX.DangerousGetSingleSpan(),
                lowX,
                lowX,
                new SetSquaredDifferenceOperator((float)LowFrequencyWeightX));

            ApplyPlaneOperator<AsymmetricDifferenceOperator, AsymmetricDifferenceOperator>(
                reference.HighFrequencyY.DangerousGetSingleSpan(),
                test.HighFrequencyY.DangerousGetSingleSpan(),
                acY,
                asymmetricY);

            ApplyPlaneOperator<AddSquaredDifferenceOperator, AddSquaredDifferenceOperator>(
                reference.MediumFrequencyY.DangerousGetSingleSpan(),
                test.MediumFrequencyY.DangerousGetSingleSpan(),
                acY,
                mediumY);

            ApplyPlaneOperator<SetSquaredDifferenceOperator, SetSquaredDifferenceOperator>(
                reference.LowFrequencyY.DangerousGetSingleSpan(),
                lowY,
                lowY,
                new SetSquaredDifferenceOperator((float)LowFrequencyWeightY));

            ApplyPlaneOperator<AddSquaredDifferenceOperator, AddSquaredDifferenceOperator>(
                reference.MediumFrequencyB.DangerousGetSingleSpan(),
                test.MediumFrequencyB.DangerousGetSingleSpan(),
                acB,
                mediumB);

            ApplyPlaneOperator<SetSquaredDifferenceOperator, SetSquaredDifferenceOperator>(
                reference.LowFrequencyB.DangerousGetSingleSpan(),
                lowB,
                lowB,
                new SetSquaredDifferenceOperator((float)LowFrequencyWeightB));

            // Masking. The medium-frequency planes of the distorted image are free now. X holds the reference mask input and then
            // the eroded mask, Y holds the distorted mask input and its blur, and B holds the blurred reference mask input.
            // The mask input is computed in two passes: X gives the squared X term, and Y adds the squared Y term.
            Span<float> mask = test.MediumFrequencyX.DangerousGetSingleSpan();
            Span<float> testMask = test.MediumFrequencyY.DangerousGetSingleSpan();
            ApplyPlaneOperator<MaskingInputXOperator, EmptyState>(
                reference.HighFrequencyX.DangerousGetSingleSpan(),
                reference.UltraHighFrequencyX.DangerousGetSingleSpan(),
                mask,
                default);

            ApplyPlaneOperator<MaskingInputYOperator, EmptyState>(
                reference.HighFrequencyY.DangerousGetSingleSpan(),
                reference.UltraHighFrequencyY.DangerousGetSingleSpan(),
                mask,
                default);

            ApplyPlaneOperator<MaskingInputXOperator, EmptyState>(
                test.HighFrequencyX.DangerousGetSingleSpan(),
                test.UltraHighFrequencyX.DangerousGetSingleSpan(),
                testMask,
                default);

            ApplyPlaneOperator<MaskingInputYOperator, EmptyState>(
                test.HighFrequencyY.DangerousGetSingleSpan(),
                test.UltraHighFrequencyY.DangerousGetSingleSpan(),
                testMask,
                default);

            Blur(test.MediumFrequencyX, MaskKernel, this.blurTemp, test.MediumFrequencyB);
            Span<float> blurredMask = test.MediumFrequencyB.DangerousGetSingleSpan();
            FuzzyErosion(blurredMask, mask, diffmap.Width, diffmap.Height);
            Blur(test.MediumFrequencyY, MaskKernel, this.blurTemp, test.MediumFrequencyY);
            ApplyPlaneOperator<MaskDifferenceOperator, EmptyState>(blurredMask, testMask, acY, default);

            CombineChannels(mask, lowX, lowY, lowB, acX, acY, acB, this.parameters.XMultiplier, diffmap);
        }
    }

    /// <summary>
    /// Holds the frequency bands of one image in the opsin dynamics XYB space.
    /// </summary>
    /// <remarks>
    /// The bands are planes of one pool of equal size. The frequency separation swaps planes between bands to avoid copies.
    /// </remarks>
    private sealed class PsychoImage : IDisposable
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="PsychoImage"/> class.
        /// </summary>
        /// <param name="allocator">The allocator of the planes.</param>
        /// <param name="width">The image width.</param>
        /// <param name="height">The image height.</param>
        public PsychoImage(MemoryAllocator allocator, int width, int height)
        {
            try
            {
                this.UltraHighFrequencyX = allocator.Allocate2D<float>(width, height, true);
                this.UltraHighFrequencyY = allocator.Allocate2D<float>(width, height, true);
                this.HighFrequencyX = allocator.Allocate2D<float>(width, height, true);
                this.HighFrequencyY = allocator.Allocate2D<float>(width, height, true);
                this.MediumFrequencyX = allocator.Allocate2D<float>(width, height, true);
                this.MediumFrequencyY = allocator.Allocate2D<float>(width, height, true);
                this.MediumFrequencyB = allocator.Allocate2D<float>(width, height, true);
                this.LowFrequencyX = allocator.Allocate2D<float>(width, height, true);
                this.LowFrequencyY = allocator.Allocate2D<float>(width, height, true);
                this.LowFrequencyB = allocator.Allocate2D<float>(width, height, true);
            }
            catch
            {
                // The caller gets no instance to dispose. Thus this constructor disposes the planes that it allocated before the failure.
                this.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Gets or sets the ultra-high-frequency X band.
        /// </summary>
        public Buffer2D<float> UltraHighFrequencyX { get; set; }

        /// <summary>
        /// Gets or sets the ultra-high-frequency Y band.
        /// </summary>
        public Buffer2D<float> UltraHighFrequencyY { get; set; }

        /// <summary>
        /// Gets or sets the high-frequency X band.
        /// </summary>
        public Buffer2D<float> HighFrequencyX { get; set; }

        /// <summary>
        /// Gets or sets the high-frequency Y band.
        /// </summary>
        public Buffer2D<float> HighFrequencyY { get; set; }

        /// <summary>
        /// Gets or sets the medium-frequency X band.
        /// </summary>
        public Buffer2D<float> MediumFrequencyX { get; set; }

        /// <summary>
        /// Gets or sets the medium-frequency Y band.
        /// </summary>
        public Buffer2D<float> MediumFrequencyY { get; set; }

        /// <summary>
        /// Gets or sets the medium-frequency B band.
        /// </summary>
        public Buffer2D<float> MediumFrequencyB { get; set; }

        /// <summary>
        /// Gets or sets the low-frequency X band, in the scaled value space of the low-frequency difference.
        /// </summary>
        public Buffer2D<float> LowFrequencyX { get; set; }

        /// <summary>
        /// Gets or sets the low-frequency Y band, in the scaled value space of the low-frequency difference.
        /// </summary>
        public Buffer2D<float> LowFrequencyY { get; set; }

        /// <summary>
        /// Gets or sets the low-frequency B band, in the scaled value space of the low-frequency difference.
        /// </summary>
        public Buffer2D<float> LowFrequencyB { get; set; }

        /// <inheritdoc/>
        /// <remarks>
        /// A failed constructor also calls this method, so a band can be <see langword="null"/>.
        /// </remarks>
        public void Dispose()
        {
            this.UltraHighFrequencyX?.Dispose();
            this.UltraHighFrequencyY?.Dispose();
            this.HighFrequencyX?.Dispose();
            this.HighFrequencyY?.Dispose();
            this.MediumFrequencyX?.Dispose();
            this.MediumFrequencyY?.Dispose();
            this.MediumFrequencyB?.Dispose();
            this.LowFrequencyX?.Dispose();
            this.LowFrequencyY?.Dispose();
            this.LowFrequencyB?.Dispose();
        }
    }
}
