// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.
#nullable disable

using System.Numerics;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jpeg.Components;

/// <summary>
/// Encapsulates the conversion of color channels from jpeg image to RGB channels.
/// </summary>
internal abstract partial class JpegColorConverterBase
{
    /// <summary>
    /// The available converters
    /// </summary>
    private static readonly JpegColorConverterBase[] Converters = CreateConverters();

    /// <summary>
    /// Initializes a new instance of the <see cref="JpegColorConverterBase"/> class.
    /// </summary>
    /// <param name="colorSpace">The color space.</param>
    /// <param name="precision">The precision in bits.</param>
    protected JpegColorConverterBase(JpegColorSpace colorSpace, int precision)
    {
        this.ColorSpace = colorSpace;
        this.Precision = precision;
        this.MaximumValue = Numerics.Exp2(precision) - 1;
        this.HalfValue = MathF.Ceiling(this.MaximumValue * 0.5F);   // /2

        // The vector operators divide by the maximum with these two parts of its reciprocal.
        Numerics.GetReciprocalParts(this.MaximumValue, out float high, out float low);
        this.ReciprocalHigh = high;
        this.ReciprocalLow = low;
    }

    /// <summary>
    /// Gets a value indicating whether this <see cref="JpegColorConverterBase"/> is available
    /// on the current runtime and CPU architecture.
    /// </summary>
    public abstract bool IsAvailable { get; }

    /// <summary>
    /// Gets a value indicating how many pixels are processed in a single batch.
    /// </summary>
    /// <remarks>
    /// This generally should be equal to register size,
    /// e.g. 1 for scalar implementation, 8 for AVX implementation and so on.
    /// </remarks>
    public abstract int ElementsPerBatch { get; }

    /// <summary>
    /// Gets the <see cref="JpegColorSpace"/> of this converter.
    /// </summary>
    public JpegColorSpace ColorSpace { get; }

    /// <summary>
    /// Gets the Precision of this converter in bits.
    /// </summary>
    public int Precision { get; }

    /// <summary>
    /// Gets the maximum value of a sample
    /// </summary>
    private float MaximumValue { get; }

    /// <summary>
    /// Gets the half of the maximum value of a sample
    /// </summary>
    private float HalfValue { get; }

    /// <summary>
    /// Gets the high part of the reciprocal of <see cref="MaximumValue"/>, from <see cref="Numerics.GetReciprocalParts(float, out float, out float)"/>.
    /// </summary>
    /// <remarks>
    /// With these parts, the vector <c>DivideByReciprocalParts</c> methods give the same float as <c>x / MaximumValue</c> for each
    /// value that a JPEG operator divides.
    /// </remarks>
    private float ReciprocalHigh { get; }

    /// <summary>
    /// Gets the low part of the reciprocal of <see cref="MaximumValue"/>, from <see cref="Numerics.GetReciprocalParts(float, out float, out float)"/>.
    /// </summary>
    private float ReciprocalLow { get; }

    /// <summary>
    /// Returns the <see cref="JpegColorConverterBase"/> corresponding to the given <see cref="JpegColorSpace"/>
    /// </summary>
    /// <param name="colorSpace">The color space.</param>
    /// <param name="precision">The precision in bits.</param>
    /// <exception cref="InvalidImageContentException">Invalid colorspace.</exception>
    public static JpegColorConverterBase GetConverter(JpegColorSpace colorSpace, int precision)
        => Array.Find(Converters, c => c.ColorSpace == colorSpace && c.Precision == precision)
        ?? throw new InvalidImageContentException($"Could not find any converter for JpegColorSpace {colorSpace}!");

    /// <summary>
    /// Converts planar JPEG component values to 8-bit RGB planes.
    /// </summary>
    /// <remarks>
    /// The method converts the first <c>red.Length</c> samples of each component. It does not change the components.
    /// Each byte is the normalized RGB value scaled to [0, 255], rounded to nearest with midpoint values away from zero, and saturated.
    /// </remarks>
    /// <param name="values">The source component planes. Each plane holds at least <c>red.Length</c> samples.</param>
    /// <param name="red">The destination red plane.</param>
    /// <param name="green">The destination green plane, with the length of <paramref name="red"/>.</param>
    /// <param name="blue">The destination blue plane, with the length of <paramref name="red"/>.</param>
    public abstract void ConvertToRgb(in ComponentValues values, Span<byte> red, Span<byte> green, Span<byte> blue);

    /// <summary>
    /// Converts RGB lanes to jpeg component values.
    /// </summary>
    /// <param name="rLane">The source red components in the byte domain.</param>
    /// <param name="gLane">The source green components in the byte domain.</param>
    /// <param name="bLane">The source blue components in the byte domain.</param>
    /// <param name="destination">The destination JPEG component planes.</param>
    public abstract void ConvertFromRgb(ReadOnlySpan<float> rLane, ReadOnlySpan<float> gLane, ReadOnlySpan<float> bLane, in ComponentValues destination);

    /// <summary>
    /// Converts JPEG codes to straight sRGB through the source ICC profile without changing the source planes.
    /// </summary>
    /// <param name="source">The source JPEG component planes.</param>
    /// <param name="destination">
    /// The output, with one scaled straight sRGB vector for each sample, and W equal to one.
    /// The span is also the input storage for the profile.
    /// </param>
    /// <param name="profileConverter">The transform from the source profile to sRGB.</param>
    public abstract void ConvertToRgb(in ComponentValues source, Span<Vector4> destination, ColorProfileConverter profileConverter);

    /// <summary>
    /// Converts straight sRGB to JPEG codes through the destination ICC profile.
    /// </summary>
    /// <param name="source">
    /// The straight, scaled sRGB vectors, including any right-edge padding. W is not color data.
    /// The method uses this storage for the profile components. Thus, the input values are not kept.
    /// </param>
    /// <param name="destination">The destination JPEG component planes.</param>
    /// <param name="profileConverter">The transform from sRGB to the destination profile.</param>
    /// <param name="scratch">Caller-owned storage for one <see cref="Rgb"/> for each vector in <paramref name="source"/>.</param>
    public abstract void ConvertFromRgb(Span<Vector4> source, in ComponentValues destination, ColorProfileConverter profileConverter, Span<Rgb> scratch);

    /// <summary>
    /// Returns the <see cref="JpegColorConverterBase"/>s for all supported color spaces and precisions.
    /// </summary>
    private static JpegColorConverterBase[] CreateConverters()
        => [

            // 8-bit converters
            GetYCbCrConverter(8),
            GetYccKConverter(8),
            GetCmykConverter(8),
            GetGrayScaleConverter(8),
            GetRgbConverter(8),
            GetTiffCmykConverter(8),
            GetTiffYccKConverter(8),

            // 12-bit converters
            GetYCbCrConverter(12),
            GetYccKConverter(12),
            GetCmykConverter(12),
            GetGrayScaleConverter(12),
            GetRgbConverter(12),
            GetTiffCmykConverter(12),
            GetTiffYccKConverter(12),
        ];

    /// <summary>
    /// Returns the <see cref="JpegColorConverterBase"/>s for the YCbCr colorspace.
    /// </summary>
    /// <param name="precision">The precision in bits.</param>
    private static JpegColorConverter<YCbCrOperator> GetYCbCrConverter(int precision)
        => new(precision);

    /// <summary>
    /// Returns the <see cref="JpegColorConverterBase"/>s for the YccK colorspace.
    /// </summary>
    /// <param name="precision">The precision in bits.</param>
    private static JpegColorConverter<YccKOperator> GetYccKConverter(int precision)
        => new(precision);

    /// <summary>
    /// Returns the <see cref="JpegColorConverterBase"/>s for the CMYK colorspace.
    /// </summary>
    /// <param name="precision">The precision in bits.</param>
    private static JpegColorConverter<CmykOperator> GetCmykConverter(int precision)
        => new(precision);

    /// <summary>
    /// Returns the <see cref="JpegColorConverterBase"/>s for the gray scale colorspace.
    /// </summary>
    /// <param name="precision">The precision in bits.</param>
    private static JpegColorConverter<GrayScaleOperator> GetGrayScaleConverter(int precision)
        => new(precision);

    /// <summary>
    /// Returns the <see cref="JpegColorConverterBase"/>s for the RGB colorspace.
    /// </summary>
    /// <param name="precision">The precision in bits.</param>
    private static JpegColorConverter<RgbOperator> GetRgbConverter(int precision)
        => new(precision);

    /// <summary>
    /// Returns the <see cref="JpegColorConverterBase"/> for non-inverted TIFF CMYK.
    /// </summary>
    /// <param name="precision">The precision in bits.</param>
    private static JpegColorConverter<TiffCmykOperator> GetTiffCmykConverter(int precision)
        => new(precision);

    /// <summary>
    /// Returns the <see cref="JpegColorConverterBase"/> for non-inverted TIFF YccK.
    /// </summary>
    /// <param name="precision">The precision in bits.</param>
    private static JpegColorConverter<TiffYccKOperator> GetTiffYccKConverter(int precision)
        => new(precision);

    /// <summary>
    /// A stack-only struct to reference the input buffers using <see cref="ReadOnlySpan{T}"/>-s.
    /// </summary>
#pragma warning disable SA1206 // Declaration keywords should follow order
    public readonly ref struct ComponentValues
#pragma warning restore SA1206 // Declaration keywords should follow order
    {
        /// <summary>
        /// The component count
        /// </summary>
        public readonly int ComponentCount;

        /// <summary>
        /// The component 0 (eg. Y)
        /// </summary>
        public readonly Span<float> Component0;

        /// <summary>
        /// The component 1 (eg. Cb). In case of grayscale, it points to <see cref="Component0"/>.
        /// </summary>
        public readonly Span<float> Component1;

        /// <summary>
        /// The component 2 (eg. Cr). In case of grayscale, it points to <see cref="Component0"/>.
        /// </summary>
        public readonly Span<float> Component2;

        /// <summary>
        /// The component 4
        /// </summary>
        public readonly Span<float> Component3;

        /// <summary>
        /// Initializes a new instance of the <see cref="ComponentValues"/> struct.
        /// </summary>
        /// <param name="componentBuffers">List of component buffers.</param>
        /// <param name="row">Row to convert</param>
        public ComponentValues(IReadOnlyList<Buffer2D<float>> componentBuffers, int row)
        {
            DebugGuard.MustBeGreaterThan(componentBuffers.Count, 0, nameof(componentBuffers));

            this.ComponentCount = componentBuffers.Count;

            this.Component0 = componentBuffers[0].DangerousGetRowSpan(row);

            // In case of grayscale, Component1 and Component2 point to Component0 memory area
            this.Component1 = this.ComponentCount > 1 ? componentBuffers[1].DangerousGetRowSpan(row) : this.Component0;
            this.Component2 = this.ComponentCount > 2 ? componentBuffers[2].DangerousGetRowSpan(row) : this.Component0;
            this.Component3 = this.ComponentCount > 3 ? componentBuffers[3].DangerousGetRowSpan(row) : [];
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="ComponentValues"/> struct.
        /// </summary>
        /// <param name="processors">List of component color processors.</param>
        /// <param name="row">Row to convert</param>
        public ComponentValues(IReadOnlyList<Decoder.ComponentProcessor> processors, int row)
        {
            DebugGuard.MustBeGreaterThan(processors.Count, 0, nameof(processors));

            this.ComponentCount = processors.Count;

            this.Component0 = processors[0].GetColorBufferRowSpan(row);

            // In case of grayscale, Component1 and Component2 point to Component0 memory area
            this.Component1 = this.ComponentCount > 1 ? processors[1].GetColorBufferRowSpan(row) : this.Component0;
            this.Component2 = this.ComponentCount > 2 ? processors[2].GetColorBufferRowSpan(row) : this.Component0;
            this.Component3 = this.ComponentCount > 3 ? processors[3].GetColorBufferRowSpan(row) : [];
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="ComponentValues"/> struct.
        /// </summary>
        /// <param name="processors">List of component color processors.</param>
        /// <param name="row">Row to convert</param>
        public ComponentValues(IReadOnlyList<Encoder.ComponentProcessor> processors, int row)
        {
            DebugGuard.MustBeGreaterThan(processors.Count, 0, nameof(processors));

            this.ComponentCount = processors.Count;

            this.Component0 = processors[0].GetColorBufferRowSpan(row);

            // In case of grayscale, Component1 and Component2 point to Component0 memory area
            this.Component1 = this.ComponentCount > 1 ? processors[1].GetColorBufferRowSpan(row) : this.Component0;
            this.Component2 = this.ComponentCount > 2 ? processors[2].GetColorBufferRowSpan(row) : this.Component0;
            this.Component3 = this.ComponentCount > 3 ? processors[3].GetColorBufferRowSpan(row) : [];
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="ComponentValues"/> struct from explicitly supplied planar spans.
        /// </summary>
        /// <param name="componentCount">The number of populated component planes.</param>
        /// <param name="c0">The first component plane.</param>
        /// <param name="c1">The second component plane, if present.</param>
        /// <param name="c2">The third component plane, if present.</param>
        /// <param name="c3">The fourth component plane, if present.</param>
        internal ComponentValues(
            int componentCount,
            Span<float> c0,
            Span<float> c1,
            Span<float> c2,
            Span<float> c3)
        {
            this.ComponentCount = componentCount;
            this.Component0 = c0;
            this.Component1 = c1;
            this.Component2 = c2;
            this.Component3 = c3;
        }

        /// <summary>
        /// Creates a view over the same component planes for the requested sample range.
        /// </summary>
        /// <param name="start">The zero-based sample offset.</param>
        /// <param name="length">The number of samples in each returned plane.</param>
        /// <returns>The sliced component values.</returns>
        public ComponentValues Slice(int start, int length)
        {
            Span<float> c0 = this.Component0.Slice(start, length);
            Span<float> c1 = this.Component1.Length > 0 ? this.Component1.Slice(start, length) : [];
            Span<float> c2 = this.Component2.Length > 0 ? this.Component2.Slice(start, length) : [];
            Span<float> c3 = this.Component3.Length > 0 ? this.Component3.Slice(start, length) : [];

            return new ComponentValues(this.ComponentCount, c0, c1, c2, c3);
        }
    }
}
