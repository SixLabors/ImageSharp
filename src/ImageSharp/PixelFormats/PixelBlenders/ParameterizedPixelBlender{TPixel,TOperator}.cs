// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp.PixelFormats.PixelBlenders;

/// <summary>
/// Blends pixels using a parameterized color blending and alpha composition operator.
/// </summary>
/// <typeparam name="TPixel">The destination pixel format.</typeparam>
/// <typeparam name="TOperator">The parameterized color blending and alpha composition operator.</typeparam>
internal sealed class ParameterizedPixelBlender<TPixel, TOperator> : PixelBlender<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
    where TOperator : struct, IParameterizedPixelBlenderOperator
{
    // This type connects pixel conversion to shared vector blending for operators carrying per-instance parameters.
    // PixelOperations owns format-specific conversion and bulk optimizations. Pixel formats own rounding and layout.
    private readonly TOperator op;

    /// <summary>
    /// Initializes a new instance of the <see cref="ParameterizedPixelBlender{TPixel, TOperator}"/> class.
    /// </summary>
    /// <param name="op">The parameterized operator supplying the blend equations.</param>
    public ParameterizedPixelBlender(TOperator op) => this.op = op;

    /// <inheritdoc />
    public override TPixel Blend(TPixel background, TPixel source, float amount)
    {
        // The operator type uniquely determines the alpha representation, so the JIT folds the static branch away.
        Vector4 backgroundVector = this.ToBlendVector4(background);
        Vector4 sourceVector = this.ToBlendVector4(source);

        Vector4 result = this.op.Invoke(backgroundVector, sourceVector, ColorNumerics.ClampToFinite(amount, 0, 1F));

        return TOperator.IsAssociatedAlpha
            ? TPixel.FromAssociatedScaledVector4(result)
            : TPixel.FromUnassociatedScaledVector4(result);
    }

    /// <inheritdoc />
    protected sealed override void ToBlendVector4<TPixelSource>(
        Configuration configuration,
        ReadOnlySpan<TPixelSource> source,
        Span<Vector4> destination)
    {
        // The input format's PixelOperations owns conversion and bulk optimizations, including cross-format overrides.
        if (TOperator.IsAssociatedAlpha)
        {
            PixelOperations<TPixelSource>.Instance.ToAssociatedScaledVector4(configuration, source, destination);
        }
        else
        {
            PixelOperations<TPixelSource>.Instance.ToUnassociatedScaledVector4(configuration, source, destination);
        }
    }

    /// <inheritdoc />
    protected sealed override Vector4 ToBlendVector4(TPixel source)
        => TOperator.IsAssociatedAlpha
            ? source.ToAssociatedScaledVector4()
            : source.ToUnassociatedScaledVector4();

    /// <inheritdoc />
    protected sealed override void FromBlendVector4(
        Configuration configuration,
        Span<Vector4> source,
        Span<TPixel> destination)
    {
        // Destination PixelOperations owns conversion, range limits, and alpha handling; pixel formats own rounding and layout.
        if (TOperator.IsAssociatedAlpha)
        {
            PixelOperations<TPixel>.Instance.FromAssociatedScaledVector4Destructive(configuration, source, destination);
        }
        else
        {
            PixelOperations<TPixel>.Instance.FromUnassociatedScaledVector4Destructive(configuration, source, destination);
        }
    }

    /// <inheritdoc />
    protected sealed override void BlendFunction(
        Span<Vector4> destination,
        ReadOnlySpan<Vector4> background,
        ReadOnlySpan<Vector4> source,
        float amount)
    {
        int scalarStart = 0;
        amount = ColorNumerics.ClampToFinite(amount, 0, 1F);

        ref Vector4 destinationRef = ref MemoryMarshal.GetReference(destination);
        ref Vector4 backgroundRef = ref MemoryMarshal.GetReference(background);
        ref Vector4 sourceRef = ref MemoryMarshal.GetReference(source);

        if (Vector512.IsHardwareAccelerated && destination.Length >= 4)
        {
            // Four contiguous [R, G, B, A] pixels fill each 512-bit register.
            ref Vector512<float> destinationBase = ref Unsafe.As<Vector4, Vector512<float>>(ref destinationRef);
            ref Vector512<float> backgroundBase = ref Unsafe.As<Vector4, Vector512<float>>(ref backgroundRef);
            ref Vector512<float> sourceBase = ref Unsafe.As<Vector4, Vector512<float>>(ref sourceRef);
            int vectorCount = destination.Length / 4;
            Vector512<float> amountVector = Vector512.Create(amount);

            for (nuint i = 0; i < (uint)vectorCount; i++)
            {
                Unsafe.Add(ref destinationBase, i) = this.op.Invoke(
                    Unsafe.Add(ref backgroundBase, i),
                    Unsafe.Add(ref sourceBase, i),
                    amountVector);
            }

            scalarStart = vectorCount * 4;
        }
        else if (Vector256.IsHardwareAccelerated && destination.Length >= 2)
        {
            // Two contiguous [R, G, B, A] pixels fill each 256-bit register.
            ref Vector256<float> destinationBase = ref Unsafe.As<Vector4, Vector256<float>>(ref destinationRef);
            ref Vector256<float> backgroundBase = ref Unsafe.As<Vector4, Vector256<float>>(ref backgroundRef);
            ref Vector256<float> sourceBase = ref Unsafe.As<Vector4, Vector256<float>>(ref sourceRef);
            int vectorCount = destination.Length / 2;
            Vector256<float> amountVector = Vector256.Create(amount);

            for (nuint i = 0; i < (uint)vectorCount; i++)
            {
                Unsafe.Add(ref destinationBase, i) = this.op.Invoke(
                    Unsafe.Add(ref backgroundBase, i),
                    Unsafe.Add(ref sourceBase, i),
                    amountVector);
            }

            scalarStart = vectorCount * 2;
        }

        // Scalar Vector4 handles the tail (0..3 pixels after AVX-512, 0..1 after AVX2) and non-SIMD targets.
        for (int i = scalarStart; i < destination.Length; i++)
        {
            Unsafe.Add(ref destinationRef, (uint)i) = this.op.Invoke(
                Unsafe.Add(ref backgroundRef, (uint)i),
                Unsafe.Add(ref sourceRef, (uint)i),
                amount);
        }
    }

    /// <inheritdoc />
    protected sealed override void BlendFunction(
        Span<Vector4> destination,
        ReadOnlySpan<Vector4> background,
        Vector4 source,
        float amount)
    {
        int scalarStart = 0;
        amount = ColorNumerics.ClampToFinite(amount, 0, 1F);

        ref Vector4 destinationRef = ref MemoryMarshal.GetReference(destination);
        ref Vector4 backgroundRef = ref MemoryMarshal.GetReference(background);

        if (Vector512.IsHardwareAccelerated && destination.Length >= 4)
        {
            // Repeat the constant source pixel four times across a 512-bit register.
            ref Vector512<float> destinationBase = ref Unsafe.As<Vector4, Vector512<float>>(ref destinationRef);
            ref Vector512<float> backgroundBase = ref Unsafe.As<Vector4, Vector512<float>>(ref backgroundRef);
            int vectorCount = destination.Length / 4;
            Vector512<float> sourceVector = PixelBlenders.CreateVector512(source);
            Vector512<float> amountVector = Vector512.Create(amount);

            for (nuint i = 0; i < (uint)vectorCount; i++)
            {
                Unsafe.Add(ref destinationBase, i) = this.op.Invoke(
                    Unsafe.Add(ref backgroundBase, i),
                    sourceVector,
                    amountVector);
            }

            scalarStart = vectorCount * 4;
        }
        else if (Vector256.IsHardwareAccelerated && destination.Length >= 2)
        {
            // Repeat the constant source pixel twice across a 256-bit register.
            ref Vector256<float> destinationBase = ref Unsafe.As<Vector4, Vector256<float>>(ref destinationRef);
            ref Vector256<float> backgroundBase = ref Unsafe.As<Vector4, Vector256<float>>(ref backgroundRef);
            int vectorCount = destination.Length / 2;
            Vector256<float> sourceVector = PixelBlenders.CreateVector256(source);
            Vector256<float> amountVector = Vector256.Create(amount);

            for (nuint i = 0; i < (uint)vectorCount; i++)
            {
                Unsafe.Add(ref destinationBase, i) = this.op.Invoke(
                    Unsafe.Add(ref backgroundBase, i),
                    sourceVector,
                    amountVector);
            }

            scalarStart = vectorCount * 2;
        }

        for (int i = scalarStart; i < destination.Length; i++)
        {
            Unsafe.Add(ref destinationRef, (uint)i) = this.op.Invoke(
                Unsafe.Add(ref backgroundRef, (uint)i),
                source,
                amount);
        }
    }

    /// <inheritdoc />
    protected sealed override void BlendFunction(
        Span<Vector4> destination,
        ReadOnlySpan<Vector4> background,
        ReadOnlySpan<Vector4> source,
        ReadOnlySpan<float> amount)
    {
        int scalarStart = 0;

        ref Vector4 destinationRef = ref MemoryMarshal.GetReference(destination);
        ref Vector4 backgroundRef = ref MemoryMarshal.GetReference(background);
        ref Vector4 sourceRef = ref MemoryMarshal.GetReference(source);
        ref float amountRef = ref MemoryMarshal.GetReference(amount);

        if (Vector512.IsHardwareAccelerated && destination.Length >= 4)
        {
            ref Vector512<float> destinationBase = ref Unsafe.As<Vector4, Vector512<float>>(ref destinationRef);
            ref Vector512<float> backgroundBase = ref Unsafe.As<Vector4, Vector512<float>>(ref backgroundRef);
            ref Vector512<float> sourceBase = ref Unsafe.As<Vector4, Vector512<float>>(ref sourceRef);
            int vectorCount = destination.Length / 4;

            for (nuint i = 0; i < (uint)vectorCount; i++)
            {
                Vector512<float> amountVector = PixelBlenders.CreateClampedVector512(ref Unsafe.Add(ref amountRef, i * 4));
                Unsafe.Add(ref destinationBase, i) = this.op.Invoke(
                    Unsafe.Add(ref backgroundBase, i),
                    Unsafe.Add(ref sourceBase, i),
                    amountVector);
            }

            scalarStart = vectorCount * 4;
        }
        else if (Vector256.IsHardwareAccelerated && destination.Length >= 2)
        {
            ref Vector256<float> destinationBase = ref Unsafe.As<Vector4, Vector256<float>>(ref destinationRef);
            ref Vector256<float> backgroundBase = ref Unsafe.As<Vector4, Vector256<float>>(ref backgroundRef);
            ref Vector256<float> sourceBase = ref Unsafe.As<Vector4, Vector256<float>>(ref sourceRef);
            int vectorCount = destination.Length / 2;

            for (nuint i = 0; i < (uint)vectorCount; i++)
            {
                Vector256<float> amountVector = PixelBlenders.CreateClampedVector256(ref Unsafe.Add(ref amountRef, i * 2));
                Unsafe.Add(ref destinationBase, i) = this.op.Invoke(
                    Unsafe.Add(ref backgroundBase, i),
                    Unsafe.Add(ref sourceBase, i),
                    amountVector);
            }

            scalarStart = vectorCount * 2;
        }

        for (int i = scalarStart; i < destination.Length; i++)
        {
            Unsafe.Add(ref destinationRef, (uint)i) = this.op.Invoke(
                Unsafe.Add(ref backgroundRef, (uint)i),
                Unsafe.Add(ref sourceRef, (uint)i),
                ColorNumerics.ClampToFinite(Unsafe.Add(ref amountRef, (uint)i), 0, 1F));
        }
    }

    /// <inheritdoc />
    protected sealed override void BlendFunction(
        Span<Vector4> destination,
        ReadOnlySpan<Vector4> background,
        Vector4 source,
        ReadOnlySpan<float> amount)
    {
        int scalarStart = 0;

        ref Vector4 destinationRef = ref MemoryMarshal.GetReference(destination);
        ref Vector4 backgroundRef = ref MemoryMarshal.GetReference(background);
        ref float amountRef = ref MemoryMarshal.GetReference(amount);

        if (Vector512.IsHardwareAccelerated && destination.Length >= 4)
        {
            ref Vector512<float> destinationBase = ref Unsafe.As<Vector4, Vector512<float>>(ref destinationRef);
            ref Vector512<float> backgroundBase = ref Unsafe.As<Vector4, Vector512<float>>(ref backgroundRef);
            int vectorCount = destination.Length / 4;
            Vector512<float> sourceVector = PixelBlenders.CreateVector512(source);

            for (nuint i = 0; i < (uint)vectorCount; i++)
            {
                Vector512<float> amountVector = PixelBlenders.CreateClampedVector512(ref Unsafe.Add(ref amountRef, i * 4));
                Unsafe.Add(ref destinationBase, i) = this.op.Invoke(
                    Unsafe.Add(ref backgroundBase, i),
                    sourceVector,
                    amountVector);
            }

            scalarStart = vectorCount * 4;
        }
        else if (Vector256.IsHardwareAccelerated && destination.Length >= 2)
        {
            ref Vector256<float> destinationBase = ref Unsafe.As<Vector4, Vector256<float>>(ref destinationRef);
            ref Vector256<float> backgroundBase = ref Unsafe.As<Vector4, Vector256<float>>(ref backgroundRef);
            int vectorCount = destination.Length / 2;
            Vector256<float> sourceVector = PixelBlenders.CreateVector256(source);

            for (nuint i = 0; i < (uint)vectorCount; i++)
            {
                Vector256<float> amountVector = PixelBlenders.CreateClampedVector256(ref Unsafe.Add(ref amountRef, i * 2));
                Unsafe.Add(ref destinationBase, i) = this.op.Invoke(
                    Unsafe.Add(ref backgroundBase, i),
                    sourceVector,
                    amountVector);
            }

            scalarStart = vectorCount * 2;
        }

        for (int i = scalarStart; i < destination.Length; i++)
        {
            Unsafe.Add(ref destinationRef, (uint)i) = this.op.Invoke(
                Unsafe.Add(ref backgroundRef, (uint)i),
                source,
                ColorNumerics.ClampToFinite(Unsafe.Add(ref amountRef, (uint)i), 0, 1F));
        }
    }

    /// <inheritdoc />
    protected sealed override void BlendWithCoverageFunction(
        Span<Vector4> destination,
        ReadOnlySpan<Vector4> background,
        ReadOnlySpan<Vector4> source,
        float amount,
        ReadOnlySpan<float> coverage)
    {
        this.BlendFunction(destination, background, source, amount);
        ApplyCoverage(destination, background, coverage);
    }

    /// <inheritdoc />
    protected sealed override void BlendWithCoverageFunction(
        Span<Vector4> destination,
        ReadOnlySpan<Vector4> background,
        Vector4 source,
        float amount,
        ReadOnlySpan<float> coverage)
    {
        this.BlendFunction(destination, background, source, amount);
        ApplyCoverage(destination, background, coverage);
    }

    /// <inheritdoc />
    protected sealed override void BlendWithCoverageFunction(
        Span<Vector4> destination,
        ReadOnlySpan<Vector4> background,
        ReadOnlySpan<Vector4> source,
        ReadOnlySpan<float> amount,
        ReadOnlySpan<float> coverage)
    {
        this.BlendFunction(destination, background, source, amount);
        ApplyCoverage(destination, background, coverage);
    }

    /// <inheritdoc />
    protected sealed override void BlendWithCoverageFunction(
        Span<Vector4> destination,
        ReadOnlySpan<Vector4> background,
        Vector4 source,
        ReadOnlySpan<float> amount,
        ReadOnlySpan<float> coverage)
    {
        this.BlendFunction(destination, background, source, amount);
        ApplyCoverage(destination, background, coverage);
    }

    /// <summary>
    /// Mixes <paramref name="destination"/> with <paramref name="background"/> using per-pixel <paramref name="coverage"/>
    /// in the alpha representation declared by <typeparamref name="TOperator"/>.
    /// </summary>
    /// <param name="destination">The composed row, updated in place.</param>
    /// <param name="background">The original background row.</param>
    /// <param name="coverage">Per-pixel coverage values in <c>[0, 1]</c>.</param>
    private static void ApplyCoverage(
        Span<Vector4> destination,
        ReadOnlySpan<Vector4> background,
        ReadOnlySpan<float> coverage)
    {
        int scalarStart = 0;

        ref Vector4 destinationRef = ref MemoryMarshal.GetReference(destination);
        ref Vector4 backgroundRef = ref MemoryMarshal.GetReference(background);
        ref float coverageRef = ref MemoryMarshal.GetReference(coverage);

        if (Vector512.IsHardwareAccelerated && destination.Length >= 4)
        {
            ref Vector512<float> destinationBase = ref Unsafe.As<Vector4, Vector512<float>>(ref destinationRef);
            ref Vector512<float> backgroundBase = ref Unsafe.As<Vector4, Vector512<float>>(ref backgroundRef);
            int vectorCount = destination.Length / 4;

            for (nuint i = 0; i < (uint)vectorCount; i++)
            {
                Vector512<float> coverageVector = PixelBlenders.CreateClampedVector512(ref Unsafe.Add(ref coverageRef, i * 4));
                ref Vector512<float> backgroundVector = ref Unsafe.Add(ref backgroundBase, i);
                ref Vector512<float> blendedVector = ref Unsafe.Add(ref destinationBase, i);

                blendedVector = TOperator.IsAssociatedAlpha
                    ? AssociatedAlphaPorterDuffFunctions.BlendWithCoverage(backgroundVector, blendedVector, coverageVector)
                    : PorterDuffFunctions.BlendWithCoverage(backgroundVector, blendedVector, coverageVector);
            }

            scalarStart = vectorCount * 4;
        }
        else if (Vector256.IsHardwareAccelerated && destination.Length >= 2)
        {
            ref Vector256<float> destinationBase = ref Unsafe.As<Vector4, Vector256<float>>(ref destinationRef);
            ref Vector256<float> backgroundBase = ref Unsafe.As<Vector4, Vector256<float>>(ref backgroundRef);
            int vectorCount = destination.Length / 2;

            for (nuint i = 0; i < (uint)vectorCount; i++)
            {
                Vector256<float> coverageVector = PixelBlenders.CreateClampedVector256(ref Unsafe.Add(ref coverageRef, i * 2));
                ref Vector256<float> backgroundVector = ref Unsafe.Add(ref backgroundBase, i);
                ref Vector256<float> blendedVector = ref Unsafe.Add(ref destinationBase, i);

                blendedVector = TOperator.IsAssociatedAlpha
                    ? AssociatedAlphaPorterDuffFunctions.BlendWithCoverage(backgroundVector, blendedVector, coverageVector)
                    : PorterDuffFunctions.BlendWithCoverage(backgroundVector, blendedVector, coverageVector);
            }

            scalarStart = vectorCount * 2;
        }

        for (int i = scalarStart; i < destination.Length; i++)
        {
            float clampedCoverage = ColorNumerics.ClampToFinite(Unsafe.Add(ref coverageRef, (uint)i), 0, 1F);
            Vector4 backgroundPixel = Unsafe.Add(ref backgroundRef, (uint)i);
            ref Vector4 blendedPixel = ref Unsafe.Add(ref destinationRef, (uint)i);

            blendedPixel = TOperator.IsAssociatedAlpha
                ? AssociatedAlphaPorterDuffFunctions.BlendWithCoverage(backgroundPixel, blendedPixel, clampedCoverage)
                : PorterDuffFunctions.BlendWithCoverage(backgroundPixel, blendedPixel, clampedCoverage);
        }
    }
}
