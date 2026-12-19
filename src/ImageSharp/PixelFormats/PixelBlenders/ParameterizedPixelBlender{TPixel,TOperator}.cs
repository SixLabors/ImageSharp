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
    // The coefficients belong to this blender. Use the same operator for one pixel,
    // complete SIMD groups and the final pixels of a row.
    private readonly TOperator op;

    /// <summary>
    /// Initializes a new instance of the <see cref="ParameterizedPixelBlender{TPixel, TOperator}"/> class.
    /// </summary>
    /// <param name="op">The parameterized operator supplying the blend equations.</param>
    public ParameterizedPixelBlender(TOperator op) => this.op = op;

    /// <inheritdoc />
    protected override bool IsAssociatedAlpha => TOperator.IsAssociatedAlpha;

    /// <inheritdoc />
    public override TPixel Blend(Configuration configuration, TPixel background, TPixel source, float amount)
    {
        // Both inputs and the result must use the same transfer curve and alpha representation.
        bool compand = configuration.Compand;
        PixelVectorRepresentation representation = this.BlendRepresentation;
        PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;
        Vector4 back = operations.ToVector4Core(configuration, background, representation, compand);
        Vector4 front = operations.ToVector4Core(configuration, source, representation, compand);
        Vector4 result = this.op.Invoke(back, front, ColorNumerics.ClampToFinite(amount, 0F, 1F));
        return operations.FromVector4Core(configuration, result, representation, compand);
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

        if (PixelBlenders.UseVector512 && destination.Length >= 4)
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
        else if (PixelBlenders.UseVector256 && destination.Length >= 2)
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

        // Each full register holds four or two pixels. Process any remaining pixels
        // with the same operator. Without SIMD, scalarStart stays at zero.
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

        if (PixelBlenders.UseVector512 && destination.Length >= 4)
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
        else if (PixelBlenders.UseVector256 && destination.Length >= 2)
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

        // The vector references advance by a register. The weight reference advances by
        // one float per pixel. Only complete groups can use the wider references.
        if (PixelBlenders.UseVector512 && destination.Length >= 4)
        {
            ref Vector512<float> destinationBase = ref Unsafe.As<Vector4, Vector512<float>>(ref destinationRef);
            ref Vector512<float> backgroundBase = ref Unsafe.As<Vector4, Vector512<float>>(ref backgroundRef);
            ref Vector512<float> sourceBase = ref Unsafe.As<Vector4, Vector512<float>>(ref sourceRef);
            int vectorCount = destination.Length / 4;

            for (nuint i = 0; i < (uint)vectorCount; i++)
            {
                // Four weights correspond to four pixels. Repeat each weight in the
                // four RGBA lanes of its pixel before the operator applies the coefficients.
                Vector512<float> amountVector = PixelBlenders.CreateClampedVector512(ref Unsafe.Add(ref amountRef, i * 4));
                Unsafe.Add(ref destinationBase, i) = this.op.Invoke(
                    Unsafe.Add(ref backgroundBase, i),
                    Unsafe.Add(ref sourceBase, i),
                    amountVector);
            }

            scalarStart = vectorCount * 4;
        }
        else if (PixelBlenders.UseVector256 && destination.Length >= 2)
        {
            ref Vector256<float> destinationBase = ref Unsafe.As<Vector4, Vector256<float>>(ref destinationRef);
            ref Vector256<float> backgroundBase = ref Unsafe.As<Vector4, Vector256<float>>(ref backgroundRef);
            ref Vector256<float> sourceBase = ref Unsafe.As<Vector4, Vector256<float>>(ref sourceRef);
            int vectorCount = destination.Length / 2;

            for (nuint i = 0; i < (uint)vectorCount; i++)
            {
                // The first weight applies to lanes 0 to 3 and the second to lanes 4 to 7.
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

        if (PixelBlenders.UseVector512 && destination.Length >= 4)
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
        else if (PixelBlenders.UseVector256 && destination.Length >= 2)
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
}
