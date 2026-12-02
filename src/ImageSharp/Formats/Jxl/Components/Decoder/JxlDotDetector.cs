// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Formats.Jxl.Components.VarDct;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Decoder;

/// <summary>
/// Finds small Gaussian dots in an XYB frame and adds them as patch candidates.
/// </summary>
/// <remarks>
/// The detection follows the libjxl dot dictionary rules. Two Gaussian blurs separate the dots from the image: a narrow blur
/// keeps the dots and a wide blur removes them. The energy of their Y difference marks dot pixels. Each small high-energy
/// connected component gets a fitted Gaussian ellipse, and a dot that the ellipse explains well becomes one patch.
/// The patch samples are the frame minus the wide blur. libjxl fits but does not quantize the ellipse; only the samples are stored.
/// </remarks>
internal static class JxlDotDetector
{
    /// <summary>
    /// The smallest Butteraugli distance with dot detection.
    /// </summary>
    private const float MinimumDistance = 3F;

    /// <summary>
    /// The energy that at least one pixel of a dot must exceed.
    /// </summary>
    private const double HighThreshold = .04;

    /// <summary>
    /// The energy that every pixel of a dot must exceed.
    /// </summary>
    private const double LowThreshold = .02;

    /// <summary>
    /// The exclusive limit of the dot bounding box width and height.
    /// </summary>
    private const int MaximumWindowSize = 5;

    /// <summary>
    /// The largest mean squared error of a kept ellipse.
    /// </summary>
    private const double MaximumL2Loss = .005;

    /// <summary>
    /// The largest custom loss of a kept ellipse.
    /// </summary>
    private const double MaximumCustomLoss = 300;

    /// <summary>
    /// The smallest weighted intensity of a kept ellipse.
    /// </summary>
    private const double MinimumIntensity = .12;

    /// <summary>
    /// The largest distance between the ellipse center and the highest-energy pixel.
    /// </summary>
    private const double MaximumDistanceMeanMode = 1;

    /// <summary>
    /// The largest number of pixels that subtraction of the dot makes negative.
    /// </summary>
    private const int MaximumNegativePixels = 0;

    /// <summary>
    /// The smallest contrast score of a component against its surroundings.
    /// </summary>
    private const float MinimumScore = 12F;

    /// <summary>
    /// The largest number of components that are fitted.
    /// </summary>
    private const int MaximumComponents = 100;

    /// <summary>
    /// The largest number of pixels of one connected component.
    /// </summary>
    private const int MaximumComponentSize = 1000;

    /// <summary>
    /// The margin around a component for its contrast statistics.
    /// </summary>
    private const int StatisticsMargin = 4;

    /// <summary>
    /// The margin around a component for the fit losses.
    /// </summary>
    private const int LossMargin = 2;

    /// <summary>
    /// The radius of the 5x5 fit window around the highest-energy pixel.
    /// </summary>
    private const int FitRadius = 2;

    /// <summary>
    /// The weight of the Y difference in the energy. libjxl gives X and B the weight zero.
    /// </summary>
    private const float EnergyWeight = 10F;

    /// <summary>
    /// The center, distance-one and distance-two weights of the blur that keeps dots (a Gaussian with sigma 0.65).
    /// </summary>
    private static readonly Vector3 NarrowWeights = new(.558311F, .210395F, .010449F);

    /// <summary>
    /// The center, distance-one and distance-two weights of the blur that removes dots. libjxl applies it twice.
    /// </summary>
    private static readonly Vector3 WideWeights = new(.222338F, .210431F, .1784F);

    /// <summary>
    /// Gets a value indicating whether libjxl searches for dots with these settings.
    /// </summary>
    /// <param name="effort">The encoder effort from 1 through 10.</param>
    /// <param name="distance">The Butteraugli distance.</param>
    /// <returns><see langword="true"/> at effort 7 and higher with a distance of at least 3.</returns>
    /// <remarks>
    /// libjxl also turns dots off when perceptual optimizations are disabled. The search runs only inside the patch search,
    /// and only when that search keeps no text-like patch.
    /// </remarks>
    public static bool IsEnabled(int effort, float distance) => effort >= 7 && distance >= MinimumDistance;

    /// <summary>
    /// Finds the dots of the frame and adds each one as a patch candidate.
    /// </summary>
    /// <param name="colors">The X, Y and B planes. The blurs use the complete planes, so padding samples take part.</param>
    /// <param name="size">The frame size. Dots are searched inside this rectangle.</param>
    /// <param name="candidates">The destination of each dot.</param>
    /// <param name="allocator">The allocator for the blur and energy planes.</param>
    /// <param name="cancellationToken">The token checked between rows.</param>
    public static void Find(
        ReadOnlySpan<Buffer2D<float>> colors,
        Size size,
        JxlPatchDictionaryEncoder.Candidates candidates,
        MemoryAllocator allocator,
        CancellationToken cancellationToken)
    {
        int width = colors[0].Width;
        int height = colors[0].Height;
        Buffer2D<float>[] smooth = new Buffer2D<float>[3];
        try
        {
            using Buffer2D<float> horizontal = allocator.Allocate2D<float>(width, height);
            using Buffer2D<float> stage = allocator.Allocate2D<float>(width, height);
            using Buffer2D<float> energy = allocator.Allocate2D<float>(width, height);

            // The wide blur runs twice to remove dots. libjxl also blurs X and B with the narrow blur, but the energy
            // gives X and B the weight zero, so only the narrow Y blur affects the result.
            for (int c = 0; c < 3; c++)
            {
                smooth[c] = allocator.Allocate2D<float>(width, height);
                JxlSymmetricConvolution.Separable5(colors[c], stage, horizontal, WideWeights, cancellationToken);
                JxlSymmetricConvolution.Separable5(stage, smooth[c], horizontal, WideWeights, cancellationToken);
            }

            JxlSymmetricConvolution.Separable5(colors[1], energy, horizontal, NarrowWeights, cancellationToken);
            for (int y = 0; y < height; y++)
            {
                Span<float> row = energy.DangerousGetRowSpan(y);
                ComputeEnergy(row, smooth[1].DangerousGetRowSpan(y), row);
            }

            // The component list grows with the image content. Growth disposes the old buffer and replaces the owner.
            IMemoryOwner<Component> components = allocator.Allocate<Component>(64);
            try
            {
                int componentCount = FindComponents(energy, horizontal, size, ref components, allocator, cancellationToken);
                Span<Component> found = components.Memory.Span[..componentCount];

                // libjxl keeps the best-scoring components when there are more than the limit. Its sort is unstable;
                // this sort breaks ties by discovery order.
                if (componentCount > MaximumComponents)
                {
                    found.Sort(default(ComponentComparer));
                    found = found[..MaximumComponents];
                }

                FitDots(colors, smooth, size, found, candidates);
            }
            finally
            {
                components.Dispose();
            }
        }
        finally
        {
            foreach (Buffer2D<float>? plane in smooth)
            {
                plane?.Dispose();
            }
        }
    }

    /// <summary>
    /// Computes one row of the dot energy: 10 * (narrow Y - wide Y)^2.
    /// </summary>
    /// <param name="narrow">The Y row of the narrow blur.</param>
    /// <param name="wide">The Y row of the twice-applied wide blur.</param>
    /// <param name="destination">The energy row. It can be the narrow row.</param>
    /// <remarks>
    /// libjxl adds the X and B terms with weight zero. Adding zero leaves the Y term unchanged for finite samples.
    /// </remarks>
    private static void ComputeEnergy(ReadOnlySpan<float> narrow, ReadOnlySpan<float> wide, Span<float> destination)
    {
        ref float narrowStart = ref MemoryMarshal.GetReference(narrow);
        ref float wideStart = ref MemoryMarshal.GetReference(wide);
        ref float output = ref MemoryMarshal.GetReference(destination);
        int count = destination.Length;
        int i = 0;

        // Each lane holds one pixel and computes (d * d) * 10, the scalar order.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint vectorCount = (count - i).Vector512Count<float>();
            for (nuint block = 0; block < vectorCount; block++, i += Vector512<float>.Count)
            {
                Vector512<float> difference = Vector512.LoadUnsafe(ref narrowStart, (nuint)i) - Vector512.LoadUnsafe(ref wideStart, (nuint)i);
                (difference * difference * EnergyWeight).StoreUnsafe(ref output, (nuint)i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint vectorCount = (count - i).Vector256Count<float>();
            for (nuint block = 0; block < vectorCount; block++, i += Vector256<float>.Count)
            {
                Vector256<float> difference = Vector256.LoadUnsafe(ref narrowStart, (nuint)i) - Vector256.LoadUnsafe(ref wideStart, (nuint)i);
                (difference * difference * EnergyWeight).StoreUnsafe(ref output, (nuint)i);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint vectorCount = (count - i).Vector128Count<float>();
            for (nuint block = 0; block < vectorCount; block++, i += Vector128<float>.Count)
            {
                Vector128<float> difference = Vector128.LoadUnsafe(ref narrowStart, (nuint)i) - Vector128.LoadUnsafe(ref wideStart, (nuint)i);
                (difference * difference * EnergyWeight).StoreUnsafe(ref output, (nuint)i);
            }
        }

        for (; i < count; i++)
        {
            float difference = narrow[i] - wide[i];
            destination[i] = difference * difference * EnergyWeight;
        }
    }

    /// <summary>
    /// Finds the first sample of a row above a threshold.
    /// </summary>
    /// <param name="row">The row samples.</param>
    /// <param name="threshold">The exclusive threshold.</param>
    /// <returns>The index of the first greater sample, or -1.</returns>
    /// <remarks>
    /// Most energy samples are below the threshold, so vector lanes skip whole blocks. Each lane applies the scalar test.
    /// </remarks>
    private static int IndexOfGreater(ReadOnlySpan<float> row, float threshold)
    {
        ref float start = ref MemoryMarshal.GetReference(row);
        int count = row.Length;
        int i = 0;
        if (Vector512.IsHardwareAccelerated)
        {
            nuint vectorCount = (count - i).Vector512Count<float>();
            for (nuint block = 0; block < vectorCount; block++, i += Vector512<float>.Count)
            {
                if (Vector512.GreaterThanAny(Vector512.LoadUnsafe(ref start, (nuint)i), Vector512.Create(threshold)))
                {
                    break;
                }
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint vectorCount = (count - i).Vector256Count<float>();
            for (nuint block = 0; block < vectorCount; block++, i += Vector256<float>.Count)
            {
                if (Vector256.GreaterThanAny(Vector256.LoadUnsafe(ref start, (nuint)i), Vector256.Create(threshold)))
                {
                    break;
                }
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint vectorCount = (count - i).Vector128Count<float>();
            for (nuint block = 0; block < vectorCount; block++, i += Vector128<float>.Count)
            {
                if (Vector128.GreaterThanAny(Vector128.LoadUnsafe(ref start, (nuint)i), Vector128.Create(threshold)))
                {
                    break;
                }
            }
        }

        // A block with a greater lane stops the vector loops at its start. The scalar loop finds the exact lane.
        for (; i < count; i++)
        {
            if (row[i] > threshold)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Finds the high-energy connected components with small bounding boxes and a high contrast score.
    /// </summary>
    /// <param name="energy">The energy plane.</param>
    /// <param name="work">A scratch plane of the same size. It receives a copy of the energy that the search clears.</param>
    /// <param name="size">The search rectangle size.</param>
    /// <param name="components">The growing component list.</param>
    /// <param name="allocator">The allocator for the lists.</param>
    /// <param name="cancellationToken">The token checked between rows.</param>
    /// <returns>The number of components.</returns>
    /// <remarks>
    /// The flood fill is serial and uses scalar code. It follows libjxl exactly, including its neighbor list, which
    /// repeats the right neighbor and omits the left neighbor. Components above 1000 pixels are dropped.
    /// The thresholds compare as double, as in libjxl.
    /// </remarks>
    private static int FindComponents(
        Buffer2D<float> energy,
        Buffer2D<float> work,
        Size size,
        ref IMemoryOwner<Component> components,
        MemoryAllocator allocator,
        CancellationToken cancellationToken)
    {
        for (int y = 0; y < energy.Height; y++)
        {
            energy.DangerousGetRowSpan(y).CopyTo(work.DangerousGetRowSpan(y));
        }

        // The pixel list stops after 1001 entries. Each popped pixel pushes at most eight neighbors.
        using IMemoryOwner<Point> pixelOwner = allocator.Allocate<Point>(MaximumComponentSize + 1);
        using IMemoryOwner<Point> stackOwner = allocator.Allocate<Point>(1 + (8 * (MaximumComponentSize + 1)));
        Span<Point> pixels = pixelOwner.Memory.Span;
        Span<Point> stack = stackOwner.Memory.Span;
        InlineArray8<Point> neighbors = default;
        neighbors[0] = new Point(1, -1);
        neighbors[1] = new Point(1, 0);
        neighbors[2] = new Point(1, 1);
        neighbors[3] = new Point(0, -1);
        neighbors[4] = new Point(0, 1);
        neighbors[5] = new Point(-1, -1);
        neighbors[6] = new Point(-1, 1);
        neighbors[7] = new Point(1, 0);

        // float(0.04) is the largest float below 0.04, so the float test equals the double test for every float sample.
        float highThreshold = (float)HighThreshold;
        int count = 0;
        for (int y = 0; y < size.Height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Span<float> row = work.DangerousGetRowSpan(y)[..size.Width];
            for (int x = 0; ;)
            {
                int index = IndexOfGreater(row[x..], highThreshold);
                if (index < 0)
                {
                    break;
                }

                x += index;
                row[x] = 0;
                stack[0] = new Point(x, y);
                int stackCount = 1;
                int pixelCount = 0;
                bool success = true;
                while (stackCount > 0)
                {
                    Point current = stack[--stackCount];
                    pixels[pixelCount++] = current;
                    if (pixelCount > MaximumComponentSize)
                    {
                        success = false;
                        break;
                    }

                    for (int n = 0; n < 8; n++)
                    {
                        int childX = current.X + neighbors[n].X;
                        int childY = current.Y + neighbors[n].Y;
                        if ((uint)childX < (uint)size.Width && (uint)childY < (uint)size.Height)
                        {
                            ref float value = ref work.DangerousGetRowSpan(childY)[childX];
                            if (value > LowThreshold)
                            {
                                value = 0;
                                stack[stackCount++] = new Point(childX, childY);
                            }
                        }
                    }
                }

                x++;
                if (!success)
                {
                    continue;
                }

                int minimumX = pixels[0].X;
                int maximumX = minimumX;
                int minimumY = pixels[0].Y;
                int maximumY = minimumY;
                foreach (Point pixel in pixels[..pixelCount])
                {
                    minimumX = Math.Min(minimumX, pixel.X);
                    maximumX = Math.Max(maximumX, pixel.X);
                    minimumY = Math.Min(minimumY, pixel.Y);
                    maximumY = Math.Max(maximumY, pixel.Y);
                }

                Rectangle bounds = new(minimumX, minimumY, maximumX - minimumX + 1, maximumY - minimumY + 1);
                if (bounds.Width >= MaximumWindowSize || bounds.Height >= MaximumWindowSize)
                {
                    continue;
                }

                Component component = ComputeStatistics(energy, size, bounds, count);

                // A NaN score fails this test and the component is kept, as in libjxl.
                if (component.Score < MinimumScore)
                {
                    continue;
                }

                JxlPatchDictionaryEncoder.EnsureCapacity(allocator, ref components, count, count + 1);
                components.Memory.Span[count++] = component;
            }
        }

        return count;
    }

    /// <summary>
    /// Computes the energy mode and the contrast score of one component.
    /// </summary>
    /// <param name="energy">The energy plane.</param>
    /// <param name="size">The search rectangle size.</param>
    /// <param name="bounds">The component bounding box.</param>
    /// <param name="order">The discovery index of the component.</param>
    /// <returns>The component with its mode and score.</returns>
    /// <remarks>
    /// The window is the bounding box plus four pixels on each side. The score is (inside mean - outside mean) divided by the
    /// outside standard deviation. The float accumulation order follows libjxl. The window has at most 12 x 12 samples,
    /// and the running maximum is serial, so this uses scalar code.
    /// </remarks>
    private static Component ComputeStatistics(Buffer2D<float> energy, Size size, Rectangle bounds, int order)
    {
        float maximum = 0;
        float insideSum = 0;
        float insideSquares = 0;
        float outsideSum = 0;
        float outsideSquares = 0;
        int insideCount = 0;
        int outsideCount = 0;
        Point mode = default;
        for (int y = bounds.Y - StatisticsMargin; y < bounds.Bottom + StatisticsMargin; y++)
        {
            if ((uint)y >= (uint)size.Height)
            {
                continue;
            }

            ReadOnlySpan<float> row = energy.DangerousGetRowSpan(y);
            for (int x = bounds.X - StatisticsMargin; x < bounds.Right + StatisticsMargin; x++)
            {
                if ((uint)x >= (uint)size.Width)
                {
                    continue;
                }

                float value = row[x];
                if (value > maximum)
                {
                    maximum = value;
                    mode = new Point(x, y);
                }

                if (bounds.Contains(x, y))
                {
                    insideSum += value;
                    insideSquares += value * value;
                    insideCount++;
                }
                else
                {
                    outsideSum += value;
                    outsideSquares += value * value;
                    outsideCount++;
                }
            }
        }

        float insideMean = insideSum / insideCount;
        float outsideMean = outsideSum / outsideCount;
        float outsideVariance = (outsideSquares / outsideCount) - (outsideMean * outsideMean);
        return new Component(bounds, mode, (insideMean - outsideMean) / MathF.Sqrt(outsideVariance), order);
    }

    /// <summary>
    /// Fits a Gaussian ellipse to each component and adds each well-fitted dot as a patch candidate.
    /// </summary>
    /// <param name="colors">The X, Y and B planes.</param>
    /// <param name="smooth">The X, Y and B planes of the twice-applied wide blur, the dot-free background.</param>
    /// <param name="size">The search rectangle size.</param>
    /// <param name="components">The components to fit.</param>
    /// <param name="candidates">The destination of each kept dot.</param>
    /// <remarks>
    /// The fit uses double precision on 5x5 and 8x8 windows of at most 100 components. This is serial scalar code.
    /// </remarks>
    private static void FitDots(
        ReadOnlySpan<Buffer2D<float>> colors,
        ReadOnlySpan<Buffer2D<float>> smooth,
        Size size,
        ReadOnlySpan<Component> components,
        JxlPatchDictionaryEncoder.Candidates candidates)
    {
        // A dot bounding box is smaller than 5 x 5, so the samples of one dot fit 3 * 4 * 4 values.
        InlineArray64<float> sampleStorage = default;
        Span<float> samples = sampleStorage;
        foreach (Component component in components)
        {
            Ellipse ellipse = FitGaussian(colors, smooth, size, component);
            if (ellipse.X < 0 || Math.Ceiling(ellipse.X) >= size.Width || ellipse.Y < 0 || Math.Ceiling(ellipse.Y) >= size.Height)
            {
                continue;
            }

            if (ellipse.NegativePixels > MaximumNegativePixels)
            {
                continue;
            }

            // The intensity weights approximate the visible luminance of the X, Y and B intensities.
            double intensity = (.21 * ellipse.IntensityX) + (.72 * ellipse.IntensityY) + (.07 * ellipse.IntensityB);
            double modeX = ellipse.X - component.Mode.X;
            double modeY = ellipse.Y - component.Mode.Y;
            double distanceMeanModeSquared = (modeX * modeX) + (modeY * modeY);

            // NaN losses fail these tests, which rejects a degenerate fit.
            if (!(ellipse.L2Loss < MaximumL2Loss
                && ellipse.CustomLoss < MaximumCustomLoss
                && intensity * intensity > MinimumIntensity * MinimumIntensity
                && distanceMeanModeSquared < MaximumDistanceMeanMode * MaximumDistanceMeanMode))
            {
                continue;
            }

            // The patch is the frame minus the dot-free background over the component bounding box.
            Rectangle bounds = component.Bounds;
            int area = bounds.Width * bounds.Height;
            for (int c = 0; c < 3; c++)
            {
                for (int y = 0; y < bounds.Height; y++)
                {
                    ReadOnlySpan<float> source = colors[c].DangerousGetRowSpan(bounds.Y + y).Slice(bounds.X, bounds.Width);
                    ReadOnlySpan<float> background = smooth[c].DangerousGetRowSpan(bounds.Y + y).Slice(bounds.X, bounds.Width);
                    Span<float> destination = samples.Slice((c * area) + (y * bounds.Width), bounds.Width);
                    for (int x = 0; x < bounds.Width; x++)
                    {
                        destination[x] = source[x] - background[x];
                    }
                }
            }

            candidates.Add(bounds, samples[..(3 * area)], []);
        }
    }

    /// <summary>
    /// Fits a Gaussian ellipse to one component and normalizes its axes and angle.
    /// </summary>
    /// <param name="colors">The X, Y and B planes.</param>
    /// <param name="background">The dot-free background planes.</param>
    /// <param name="size">The search rectangle size.</param>
    /// <param name="component">The component.</param>
    /// <returns>The ellipse with its losses.</returns>
    /// <remarks>
    /// The center and the covariance come from the first and second moments of the Y contrast in the 5x5 window around the mode.
    /// The covariance eigenvalues give the two axes, and the eigenvector gives the angle. Least squares then give each channel
    /// intensity for the fixed shape. The major axis is always first, and the angle is in [0, pi).
    /// </remarks>
    private static Ellipse FitGaussian(ReadOnlySpan<Buffer2D<float>> colors, ReadOnlySpan<Buffer2D<float>> background, Size size, Component component)
    {
        // The sign of the Y contrast at the mode selects bright or dark dots. libjxl also sets initial intensities from
        // the mode contrast, but least squares replaces them before any use.
        Point mode = component.Mode;
        double sign = colors[1].DangerousGetRowSpan(mode.Y)[mode.X] - background[1].DangerousGetRowSpan(mode.Y)[mode.X] > 0 ? 1 : -1;
        double sum = 0;
        double meanX = 0;
        double meanY = 0;
        double momentXX = 0;
        double momentXY = 0;
        double momentYY = 0;
        double backgroundX = 0;
        double backgroundY = 0;
        double backgroundB = 0;
        int count = 0;
        for (int y = mode.Y - FitRadius; y <= mode.Y + FitRadius; y++)
        {
            if ((uint)y >= (uint)size.Height)
            {
                continue;
            }

            for (int x = mode.X - FitRadius; x <= mode.X + FitRadius; x++)
            {
                if ((uint)x >= (uint)size.Width)
                {
                    continue;
                }

                // The weight is the Y contrast with the sign of the dot, and at least 1e-6.
                double weight = Math.Max(1e-6, sign * (colors[1].DangerousGetRowSpan(y)[x] - background[1].DangerousGetRowSpan(y)[x]));
                sum += weight;
                meanX += weight * x;
                meanY += weight * y;
                momentXX += weight * x * x;
                momentXY += weight * x * y;
                momentYY += weight * y * y;
                backgroundX += background[0].DangerousGetRowSpan(y)[x];
                backgroundY += background[1].DangerousGetRowSpan(y)[x];
                backgroundB += background[2].DangerousGetRowSpan(y)[x];
                count++;
            }
        }

        meanX /= sum;
        meanY /= sum;
        momentXX /= sum;
        momentXY /= sum;
        momentYY /= sum;
        Ellipse ellipse = default;
        ellipse.X = meanX;
        ellipse.Y = meanY;
        ellipse.BackgroundX = backgroundX / count;
        ellipse.BackgroundY = backgroundY / count;
        ellipse.BackgroundB = backgroundB / count;

        // Diagonalize the symmetric covariance [[a, b], [b, d]]. The eigenvalues are the roots of l^2 + p * l + q.
        double a = momentXX - (meanX * meanX);
        double d = momentYY - (meanY * meanY);
        double b = momentXY - (meanX * meanY);
        double p = -(a + d);
        double q = (a * d) - (b * b);
        double discriminant = (p * p) - (4 * q);
        double eigenvalue0;
        double eigenvalue1;
        double vectorX;
        double vectorY;
        if (Math.Abs(b) < 1e-10 || discriminant < 0)
        {
            // The covariance is already diagonal. The second row of the identity is the eigenvector.
            eigenvalue0 = a;
            eigenvalue1 = d;
            vectorX = 0;
            vectorY = 1;
        }
        else
        {
            double root = Math.Sqrt(discriminant);
            eigenvalue0 = (-p - root) * .5;
            eigenvalue1 = (-p + root) * .5;
            double first = a - eigenvalue0;
            double norm = 1 / double.Hypot(first, b);

            // The second row of the libjxl rotation matrix is the normalized first eigenvector.
            vectorX = first * norm;
            vectorY = b * norm;
        }

        // The larger eigenvalue is the first axis. The angle comes from the matching eigenvector components.
        bool swap = eigenvalue0 < eigenvalue1;
        ellipse.SigmaX = swap ? eigenvalue1 : eigenvalue0;
        ellipse.SigmaY = swap ? eigenvalue0 : eigenvalue1;
        ellipse.Angle = swap ? Math.Atan2(vectorY, vectorX) : Math.Atan2(vectorX, vectorY);

        // Least squares for each channel intensity with the fixed shape and background: sum(g * t) / (sum(g * g) + 1e-6).
        double cosine = Math.Cos(ellipse.Angle);
        double sine = Math.Sin(ellipse.Angle);
        InlineArray3<double> intensities = default;
        for (int c = 0; c < 3; c++)
        {
            double gaussianSquares = 0;
            double gaussianTarget = 0;
            for (int y = mode.Y - FitRadius; y <= mode.Y + FitRadius; y++)
            {
                if ((uint)y >= (uint)size.Height)
                {
                    continue;
                }

                for (int x = mode.X - FitRadius; x <= mode.X + FitRadius; x++)
                {
                    if ((uint)x >= (uint)size.Width)
                    {
                        continue;
                    }

                    double target = colors[c].DangerousGetRowSpan(y)[x] - background[c].DangerousGetRowSpan(y)[x];
                    double gaussian = GaussianModel(x - ellipse.X, y - ellipse.Y, cosine, sine, ellipse.SigmaX, ellipse.SigmaY, 1);
                    gaussianSquares += gaussian * gaussian;
                    gaussianTarget += gaussian * target;
                }
            }

            intensities[c] = gaussianTarget / (gaussianSquares + 1e-6);
        }

        ellipse.IntensityX = intensities[0];
        ellipse.IntensityY = intensities[1];
        ellipse.IntensityB = intensities[2];
        ComputeLosses(ref ellipse, colors, size, component);

        // Keep the major axis first, then fold the angle into [0, pi). Angles within 1e-6 of 0 or pi become 0.
        // The libjxl range assertion fails only for NaN input; such an ellipse fails the loss tests instead.
        if (ellipse.SigmaX < ellipse.SigmaY)
        {
            (ellipse.SigmaX, ellipse.SigmaY) = (ellipse.SigmaY, ellipse.SigmaX);
            ellipse.Angle += Math.PI / 2;
        }

        ellipse.Angle -= Math.PI * Math.Floor(ellipse.Angle / Math.PI);
        if (Math.Abs(ellipse.Angle - Math.PI) < 1e-6 || Math.Abs(ellipse.Angle) < 1e-6)
        {
            ellipse.Angle = 0;
        }

        return ellipse;
    }

    /// <summary>
    /// Computes the fit losses of an ellipse over the component bounding box plus two pixels on each side.
    /// </summary>
    /// <param name="ellipse">The ellipse. Its loss fields are written.</param>
    /// <param name="colors">The X, Y and B planes.</param>
    /// <param name="size">The search rectangle size.</param>
    /// <param name="component">The component.</param>
    /// <remarks>
    /// The prediction is the mean background color plus the dot. The custom loss weights each squared error with a wide
    /// Gaussian around the mode, then adds 20 times the squared center-to-mode distance and the negative Y debt.
    /// libjxl also computes an L1 loss and a ridge loss that no decision reads; they are not computed here.
    /// </remarks>
    private static void ComputeLosses(ref Ellipse ellipse, ReadOnlySpan<Buffer2D<float>> colors, Size size, Component component)
    {
        // A dot that pushes a sample more than this below its target counts as a negative pixel.
        const double zeroEpsilon = .1;
        Rectangle bounds = component.Bounds;
        Point mode = component.Mode;
        double cosine = Math.Cos(ellipse.Angle);
        double sine = Math.Sin(ellipse.Angle);
        double l2Loss = 0;
        double customLoss = 0;
        double negativeY = 0;
        int negativePixels = 0;
        int count = 0;
        for (int c = 0; c < 3; c++)
        {
            double intensity = c == 0 ? ellipse.IntensityX : c == 1 ? ellipse.IntensityY : ellipse.IntensityB;
            double backgroundColor = c == 0 ? ellipse.BackgroundX : c == 1 ? ellipse.BackgroundY : ellipse.BackgroundB;
            for (int y = bounds.Y - LossMargin; y < bounds.Bottom + LossMargin; y++)
            {
                if ((uint)y >= (uint)size.Height)
                {
                    continue;
                }

                ReadOnlySpan<float> row = colors[c].DangerousGetRowSpan(y);
                for (int x = bounds.X - LossMargin; x < bounds.Right + LossMargin; x++)
                {
                    if ((uint)x >= (uint)size.Width)
                    {
                        continue;
                    }

                    double target = row[x];
                    double dot = GaussianModel(x - ellipse.X, y - ellipse.Y, cosine, sine, ellipse.SigmaX, ellipse.SigmaY, intensity);
                    if (dot > target + zeroEpsilon)
                    {
                        negativePixels++;
                        if (c == 1)
                        {
                            negativeY += dot - target;
                        }
                    }

                    double difference = target - (backgroundColor + dot);
                    double squared = difference * difference;
                    l2Loss += squared;
                    customLoss += GaussianModel(x - mode.X, y - mode.Y, 1, 0, 1 + ellipse.SigmaX, 1 + ellipse.SigmaY, 1) * squared;
                    count++;
                }
            }
        }

        double modeX = mode.X - ellipse.X;
        double modeY = mode.Y - ellipse.Y;
        ellipse.L2Loss = l2Loss / count;
        ellipse.CustomLoss = (customLoss / count) + (20 * ((modeX * modeX) + (modeY * modeY))) + negativeY;
        ellipse.NegativePixels = negativePixels;
    }

    /// <summary>
    /// Evaluates the rotated Gaussian dot model.
    /// </summary>
    /// <param name="dx">The horizontal offset from the center.</param>
    /// <param name="dy">The vertical offset from the center.</param>
    /// <param name="cosine">The cosine of the rotation.</param>
    /// <param name="sine">The sine of the rotation.</param>
    /// <param name="sigmaX">The variance along the first rotated axis.</param>
    /// <param name="sigmaY">The variance along the second rotated axis.</param>
    /// <param name="intensity">The peak value.</param>
    /// <returns>intensity * exp(-0.5 * (rx^2 / sigmaX + ry^2 / sigmaY)).</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double GaussianModel(double dx, double dy, double cosine, double sine, double sigmaX, double sigmaY, double intensity)
    {
        double rotatedX = (cosine * dx) + (sine * dy);
        double rotatedY = (-sine * dx) + (cosine * dy);
        double distance = (rotatedX * rotatedX / sigmaX) + (rotatedY * rotatedY / sigmaY);
        return intensity * Math.Exp(-.5 * distance);
    }

    /// <summary>
    /// Holds one candidate dot component.
    /// </summary>
    private readonly struct Component
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="Component"/> struct.
        /// </summary>
        /// <param name="bounds">The bounding box.</param>
        /// <param name="mode">The highest-energy pixel near the component.</param>
        /// <param name="score">The contrast score.</param>
        /// <param name="order">The discovery index.</param>
        public Component(Rectangle bounds, Point mode, float score, int order)
        {
            this.Bounds = bounds;
            this.Mode = mode;
            this.Score = score;
            this.Order = order;
        }

        /// <summary>
        /// Gets the bounding box.
        /// </summary>
        public Rectangle Bounds { get; }

        /// <summary>
        /// Gets the highest-energy pixel in the statistics window.
        /// </summary>
        public Point Mode { get; }

        /// <summary>
        /// Gets the contrast score.
        /// </summary>
        public float Score { get; }

        /// <summary>
        /// Gets the discovery index, used to break score ties.
        /// </summary>
        public int Order { get; }
    }

    /// <summary>
    /// Orders components by score, highest first, then by discovery index.
    /// </summary>
    private readonly struct ComponentComparer : IComparer<Component>
    {
        /// <inheritdoc/>
        public int Compare(Component x, Component y)
        {
            int score = y.Score.CompareTo(x.Score);
            return score != 0 ? score : x.Order.CompareTo(y.Order);
        }
    }

    /// <summary>
    /// Holds a fitted Gaussian ellipse and the losses that decide whether it is kept.
    /// </summary>
    private struct Ellipse
    {
        /// <summary>
        /// Gets or sets the horizontal center.
        /// </summary>
        public double X { get; set; }

        /// <summary>
        /// Gets or sets the vertical center.
        /// </summary>
        public double Y { get; set; }

        /// <summary>
        /// Gets or sets the variance along the major axis.
        /// </summary>
        public double SigmaX { get; set; }

        /// <summary>
        /// Gets or sets the variance along the minor axis.
        /// </summary>
        public double SigmaY { get; set; }

        /// <summary>
        /// Gets or sets the rotation in radians.
        /// </summary>
        public double Angle { get; set; }

        /// <summary>
        /// Gets or sets the X intensity.
        /// </summary>
        public double IntensityX { get; set; }

        /// <summary>
        /// Gets or sets the Y intensity.
        /// </summary>
        public double IntensityY { get; set; }

        /// <summary>
        /// Gets or sets the B intensity.
        /// </summary>
        public double IntensityB { get; set; }

        /// <summary>
        /// Gets or sets the mean X background in the fit window.
        /// </summary>
        public double BackgroundX { get; set; }

        /// <summary>
        /// Gets or sets the mean Y background in the fit window.
        /// </summary>
        public double BackgroundY { get; set; }

        /// <summary>
        /// Gets or sets the mean B background in the fit window.
        /// </summary>
        public double BackgroundB { get; set; }

        /// <summary>
        /// Gets or sets the mean squared prediction error.
        /// </summary>
        public double L2Loss { get; set; }

        /// <summary>
        /// Gets or sets the mode-weighted loss with the center and negative penalties.
        /// </summary>
        public double CustomLoss { get; set; }

        /// <summary>
        /// Gets or sets the number of samples that the dot pushes below zero.
        /// </summary>
        public int NegativePixels { get; set; }
    }
}
