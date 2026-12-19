// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Collections.Concurrent;
using System.Reflection;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Tests;

/// <summary>
/// Utility class to provide information about the test image & the test case for the test code,
/// and help managing IO.
/// </summary>
public class ImagingTestCaseUtility
{
    /// <summary>
    /// Maps each written output path to the display name of the test case that wrote it.
    /// </summary>
    private static readonly ConcurrentDictionary<string, string> OutputOwners = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Gets or sets the name of the TPixel in the owner <see cref="TestImageProvider{TPixel}"/>
    /// </summary>
    public string PixelTypeName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the name of the file which is provided by <see cref="TestImageProvider{TPixel}"/>
    /// Or a short string describing the image in the case of a non-file based image provider.
    /// </summary>
    public string SourceFileOrDescription { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the test group name.
    /// By default this is the name of the test class, but it's possible to change it.
    /// </summary>
    public string TestGroupName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the optional folder between the output root and the test group folder.
    /// </summary>
    public string OutputSubfolderName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the name of the test case (by default).
    /// </summary>
    public string TestName { get; set; } = string.Empty;

    private string GetTestOutputFileNameImpl(
        string extension,
        string details,
        bool appendPixelTypeToFileName,
        bool appendSourceFileOrDescription)
    {
        if (string.IsNullOrWhiteSpace(extension))
        {
            extension = null;
        }

        string fn = appendSourceFileOrDescription
            ? Path.GetFileNameWithoutExtension(this.SourceFileOrDescription)
            : string.Empty;

        if (string.IsNullOrWhiteSpace(extension))
        {
            extension = Path.GetExtension(this.SourceFileOrDescription);
        }

        if (string.IsNullOrWhiteSpace(extension))
        {
            extension = ".bmp";
        }

        extension = extension.ToLowerInvariant();

        if (extension[0] != '.')
        {
            extension = '.' + extension;
        }

        if (fn != string.Empty)
        {
            fn = '_' + fn;
        }

        string pixName = string.Empty;

        if (appendPixelTypeToFileName)
        {
            pixName = this.PixelTypeName;

            if (pixName != string.Empty)
            {
                pixName = '_' + pixName;
            }
        }

        details ??= string.Empty;
        if (details != string.Empty)
        {
            details = '_' + details;
        }

        return TestUtils.AsInvariantString($"{this.GetTestOutputDir()}{Path.DirectorySeparatorChar}{this.TestName}{pixName}{fn}{details}{extension}");
    }

    /// <summary>
    /// Gets the recommended file name for the output of the test
    /// </summary>
    /// <param name="extension">The required extension</param>
    /// <param name="testOutputDetails">The settings modifying the output path</param>
    /// <param name="appendPixelTypeToFileName">A boolean indicating whether to append the pixel type to output file name.</param>
    /// <param name="appendSourceFileOrDescription">A boolean indicating whether to append <see cref="ITestImageProvider.SourceFileOrDescription"/> to the test output file name.</param>
    /// <returns>The file test name</returns>
    public string GetTestOutputFileName(
        string extension = null,
        object testOutputDetails = null,
        bool appendPixelTypeToFileName = true,
        bool appendSourceFileOrDescription = true)
    {
        string detailsString = null;

        if (testOutputDetails is FormattableString fs)
        {
            detailsString = fs.AsInvariantString();
        }
        else if (testOutputDetails is string s)
        {
            detailsString = s;
        }
        else if (testOutputDetails != null)
        {
            Type type = testOutputDetails.GetType();
            TypeInfo info = type.GetTypeInfo();
            if (info.IsPrimitive || info.IsEnum || type == typeof(decimal))
            {
                detailsString = TestUtils.AsInvariantString($"{testOutputDetails}");
            }
            else
            {
                IEnumerable<PropertyInfo> properties = testOutputDetails.GetType().GetRuntimeProperties();

                detailsString = string.Join(
                    "_",
                    properties.ToDictionary(x => x.Name, x => x.GetValue(testOutputDetails))
                        .Select(x => TestUtils.AsInvariantString($"{x.Key}-{x.Value}")));
            }
        }

        return this.GetTestOutputFileNameImpl(
            extension,
            detailsString,
            appendPixelTypeToFileName,
            appendSourceFileOrDescription);
    }

    /// <summary>
    /// Encodes image by the format matching the required extension, then saves it to the recommended output file.
    /// </summary>
    /// <param name="image">The image instance.</param>
    /// <param name="extension">The requested extension.</param>
    /// <param name="encoder">Optional encoder.</param>
    /// <param name="testOutputDetails">Additional information to append to the test output file name.</param>
    /// <param name="appendPixelTypeToFileName">A value indicating whether to append the pixel type to the test output file name.</param>
    /// <param name="appendSourceFileOrDescription">A boolean indicating whether to append <see cref="ITestImageProvider.SourceFileOrDescription"/> to the test output file name.</param>
    /// <returns>The path to the saved image file.</returns>
    public string SaveTestOutputFile(
        Image image,
        string extension = null,
        IImageEncoder encoder = null,
        object testOutputDetails = null,
        bool appendPixelTypeToFileName = true,
        bool appendSourceFileOrDescription = true)
    {
        string path = this.GetTestOutputFileName(
            extension,
            testOutputDetails,
            appendPixelTypeToFileName,
            appendSourceFileOrDescription);

        encoder ??= TestEnvironment.GetReferenceEncoder(path);

        ClaimOutputPath(path);
        using (FileStream stream = File.Create(path))
        {
            image.Save(stream, encoder);
        }

        return path;
    }

    /// <summary>
    /// Gets one output file name for each selected frame. The files are in a folder. The folder path is the output file name
    /// for the same arguments and an empty extension, so the folder name ends with the extension of the source file, or with
    /// ".bmp" when the source has no extension. The enumeration makes the folder if it does not exist.
    /// </summary>
    /// <param name="frameCount">The frame count of the image.</param>
    /// <param name="extension">The file extension, without the dot.</param>
    /// <param name="testOutputDetails">The test parameters in the folder name.</param>
    /// <param name="appendPixelTypeToFileName">A value indicating whether the folder name contains the pixel type.</param>
    /// <param name="appendSourceFileOrDescription">A value indicating whether the folder name contains the provider source.</param>
    /// <param name="predicate">Selects the frames from the frame index and frame count, or <see langword="null"/> for all frames.</param>
    /// <returns>The frame index and the file name of each selected frame.</returns>
    public IEnumerable<(int Index, string FileName)> GetTestOutputFileNamesMultiFrame(
        int frameCount,
        string extension = null,
        object testOutputDetails = null,
        bool appendPixelTypeToFileName = true,
        bool appendSourceFileOrDescription = true,
        Func<int, int, bool> predicate = null)
    {
        string baseDir = this.GetTestOutputFileName(string.Empty, testOutputDetails, appendPixelTypeToFileName, appendSourceFileOrDescription);

        if (!Directory.Exists(baseDir))
        {
            Directory.CreateDirectory(baseDir);
        }

        for (int i = 0; i < frameCount; i++)
        {
            if (predicate != null && !predicate(i, frameCount))
            {
                continue;
            }

            yield return (i, $"{baseDir}/{i:D2}.{extension}");
        }
    }

    /// <summary>
    /// Saves each selected frame of the image to its own output file.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="image">The image.</param>
    /// <param name="extension">The file extension, without the dot.</param>
    /// <param name="encoder">The encoder, or <see langword="null"/> to select the test encoder for the extension.</param>
    /// <param name="testOutputDetails">The test parameters in the folder name.</param>
    /// <param name="appendPixelTypeToFileName">A value indicating whether the folder name contains the pixel type.</param>
    /// <param name="predicate">Selects the frames from the frame index and frame count, or <see langword="null"/> for all frames.</param>
    /// <returns>The frame index and the file name of each saved frame.</returns>
    public (int Index, string FileName)[] SaveTestOutputFileMultiFrame<TPixel>(
        Image<TPixel> image,
        string extension = "png",
        IImageEncoder encoder = null,
        object testOutputDetails = null,
        bool appendPixelTypeToFileName = true,
        Func<int, int, bool> predicate = null)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        encoder ??= TestEnvironment.GetReferenceEncoder($"foo.{extension}");

        (int Index, string FileName)[] files =
        [
            .. this.GetTestOutputFileNamesMultiFrame(
                image.Frames.Count,
                extension,
                testOutputDetails,
                appendPixelTypeToFileName,
                true,
                predicate)
        ];

        foreach ((int Index, string FileName) file in files)
        {
            using Image<TPixel> frameImage = image.Frames.CloneFrame(file.Index);
            string filePath = file.FileName;
            ClaimOutputPath(filePath);
            using FileStream stream = File.Create(filePath);
            frameImage.Save(stream, encoder);
        }

        return files;
    }

    /// <summary>
    /// Records the current test case as the owner of an output path.
    /// </summary>
    /// <remarks>
    /// Each test case must write its own output files. When two cases write the same path, the second write replaces
    /// the first output, and parallel cases can write the same file at the same time. The check fails on the second
    /// writer every time, so the collision shows in a serial run too.
    /// </remarks>
    /// <param name="path">The output path to write.</param>
    private static void ClaimOutputPath(string path)
    {
        string testCase = TestContext.Current.Test?.TestDisplayName ?? string.Empty;
        string owner = OutputOwners.GetOrAdd(Path.GetFullPath(path), testCase);

        if (owner != testCase)
        {
            Assert.Fail($"The test output '{path}' is also written by '{owner}'. Give each test case its own output name.");
        }
    }

    /// <summary>
    /// Gets the reference output file name that matches the test output file name for the same arguments.
    /// </summary>
    /// <param name="extension">The file extension.</param>
    /// <param name="testOutputDetails">The test parameters in the file name.</param>
    /// <param name="appendPixelTypeToFileName">A value indicating whether the file name contains the pixel type.</param>
    /// <param name="appendSourceFileOrDescription">A value indicating whether the file name contains the provider source.</param>
    /// <returns>The full path of the reference output file.</returns>
    internal string GetReferenceOutputFileName(
        string extension,
        object testOutputDetails,
        bool appendPixelTypeToFileName,
        bool appendSourceFileOrDescription)
        => TestEnvironment.GetReferenceOutputFileName(
            this.GetTestOutputFileName(extension, testOutputDetails, appendPixelTypeToFileName, appendSourceFileOrDescription));

    /// <summary>
    /// Sets the names that the output file names use.
    /// </summary>
    /// <param name="typeName">The test group name.</param>
    /// <param name="methodName">The test name.</param>
    /// <param name="outputSubfolderName">The optional output subfolder name.</param>
    internal void Init(string typeName, string methodName, string outputSubfolderName)
    {
        this.TestGroupName = typeName;
        this.TestName = methodName;
        this.OutputSubfolderName = outputSubfolderName;
    }

    /// <summary>
    /// Gets the output folder of the test group, and makes the folder if it does not exist.
    /// </summary>
    /// <returns>The full path of the output folder.</returns>
    internal string GetTestOutputDir()
    {
        string testGroupName = Path.GetFileNameWithoutExtension(this.TestGroupName);

        if (!string.IsNullOrEmpty(this.OutputSubfolderName))
        {
            testGroupName = Path.Combine(this.OutputSubfolderName, testGroupName);
        }

        return TestEnvironment.CreateOutputDirectory(testGroupName);
    }

    /// <summary>
    /// Changes the pixel in the root frame of the image in the same way as
    /// <see cref="ModifyPixel{TPixel}(ImageFrame{TPixel}, int, int, byte)"/>.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="img">The image.</param>
    /// <param name="x">The x coordinate of the pixel.</param>
    /// <param name="y">The y coordinate of the pixel.</param>
    /// <param name="perChannelChange">The change of each channel in 8-bit units.</param>
    public static void ModifyPixel<TPixel>(Image<TPixel> img, int x, int y, byte perChannelChange)
        where TPixel : unmanaged, IPixel<TPixel> => ModifyPixel(img.Frames.RootFrame, x, y, perChannelChange);

    /// <summary>
    /// Converts the pixel to <see cref="Rgba64"/> and changes each channel by the given amount in 8-bit units. A channel goes up
    /// when the result is not more than the maximum channel value, and goes down in the other case. When the amount is more
    /// than 127, a channel that goes down can wrap. The pixel format stores the result, so the stored change can be different:
    /// for example, a format without alpha drops the alpha change, and a format with fewer than 8 bits per channel rounds it.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="img">The frame.</param>
    /// <param name="x">The x coordinate of the pixel.</param>
    /// <param name="y">The y coordinate of the pixel.</param>
    /// <param name="perChannelChange">The change of each channel in 8-bit units.</param>
    public static void ModifyPixel<TPixel>(ImageFrame<TPixel> img, int x, int y, byte perChannelChange)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;
        Rgba64 rgbaPixel = operations.To<Rgba64>(img.Configuration, img[x, y]);

        // The channels are 16-bit. One 8-bit unit is 257 sixteen-bit units, so the change is exact for each 8-bit format.
        ushort change = (ushort)(perChannelChange * 257);
        rgbaPixel.R = Modify(rgbaPixel.R, change);
        rgbaPixel.G = Modify(rgbaPixel.G, change);
        rgbaPixel.B = Modify(rgbaPixel.B, change);
        rgbaPixel.A = Modify(rgbaPixel.A, change);

        img[x, y] = operations.From(img.Configuration, rgbaPixel);

        static ushort Modify(ushort value, ushort change)
            => value + change <= ushort.MaxValue ? (ushort)(value + change) : (ushort)(value - change);
    }
}
