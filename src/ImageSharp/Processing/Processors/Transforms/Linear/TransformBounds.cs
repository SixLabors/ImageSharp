// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Processing.Processors.Convolution;

namespace SixLabors.ImageSharp.Processing.Processors.Transforms;

/// <summary>
/// Keeps the edges of a source rectangle separate from the pixels it covers.
/// A transform wraps coordinates at the edges and reads only the covered pixels.
/// </summary>
internal readonly struct TransformBounds
{
    /// <summary>
    /// The sampling limits along the rows.
    /// </summary>
    public readonly Axis Horizontal;

    /// <summary>
    /// The sampling limits along the columns.
    /// </summary>
    public readonly Axis Vertical;

    /// <summary>
    /// Initializes a new instance of the <see cref="TransformBounds"/> struct.
    /// </summary>
    /// <param name="region">The requested source rectangle.</param>
    /// <param name="clip">The area of the image available to the processor.</param>
    public TransformBounds(RectangleF region, Rectangle clip)
    {
        // Keep the integer clip exact even when its last pixel cannot fit in a float.
        // Subtracting two rounded edges can change the period of a repeated region.
        double left = Math.Max((double)region.Left, clip.Left);
        double top = Math.Max((double)region.Top, clip.Top);
        double right = Math.Min((double)region.Left + region.Width, clip.Right);
        double bottom = Math.Min((double)region.Top + region.Height, clip.Bottom);
        if (!(right > left && bottom > top))
        {
            this = default;
            return;
        }

        this.Horizontal = new Axis(left, right);
        this.Vertical = new Axis(top, bottom);
        this.Pixels = Rectangle.FromLTRB(this.Horizontal.First, this.Vertical.First, this.Horizontal.Last + 1, this.Vertical.Last + 1);
        this.IsAligned = this.Horizontal.IsAligned && this.Vertical.IsAligned;
    }

    /// <summary>
    /// Gets the pixels available to the filter.
    /// </summary>
    public Rectangle Pixels { get; }

    /// <summary>
    /// Gets a value indicating whether the source edges align with the pixel grid.
    /// </summary>
    public bool IsAligned { get; }

    /// <summary>
    /// Stores the limits shared by all samples on one axis.
    /// </summary>
    public readonly struct Axis
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="Axis"/> struct.
        /// </summary>
        /// <param name="start">The first edge of the source interval.</param>
        /// <param name="end">The exclusive end of the source interval.</param>
        public Axis(double start, double end)
        {
            this.Start = start;
            this.End = end;
            this.First = (int)start;
            this.Last = (int)Math.Ceiling(end) - 1;
            this.Length = end - start;
            this.IsAligned = start == this.First && end == this.Last + 1;

            if (this.IsAligned || this.First == this.Last)
            {
                this.Minimum = start;
                this.Maximum = end;
                this.RepeatScale = 1;
                return;
            }

            // Keep the spacing between pixel centers in the crop. If the crop
            // excludes a center, keep the inner edge of that pixel fixed instead.
            // The filter then crosses the two partial pixels in one continuous step.
            this.Minimum = start <= this.First + 0.5D ? this.First + 0.5D : this.First + 1D;
            this.Maximum = end >= this.Last + 0.5D ? this.Last + 0.5D : this.Last;

            // Two centers on opposite edges occupy the same position on repeat.
            // Use the inner edges so both half pixels share the interval.
            if (this.Minimum == start && this.Maximum == end)
            {
                this.Minimum = this.First + 1D;
                this.Maximum = this.Last;
            }

            double interior = this.Maximum - this.Minimum;
            this.RepeatScale = (this.Last + 1 - this.First - interior) / (this.Length - interior);
        }

        /// <summary>
        /// Gets a value indicating whether both edges lie on source pixel boundaries.
        /// </summary>
        public bool IsAligned { get; }

        /// <summary>
        /// Gets the start of the source interval.
        /// </summary>
        public double Start { get; }

        /// <summary>
        /// Gets the exclusive end of the source interval.
        /// </summary>
        public double End { get; }

        /// <summary>
        /// Gets the length of one tile.
        /// </summary>
        public double Length { get; }

        /// <summary>
        /// Gets the first pixel index.
        /// </summary>
        public int First { get; }

        /// <summary>
        /// Gets the last pixel index.
        /// </summary>
        public int Last { get; }

        /// <summary>
        /// Gets the start of the interval that keeps the original sample spacing.
        /// </summary>
        public double Minimum { get; }

        /// <summary>
        /// Gets the end of the interval that keeps the original sample spacing.
        /// </summary>
        public double Maximum { get; }

        /// <summary>
        /// Gets the number of sample steps per source pixel across the repeat boundary.
        /// </summary>
        public double RepeatScale { get; }

        /// <summary>
        /// Finds the source pixels for one axis of a strip. An empty range has a last index below the first.
        /// </summary>
        /// <param name="min">The lowest projected coordinate.</param>
        /// <param name="max">The highest projected coordinate.</param>
        /// <param name="radius">The maximum filter radius in source pixels.</param>
        /// <param name="mode">The border rule for this axis.</param>
        /// <param name="stripLength">The number of destination pixels in a full strip on this axis.</param>
        /// <param name="first">The first source pixel to convert.</param>
        /// <param name="last">The last source pixel to convert.</param>
        /// <param name="offset">The distance to subtract from each projected coordinate.</param>
        /// <returns>True when one continuous range can supply the samples.</returns>
        public bool TryGetRange(
            double min,
            double max,
            float radius,
            BorderWrappingMode mode,
            int stripLength,
            out int first,
            out int last,
            out double offset)
        {
            first = this.First;
            last = this.Last;
            if (this.TryGetOffset(min, max, mode, out offset))
            {
                // The filter uses single precision after the shift to pixel centers.
                // Round out by one float step to include every tap at either edge.
                float low = MathF.BitDecrement((float)(min - offset - 0.5D));
                float high = MathF.BitIncrement((float)(max - offset - 0.5D));

                // Add the radius in the same precision as ResamplingKernel.
                // A float sum can round to the next whole pixel.
                double start = MathF.Ceiling(low - radius);
                double end = MathF.Floor(high + radius);

                if (mode == BorderWrappingMode.None && (start > last || end < first))
                {
                    last = first - 1;
                    return true;
                }

                // Repeat clamps each tap to the nearest end pixel.
                if (mode is BorderWrappingMode.None or BorderWrappingMode.Repeat || (start >= first && end <= last))
                {
                    first = (int)Math.Clamp(start, this.First, this.Last);
                    last = (int)Math.Clamp(end, this.First, this.Last);
                    return true;
                }
            }

            // A join can need both ends of the tile. Keep a small tile in the
            // buffer. For a larger tile, split the row to skip the unused middle.
            offset = 0;
            return last - first < stripLength;
        }

        /// <summary>
        /// Finds the offset of a tile that contains the projected interval.
        /// </summary>
        /// <param name="min">The lowest projected coordinate.</param>
        /// <param name="max">The highest projected coordinate.</param>
        /// <param name="mode">The border rule for this axis.</param>
        /// <param name="offset">The distance to subtract from each coordinate.</param>
        /// <returns>True if the samples use the same spacing throughout the interval.</returns>
        private bool TryGetOffset(double min, double max, BorderWrappingMode mode, out double offset)
        {
            offset = 0;
            if (mode == BorderWrappingMode.Wrap)
            {
                // Preserve fractional periods. The entire interval must be inside
                // one copy before we can translate all of its samples together.
                if (min >= this.Minimum && max <= this.Maximum)
                {
                    return true;
                }

                // For a distant tile, subtracting its offset can lose the
                // remainder. Use the same remainder as individual samples.
                double first = this.Minimum + TransformUtilities.WrapCoordinate(min - this.Minimum, this.Length);
                offset = min - first;
                return min - offset == first && max - offset <= this.Maximum
                    && max - offset == this.Minimum + TransformUtilities.WrapCoordinate(max - this.Minimum, this.Length);
            }

            if (this.IsAligned || mode is BorderWrappingMode.None or BorderWrappingMode.Repeat)
            {
                return true;
            }

            return mode switch
            {
                BorderWrappingMode.Mirror => min >= this.Start && max <= this.End,
                BorderWrappingMode.Bounce => this.Length > 1 && min >= this.Start + 0.5D && max <= this.End - 0.5D,
                _ => min >= this.Minimum && max <= this.Maximum
            };
        }
    }
}
