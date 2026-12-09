// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Reflection;
using System.Runtime.InteropServices;

namespace SixLabors.ImageSharp.Tests;

public static partial class TestEnvironment
{
    private const string ImageSharpSolutionFileName = "ImageSharp.slnx";

    private const string InputImagesRelativePath = @"tests\Images\Input";

    private const string ActualOutputDirectoryRelativePath = @"tests\Images\ActualOutput";

    private const string ReferenceOutputDirectoryRelativePath = @"tests\Images\External\ReferenceOutput";

    private const string ToolsDirectoryRelativePath = @"tests\Images\External\tools";

    private static readonly Lazy<string> SolutionDirectoryFullPathLazy = new(GetSolutionDirectoryFullPathImpl);

    // ReSharper disable once InconsistentNaming

    /// <summary>
    /// Gets a value indicating whether test execution runs on CI.
    /// </summary>
#if ENV_CI
    internal static bool RunsOnCI => true;
#else
    internal static bool RunsOnCI => false;
#endif

    /// <summary>
    /// Gets a value indicating whether test execution is running with code coverage testing enabled.
    /// </summary>
#if ENV_CODECOV
    internal static bool RunsWithCodeCoverage => true;
#else
    internal static bool RunsWithCodeCoverage => false;
#endif

    internal static string SolutionDirectoryFullPath => SolutionDirectoryFullPathLazy.Value;

    private static readonly FileInfo TestAssemblyFile = new(typeof(TestEnvironment).GetTypeInfo().Assembly.Location);

    private static string GetSolutionDirectoryFullPathImpl()
    {
        DirectoryInfo directory = TestAssemblyFile.Directory;

        while (!directory.EnumerateFiles(ImageSharpSolutionFileName).Any())
        {
            try
            {
                directory = directory.Parent;
            }
            catch (Exception ex)
            {
                throw new DirectoryNotFoundException(
                    $"Unable to find ImageSharp solution directory from {TestAssemblyFile} because of {ex.GetType().Name}!",
                    ex);
            }

            if (directory == null)
            {
                throw new DirectoryNotFoundException($"Unable to find ImageSharp solution directory from {TestAssemblyFile}!");
            }
        }

        return directory.FullName;
    }

    private static string GetFullPath(string relativePath) =>
        Path.Combine(SolutionDirectoryFullPath, relativePath)
        .Replace('\\', Path.DirectorySeparatorChar);

    /// <summary>
    /// Gets the correct full path to the Input Images directory.
    /// </summary>
    internal static string InputImagesDirectoryFullPath => GetFullPath(InputImagesRelativePath);

    /// <summary>
    /// Gets the correct full path to the Actual Output directory. (To be written to by the test cases.)
    /// </summary>
    internal static string ActualOutputDirectoryFullPath => GetFullPath(ActualOutputDirectoryRelativePath);

    /// <summary>
    /// Gets the correct full path to the Expected Output directory. (To compare the test results to.)
    /// </summary>
    internal static string ReferenceOutputDirectoryFullPath => GetFullPath(ReferenceOutputDirectoryRelativePath);

    internal static string ToolsDirectoryFullPath => GetFullPath(ToolsDirectoryRelativePath);

    internal static string GetReferenceOutputFileName(string actualOutputFileName) =>
        actualOutputFileName.Replace("ActualOutput", @"External\ReferenceOutput").Replace('\\', Path.DirectorySeparatorChar);

    internal static bool IsLinux => RuntimeInformation.IsOSPlatform(OSPlatform.Linux);

    internal static bool IsMacOS => RuntimeInformation.IsOSPlatform(OSPlatform.OSX);

    internal static bool IsWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

    internal static Architecture OSArchitecture => RuntimeInformation.OSArchitecture;

    internal static Architecture ProcessArchitecture => RuntimeInformation.ProcessArchitecture;

    /// <summary>
    /// A dummy operation to enforce the execution of the static constructor.
    /// </summary>
    internal static void EnsureSharedInitializersDone()
    {
    }

    /// <summary>
    /// Creates the image output directory.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <param name="pathParts">The path parts.</param>
    /// <returns>
    /// The <see cref="string"/>.
    /// </returns>
    internal static string CreateOutputDirectory(string path, params string[] pathParts)
    {
        path = Path.Combine(ActualOutputDirectoryFullPath, path);

        if (pathParts != null && pathParts.Length > 0)
        {
            path = Path.Combine([path, .. pathParts]);
        }

        if (!Directory.Exists(path))
        {
            Directory.CreateDirectory(path);
        }

        return path;
    }
}
