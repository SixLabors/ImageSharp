// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.
#nullable disable

using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Memory;
using static SixLabors.ImageSharp.ColorProfiles.ColorProfileConverterExtensionsIcc;

namespace SixLabors.ImageSharp.Formats.Jpeg.Components;

internal abstract partial class JpegColorConverterBase
{
    /// <summary>
    /// The YCbCr converter of the same precision. The YccK models use it for their three chromatic planes.
    /// </summary>
    private JpegColorConverterBase yCbCrConverter;

    /// <summary>
    /// Converts planar JPEG samples in <paramref name="values"/> to RGB in place with the selected ICC transform.
    /// </summary>
    /// <param name="configuration">The configuration instance to use for the conversion.</param>
    /// <param name="values">The input/output as a stack-only <see cref="ComponentValues"/> struct.</param>
    /// <param name="transform">The ICC transform selected for the source profile.</param>
    public void ConvertToRgbInPlaceWithIcc(Configuration configuration, in ComponentValues values, IccTransform transform)
    {
        Span<float> c0 = values.Component0;
        Span<float> c1 = values.Component1;
        Span<float> c2 = values.Component2;
        int length = c0.Length;

        // Four-component JPEG models need room for an interleaved CMYK or YccK source. Every conversion
        // finishes with three packed RGB floats, which safely occupy the start of the same temporary buffer.
        bool hasFourthComponent = this.ColorSpace is JpegColorSpace.Ycck
            or JpegColorSpace.Cmyk
            or JpegColorSpace.TiffYccK
            or JpegColorSpace.TiffCmyk;
        int packedComponentCount = hasFourthComponent ? 4 : 3;

        using IMemoryOwner<float> memoryOwner = configuration.MemoryAllocator.Allocate<float>(length * packedComponentCount);
        Span<float> packed = memoryOwner.Memory.Span;

        if (this.ColorSpace == JpegColorSpace.Grayscale)
        {
            // The single luminance plane is the ICC source, so it is normalized in place. The temporary
            // buffer is still RGB-sized because the profile conversion expands each Y sample to three lanes.
            TensorPrimitives_.Multiply(c0, 1F / this.MaximumValue, c0);

            Span<Y> source = MemoryMarshal.Cast<float, Y>(c0);
            Span<Rgb> destination = MemoryMarshal.Cast<float, Rgb>(packed);
            transform.Convert<Y, Rgb>(source, destination, MemoryAllocator.Default);
            UnpackDeinterleave3(MemoryMarshal.Cast<float, Vector3>(packed)[..length], c0, c1, c2);
            return;
        }

        // RGB and YCbCr become packed RGB before the profile transform. CMYK models remain packed CMYK,
        // because their source profile describes that four-component space rather than an intermediate RGB space.
        bool profileSourceIsCmyk = false;

        switch (this.ColorSpace)
        {
            case JpegColorSpace.RGB:
                // JPEG RGB planes use the integer sample domain; ICC RGB values use normalized interleaved lanes.
                PackedNormalizeInterleave3(c0, c1, c2, packed, 1F / this.MaximumValue);
                break;

            case JpegColorSpace.YCbCr:
                // ICC profiles rarely expose YCbCr transforms. BT.601 therefore produces RGB in the profile's
                // source space first, and that packed RGB becomes the input to the profile transform below.
                PackedNormalizeInterleave3(c0, c1, c2, packed, 1F / this.MaximumValue);

                ColorProfileConverter yCbCrConverter = new();
                Span<YCbCr> yCbCr = MemoryMarshal.Cast<float, YCbCr>(packed);
                Span<Rgb> yCbCrDestination = MemoryMarshal.Cast<float, Rgb>(packed);
                yCbCrConverter.Convert<YCbCr, Rgb>(yCbCr, yCbCrDestination);
                break;

            case JpegColorSpace.Cmyk:
                // Adobe-style JPEG CMYK stores inverted samples, while ICC consumes conventional normalized CMYK.
                PackedInvertNormalizeInterleave4(c0, c1, c2, values.Component3, packed, this.MaximumValue);
                profileSourceIsCmyk = true;
                break;

            case JpegColorSpace.TiffCmyk:
                // TIFF JPEG CMYK is already non-inverted, so only normalization and interleaving are required.
                PackedNormalizeInterleave4(c0, c1, c2, values.Component3, packed, this.MaximumValue);
                profileSourceIsCmyk = true;
                break;

            case JpegColorSpace.Ycck:
            case JpegColorSpace.TiffYccK:
            {
                // The YCbCr matrix codes the three chromatic components only. K is a device component and keeps its value.
                // A conversion through RGB loses the CMYK separation of the image, because many CMYK values give one RGB value.
                // The profile then gets ink values that the image does not contain.
                // The planar YCbCr converter uses the integer chroma midpoint of the JPEG samples and changes the three lanes in place.
                this.yCbCrConverter ??= GetConverter(JpegColorSpace.YCbCr, this.Precision);
                this.yCbCrConverter.ConvertToRgbInPlace(in values);

                // The three lanes are now in the range of 0 to 1. Change K to 1 - (K / maximum),
                // so that one packer call with a maximum of 1 can interleave the four lanes.
                Span<float> c3 = values.Component3;
                TensorPrimitives_.Multiply(c3, -1F / this.MaximumValue, c3);
                TensorPrimitives_.Add(c3, 1F, c3);

                if (this.ColorSpace == JpegColorSpace.Ycck)
                {
                    // Adobe-style JPEG YccK stores the matrix of the CMY ink values and the complement of K.
                    PackedNormalizeInterleave4(c0, c1, c2, c3, packed, 1F);
                }
                else
                {
                    // TIFF JPEG YccK stores the matrix of the CMY complements and K.
                    // The inversion gives the CMY ink values and restores K.
                    PackedInvertNormalizeInterleave4(c0, c1, c2, c3, packed, 1F);
                }

                profileSourceIsCmyk = true;
                break;
            }
        }

        Span<Rgb> rgb = MemoryMarshal.Cast<float, Rgb>(packed)[..length];

        if (profileSourceIsCmyk)
        {
            // The destination aliases the first three floats of each four-float source item. The converter
            // supports this established in-place contraction, and the source span retains its original length.
            transform.Convert<Cmyk, Rgb>(MemoryMarshal.Cast<float, Cmyk>(packed), rgb, MemoryAllocator.Default);
        }
        else
        {
            transform.Convert<Rgb, Rgb>(rgb, rgb, MemoryAllocator.Default);
        }

        // Only the packed RGB prefix is meaningful after four-component conversion; scatter it back to the
        // decoder's three planar output buffers. The decoder does not read the fourth component after this conversion.
        UnpackDeinterleave3(MemoryMarshal.Cast<float, Vector3>(packed)[..length], c0, c1, c2);
    }
}
