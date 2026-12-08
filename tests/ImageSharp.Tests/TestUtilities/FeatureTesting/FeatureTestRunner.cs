// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Diagnostics;
using System.Globalization;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using Microsoft.DotNet.RemoteExecutor;
using Xunit.Sdk;

namespace SixLabors.ImageSharp.Tests.TestUtilities;

/// <summary>
/// Allows the testing against specific feature sets.
/// </summary>
public static class FeatureTestRunner
{
    private static readonly char[] SplitChars = [',', ' '];

    /// <summary>
    /// Allows the deserialization of parameters passed to the feature test.
    /// <remark>
    /// <para>
    /// This is required because <see cref="RemoteExecutor"/> does not allow
    /// marshalling of fields so we cannot pass a wrapped <see cref="Action{T}"/>
    /// allowing automatic deserialization.
    /// </para>
    /// </remark>
    /// </summary>
    /// <typeparam name="T">The type to deserialize to.</typeparam>
    /// <param name="value">The string value to deserialize.</param>
    /// <returns>The <see cref="T"/> value.</returns>
    public static T DeserializeForXunit<T>(string value)
        where T : IXunitSerializable
        => BasicSerializer.Deserialize<T>(value);

    /// <summary>
    /// Allows the deserialization of types implementing <see cref="IConvertible"/>
    /// passed to the feature test.
    /// </summary>
    /// <typeparam name="T">The type of object to deserialize.</typeparam>
    /// <param name="value">The string value to deserialize.</param>
    /// <returns>The <typeparamref name="T"/> value.</returns>
    public static T Deserialize<T>(string value)
        where T : IConvertible
        => (T)Convert.ChangeType(value, typeof(T), CultureInfo.InvariantCulture);

    /// <summary>
    /// Runs the given test <paramref name="action"/> once for each of the given <paramref name="intrinsics"/> features.
    /// </summary>
    /// <param name="action">The test action to run.</param>
    /// <param name="intrinsics">The intrinsics features.</param>
    public static void RunWithHwIntrinsicsFeature(
        Action action,
        HwIntrinsics intrinsics)
        => Run(
            intrinsics,
            _ => action(),
            (_, options) => RemoteExecutor.Invoke(action, options));

    /// <summary>
    /// Runs the given test <paramref name="action"/> once for each of the given <paramref name="intrinsics"/> features.
    /// </summary>
    /// <param name="action">
    /// The test action to run.
    /// The parameter passed will be a string representing the currently testing <see cref="HwIntrinsics"/>.</param>
    /// <param name="intrinsics">The intrinsics features.</param>
    public static void RunWithHwIntrinsicsFeature(
        Action<string> action,
        HwIntrinsics intrinsics)
        => Run(
            intrinsics,
            action,
            (intrinsic, options) => RemoteExecutor.Invoke(action, intrinsic, options));

    /// <summary>
    /// Runs the given test <paramref name="action"/> once for each of the given <paramref name="intrinsics"/> features.
    /// </summary>
    /// <typeparam name="T">The type of argument.</typeparam>
    /// <param name="action">The test action to run.</param>
    /// <param name="intrinsics">The intrinsics features.</param>
    /// <param name="serializable">The value to pass as a parameter to the test action.</param>
    public static void RunWithHwIntrinsicsFeature<T>(
        Action<string> action,
        HwIntrinsics intrinsics,
        T serializable)
        where T : IXunitSerializable
    {
        string value = BasicSerializer.Serialize(serializable);
        Run(
            intrinsics,
            _ => action(value),
            (_, options) => RemoteExecutor.Invoke(action, value, options));
    }

    /// <summary>
    /// Runs the given test <paramref name="action"/> once for each of the given <paramref name="intrinsics"/> features.
    /// </summary>
    /// <typeparam name="T">The type of argument.</typeparam>
    /// <param name="action">
    /// The test action to run.
    /// The second parameter passed will be a string representing the currently testing <see cref="HwIntrinsics"/>.</param>
    /// <param name="intrinsics">The intrinsics features.</param>
    /// <param name="serializable">The value to pass as a parameter to the test action.</param>
    public static void RunWithHwIntrinsicsFeature<T>(
        Action<string, string> action,
        HwIntrinsics intrinsics,
        T serializable)
        where T : IXunitSerializable
    {
        string value = BasicSerializer.Serialize(serializable);
        Run(
            intrinsics,
            intrinsic => action(value, intrinsic),
            (intrinsic, options) => RemoteExecutor.Invoke(action, value, intrinsic, options));
    }

    /// <summary>
    /// Runs the given test <paramref name="action"/> once for each of the given <paramref name="intrinsics"/> features.
    /// </summary>
    /// <typeparam name="T">The type of argument.</typeparam>
    /// <typeparam name="T2">The addition type of argument.</typeparam>
    /// <param name="action">The test action to run.</param>
    /// <param name="intrinsics">The intrinsics features.</param>
    /// <param name="arg1">The value to pass as a parameter to the test action.</param>
    /// <param name="arg2">The second value to pass as a parameter to the test action.</param>
    public static void RunWithHwIntrinsicsFeature<T, T2>(
        Action<string, string> action,
        HwIntrinsics intrinsics,
        T arg1,
        T2 arg2)
        where T : IXunitSerializable
        where T2 : IXunitSerializable
    {
        string value1 = BasicSerializer.Serialize(arg1);
        string value2 = BasicSerializer.Serialize(arg2);
        Run(
            intrinsics,
            _ => action(value1, value2),
            (_, options) => RemoteExecutor.Invoke(action, value1, value2, options));
    }

    /// <summary>
    /// Runs the given test <paramref name="action"/> once for each of the given <paramref name="intrinsics"/> features.
    /// </summary>
    /// <typeparam name="T">The type of argument.</typeparam>
    /// <param name="action">The test action to run.</param>
    /// <param name="intrinsics">The intrinsics features.</param>
    /// <param name="arg1">The value to pass as a parameter to the test action.</param>
    /// <param name="arg2">The second value to pass as a parameter to the test action.</param>
    public static void RunWithHwIntrinsicsFeature<T>(
        Action<string, string> action,
        HwIntrinsics intrinsics,
        T arg1,
        string arg2)
        where T : IXunitSerializable
    {
        string value1 = BasicSerializer.Serialize(arg1);
        Run(
            intrinsics,
            _ => action(value1, arg2),
            (_, options) => RemoteExecutor.Invoke(action, value1, arg2, options));
    }

    /// <summary>
    /// Runs the given test <paramref name="action"/> once for each of the given <paramref name="intrinsics"/> features.
    /// </summary>
    /// <typeparam name="T">The type of argument.</typeparam>
    /// <param name="action">The test action to run.</param>
    /// <param name="serializable">The value to pass as a parameter to the test action.</param>
    /// <param name="intrinsics">The intrinsics features.</param>
    public static void RunWithHwIntrinsicsFeature<T>(
        Action<string> action,
        T serializable,
        HwIntrinsics intrinsics)
        where T : IConvertible
    {
        string value = serializable.ToString();
        Run(
            intrinsics,
            _ => action(value),
            (_, options) => RemoteExecutor.Invoke(action, value, options));
    }

    /// <summary>
    /// Runs the given test <paramref name="action"/> once for each of the given <paramref name="intrinsics"/> features.
    /// </summary>
    /// <typeparam name="T">The type of argument.</typeparam>
    /// <param name="action">The test action to run.</param>
    /// <param name="arg0">The value to pass as a parameter #0 to the test action.</param>
    /// <param name="arg1">The value to pass as a parameter #1 to the test action.</param>
    /// <param name="intrinsics">The intrinsics features.</param>
    public static void RunWithHwIntrinsicsFeature<T>(
        Action<string, string> action,
        T arg0,
        T arg1,
        HwIntrinsics intrinsics)
        where T : IConvertible
    {
        string value0 = arg0.ToString();
        string value1 = arg1.ToString();
        Run(
            intrinsics,
            _ => action(value0, value1),
            (_, options) => RemoteExecutor.Invoke(action, value0, value1, options));
    }

    /// <summary>
    /// Gets the runtime switch name of each requested feature.
    /// </summary>
    /// <param name="intrinsics">The requested features.</param>
    /// <returns>
    /// The <c>DOTNET_</c> switch name of each feature that the current runtime can disable, or
    /// <see cref="HwIntrinsics.AllowAll"/> for a run with the default features.
    /// </returns>
    public static Dictionary<HwIntrinsics, string> ToFeatureKeyValueCollection(this HwIntrinsics intrinsics)
    {
        // Translate each requested flag into the name of its DOTNET_ runtime switch.
        Dictionary<HwIntrinsics, string> features = [];
        foreach (string intrinsic in intrinsics.ToString("G").Split(SplitChars, StringSplitOptions.RemoveEmptyEntries))
        {
            HwIntrinsics key = Enum.Parse<HwIntrinsics>(intrinsic);
            switch (intrinsic)
            {
                case nameof(HwIntrinsics.AllowAll):

                    // Not a runtime switch. Run uses this key to run the action in this process.
                    features.Add(key, nameof(HwIntrinsics.AllowAll));
                    break;
#if NET10_0_OR_GREATER
                case nameof(HwIntrinsics.DisableAVX512F):

                    // .NET 10 groups AVX512F, BW, CD, DQ, and VL under EnableAVX512; EnableAVX512F has no effect.
                    // https://github.com/dotnet/runtime/blob/v10.0.12/src/coreclr/inc/clrconfigvalues.h
                    features.Add(key, "EnableAVX512");
                    break;
#endif
#if NET11_0_OR_GREATER
                case nameof(HwIntrinsics.DisableSSE42):

                    // SSE3 through SSE4.2 and POPCNT are x86-64-v2 baseline in .NET 11+ and the
                    // switch is inert, so skip it entirely rather than spawn a child that tests nothing.
                    // https://learn.microsoft.com/en-us/dotnet/core/compatibility/jit/11/minimum-hardware-requirements
                    break;
#endif
                default:
                    features.Add(key, intrinsic.Replace("Disable", "Enable"));
                    break;
            }
        }

        return features;
    }

    /// <summary>
    /// Runs one test action for each runnable feature of <paramref name="intrinsics"/>.
    /// </summary>
    /// <param name="intrinsics">The intrinsics features.</param>
    /// <param name="runInProcess">Runs the test action in this process. The parameter is the name of the current feature.</param>
    /// <param name="runInChild">
    /// Starts the test action in a child process with the given options. The first parameter is the name of the current feature.
    /// The delegate must pass the original static test method to <see cref="RemoteExecutor"/>, because the child process
    /// finds the method by its name.
    /// </param>
    private static void Run(
        HwIntrinsics intrinsics,
        Action<string> runInProcess,
        Func<string, RemoteInvokeOptions, RemoteInvokeHandle> runInChild)
    {
        if (!RemoteExecutor.IsSupported)
        {
            return;
        }

        foreach (KeyValuePair<HwIntrinsics, string> intrinsic in intrinsics.ToRunnableFeatureKeyValueCollection())
        {
            string name = intrinsic.Key.ToString();
            if (intrinsic.Key == HwIntrinsics.AllowAll)
            {
                // The default features need no runtime switch, so a child process adds cost and no coverage.
                runInProcess(name);
                continue;
            }

            ProcessStartInfo processStartInfo = new();
            processStartInfo.Environment[$"DOTNET_{intrinsic.Value}"] = "0";
            runInChild(name, new RemoteInvokeOptions { StartInfo = processStartInfo }).Dispose();
        }
    }

    /// <summary>
    /// Gets the feature runs that change the code paths on the current processor.
    /// </summary>
    /// <param name="intrinsics">The requested features.</param>
    /// <returns>The runtime switch of each run, or <see cref="HwIntrinsics.AllowAll"/> for a run in this process.</returns>
    /// <remarks>
    /// A switch that disables an instruction set the processor does not have has no effect. The child process then runs the same
    /// code as <see cref="HwIntrinsics.AllowAll"/>. For example, the x86 switches have no effect on Arm64. Run that code once in this
    /// process instead of starting a child process for each such switch.
    /// </remarks>
    private static Dictionary<HwIntrinsics, string> ToRunnableFeatureKeyValueCollection(this HwIntrinsics intrinsics)
    {
        Dictionary<HwIntrinsics, string> runs = [];
        foreach (KeyValuePair<HwIntrinsics, string> feature in intrinsics.ToFeatureKeyValueCollection())
        {
            if (IsSupportedByProcessor(feature.Key))
            {
                runs.TryAdd(feature.Key, feature.Value);
            }
            else
            {
                runs.TryAdd(HwIntrinsics.AllowAll, nameof(HwIntrinsics.AllowAll));
            }
        }

        return runs;
    }

    /// <summary>
    /// Gets a value indicating whether the processor has the instruction set that a disable switch turns off.
    /// </summary>
    /// <param name="intrinsic">One requested feature.</param>
    /// <returns>
    /// <see langword="false"/> when the switch has no effect on this processor; otherwise, <see langword="true"/>.
    /// Switches without a single matching instruction set return <see langword="true"/>, so they always run.
    /// </returns>
    private static bool IsSupportedByProcessor(HwIntrinsics intrinsic) => intrinsic switch
    {
        HwIntrinsics.DisableSSE42 => Sse42.IsSupported,
        HwIntrinsics.DisableAVX => Avx.IsSupported,
        HwIntrinsics.DisableAVX2 => Avx2.IsSupported,
        HwIntrinsics.DisableAVX512F => Avx512F.IsSupported,
        HwIntrinsics.DisableAES => System.Runtime.Intrinsics.X86.Aes.IsSupported,
        HwIntrinsics.DisableArm64Aes => System.Runtime.Intrinsics.Arm.Aes.IsSupported,
        HwIntrinsics.DisableArm64Crc32 => Crc32.IsSupported,
        HwIntrinsics.DisableArm64Dp => Dp.IsSupported,
        HwIntrinsics.DisableArm64Rdm => Rdm.IsSupported,
        HwIntrinsics.DisableArm64Sha1 => Sha1.IsSupported,
        HwIntrinsics.DisableArm64Sha256 => Sha256.IsSupported,
        _ => true
    };
}

/// <summary>
/// See <see href="https://github.com/dotnet/runtime/blob/58601ba7da092fe82bb71d087d30df95472968b6/src/coreclr/jit/jitconfigvalues.h#L315"/>
/// </summary>
[Flags]
#pragma warning disable RCS1135 // Declare enum member with zero value (when enum has FlagsAttribute).
public enum HwIntrinsics : long
#pragma warning restore RCS1135 // Declare enum member with zero value (when enum has FlagsAttribute).
{
    // Use flags so we can pass multiple values without using params.
    // Don't base on 0 or use inverse for All as that doesn't translate to string values.
    DisableHWIntrinsic = 1L << 0,
    DisableSSE42 = 1L << 1,
    DisableAVX = 1L << 2,
    DisableAVX2 = 1L << 3,
    DisableAVX512F = 1L << 4,
    DisableAVX512v2 = 1L << 5,
    DisableAVX512v3 = 1L << 6,
    DisableAVX10v1 = 1L << 7,
    DisableAVX10v2 = 1L << 8,
    DisableAPX = 1L << 9,
    DisableAES = 1L << 10,
    DisableAVX512VP2INTERSECT = 1L << 11,
    DisableAVXIFMA = 1L << 12,
    DisableAVXVNNI = 1L << 13,
    DisableAVXVNNIINT = 1L << 14,
    DisableGFNI = 1L << 15,
    DisableSHA = 1L << 16,
    DisableVAES = 1L << 17,
    DisableWAITPKG = 1L << 18,
    DisableX86Serialize = 1 << 19,

    // Arm64
    DisableArm64Aes = 1L << 20,
    DisableArm64Atomics = 1L << 21,
    DisableArm64Crc32 = 1L << 22,
    DisableArm64Dczva = 1L << 23,
    DisableArm64Dp = 1L << 24,
    DisableArm64Rdm = 1L << 25,
    DisableArm64Sha1 = 1L << 26,
    DisableArm64Sha256 = 1L << 27,
    DisableArm64Sve = 1L << 28,
    DisableArm64Sve2 = 1L << 29,

    // RISC-V64
    DisableRiscV64Zba = 1L << 30,
    DisableRiscV64Zbb = 1L << 31,
    AllowAll = 1L << 32,
}
