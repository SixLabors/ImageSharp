// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.ColorProfiles.WorkingSpaces;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Tiff;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Convolution;
using SixLabors.ImageSharp.Processing.Processors.Dithering;
using SixLabors.ImageSharp.Processing.Processors.Quantization;
using SixLabors.ImageSharp.Processing.Processors.Transforms;
using SixLabors.ImageSharp.Tests.Memory.DiscontiguousBuffers;
using SixLabors.ImageSharp.Tests.TestDataIcc;
using SixLabors.ImageSharp.Tests.TestDataIcc.Conversion;
using SixLabors.ImageSharp.Tests.TestUtilities;
using Xunit.Sdk;

// xUnit discovers one test case for each theory data row only when it can serialize every value in the row.
// This registration covers the ImageSharp types that the theory data of this assembly uses.
// A registered base type or interface also covers the types that derive from it.
// xUnit does not support jagged arrays and does not accept array types here, so Array is registered for them.
[assembly: RegisterXunitSerializer(
    typeof(TestDataSerializer),
    typeof(Array),
    typeof(CieXyChromaticityCoordinates),
    typeof(CieXyz),
    typeof(DenseMatrix<float>),
    typeof(EdgeDetector2DKernel),
    typeof(EdgeDetectorCompassKernel),
    typeof(EdgeDetectorKernel),
    typeof(ExifTag),
    typeof(IccClut),
    typeof(IccColorantTableEntry),
    typeof(IccCurveSegment),
    typeof(IccLut),
    typeof(IccMultiProcessElement),
    typeof(IccNamedColor),
    typeof(IccOneDimensionalCurve),
    typeof(IccParametricCurve),
    typeof(IccPositionNumber),
    typeof(IccProfileDescription),
    typeof(IccProfileId),
    typeof(IccResponseCurve),
    typeof(IccResponseNumber),
    typeof(IccScreeningChannel),
    typeof(IccTagDataEntry),
    typeof(IccVersion),
    typeof(IColorProfile),
    typeof(IDither),
    typeof(IQuantizer),
    typeof(IResampler),
    typeof(Matrix4x4),
    typeof(PointF),
    typeof(Rgba32),
    typeof(RgbWorkingSpace),
    typeof(S4),
    typeof(S5),
    typeof(Size),
    typeof(TiffBitsPerSample),
    typeof(Vector2),
    typeof(Vector3),
    typeof(Vector4))]

namespace SixLabors.ImageSharp.Tests.TestUtilities;

/// <summary>
/// Serializes the ImageSharp values that theory data uses, so that xUnit discovers each data row as a separate test case.
/// </summary>
/// <remarks>
/// The serializer supports six kinds of value. It checks them in this order:
/// <list type="number">
/// <item>A known instance: the value of a static member of a known owner type. It is serialized as the member name.</item>
/// <item>A quantizer that has a constructor with one <see cref="QuantizerOptions"/> parameter. It is serialized as its type and options.</item>
/// <item>A <see cref="DenseMatrix{T}"/> of <see cref="float"/>. It is serialized as its size and the raw bytes of its data.</item>
/// <item>An array of unmanaged values. It is serialized as its element type and the raw bytes of all elements.</item>
/// <item>A jagged array of unmanaged values. It is serialized as its element type and the raw bytes of each inner array.</item>
/// <item>An unmanaged value. It is serialized as its runtime type and its raw bytes.</item>
/// </list>
/// Each kind gives an identical copy when xUnit deserializes it.
/// All reflection is done one time for each type, because xUnit calls this serializer for each value of each row.
/// </remarks>
internal sealed class TestDataSerializer : IXunitSerializer
{
    private const char Separator = '|';

    private const string KnownInstanceKind = "K";

    private const string QuantizerKind = "Q";

    private const string MatrixKind = "M";

    private const string UnmanagedArrayKind = "A";

    private const string JaggedArrayKind = "J";

    private const char ArraySeparator = ',';

    private const string UnmanagedKind = "U";

    // The owner types whose static members the test data uses.
    // Each key is "Owner.Member", for example "KnownDitherings.Atkinson".
    private static readonly Dictionary<string, object> KnownInstances = GetKnownInstances(
        typeof(ExifTag),
        typeof(IccConversionDataClut),
        typeof(IccConversionDataLut),
        typeof(IccConversionDataLutAB),
        typeof(IccConversionDataLutEntry),
        typeof(IccConversionDataMatrix),
        typeof(IccConversionDataTrc),
        typeof(IccTestDataArray),
        typeof(IccTestDataCurves),
        typeof(IccTestDataLut),
        typeof(IccTestDataMatrix),
        typeof(IccTestDataMultiProcessElements),
        typeof(IccTestDataNonPrimitives),
        typeof(IccTestDataPrimitives),
        typeof(IccTestDataTagDataEntry),
        typeof(KnownDitherings),
        typeof(KnownEdgeDetectorKernels),
        typeof(KnownResamplers),
        typeof(KnownRgbWorkingSpaces));

    // The reverse map of KnownInstances. The first member that returns a value gives its name.
    private static readonly Dictionary<object, string> KnownInstanceNames = GetKnownInstanceNames(KnownInstances);

    // Holds one codec for each runtime type, or null when the type is not unmanaged.
    private static readonly ConcurrentDictionary<Type, UnmanagedCodec> UnmanagedCodecs = new();

    private static readonly MethodInfo SerializeUnmanagedMethod =
        typeof(TestDataSerializer).GetMethod(nameof(SerializeUnmanaged), BindingFlags.NonPublic | BindingFlags.Static);

    private static readonly MethodInfo DeserializeUnmanagedMethod =
        typeof(TestDataSerializer).GetMethod(nameof(DeserializeUnmanaged), BindingFlags.NonPublic | BindingFlags.Static);

    private static readonly MethodInfo SerializeUnmanagedArrayMethod =
        typeof(TestDataSerializer).GetMethod(nameof(SerializeUnmanagedArray), BindingFlags.NonPublic | BindingFlags.Static);

    private static readonly MethodInfo DeserializeUnmanagedArrayMethod =
        typeof(TestDataSerializer).GetMethod(nameof(DeserializeUnmanagedArray), BindingFlags.NonPublic | BindingFlags.Static);

    /// <inheritdoc/>
    public bool IsSerializable(Type type, object value, out string failureReason)
    {
        bool serializable = IsSupported(value);
        failureReason = serializable ? null : $"The value '{value}' of type '{value.GetType()}' is not a supported test data value.";
        return serializable;
    }

    /// <inheritdoc/>
    public string Serialize(object value)
    {
        if (KnownInstanceNames.TryGetValue(value, out string name))
        {
            return KnownInstanceKind + Separator + name;
        }

        // xUnit gives the declared type to Deserialize, so the quantizer and unmanaged kinds store the runtime type.
        if (value is IQuantizer quantizer)
        {
            QuantizerOptions options = quantizer.Options;
            return string.Join(
                Separator,
                QuantizerKind,
                quantizer.GetType().AssemblyQualifiedName,
                options.Dither is null ? string.Empty : KnownInstanceNames[options.Dither],
                options.DitherScale.ToString("R", CultureInfo.InvariantCulture),
                options.MaxColors.ToString(CultureInfo.InvariantCulture),
                options.ColorMatchingMode.ToString(),
                options.TransparencyThreshold.ToString("R", CultureInfo.InvariantCulture),
                options.TransparentColorMode.ToString());
        }

        if (value is DenseMatrix<float> matrix)
        {
            return string.Join(
                Separator,
                MatrixKind,
                matrix.Columns.ToString(CultureInfo.InvariantCulture),
                matrix.Rows.ToString(CultureInfo.InvariantCulture),
                Convert.ToBase64String(MemoryMarshal.AsBytes(matrix.Span)));
        }

        Type type = value.GetType();
        if (type.IsArray)
        {
            // One string for the whole array is much smaller and faster than one string for each element.
            Type elementType = type.GetElementType();
            if (!elementType.IsArray)
            {
                return UnmanagedArrayKind + Separator + elementType.AssemblyQualifiedName + Separator + GetUnmanagedCodec(elementType).SerializeArray(value);
            }

            // A jagged array stores the inner arrays in order. The count is stored because an empty list has no separator.
            Type leafType = elementType.GetElementType();
            UnmanagedCodec codec = GetUnmanagedCodec(leafType);
            Array rows = (Array)value;
            return string.Join(
                Separator,
                JaggedArrayKind,
                leafType.AssemblyQualifiedName,
                rows.Length.ToString(CultureInfo.InvariantCulture),
                string.Join(ArraySeparator, rows.Cast<object>().Select(codec.SerializeArray)));
        }

        return UnmanagedKind + Separator + type.AssemblyQualifiedName + Separator + GetUnmanagedCodec(type).Serialize(value);
    }

    /// <inheritdoc/>
    public object Deserialize(Type type, string serializedValue)
    {
        string[] parts = serializedValue.Split(Separator);
        switch (parts[0])
        {
            case KnownInstanceKind:
                return KnownInstances[parts[1]];

            case QuantizerKind:
                QuantizerOptions options = new()
                {
                    Dither = parts[2].Length == 0 ? null : (IDither)KnownInstances[parts[2]],
                    DitherScale = float.Parse(parts[3], CultureInfo.InvariantCulture),
                    MaxColors = int.Parse(parts[4], CultureInfo.InvariantCulture),
                    ColorMatchingMode = Enum.Parse<ColorMatchingMode>(parts[5]),
                    TransparencyThreshold = float.Parse(parts[6], CultureInfo.InvariantCulture),
                    TransparentColorMode = Enum.Parse<TransparentColorMode>(parts[7])
                };

                return Activator.CreateInstance(Type.GetType(parts[1], true), options);

            case MatrixKind:
                float[] data = MemoryMarshal.Cast<byte, float>(Convert.FromBase64String(parts[3])).ToArray();
                return new DenseMatrix<float>(
                    int.Parse(parts[1], CultureInfo.InvariantCulture),
                    int.Parse(parts[2], CultureInfo.InvariantCulture),
                    data);

            case UnmanagedArrayKind:
                return GetUnmanagedCodec(Type.GetType(parts[1], true)).DeserializeArray(parts[2]);

            case JaggedArrayKind:
                Type leafType = Type.GetType(parts[1], true);
                UnmanagedCodec codec = GetUnmanagedCodec(leafType);
                int count = int.Parse(parts[2], CultureInfo.InvariantCulture);
                string[] rowValues = count == 0 ? [] : parts[3].Split(ArraySeparator);
                Array rows = Array.CreateInstance(leafType.MakeArrayType(), count);
                for (int i = 0; i < count; i++)
                {
                    rows.SetValue(codec.DeserializeArray(rowValues[i]), i);
                }

                return rows;

            default:
                return GetUnmanagedCodec(Type.GetType(parts[1], true)).Deserialize(parts[2]);
        }
    }

    /// <summary>
    /// Gets a value indicating whether this serializer can serialize the value.
    /// </summary>
    /// <param name="value">
    /// The value. xUnit gives the whole array, which can be a jagged array, when the array element type is registered.
    /// </param>
    /// <returns>
    /// <see langword="true"/> if the value, or each element of the array, is <see langword="null"/> or a supported value;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    private static bool IsSupported(object value)
        => value switch
        {
            null => true,

            // An array of unmanaged values is serialized as one block, so its elements need no check.
            Array array when array.Rank == 1 && GetUnmanagedCodec(array.GetType().GetElementType()) is not null => true,

            // A jagged array of unmanaged values is serialized as one block for each inner array.
            Array array when array.Rank == 1
                && array.GetType().GetElementType() is { IsArray: true } elementType
                && elementType.GetArrayRank() == 1
                && GetUnmanagedCodec(elementType.GetElementType()) is not null => true,

            // The elements of any other array must each be supported.
            Array array => array.Cast<object>().All(IsSupported),
            _ when KnownInstanceNames.ContainsKey(value) => true,

            // Only a quantizer that its options fully describe can be created again.
            IQuantizer quantizer => quantizer.GetType().GetConstructor([typeof(QuantizerOptions)]) is not null
                && (quantizer.Options.Dither is null || KnownInstanceNames.ContainsKey(quantizer.Options.Dither)),
            DenseMatrix<float> => true,
            _ => GetUnmanagedCodec(value.GetType()) is not null
        };

    /// <summary>
    /// Gets the values of the static properties and fields of the owner types.
    /// </summary>
    /// <param name="owners">The types that declare the known instances.</param>
    /// <returns>The values by "Owner.Member" name. Members that return <see langword="null"/> are not included.</returns>
    private static Dictionary<string, object> GetKnownInstances(params Type[] owners)
    {
        // Test data classes keep their shared values in private and internal fields too.
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly;
        Dictionary<string, object> instances = [];
        foreach (Type owner in owners)
        {
            foreach (PropertyInfo property in owner.GetProperties(flags))
            {
                AddKnownInstance(instances, owner, property.Name, property.GetValue(null));
            }

            // The backing fields of auto-properties have the same values as the properties.
            foreach (FieldInfo field in owner.GetFields(flags).Where(f => !f.IsDefined(typeof(CompilerGeneratedAttribute))))
            {
                AddKnownInstance(instances, owner, field.Name, field.GetValue(null));
            }
        }

        return instances;
    }

    /// <summary>
    /// Adds a known instance when it is not <see langword="null"/>.
    /// </summary>
    /// <param name="instances">The known instances by name.</param>
    /// <param name="owner">The type that declares the member.</param>
    /// <param name="memberName">The name of the member.</param>
    /// <param name="value">The value of the member.</param>
    private static void AddKnownInstance(Dictionary<string, object> instances, Type owner, string memberName, object value)
    {
        if (value is not null)
        {
            instances.Add(owner.Name + "." + memberName, value);
        }
    }

    /// <summary>
    /// Creates the reverse map of the known instances.
    /// </summary>
    /// <param name="instances">The known instances by name.</param>
    /// <returns>The names by known instance.</returns>
    private static Dictionary<object, string> GetKnownInstanceNames(Dictionary<string, object> instances)
    {
        Dictionary<object, string> names = new(KnownInstanceComparer.Instance);
        foreach (KeyValuePair<string, object> instance in instances)
        {
            // Some members return the same instance, for example IccTestDataLut.ClutVal8. The first name is kept.
            names.TryAdd(instance.Value, instance.Key);
        }

        return names;
    }

    /// <summary>
    /// Gets the cached codec for the type.
    /// </summary>
    /// <param name="type">The runtime type of the value.</param>
    /// <returns>The codec, or <see langword="null"/> if the type is not unmanaged.</returns>
    private static UnmanagedCodec GetUnmanagedCodec(Type type) => UnmanagedCodecs.GetOrAdd(type, CreateUnmanagedCodec);

    /// <summary>
    /// Creates the codec for the type. <see cref="GetUnmanagedCodec(Type)"/> caches the result for each type.
    /// </summary>
    /// <param name="type">The runtime type of the value.</param>
    /// <returns>The codec, or <see langword="null"/> if the type is not unmanaged.</returns>
    private static UnmanagedCodec CreateUnmanagedCodec(Type type)
    {
        if (!IsUnmanaged(type))
        {
            return null;
        }

        // The generic methods need T : unmanaged, which IsUnmanaged has checked.
        return new UnmanagedCodec(
            SerializeUnmanagedMethod.MakeGenericMethod(type).CreateDelegate<Func<object, string>>(),
            DeserializeUnmanagedMethod.MakeGenericMethod(type).CreateDelegate<Func<string, object>>(),
            SerializeUnmanagedArrayMethod.MakeGenericMethod(type).CreateDelegate<Func<object, string>>(),
            DeserializeUnmanagedArrayMethod.MakeGenericMethod(type).CreateDelegate<Func<string, object>>());
    }

    /// <summary>
    /// Gets a value indicating whether the type contains no references, so that its raw bytes are its complete value.
    /// </summary>
    /// <param name="type">The type to check.</param>
    /// <returns><see langword="true"/> if the type is unmanaged; otherwise, <see langword="false"/>.</returns>
    private static bool IsUnmanaged(Type type)
        => type.IsPrimitive
        || type.IsEnum
        || (type.IsValueType && type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).All(f => IsUnmanaged(f.FieldType)));

    /// <summary>
    /// Serializes the raw bytes of an unmanaged value as a Base64 string.
    /// </summary>
    /// <typeparam name="T">The runtime type of the value.</typeparam>
    /// <param name="value">The boxed value.</param>
    /// <returns>The Base64 string.</returns>
    private static string SerializeUnmanaged<T>(object value)
        where T : unmanaged
    {
        T typed = (T)value;
        return Convert.ToBase64String(MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in typed)));
    }

    /// <summary>
    /// Deserializes an unmanaged value from the Base64 string that <see cref="SerializeUnmanaged{T}(object)"/> returns.
    /// </summary>
    /// <typeparam name="T">The runtime type of the value.</typeparam>
    /// <param name="value">The Base64 string.</param>
    /// <returns>The boxed value.</returns>
    private static object DeserializeUnmanaged<T>(string value)
        where T : unmanaged
        => MemoryMarshal.Read<T>(Convert.FromBase64String(value));

    /// <summary>
    /// Serializes the raw bytes of all elements of an unmanaged array as a Base64 string.
    /// </summary>
    /// <typeparam name="T">The element type of the array.</typeparam>
    /// <param name="value">The array.</param>
    /// <returns>The Base64 string.</returns>
    private static string SerializeUnmanagedArray<T>(object value)
        where T : unmanaged
        => Convert.ToBase64String(MemoryMarshal.AsBytes<T>((T[])value));

    /// <summary>
    /// Deserializes an unmanaged array from the Base64 string that <see cref="SerializeUnmanagedArray{T}(object)"/> returns.
    /// </summary>
    /// <typeparam name="T">The element type of the array.</typeparam>
    /// <param name="value">The Base64 string.</param>
    /// <returns>The array.</returns>
    private static object DeserializeUnmanagedArray<T>(string value)
        where T : unmanaged
        => MemoryMarshal.Cast<byte, T>(Convert.FromBase64String(value)).ToArray();

    /// <summary>
    /// Holds the serialize and deserialize delegates of one unmanaged type and of arrays of that type.
    /// </summary>
    private sealed class UnmanagedCodec
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="UnmanagedCodec"/> class.
        /// </summary>
        /// <param name="serialize">Serializes a boxed value to a Base64 string.</param>
        /// <param name="deserialize">Deserializes a boxed value from a Base64 string.</param>
        /// <param name="serializeArray">Serializes an array to a Base64 string.</param>
        /// <param name="deserializeArray">Deserializes an array from a Base64 string.</param>
        public UnmanagedCodec(
            Func<object, string> serialize,
            Func<string, object> deserialize,
            Func<object, string> serializeArray,
            Func<string, object> deserializeArray)
        {
            this.Serialize = serialize;
            this.Deserialize = deserialize;
            this.SerializeArray = serializeArray;
            this.DeserializeArray = deserializeArray;
        }

        /// <summary>
        /// Gets the delegate that serializes a boxed value to a Base64 string.
        /// </summary>
        public Func<object, string> Serialize { get; }

        /// <summary>
        /// Gets the delegate that deserializes a boxed value from a Base64 string.
        /// </summary>
        public Func<string, object> Deserialize { get; }

        /// <summary>
        /// Gets the delegate that serializes an array to a Base64 string.
        /// </summary>
        public Func<object, string> SerializeArray { get; }

        /// <summary>
        /// Gets the delegate that deserializes an array from a Base64 string.
        /// </summary>
        public Func<string, object> DeserializeArray { get; }
    }

    /// <summary>
    /// Compares known instances with the equality of their type. Theory data can hold a new copy of a known instance,
    /// for example a boxed struct or an <see cref="ExifTag"/> that a property creates on each call.
    /// The runtime types must also match, because the equality of some types ignores the generic type argument.
    /// </summary>
    private sealed class KnownInstanceComparer : IEqualityComparer<object>
    {
        /// <summary>
        /// Gets the shared instance.
        /// </summary>
        public static KnownInstanceComparer Instance { get; } = new();

        /// <inheritdoc/>
        public new bool Equals(object x, object y)
            => ReferenceEquals(x, y) || (x.GetType() == y.GetType() && x.Equals(y));

        /// <inheritdoc/>
        public int GetHashCode(object obj) => obj.GetHashCode();
    }
}
