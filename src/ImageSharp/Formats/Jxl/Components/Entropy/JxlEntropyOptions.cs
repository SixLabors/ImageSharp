// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;

/// <summary>
/// The choices of the entropy encoder for one entropy-coded stream: the clustering of the context histograms, the hybrid integer
/// configuration, the copy search, the ANS distribution search and the code type.
/// </summary>
/// <remarks>
/// The factories give the choices that libjxl makes for each stream type at each effort. libjxl numbers its speed tiers from 9 at
/// effort 1 down to 0 at effort 10, so a condition on the tier is a condition on the effort here.
/// </remarks>
internal readonly struct JxlEntropyOptions
{
    /// <summary>
    /// Initializes a new instance of the <see cref="JxlEntropyOptions"/> struct.
    /// </summary>
    /// <param name="clustering">The clustering of the context histograms.</param>
    /// <param name="hybridUintMethod">The search for the hybrid integer configuration of each cluster.</param>
    /// <param name="lz77Method">The search for copies.</param>
    /// <param name="ansHistogramStrategy">The search for the stored ANS distribution of each cluster.</param>
    /// <param name="forcePrefixCodes">Whether the stream always uses prefix codes.</param>
    public JxlEntropyOptions(
        JxlClustering clustering,
        JxlHybridUintMethod hybridUintMethod,
        JxlLz77Method lz77Method,
        JxlAnsHistogramStrategy ansHistogramStrategy,
        bool forcePrefixCodes)
    {
        this.Clustering = clustering;
        this.HybridUintMethod = hybridUintMethod;
        this.Lz77Method = lz77Method;
        this.AnsHistogramStrategy = ansHistogramStrategy;
        this.ForcePrefixCodes = forcePrefixCodes;
    }

    /// <summary>
    /// Gets the clustering of the context histograms.
    /// </summary>
    public JxlClustering Clustering { get; }

    /// <summary>
    /// Gets the search for the hybrid integer configuration of each cluster.
    /// </summary>
    public JxlHybridUintMethod HybridUintMethod { get; }

    /// <summary>
    /// Gets the search for copies.
    /// </summary>
    public JxlLz77Method Lz77Method { get; }

    /// <summary>
    /// Gets the search for the stored ANS distribution of each cluster.
    /// </summary>
    public JxlAnsHistogramStrategy AnsHistogramStrategy { get; }

    /// <summary>
    /// Gets a value indicating whether the stream always uses prefix codes. Otherwise the stream uses ANS when it has 100 or more tokens,
    /// the clustering is not <see cref="JxlClustering.Fastest"/>, and a context has more than one symbol.
    /// </summary>
    public bool ForcePrefixCodes { get; }

    /// <summary>
    /// Gets the choices for the MA tree stream and the modular sample streams, as libjxl makes them for modular streams.
    /// </summary>
    /// <param name="effort">The encoding effort, from 1 to 10.</param>
    /// <param name="zeroPredictor">
    /// Whether the samples use the zero predictor. Then the residuals are the samples, so libjxl searches copies at a lower effort.
    /// </param>
    /// <param name="modularMode">
    /// Whether the streams belong to a modular frame. The modular streams of a VarDCT frame get no run copies and no hybrid integer
    /// search below effort 8, and the zero predictor does not change their copy search.
    /// </param>
    /// <param name="extraDcPrecision">
    /// Whether the VarDCT DC streams use an extra DC precision bit. Then efforts 1 to 7 also search two hybrid integer configurations,
    /// because the finer DC residuals need a better configuration.
    /// </param>
    /// <returns>The options.</returns>
    public static JxlEntropyOptions ForModular(int effort, bool zeroPredictor, bool modularMode, bool extraDcPrecision)
    {
        JxlClustering clustering = JxlClustering.Best;
        JxlHybridUintMethod hybridUintMethod = JxlHybridUintMethod.Best;
        JxlAnsHistogramStrategy ansHistogramStrategy = JxlAnsHistogramStrategy.Precise;
        JxlLz77Method lz77Method;
        if (effort <= 7)
        {
            // Effort 1 uses the fastest distribution search. In a modular frame, efforts 5 to 7 search run copies and two hybrid integer
            // configurations. A VarDCT frame with the extra DC precision searches the two configurations at every effort up to 7.
            clustering = JxlClustering.Fast;
            ansHistogramStrategy = effort == 1 ? JxlAnsHistogramStrategy.Fast : JxlAnsHistogramStrategy.Approximate;
            lz77Method = modularMode && effort >= 5 ? JxlLz77Method.Rle : JxlLz77Method.None;
            hybridUintMethod = extraDcPrecision || (modularMode && effort >= 5) ? JxlHybridUintMethod.Fast : JxlHybridUintMethod.None;
        }
        else
        {
            lz77Method = effort >= 9 ? JxlLz77Method.Optimal : JxlLz77Method.Greedy;
        }

        if (zeroPredictor && modularMode)
        {
            lz77Method = effort <= 3 ? JxlLz77Method.None
                : effort <= 5 ? JxlLz77Method.Rle
                : effort <= 8 ? JxlLz77Method.Greedy
                : JxlLz77Method.Optimal;
        }

        return new JxlEntropyOptions(clustering, hybridUintMethod, lz77Method, ansHistogramStrategy, false);
    }

    /// <summary>
    /// Gets the choices for the VarDCT AC coefficient stream, as libjxl makes them for the AC histograms.
    /// </summary>
    /// <param name="effort">The encoding effort, from 1 to 10.</param>
    /// <returns>The options.</returns>
    public static JxlEntropyOptions ForAc(int effort)
    {
        // Efforts 1 and 2 use at most 4 clusters, so they use prefix codes. Copies are searched only at efforts 9 and 10.
        JxlClustering clustering = effort <= 2 ? JxlClustering.Fastest : effort <= 8 ? JxlClustering.Fast : JxlClustering.Best;
        JxlHybridUintMethod hybridUintMethod = effort <= 8 ? JxlHybridUintMethod.None : JxlHybridUintMethod.Best;
        JxlAnsHistogramStrategy ansHistogramStrategy = effort <= 7 ? JxlAnsHistogramStrategy.Approximate : JxlAnsHistogramStrategy.Precise;
        JxlLz77Method lz77Method = effort <= 8 ? JxlLz77Method.None : JxlLz77Method.Rle;
        return new JxlEntropyOptions(clustering, hybridUintMethod, lz77Method, ansHistogramStrategy, false);
    }

    /// <summary>
    /// Gets the libjxl default histogram parameters, which libjxl uses at every effort: the best clustering, the best hybrid integer
    /// search, run copies and the precise distribution search. The coefficient order stream of a VarDCT pass and the patch dictionary
    /// use them.
    /// </summary>
    /// <returns>The options.</returns>
    public static JxlEntropyOptions ForDefaultHistograms()
        => new(JxlClustering.Best, JxlHybridUintMethod.Best, JxlLz77Method.Rle, JxlAnsHistogramStrategy.Precise, false);

    /// <summary>
    /// Gets the choices for the stream of an entropy-coded context map, as libjxl makes them at every effort. The stream of a context
    /// map with 2 or fewer entries has no copies, because the format allows copies only in a larger context map (ISO/IEC 18181-1).
    /// </summary>
    /// <param name="entryCount">The number of entries of the context map.</param>
    /// <returns>The options.</returns>
    public static JxlEntropyOptions ForContextMap(int entryCount)
    {
        JxlLz77Method lz77Method = entryCount > 2 ? JxlLz77Method.Rle : JxlLz77Method.None;
        return new JxlEntropyOptions(JxlClustering.Best, JxlHybridUintMethod.ContextMap, lz77Method, JxlAnsHistogramStrategy.Precise, false);
    }

    /// <summary>
    /// Gets the choices for the ICC profile stream, as libjxl makes them at every effort: prefix codes, and the optimal copy search for a
    /// profile stream of fewer than 16384 bytes, else the greedy copy search.
    /// </summary>
    /// <param name="length">The number of bytes of the profile stream.</param>
    /// <returns>The options.</returns>
    public static JxlEntropyOptions ForIcc(int length)
    {
        JxlLz77Method lz77Method = length < 16384 ? JxlLz77Method.Optimal : JxlLz77Method.Greedy;
        return new JxlEntropyOptions(JxlClustering.Best, JxlHybridUintMethod.Best, lz77Method, JxlAnsHistogramStrategy.Precise, true);
    }
}
