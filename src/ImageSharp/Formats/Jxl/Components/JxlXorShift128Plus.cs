// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Jxl.Components;

/// <summary>
/// The xorshift128+ generator of the libjxl encoder, with its fixed seed. The sample selections of the encoder use it.
/// </summary>
/// <remarks>
/// <para>
/// The generator is a mutable struct. Pass it by reference, so each call advances the one state of the caller.
/// </para>
/// <para>
/// The runtime has no xorshift128+ generator. <see cref="Random"/> uses other algorithms, so it cannot give the sequence that libjxl
/// gives. The encoder needs that exact sequence to select the same samples as libjxl.
/// </para>
/// </remarks>
internal partial struct JxlXorShift128Plus
{
    /// <summary>
    /// The first state word of the seed.
    /// </summary>
    private const ulong Seed0 = 0x94D049BB133111EBUL;

    /// <summary>
    /// The second state word of the seed, before the increment.
    /// </summary>
    private const ulong Seed1 = 0xBF58476D1CE4E5B9UL;

    /// <summary>
    /// The first state word.
    /// </summary>
    private ulong state0;

    /// <summary>
    /// The second state word.
    /// </summary>
    private ulong state1;

    /// <summary>
    /// Initializes a new instance of the <see cref="JxlXorShift128Plus"/> struct with the fixed seed.
    /// </summary>
    /// <param name="increment">The value that the generator adds to the second seed word. libjxl gives each stream its own sequence with it.</param>
    public JxlXorShift128Plus(ulong increment)
    {
        this.state0 = Seed0;
        this.state1 = Seed1 + increment;
    }

    /// <summary>
    /// Gets the next value and advances the state.
    /// </summary>
    /// <returns>The sum of the two state words before the step.</returns>
    public ulong Next() => StepOperator.Invoke(ref this.state0, ref this.state1);
}
