// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Formats.Heif.Av1.Transform;

namespace SixLabors.ImageSharp.Formats.Heif.Av1.Pipeline;

/// <content>
/// Provides residual-energy models and ordered pruning for inter transform types.
/// </content>
internal static partial class Av1IntraSuperblockEncoder
{
    /// <summary>
    /// Gets the hidden layer weights of the 4x4 transform type model of the horizontal axis.
    /// Each hidden node has one row of input feature weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType4x4HorizontalWeights0 =>
    [
        -1.64947F, -1.54497F, -1.62832F, -0.17774F, -2.89498F, -0.72498F, 0.72036F, 0.17996F,
        1.20000F, -0.27654F, 0.77396F, 1.21684F, -1.75909F, -0.51272F, -1.25923F, 0.35005F,
        -0.04257F, -0.23389F, -0.41841F, -0.08229F, 0.09503F, 2.73144F, -0.16875F, -0.23482F,
        0.02194F, -0.26427F, 0.28049F, 0.21260F, 1.35792F, 0.27733F, 0.88660F, -0.68304F
    ];

    /// <summary>
    /// Gets the hidden layer biases of the 4x4 transform type model of the horizontal axis.
    /// Each hidden node has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType4x4HorizontalBias0 =>
    [
        1.38742F, 0.59540F, -1.37622F, 1.92114F, 0.00000F, -0.38998F, -0.32726F, -0.15650F
    ];

    /// <summary>
    /// Gets the output weights of the 4x4 transform type model of the horizontal axis.
    /// Each of the four one-dimensional transform scores has one row of hidden node weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType4x4HorizontalWeights1 =>
    [
        1.65254F, 1.00915F, -0.89318F, -2.05142F, -0.23235F, 0.96781F, -0.37145F, -0.21056F,
        1.13891F, 0.38675F, 0.87739F, -1.42697F, 0.48015F, 0.61883F, -0.03979F, 0.11487F,
        0.48042F, 0.45200F, -0.23242F, 0.75166F, 0.55458F, 0.39452F, -0.35285F, 1.59120F,
        -1.49221F, -0.48349F, -0.64692F, 1.49297F, -0.26782F, -0.65416F, -0.10648F, 0.05568F
    ];

    /// <summary>
    /// Gets the output biases of the 4x4 transform type model of the horizontal axis.
    /// Each of the four one-dimensional transform scores has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType4x4HorizontalBias1 =>
    [
        4.07177F, 3.26961F, 0.58083F, 1.21199F
    ];

    /// <summary>
    /// Gets the hidden layer weights of the 4x4 transform type model of the vertical axis.
    /// Each hidden node has one row of input feature weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType4x4VerticalWeights0 =>
    [
        -0.02032F, 2.61610F, 0.02098F, -0.30217F, 0.12637F, 0.11017F, -3.01996F, 0.35144F,
        1.93776F, -0.20463F, 1.64102F, -1.41986F, -3.66717F, -0.51655F, 0.43910F, 0.37778F,
        -1.02634F, 0.85337F, -0.69753F, 1.00206F, 2.11784F, 1.89427F, 1.92919F, 0.43201F,
        -1.67358F, -1.67035F, -1.54623F, 0.16714F, -0.06589F, -0.28142F, -0.33118F, 1.72227F
    ];

    /// <summary>
    /// Gets the hidden layer biases of the 4x4 transform type model of the vertical axis.
    /// Each hidden node has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType4x4VerticalBias0 =>
    [
        -0.33685F, 0.22025F, 0.28140F, 0.56138F, 0.93489F, -1.77048F, 1.34989F, -0.93747F
    ];

    /// <summary>
    /// Gets the output weights of the 4x4 transform type model of the vertical axis.
    /// Each of the four one-dimensional transform scores has one row of hidden node weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType4x4VerticalWeights1 =>
    [
        -1.39506F, -1.06271F, -1.10886F, -1.69719F, 0.19699F, -2.39850F, -1.26457F, 0.75328F,
        -1.26005F, -0.82738F, -0.12015F, -1.02702F, 1.40828F, -2.37739F, -0.65639F, -0.71992F,
        -0.90453F, -1.12510F, -2.41362F, -1.16061F, -1.85577F, -0.99165F, -1.91366F, 0.16785F,
        0.34776F, 0.58154F, -0.18217F, -0.29257F, -0.86315F, -0.53336F, 0.30320F, -1.32331F
    ];

    /// <summary>
    /// Gets the output biases of the 4x4 transform type model of the vertical axis.
    /// Each of the four one-dimensional transform scores has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType4x4VerticalBias1 =>
    [
        -1.31519F, -3.26321F, 1.71794F, -1.90778F
    ];

    /// <summary>
    /// Gets the hidden layer weights of the 4x8 transform type model of the horizontal axis.
    /// Each hidden node has one row of input feature weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType4x8HorizontalWeights0 =>
    [
        0.00218F, -0.41880F, -0.61215F, -0.92588F, 0.54291F, -0.10898F, 0.70691F, 0.46819F,
        -1.61598F, -0.08834F, -0.96839F, 1.18489F, -0.45171F, -0.65445F, -0.32179F, -0.10399F,
        1.04379F, 0.91895F, 0.85589F, 0.08267F, 1.35388F, -2.03096F, 0.08168F, -0.06372F,
        -0.26732F, -0.48262F, -0.08682F, 2.44071F, -1.35896F, -1.17121F, 1.68866F, 0.10357F
    ];

    /// <summary>
    /// Gets the hidden layer biases of the 4x8 transform type model of the horizontal axis.
    /// Each hidden node has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType4x8HorizontalBias0 =>
    [
        2.93391F, 0.66831F, -0.21419F, 0.00000F, -0.72878F, 0.15127F, -1.46755F, 0.16658F
    ];

    /// <summary>
    /// Gets the output weights of the 4x8 transform type model of the horizontal axis.
    /// Each of the four one-dimensional transform scores has one row of hidden node weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType4x8HorizontalWeights1 =>
    [
        -1.52077F, -1.06243F, 0.35319F, -0.49207F, 0.54524F, 0.44271F, 1.37117F, -0.38957F,
        -1.28889F, -0.57133F, 0.04658F, 0.62278F, 0.37984F, 0.33247F, 1.65547F, -0.56806F,
        -1.38645F, -0.76258F, 0.67926F, 0.08783F, -0.01443F, 0.34950F, 1.45812F, -0.51332F,
        -1.41331F, -0.16453F, 0.05755F, 0.31405F, -0.50191F, 0.18219F, 1.83664F, -0.75276F
    ];

    /// <summary>
    /// Gets the output biases of the 4x8 transform type model of the horizontal axis.
    /// Each of the four one-dimensional transform scores has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType4x8HorizontalBias1 =>
    [
        -1.17455F, -2.26089F, -1.79863F, -2.26333F
    ];

    /// <summary>
    /// Gets the hidden layer weights of the 4x8 transform type model of the vertical axis.
    /// Each hidden node has one row of input feature weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType4x8VerticalWeights0 =>
    [
        -0.00952F, -0.98858F, -0.93181F, 1.39594F, 0.96559F, 0.18162F, -0.76064F, -0.06066F,
        0.07907F, -0.09365F, -0.21313F, -0.02187F, -2.61707F, -2.68702F, -0.10982F, 0.18559F,
        1.17049F, 1.11387F, 1.12697F, 1.05804F, 1.12764F, 1.06318F, 1.12052F, 0.17406F,
        1.83157F, 0.19362F, 0.46910F, 0.39608F, 0.33342F, 0.40083F, 0.27645F, 1.06864F,
        -4.06645F, -0.38775F, -0.11070F, 0.03781F, -0.09141F, 0.06185F, -0.04852F, 0.20163F,
        0.16784F, 0.16641F, -0.50941F, -0.61087F, 2.07008F, -0.82381F, -0.85558F, 0.05528F,
        -0.10535F, -2.81150F, 0.67038F, 0.43643F, 0.49062F, -0.04465F, 0.90438F, 0.00977F,
        0.46272F, 1.59751F, 0.95234F, 0.35086F, 0.85624F, 0.73149F, 1.67779F, -2.21511F,
        -1.24746F, -1.09014F, -0.92441F, -1.22591F, -1.06961F, -0.95897F, -1.24956F, 0.73797F,
        1.23275F, -0.60064F, -0.07851F, 0.14397F, 0.22110F, -0.04422F, 0.14350F, 0.75926F,
        0.35032F, 0.48104F, 2.81408F, 0.34662F, 0.42090F, 0.35521F, -1.36804F, -0.14974F,
        -0.47696F, -0.07892F, 0.36910F, 0.32299F, 0.23916F, 0.06032F, -0.17844F, -0.17558F,
        -1.42746F, -0.55828F, -1.00418F, -0.64823F, -0.73654F, -0.85197F, -1.50989F, 1.69385F,
        -0.04973F, -0.09273F, 1.04249F, 0.79235F, 1.13229F, 0.99617F, 0.03851F, 0.56334F,
        0.90795F, 1.08296F, 0.58519F, 1.74765F, 0.63971F, 1.35951F, 0.07803F, -0.05127F,
        0.26514F, -0.84629F, -0.66343F, -2.10630F, 0.11017F, 2.18528F, -0.21958F, 0.05970F
    ];

    /// <summary>
    /// Gets the hidden layer biases of the 4x8 transform type model of the vertical axis.
    /// Each hidden node has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType4x8VerticalBias0 =>
    [
        0.04205F, 0.22260F, -1.03870F, -1.19568F, 0.44283F, 0.01143F, 0.00235F, 4.26772F,
        0.44364F, -0.33199F, -0.39076F, -0.35129F, 0.08288F, 0.18195F, -0.79890F, 0.10047F
    ];

    /// <summary>
    /// Gets the output weights of the 4x8 transform type model of the vertical axis.
    /// Each of the four one-dimensional transform scores has one row of hidden node weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType4x8VerticalWeights1 =>
    [
        -0.38193F, -0.12095F, 1.57802F, 0.34932F, -0.47333F, -0.12304F, -0.01736F, -2.52445F,
        0.18983F, -0.64707F, -0.60889F, -0.53750F, 0.91666F, -0.62823F, -0.13377F, -0.43594F,
        -0.38618F, -0.01328F, 0.97457F, 1.48589F, -1.03238F, -0.33459F, -0.35108F, -2.42417F,
        0.60229F, 0.06824F, -0.75495F, 0.26902F, 0.65311F, -0.23887F, -0.44604F, -0.55800F,
        -0.33842F, 0.04259F, -0.59589F, 0.49738F, -0.62301F, -0.30896F, -0.29602F, -2.57052F,
        2.00943F, -0.66490F, -0.76312F, 0.28256F, 1.06311F, -0.38364F, -0.63508F, -0.57609F,
        -0.88765F, -1.04403F, -0.46531F, 0.34084F, -1.20498F, -0.68352F, -0.72251F, -2.63242F,
        -0.68736F, -0.37904F, -1.32371F, 0.47288F, 1.51904F, 0.78372F, -1.01830F, -1.01848F
    ];

    /// <summary>
    /// Gets the output biases of the 4x8 transform type model of the vertical axis.
    /// Each of the four one-dimensional transform scores has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType4x8VerticalBias1 =>
    [
        -1.45955F, -2.08949F, -1.24813F, -1.55368F
    ];

    /// <summary>
    /// Gets the hidden layer weights of the 8x4 transform type model of the horizontal axis.
    /// Each hidden node has one row of input feature weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType8x4HorizontalWeights0 =>
    [
        -0.22492F, 0.13341F, -4.03243F, -0.64015F, 0.02783F, 0.60466F, -0.13335F, 0.16828F,
        0.12336F, 0.52904F, 1.18455F, -0.32425F, 0.13052F, 0.93810F, -3.71165F, 0.02990F,
        -4.63558F, 0.05666F, 0.03524F, -0.07449F, -0.44006F, -0.33215F, -0.33713F, 0.08097F,
        0.60873F, 0.29582F, 0.21696F, -0.78729F, -0.16757F, -0.26567F, -0.00720F, -1.11226F,
        1.58189F, 1.58463F, 1.48536F, 1.54374F, 1.60069F, 1.46125F, 1.53932F, 0.05974F,
        -1.82192F, 0.47043F, 0.38090F, 0.20833F, -0.05637F, 0.05183F, 0.01323F, -0.25662F,
        0.78634F, -0.55069F, -0.02975F, -1.29294F, -0.77192F, -2.34299F, -1.28074F, 0.77894F,
        -1.69740F, -1.66032F, -1.44323F, -1.55063F, -1.50845F, -1.23690F, -1.80663F, 0.75079F,
        2.32551F, 0.05878F, 0.80438F, 0.88584F, 0.69153F, 0.89060F, 0.73660F, 0.87259F,
        -0.00745F, -1.30044F, -0.59430F, 2.07270F, 1.03307F, -0.84697F, -1.19393F, 0.17549F,
        -0.24978F, -3.67234F, 0.20781F, -0.53946F, -0.05068F, 0.88274F, 1.30371F, 0.10288F,
        0.07585F, 0.12259F, -0.30815F, 0.25437F, -2.82096F, -2.69482F, 0.02370F, 0.12500F,
        -0.21019F, -0.49220F, 0.03638F, -0.29795F, 0.28645F, -0.48432F, -0.38584F, -0.32148F,
        -0.47197F, 0.32437F, 0.32528F, -0.19437F, 0.30383F, -0.31879F, 0.26359F, -0.12164F,
        -0.43647F, -0.08288F, -0.33438F, -0.63608F, -0.46647F, -0.46574F, 0.47806F, -0.49012F,
        -1.51234F, -1.13502F, -1.20470F, -1.02913F, -1.09182F, -0.93921F, -1.85523F, 0.92532F
    ];

    /// <summary>
    /// Gets the hidden layer biases of the 8x4 transform type model of the horizontal axis.
    /// Each hidden node has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType8x4HorizontalBias0 =>
    [
        0.36631F, 0.02901F, 0.64305F, 1.53074F, -1.40229F, 0.03852F, -0.05043F, 0.89632F,
        -1.23312F, 0.07036F, 0.17070F, 0.56250F, -0.28958F, -0.32869F, -0.01704F, 0.68171F
    ];

    /// <summary>
    /// Gets the output weights of the 8x4 transform type model of the horizontal axis.
    /// Each of the four one-dimensional transform scores has one row of hidden node weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType8x4HorizontalWeights1 =>
    [
        -0.49441F, -0.31960F, -0.84946F, -0.85800F, -2.37767F, 0.81373F, -0.73172F, -0.69337F,
        0.88807F, -0.49242F, -0.44717F, -0.11436F, 0.09978F, 0.15393F, 0.17083F, 1.44850F,
        -0.20582F, -0.04906F, 0.42990F, -0.61939F, -1.09692F, -1.14885F, -1.36879F, -1.30828F,
        -0.59558F, -0.30903F, -0.08906F, 0.06953F, 0.15383F, -0.04193F, -0.54858F, 1.82676F,
        -0.22411F, 0.05264F, -0.45848F, -0.72985F, 0.87553F, 0.04116F, -1.29774F, -2.63018F,
        1.09089F, -0.36048F, -0.16725F, 0.11627F, 0.49918F, 0.07539F, 0.00763F, 0.73706F,
        0.87800F, 0.57049F, 0.60969F, 1.02779F, 1.53339F, -0.35915F, 0.06410F, 1.44582F,
        0.09698F, 0.71888F, 0.60594F, 0.84103F, -0.50440F, -0.38825F, 0.15626F, -1.10654F
    ];

    /// <summary>
    /// Gets the output biases of the 8x4 transform type model of the horizontal axis.
    /// Each of the four one-dimensional transform scores has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType8x4HorizontalBias1 =>
    [
        -0.92861F, -1.45151F, -1.33588F, -4.33853F
    ];

    /// <summary>
    /// Gets the hidden layer weights of the 8x4 transform type model of the vertical axis.
    /// Each hidden node has one row of input feature weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType8x4VerticalWeights0 =>
    [
        -1.10946F, 1.86574F, -1.59343F, 0.27018F, -1.70676F, -0.73982F, -0.19021F, -1.94208F,
        -2.29759F, -1.44402F, 0.28700F, -1.18340F, -1.50158F, -0.44175F, -1.36831F, 1.00374F,
        2.59312F, 0.50291F, -0.71042F, -0.12238F, -0.15901F, -0.22807F, -0.67376F, -0.30215F,
        0.54407F, -0.45538F, 1.18262F, 2.28687F, 1.66212F, 1.70826F, 1.55182F, 0.12230F
    ];

    /// <summary>
    /// Gets the hidden layer biases of the 8x4 transform type model of the vertical axis.
    /// Each hidden node has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType8x4VerticalBias0 =>
    [
        0.10943F, 2.09789F, 2.16578F, 0.15766F, -0.42461F, 0.00000F, 1.22090F, -1.28717F
    ];

    /// <summary>
    /// Gets the output weights of the 8x4 transform type model of the vertical axis.
    /// Each of the four one-dimensional transform scores has one row of hidden node weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType8x4VerticalWeights1 =>
    [
        1.20426F, -1.23237F, 2.41053F, -0.72488F, 1.25249F, 0.18018F, -0.09586F, 2.17901F,
        0.15364F, 1.21535F, -0.38263F, -0.74309F, 0.50551F, -0.54208F, 0.59139F, 1.16095F,
        0.55919F, -0.60183F, 1.18949F, 1.60787F, 0.54002F, -0.10712F, -0.16153F, 0.16207F,
        -0.32338F, 2.68712F, -2.83483F, -0.27086F, -1.15005F, -0.39311F, 1.51236F, -1.68973F
    ];

    /// <summary>
    /// Gets the output biases of the 8x4 transform type model of the vertical axis.
    /// Each of the four one-dimensional transform scores has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType8x4VerticalBias1 =>
    [
        1.81013F, 1.10517F, 2.90059F, 0.95391F
    ];

    /// <summary>
    /// Gets the hidden layer weights of the 8x8 transform type model of the horizontal axis.
    /// Each hidden node has one row of input feature weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType8x8HorizontalWeights0 =>
    [
        -0.85529F, 0.37619F, 0.12754F, 0.08622F, 0.45278F, 0.54929F, 1.60651F, -0.62654F,
        -0.54929F, -0.10131F, -0.17569F, 0.13948F, 0.31695F, -0.05616F, 0.20483F, -0.36448F,
        2.27203F, -0.33087F, 0.47679F, 0.86888F, 0.39370F, 0.46239F, 0.01113F, 1.50327F,
        -1.48226F, -1.69621F, -1.49777F, -1.38885F, -1.37753F, -1.22681F, -1.70576F, 0.51329F,
        -1.65662F, 1.74197F, -0.13579F, -0.13133F, -0.58396F, -0.55510F, -1.10709F, -2.34975F,
        0.22445F, -0.56491F, -0.83432F, 0.13492F, 1.32147F, 2.85285F, 0.13819F, 0.03792F,
        -1.30792F, 0.04155F, -0.70644F, -0.43430F, -0.16212F, -0.86945F, -1.16976F, 1.68339F,
        0.29540F, 0.01137F, -0.25335F, -0.16856F, 0.12028F, 0.05207F, 0.39357F, -0.01545F,
        -0.21980F, -1.94091F, -1.01315F, -0.68270F, -0.40590F, -0.67111F, 2.08283F, 0.19291F,
        -4.81426F, -0.65044F, -0.24598F, 0.06371F, -0.10272F, -0.14502F, -0.06821F, 0.45202F,
        0.21091F, -0.80864F, 0.39255F, 1.79189F, 1.80453F, 1.10484F, 1.17608F, 0.96901F,
        -0.35871F, -0.94311F, 0.63147F, 2.95157F, 0.45917F, -0.42849F, -0.55643F, -0.06097F,
        3.49299F, -0.50972F, 0.11075F, -0.08405F, -0.09274F, -0.22694F, -0.42426F, 0.48632F,
        -1.61074F, 1.82998F, 0.37623F, -1.20330F, -0.01142F, -1.33307F, -0.27492F, -2.23621F,
        1.38846F, 1.42085F, 1.42568F, 1.36152F, 1.46910F, 1.27473F, 1.34752F, 0.12753F,
        -1.08197F, -1.08280F, -0.79489F, -1.12338F, -1.06795F, -0.87857F, -0.99892F, 1.09823F
    ];

    /// <summary>
    /// Gets the hidden layer biases of the 8x8 transform type model of the horizontal axis.
    /// Each hidden node has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType8x8HorizontalBias0 =>
    [
        -0.49232F, -0.29685F, -1.44020F, 1.10940F, 1.16452F, -0.34862F, -0.38761F, -0.36243F,
        0.21776F, 0.28234F, 2.34269F, -0.04104F, -0.26319F, 2.65579F, -1.30137F, -0.01487F
    ];

    /// <summary>
    /// Gets the output weights of the 8x8 transform type model of the horizontal axis.
    /// Each of the four one-dimensional transform scores has one row of hidden node weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType8x8HorizontalWeights1 =>
    [
        -0.38058F, -0.41295F, -1.26884F, -0.75560F, -1.57450F, 0.56072F, -1.42322F, -0.29106F,
        0.07228F, 0.04391F, 1.61388F, -0.03055F, 0.81637F, 2.06045F, 0.27119F, -0.48328F,
        -0.45528F, -0.60534F, -1.61209F, -0.78157F, -1.65034F, 0.60958F, -1.30523F, 0.25143F,
        0.11398F, 0.37860F, 1.54829F, 0.02309F, 0.67288F, 2.11447F, 0.44845F, -0.70406F,
        -0.67897F, -0.38759F, -1.30383F, -1.22646F, -1.54571F, 0.60552F, -1.52565F, 0.11469F,
        0.17344F, 0.08622F, 1.57906F, -0.00909F, 0.81634F, 2.04909F, 1.26466F, -1.45741F,
        -0.75229F, 0.06200F, -1.05835F, -0.66257F, -1.73766F, 0.99923F, -1.87082F, 0.14580F,
        0.49525F, 0.46839F, 1.32203F, 0.33923F, 0.97001F, 2.38584F, 1.58811F, 0.06161F
    ];

    /// <summary>
    /// Gets the output biases of the 8x8 transform type model of the horizontal axis.
    /// Each of the four one-dimensional transform scores has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType8x8HorizontalBias1 =>
    [
        1.70385F, 1.82373F, 1.78496F, 1.80826F
    ];

    /// <summary>
    /// Gets the hidden layer weights of the 8x8 transform type model of the vertical axis.
    /// Each hidden node has one row of input feature weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType8x8VerticalWeights0 =>
    [
        -0.67016F, -1.72366F, -1.86576F, -1.50962F, -1.70419F, -1.73964F, -1.84615F, 2.09681F,
        -0.05081F, -0.61030F, 2.02541F, 0.60222F, 0.99936F, 2.02114F, -0.53893F, -0.23757F,
        0.73566F, 0.25443F, 0.00132F, -0.74036F, -0.75351F, -0.76964F, -1.71007F, -0.15770F,
        1.60982F, 2.17638F, 0.90681F, 0.64973F, 0.85914F, 0.58786F, -1.46228F, 0.05187F,
        1.18804F, 0.30850F, 0.29512F, 0.40526F, 0.37635F, 0.32311F, 0.37471F, 1.12346F,
        3.41856F, -0.36653F, 0.42537F, -0.19240F, 0.00155F, 0.30826F, -0.02116F, -0.53435F,
        -0.34829F, -0.52466F, -0.11521F, -0.29163F, -2.05689F, -2.87372F, -0.62626F, 0.09585F,
        -0.75257F, 0.10057F, 1.43474F, 0.89450F, 0.75900F, 1.11147F, 1.00558F, 0.25886F,
        2.22095F, -0.17926F, 0.57161F, 0.39546F, 0.47846F, 0.40452F, 0.54298F, 0.45814F,
        -3.62788F, -3.02374F, 0.03716F, -0.13937F, -0.09415F, -0.12463F, 0.05682F, 0.03672F,
        1.20746F, 1.25003F, 1.27071F, 1.31883F, 1.27473F, 1.34943F, 1.23158F, 0.09039F,
        0.19388F, 0.63420F, 2.79612F, 0.93803F, -0.11323F, -0.02027F, 0.41286F, -0.05979F,
        -3.80705F, -0.52451F, -0.77098F, -0.68132F, -0.65559F, -0.60975F, -1.26165F, 0.25582F,
        0.05346F, 0.61403F, 0.32140F, -2.39831F, -1.42355F, 1.30541F, 1.02361F, 0.12930F,
        -1.61469F, -0.77036F, -0.59144F, 1.27769F, 1.52068F, 0.82137F, 1.83159F, -0.66626F,
        -0.69806F, -1.00564F, -0.85995F, -0.90889F, -0.84412F, -0.85712F, -1.29848F, 0.39308F
    ];

    /// <summary>
    /// Gets the hidden layer biases of the 8x8 transform type model of the vertical axis.
    /// Each hidden node has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType8x8VerticalBias0 =>
    [
        -0.14868F, -0.48343F, 3.94416F, -0.78037F, -1.33789F, -0.60611F, 0.51793F, 0.44030F,
        -0.71563F, 0.22561F, -1.19083F, -0.46149F, 0.83015F, 0.06024F, 1.17180F, 0.65122F
    ];

    /// <summary>
    /// Gets the output weights of the 8x8 transform type model of the vertical axis.
    /// Each of the four one-dimensional transform scores has one row of hidden node weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType8x8VerticalWeights1 =>
    [
        -1.42711F, -0.21683F, 2.12061F, 0.20489F, -0.50228F, -0.24770F, 0.23391F, 1.03470F,
        -0.44847F, -0.63225F, -0.21583F, -0.06467F, -0.21892F, -0.07786F, 1.43322F, 0.00280F,
        -1.53057F, -0.18912F, 1.95333F, 0.31151F, -2.07601F, 0.06776F, 0.25529F, 0.94800F,
        -1.11453F, -0.20594F, -0.13281F, 0.01485F, 0.17650F, -0.07955F, 1.43734F, -0.23193F,
        -2.06463F, -0.21238F, 2.13707F, 0.30351F, 0.27594F, -0.36245F, 0.19539F, 0.91045F,
        -0.24068F, -0.37616F, 0.88792F, 0.02947F, -0.16903F, -0.04932F, 1.51293F, -0.95967F,
        -1.62903F, 0.05326F, 2.30703F, 0.64445F, -1.09464F, -0.16623F, 1.00240F, 0.07548F,
        -0.50406F, 0.63854F, 1.02340F, 0.49833F, 0.13671F, 0.26722F, 2.09516F, -0.41305F
    ];

    /// <summary>
    /// Gets the output biases of the 8x8 transform type model of the vertical axis.
    /// Each of the four one-dimensional transform scores has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType8x8VerticalBias1 =>
    [
        2.14067F, 2.76699F, 2.04233F, 1.34803F
    ];

    /// <summary>
    /// Gets the hidden layer weights of the 8x16 transform type model of the horizontal axis.
    /// Each hidden node has one row of input feature weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType8x16HorizontalWeights0 =>
    [
        -1.61872F, -1.58520F, -1.41236F, -1.53255F, -1.59794F, -1.25769F, -1.90043F, 0.73431F,
        1.10135F, 0.47054F, 0.43230F, -0.43009F, -0.09135F, -0.07289F, -0.38785F, 1.23775F,
        -0.35312F, 0.73789F, 0.88864F, 0.75957F, 0.62579F, 0.46974F, 0.21851F, 1.63821F,
        -2.27289F, -0.68522F, -0.69814F, -0.84368F, -0.91320F, -0.63055F, -1.03296F, 0.55778F,
        -0.00071F, 1.27539F, 1.60068F, 1.40975F, 0.97372F, 0.92843F, 1.90853F, 0.12626F,
        1.71953F, 1.41978F, -0.12234F, -1.27058F, 0.76207F, 0.02495F, -0.67038F, -0.05255F,
        1.72923F, 1.47630F, 1.47058F, 1.47614F, 1.49354F, 1.66131F, 1.50801F, 0.17145F,
        -2.30947F, -2.10850F, -1.25636F, -0.24900F, 0.72602F, 1.26572F, 0.97865F, -0.65466F,
        1.31129F, 0.26916F, 0.12139F, -0.12761F, -0.39143F, -0.28134F, 0.06584F, 2.24418F,
        0.22516F, 0.05011F, -0.01671F, -0.29476F, -0.40326F, 0.21138F, -0.11573F, -0.31154F,
        -0.36828F, 0.03694F, -0.07172F, -0.63419F, -3.14351F, -1.23125F, 0.65311F, -0.11406F,
        1.97287F, -0.10422F, 0.83896F, 0.85033F, 0.49724F, 0.80482F, 0.51454F, 1.06447F,
        0.76693F, 0.72599F, -0.78573F, -0.53950F, 0.40894F, 0.00086F, 0.10784F, -0.70498F,
        1.16395F, 1.14597F, 1.13496F, 1.12177F, 1.02100F, -1.37574F, -2.97144F, 0.33899F,
        0.42013F, 0.86327F, 2.31983F, 2.04008F, 0.95503F, 0.15081F, 0.11530F, -0.02574F,
        -4.77119F, 0.13257F, -0.01704F, -0.23087F, -0.00825F, 0.07029F, -0.28136F, 0.42556F
    ];

    /// <summary>
    /// Gets the hidden layer biases of the 8x16 transform type model of the horizontal axis.
    /// Each hidden node has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType8x16HorizontalBias0 =>
    [
        0.93617F, -0.24000F, -1.26821F, 0.78780F, 0.13690F, -0.21948F, -1.45162F, 0.44584F,
        -1.92582F, -0.23169F, 0.56004F, -1.19937F, 1.81560F, -1.02643F, -0.81690F, 0.08302F
    ];

    /// <summary>
    /// Gets the output weights of the 8x16 transform type model of the horizontal axis.
    /// Each of the four one-dimensional transform scores has one row of hidden node weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType8x16HorizontalWeights1 =>
    [
        0.06696F, -0.11538F, -1.42029F, 0.32965F, 0.81046F, 0.01146F, 1.20945F, -0.16899F,
        0.53224F, -0.40232F, 0.01786F, -0.73242F, 1.29750F, 1.95185F, 0.70143F, 1.43287F,
        0.76220F, 0.79937F, -1.79011F, -1.15178F, 0.42526F, -0.67519F, 0.77267F, -0.30697F,
        2.46004F, -0.49828F, 0.02875F, 1.09972F, 1.47662F, 0.61719F, 0.61417F, -0.12363F,
        2.53048F, 0.00418F, -1.38964F, 0.88117F, 0.39239F, -0.19347F, -2.58600F, -0.33715F,
        1.09323F, -0.32127F, 0.02456F, -0.19125F, 1.12728F, 0.66502F, 0.34296F, 1.14897F,
        0.29967F, 1.19209F, 0.22108F, -0.11975F, 1.49776F, -1.34624F, -2.58478F, -1.34632F,
        1.53207F, 0.45634F, -1.48476F, 0.17489F, 0.71790F, -2.12086F, -1.21778F, -1.31243F
    ];

    /// <summary>
    /// Gets the output biases of the 8x16 transform type model of the horizontal axis.
    /// Each of the four one-dimensional transform scores has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType8x16HorizontalBias1 =>
    [
        0.83359F, 1.06875F, 1.77645F, 1.49570F
    ];

    /// <summary>
    /// Gets the hidden layer weights of the 8x16 transform type model of the vertical axis.
    /// Each hidden node has one row of input feature weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType8x16VerticalWeights0 =>
    [
        0.32858F, -1.28887F, 0.25632F, -0.05262F, 2.69203F, -0.07004F, 1.37337F, -0.05725F,
        -0.05659F, 0.05592F, 0.01039F, -0.29343F, 1.58628F, -0.30003F, -3.43118F, 0.00272F,
        1.70928F, -0.76348F, 0.05889F, -0.03263F, -0.07724F, 0.03523F, -0.19890F, 1.18005F,
        -0.03605F, -0.20530F, -4.00733F, 0.10210F, -0.05368F, -0.17650F, -0.15317F, 0.06499F,
        0.56705F, 1.04341F, 0.62890F, 0.73451F, -0.22199F, 0.86659F, 0.78443F, -0.61664F,
        -0.50606F, 0.30247F, 0.14455F, 0.39276F, 0.49203F, 0.65019F, 0.12269F, 1.64080F,
        1.68289F, 1.42694F, 1.60825F, 1.58501F, 1.47252F, 1.62589F, 1.48218F, 0.17726F,
        -0.04884F, 0.35376F, -0.04796F, 0.32589F, 0.35087F, 0.35258F, -0.46103F, -0.31176F,
        -0.05203F, 0.07247F, -0.26756F, 0.22019F, 0.03412F, 0.33773F, 0.29811F, -0.11140F,
        0.12831F, -0.44673F, -0.09858F, 0.07889F, 0.15137F, 0.00347F, -0.23394F, 0.08886F,
        -0.31201F, -0.79912F, -0.51092F, 0.14123F, -1.09599F, -4.26020F, -0.68675F, -0.02842F,
        -1.54538F, -1.28977F, -1.30558F, -1.21074F, -1.37142F, -1.14743F, -1.85397F, 0.82985F,
        -0.30681F, 0.04494F, -0.24023F, -4.18053F, -0.16096F, -0.55492F, -0.27882F, 0.05829F,
        -0.41224F, -2.52088F, -0.56162F, -1.04547F, -1.70685F, -0.28842F, -1.43673F, -0.01468F,
        -3.20585F, -0.69120F, -0.43931F, -0.46270F, -0.65885F, -0.55884F, -0.75138F, 0.36381F,
        -5.70858F, -0.14548F, -0.15745F, -0.11812F, -0.07605F, -0.07693F, -0.12236F, 0.16075F
    ];

    /// <summary>
    /// Gets the hidden layer biases of the 8x16 transform type model of the vertical axis.
    /// Each hidden node has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType8x16VerticalBias0 =>
    [
        -0.35385F, 0.30491F, -0.90011F, 0.42941F, 1.20928F, -0.88331F, -1.48818F, -0.34785F,
        -0.32668F, -0.22695F, 0.89188F, 0.65521F, 0.57598F, 0.99819F, 0.75175F, 0.17044F
    ];

    /// <summary>
    /// Gets the output weights of the 8x16 transform type model of the vertical axis.
    /// Each of the four one-dimensional transform scores has one row of hidden node weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType8x16VerticalWeights1 =>
    [
        -0.62913F, -0.34304F, 0.42963F, -0.17440F, -1.44092F, 0.69142F, -1.36067F, 0.52211F,
        0.44658F, -0.26501F, -0.41657F, 0.34428F, -0.34390F, -0.58567F, -0.84097F, -1.96311F,
        -0.37215F, -0.22250F, -1.23811F, -0.07247F, -0.81731F, 0.58755F, -1.30559F, 0.39551F,
        0.41743F, -0.09940F, -0.33230F, 0.14458F, -0.25139F, -0.54517F, 0.13469F, -0.38157F,
        -0.39109F, -0.18205F, 0.06834F, -0.08395F, -0.92187F, 0.56724F, 1.44381F, 0.53226F,
        -0.22356F, 0.12285F, -0.29418F, -1.86749F, -0.22372F, -0.60204F, -0.87746F, -1.16936F,
        0.56884F, 0.62641F, -0.11823F, 1.00395F, 1.64794F, -0.64535F, 2.29322F, -0.23397F,
        0.17251F, -0.35927F, 0.65631F, -0.26812F, 0.80128F, 0.85748F, 0.47404F, 2.20547F
    ];

    /// <summary>
    /// Gets the output biases of the 8x16 transform type model of the vertical axis.
    /// Each of the four one-dimensional transform scores has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType8x16VerticalBias1 =>
    [
        -0.44080F, -1.67455F, -1.46332F, -6.13206F
    ];

    /// <summary>
    /// Gets the hidden layer weights of the 16x8 transform type model of the horizontal axis.
    /// Each hidden node has one row of input feature weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType16x8HorizontalWeights0 =>
    [
        0.02600F, 0.09786F, -1.05107F, -0.35594F, -0.15658F, 2.99828F, -0.07106F, -0.10101F,
        -0.14412F, -0.83790F, -0.19434F, 2.28368F, 1.91727F, -0.00956F, -0.90640F, 0.09174F,
        1.58895F, 1.38945F, 1.49431F, 1.51381F, 1.44803F, 1.53544F, 1.44694F, 0.17753F,
        1.69735F, -0.78652F, 0.31092F, -0.23736F, 0.02231F, -0.09884F, -0.00493F, 1.21189F,
        -1.94382F, -0.34629F, -0.58309F, 0.72291F, -0.30056F, 0.90660F, -0.57495F, 3.07809F,
        0.73644F, 1.43050F, 1.34356F, -0.66554F, 0.50102F, -0.64305F, 0.42044F, -1.66165F,
        -0.05733F, -2.51402F, -1.01067F, -0.33390F, -0.32986F, -0.92431F, 1.86281F, -0.07290F,
        -0.26290F, -0.68941F, 1.81156F, 0.66125F, -2.09974F, 0.17032F, -0.67461F, -0.00876F,
        -1.50154F, 1.17153F, 1.00377F, 0.33022F, 0.74689F, 0.42878F, 0.61725F, -0.83967F,
        0.09467F, -0.39892F, 0.33863F, 0.10656F, -0.09249F, -0.39757F, 0.48481F, -0.35162F,
        1.47014F, 1.67827F, -1.84051F, 0.16291F, -0.50135F, -2.29911F, -0.42217F, -0.13358F,
        1.45899F, -0.14743F, -0.02763F, -0.28003F, -0.01364F, 0.21014F, -0.29026F, -0.20198F,
        1.38782F, 0.56731F, 0.27489F, 0.43227F, 0.41326F, 0.42721F, 0.87720F, -1.90067F,
        -5.04951F, -0.17638F, -0.58119F, -0.08954F, -0.13692F, -0.12325F, -0.38548F, 0.66462F,
        -1.42377F, -1.21917F, -1.38193F, -1.36539F, -1.39378F, -1.19629F, -1.59812F, 0.28689F,
        0.32394F, 0.52128F, 0.01013F, -0.28948F, -0.26293F, -0.44331F, -0.36570F, -0.50757F
    ];

    /// <summary>
    /// Gets the hidden layer biases of the 16x8 transform type model of the horizontal axis.
    /// Each hidden node has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType16x8HorizontalBias0 =>
    [
        -0.08696F, -0.22110F, -1.43604F, -1.00451F, -1.51029F, 0.63736F, 0.45260F, 0.16229F,
        4.01393F, -0.21748F, 0.36411F, -0.08764F, -0.12329F, 0.08986F, 1.08117F, -0.00220F
    ];

    /// <summary>
    /// Gets the output weights of the 16x8 transform type model of the horizontal axis.
    /// Each of the four one-dimensional transform scores has one row of hidden node weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType16x8HorizontalWeights1 =>
    [
        0.55824F, -0.14648F, 0.81947F, -0.45867F, -1.86078F, -0.17291F, 0.34849F, 0.15153F,
        1.75625F, -0.25760F, 0.72015F, -0.30059F, -0.57975F, 0.07609F, -0.02036F, 0.07912F,
        0.57080F, -0.13792F, 0.74184F, -0.87669F, -1.87572F, -0.27270F, 0.39751F, 0.19652F,
        2.03514F, -0.32944F, 0.76251F, 0.04399F, -0.63175F, 0.37420F, 0.08309F, 0.04466F,
        0.60255F, -0.12820F, 1.66065F, -0.59496F, -1.94794F, -0.14847F, 0.39424F, 0.16273F,
        1.80587F, 0.41197F, 0.74691F, -0.21217F, -0.63173F, 0.09510F, -0.35538F, -0.04407F,
        0.92847F, 0.20141F, 1.68680F, -0.56528F, -2.26960F, 0.12978F, 0.73748F, 0.42438F,
        2.00673F, -0.40189F, 0.95423F, 0.23234F, -0.80953F, 0.65814F, 0.49444F, -0.23347F
    ];

    /// <summary>
    /// Gets the output biases of the 16x8 transform type model of the horizontal axis.
    /// Each of the four one-dimensional transform scores has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType16x8HorizontalBias1 =>
    [
        3.57175F, 2.42612F, 3.31259F, 2.08287F
    ];

    /// <summary>
    /// Gets the hidden layer weights of the 16x8 transform type model of the vertical axis.
    /// Each hidden node has one row of input feature weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType16x8VerticalWeights0 =>
    [
        0.46633F, 1.55328F, -0.11230F, -0.29571F, 0.18814F, -1.52430F, -2.34660F, 0.08644F,
        -1.97718F, -1.29140F, -1.12262F, -1.12985F, -1.25911F, -0.96506F, -1.57129F, 0.96021F,
        1.34192F, 1.28623F, 1.21655F, 1.28758F, 1.25482F, 1.30195F, 1.19190F, 0.09310F,
        0.52072F, 0.91487F, 1.24100F, 1.61236F, 1.72166F, 2.20750F, 1.62379F, -1.43936F,
        0.50665F, 0.40213F, 0.66502F, -1.66699F, -3.07618F, 0.05877F, 0.60987F, -0.09995F,
        -0.10916F, 0.48049F, 0.23812F, 0.39847F, -0.21682F, -0.63455F, 0.33453F, -0.67939F,
        -4.14355F, -0.62756F, -0.22502F, -0.17215F, 0.01062F, 0.27049F, -0.10748F, 0.30945F,
        2.72445F, -0.89181F, -0.06800F, 0.20595F, -0.73385F, 0.04071F, -1.30294F, 1.83507F,
        0.92570F, 0.69609F, 0.76285F, 0.69892F, 0.76409F, 0.63104F, 0.73397F, 1.09575F,
        -0.20129F, -0.24022F, -0.24599F, -0.59107F, -0.88755F, -0.68987F, -0.75495F, -1.31002F,
        -1.30237F, -0.94093F, -2.15678F, -1.49303F, -1.17498F, -1.39952F, -0.91270F, -0.05587F,
        1.02381F, -0.75580F, -0.65263F, -0.78996F, -0.71075F, -0.71018F, -0.70350F, -1.26196F,
        2.34208F, -0.53611F, 0.19752F, -0.16842F, -0.24828F, 0.21857F, 0.08222F, -2.55894F,
        -1.75702F, 0.11394F, 1.03083F, 0.79972F, -1.54112F, -1.82341F, -0.57597F, -0.02077F,
        -0.39616F, -0.00995F, -0.12809F, 0.01188F, -0.25117F, 0.09202F, 0.09336F, -0.05614F,
        -0.30039F, 0.25834F, 1.19944F, 1.22533F, 0.92330F, 0.75967F, -0.81945F, -0.41647F
    ];

    /// <summary>
    /// Gets the hidden layer biases of the 16x8 transform type model of the vertical axis.
    /// Each hidden node has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType16x8VerticalBias0 =>
    [
        0.17841F, 0.67315F, -1.24450F, 3.13859F, 0.16203F, -0.14992F, 0.29553F, -1.15567F,
        -0.71421F, 1.15977F, 1.14585F, 3.02460F, -0.04510F, 0.48000F, -0.09354F, -0.42422F
    ];

    /// <summary>
    /// Gets the output weights of the 16x8 transform type model of the vertical axis.
    /// Each of the four one-dimensional transform scores has one row of hidden node weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType16x8VerticalWeights1 =>
    [
        0.29912F, -0.10009F, -1.11478F, 1.76812F, -0.27719F, 0.52148F, 0.17622F, -1.17116F,
        0.73397F, -0.69279F, -0.11080F, 1.53751F, -1.42003F, 0.14731F, 0.13592F, -0.04883F,
        0.39186F, -0.13655F, -0.43994F, 1.82759F, -0.25601F, -0.15018F, 0.51920F, -1.56070F,
        0.31683F, -0.79367F, -0.02904F, 1.28637F, -1.15203F, 0.26627F, 0.42828F, -0.24258F,
        0.38647F, -0.83352F, 0.32553F, 2.09522F, -0.26822F, -0.42191F, 0.32825F, -1.30748F,
        1.50551F, -0.52669F, 0.20045F, 1.69318F, -1.47839F, 0.30802F, -0.07290F, -0.28106F,
        0.68192F, -0.15522F, 1.12579F, 2.21921F, 0.09720F, -0.50265F, 0.83165F, -1.31721F,
        0.72422F, -1.24952F, 0.61653F, 2.04117F, -1.42406F, 0.52568F, -0.46180F, -0.00873F
    ];

    /// <summary>
    /// Gets the output biases of the 16x8 transform type model of the vertical axis.
    /// Each of the four one-dimensional transform scores has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType16x8VerticalBias1 =>
    [
        3.34981F, 3.74710F, 1.38339F, 0.45176F
    ];

    /// <summary>
    /// Gets the hidden layer weights of the 16x16 transform type model. Both axes use this model.
    /// Each hidden node has one row of input feature weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType16x16Weights0 =>
    [
        1.26592F, 1.36313F, 1.30956F, 1.29926F, 1.48816F, 1.68851F, 1.32000F, 0.13321F,
        -0.22477F, -0.88906F, -0.19622F, 1.69605F, 1.22180F, -1.57771F, -1.15765F, 0.05710F,
        -1.13355F, -0.85486F, -0.99971F, -0.91571F, -1.06031F, -0.77952F, -1.15723F, 1.17809F,
        1.35602F, -0.05243F, -0.37596F, 0.26108F, 0.17611F, -0.10323F, 0.77279F, -0.48911F,
        -0.79308F, 0.55112F, 0.43918F, 0.27872F, 0.28714F, 0.45830F, 1.05689F, 0.03705F,
        -2.49975F, -0.01940F, 0.05709F, 0.07942F, -0.13290F, -0.10359F, 0.00143F, 0.37303F,
        0.96470F, 0.53293F, 1.14459F, 0.89185F, 0.43378F, 0.47764F, 0.90924F, 0.15279F,
        -0.15361F, 0.02949F, 0.42240F, 0.68143F, 0.89588F, 0.73754F, 0.10974F, 1.57755F,
        -0.39870F, -0.32914F, 0.35638F, 0.34991F, -0.00003F, -0.23373F, 0.29630F, -0.76699F,
        -0.01356F, 0.04234F, 0.84253F, 1.92078F, 0.93160F, 0.71993F, 0.71604F, 0.76455F,
        -1.59782F, 0.32332F, 1.11628F, 0.33062F, -0.03728F, -0.05710F, 0.80447F, -0.14719F,
        1.34658F, -0.05718F, 0.64015F, 0.21926F, 0.41653F, 0.12720F, 0.54092F, 1.39411F,
        1.81819F, -0.24513F, 0.00955F, 0.38011F, -0.57787F, -0.41759F, 0.68834F, -0.31783F,
        -0.40607F, -0.10107F, -0.79374F, 0.75599F, -0.16282F, -0.14490F, -0.20783F, -0.55019F,
        -0.13793F, -0.22293F, 0.18305F, 0.12445F, 0.56830F, 0.24567F, 0.09278F, 0.70803F,
        0.35803F, -1.52676F, -0.89624F, 0.77665F, 0.19877F, 0.77175F, 0.50355F, 0.08592F
    ];

    /// <summary>
    /// Gets the hidden layer biases of the 16x16 transform type model. Both axes use this model.
    /// Each hidden node has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType16x16Bias0 =>
    [
        -1.31834F, 0.14346F, -0.10062F, 0.84489F, 0.95617F, -0.06720F, -0.68502F, -0.91442F,
        -0.31932F, 0.25276F, -0.15138F, -1.57661F, -0.14062F, -0.42120F, 0.94573F, -0.09287F
    ];

    /// <summary>
    /// Gets the output weights of the 16x16 transform type model. Both axes use this model.
    /// Each of the four one-dimensional transform scores has one row of hidden node weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType16x16Weights1 =>
    [
        -1.80333F, -1.06353F, 0.55139F, 0.74644F, 0.13747F, -0.93018F, -0.10286F, 0.67133F,
        0.24460F, 1.44583F, 0.02173F, 0.26037F, -0.73687F, 0.19566F, 0.61846F, -0.58601F,
        -1.03196F, -0.74415F, 0.30041F, -0.41967F, 1.08740F, 0.96224F, -0.59139F, 0.03813F,
        0.05403F, 1.33427F, -0.54375F, -1.92181F, 0.54704F, 0.13608F, 0.22151F, -0.38076F,
        1.18390F, -0.77508F, -1.84283F, 1.00894F, 0.62318F, -0.15296F, 1.27600F, 0.22822F,
        0.12751F, 0.93910F, -0.28502F, 0.53912F, -0.96889F, 0.10182F, 0.81508F, -0.43028F,
        2.67386F, 0.52204F, 0.49820F, -0.41711F, 1.05038F, 1.12192F, 0.74349F, -0.75417F,
        -0.03718F, -0.35769F, 0.89651F, 0.63236F, 0.54215F, -0.07894F, 0.48274F, 1.08829F
    ];

    /// <summary>
    /// Gets the output biases of the 16x16 transform type model. Both axes use this model.
    /// Each of the four one-dimensional transform scores has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType16x16Bias1 =>
    [
        0.81986F, 1.26865F, 0.11118F, 2.48404F
    ];

    /// <summary>
    /// Gets the hidden layer weights of the 4x16 transform type model of the horizontal axis.
    /// Each hidden node has one row of input feature weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType4x16HorizontalWeights0 =>
    [
        0.36539F, 0.25667F, 0.01491F, -0.21959F, 2.55105F, 0.17615F, 1.79884F, 1.65936F,
        -0.44363F, 0.00706F, -0.68004F, -0.64360F, 1.75760F, 1.91906F, 1.47682F, 0.09650F,
        -3.59244F, -0.35004F, 0.93295F, 0.25806F, -0.08154F, 0.79332F, 0.79535F, 1.09467F,
        1.57855F, -0.51359F, 0.90553F, -1.67744F, -1.74563F, -0.88830F, -1.77603F, 2.15935F
    ];

    /// <summary>
    /// Gets the hidden layer biases of the 4x16 transform type model of the horizontal axis.
    /// Each hidden node has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType4x16HorizontalBias0 =>
    [
        -0.36435F, -2.22731F, -0.00837F, -1.34546F, 0.62806F, -0.20675F, 4.91940F, -0.56079F
    ];

    /// <summary>
    /// Gets the output weights of the 4x16 transform type model of the horizontal axis.
    /// Each of the four one-dimensional transform scores has one row of hidden node weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType4x16HorizontalWeights1 =>
    [
        -0.57191F, -1.46418F, 0.67331F, -1.15027F, 0.46288F, 0.81251F, 2.51768F, -0.27147F,
        0.00761F, -2.15214F, -0.69650F, -0.50808F, 0.92832F, 0.45668F, 2.34201F, -0.52941F,
        0.51008F, -1.55496F, -0.01371F, -0.12356F, 0.66624F, 0.88043F, 2.64862F, -1.28024F,
        -0.17578F, -1.80034F, -0.32217F, 0.89519F, 1.28413F, -0.30326F, 2.45329F, -0.83335F
    ];

    /// <summary>
    /// Gets the output biases of the 4x16 transform type model of the horizontal axis.
    /// Each of the four one-dimensional transform scores has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType4x16HorizontalBias1 =>
    [
        2.33198F, 3.36245F, 1.62603F, 2.91056F
    ];

    /// <summary>
    /// Gets the hidden layer weights of the 4x16 transform type model of the vertical axis.
    /// Each hidden node has one row of input feature weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType4x16VerticalWeights0 =>
    [
        1.61392F, 1.41239F, 1.47646F, 1.47325F, 1.46110F, 1.49208F, 1.49414F, 0.12835F,
        -0.76986F, 0.07087F, -0.24572F, -0.93168F, 3.07935F, -0.18183F, -0.09831F, -0.07703F,
        -0.03222F, -0.25473F, -0.06090F, 2.93713F, -0.38711F, -0.12884F, -0.18329F, -0.06262F,
        -0.00327F, -0.02930F, -0.01641F, -0.00622F, -0.03305F, -4.07069F, -2.76643F, 0.04413F,
        -1.03176F, -0.19217F, -0.44980F, -2.48615F, -2.58112F, -0.87695F, 0.16187F, -0.04891F,
        -0.06854F, 1.08104F, 0.75245F, 1.49302F, 0.63363F, 1.45715F, 0.92574F, 1.72029F,
        0.33326F, 3.86646F, 0.04422F, 0.41019F, 0.36212F, 0.56600F, -1.01552F, 0.05128F,
        0.40454F, -1.05100F, -0.47461F, -1.33168F, -0.46145F, -1.36870F, -0.88838F, -1.05358F,
        -0.18537F, -0.34357F, -0.03698F, 0.68905F, 0.41010F, 0.31223F, -0.43382F, -0.74715F,
        2.03366F, -0.30419F, 0.45747F, 0.09526F, 0.31678F, 0.22915F, 0.21832F, 1.26385F,
        -0.06814F, -0.71417F, -1.18947F, 0.03762F, 0.10936F, 2.97396F, -0.42638F, -0.03123F,
        -5.49756F, -0.17029F, -0.11323F, 0.05173F, -0.44274F, -0.15738F, 0.11311F, 0.43872F,
        0.16837F, -0.52849F, 2.90050F, -0.54735F, -0.29591F, 1.24030F, 0.21696F, -0.04443F,
        -1.60877F, -1.36365F, -1.27432F, -1.52060F, -1.34397F, -1.13371F, -1.87554F, 0.80123F,
        0.42820F, -0.14157F, -2.73963F, -0.68040F, -0.35236F, 0.14490F, 2.23477F, 0.01370F,
        -0.20426F, -1.51411F, -0.72293F, 0.64516F, 0.97638F, 0.32616F, -0.27975F, -0.01149F
    ];

    /// <summary>
    /// Gets the hidden layer biases of the 4x16 transform type model of the vertical axis.
    /// Each hidden node has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType4x16VerticalBias0 =>
    [
        -1.37863F, -0.05763F, -0.07041F, 0.15306F, 0.96026F, -1.42105F, -0.55822F, 1.04845F,
        -0.17662F, -1.25345F, -0.11927F, 0.49845F, -0.32530F, 0.73483F, 0.08322F, -0.23890F
    ];

    /// <summary>
    /// Gets the output weights of the 4x16 transform type model of the vertical axis.
    /// Each of the four one-dimensional transform scores has one row of hidden node weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType4x16VerticalWeights1 =>
    [
        0.27194F, 0.50607F, 0.49229F, -0.48192F, 0.15667F, -1.38891F, 0.38102F, -0.58825F,
        -0.07337F, -0.52909F, 0.36975F, 0.28710F, 0.34992F, -0.73630F, 0.30386F, -0.58822F,
        0.36127F, 0.57950F, 0.55878F, -0.42796F, 0.19967F, -1.45517F, 0.42529F, -0.54630F,
        -0.38169F, -0.84899F, 0.41622F, 0.46935F, 0.39077F, -0.75448F, 0.31698F, -0.76187F,
        0.97765F, 0.57052F, 0.55825F, -0.54273F, 0.20466F, -1.46347F, 0.41813F, -0.55019F,
        -0.19948F, -0.57982F, 0.41206F, 0.32373F, 0.38537F, -1.11657F, 0.32887F, -0.76911F,
        1.12259F, 0.72163F, 0.82603F, 0.37786F, 0.34976F, -1.86642F, 0.59961F, -0.16329F,
        -0.36631F, -0.56814F, 0.60410F, 0.53158F, 0.56389F, -0.70508F, 0.51009F, -0.56513F
    ];

    /// <summary>
    /// Gets the output biases of the 4x16 transform type model of the vertical axis.
    /// Each of the four one-dimensional transform scores has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType4x16VerticalBias1 =>
    [
        4.60896F, 4.53551F, 4.53124F, 4.27435F
    ];

    /// <summary>
    /// Gets the hidden layer weights of the 16x4 transform type model of the horizontal axis.
    /// Each hidden node has one row of input feature weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType16x4HorizontalWeights0 =>
    [
        1.45347F, -0.15743F, 0.44236F, 0.25808F, 0.33944F, 0.38678F, 0.24428F, 1.67287F,
        0.09539F, -0.42940F, -0.31507F, -0.00154F, -2.98755F, -2.27744F, -0.49183F, 0.09333F,
        -0.99026F, -0.22157F, 0.53701F, 0.60447F, 0.15686F, -0.04646F, 0.26341F, 2.12361F,
        0.27090F, -1.14716F, -0.64146F, -0.91604F, -0.75335F, -0.60056F, -1.25084F, 1.68473F,
        -3.24075F, -4.03867F, -2.07877F, -0.02347F, 0.00333F, -0.01259F, -0.00465F, 0.02526F,
        0.36286F, -0.10324F, 2.12780F, -0.74584F, -1.05052F, 1.78467F, -0.55065F, -0.03326F,
        2.46781F, 1.18349F, 0.96015F, 1.01696F, 1.10584F, 1.07263F, 1.11531F, -1.06413F,
        0.32389F, -1.87360F, -0.14435F, 1.77926F, 1.09966F, -0.12680F, -0.61386F, -0.09724F,
        -0.33095F, 1.12122F, 1.00791F, 1.52416F, 1.35004F, 1.32657F, 0.60950F, -1.13538F,
        -0.38654F, 0.06473F, 2.10669F, 0.27734F, -0.38359F, -1.91455F, -1.22676F, 0.05786F,
        0.97432F, 2.19967F, 0.50457F, 0.78976F, 0.95183F, -0.32414F, 0.49437F, -0.04506F,
        0.18993F, -0.07971F, 0.23889F, -0.09872F, -0.66036F, 0.05377F, 2.69638F, -0.08259F,
        -0.69210F, -1.08296F, -1.96504F, -2.31947F, -0.80161F, -0.80456F, -1.35556F, -0.05323F,
        -4.42658F, -0.30732F, -0.12043F, 0.11126F, 0.10771F, -0.14956F, -0.02218F, 0.41016F,
        1.16599F, 1.14629F, 1.12881F, 1.18676F, 1.24677F, 1.28695F, 1.11270F, 0.08233F,
        1.75440F, 0.49228F, -0.34858F, -0.17032F, 0.29288F, 0.47175F, 0.19055F, -1.56413F
    ];

    /// <summary>
    /// Gets the hidden layer biases of the 16x4 transform type model of the horizontal axis.
    /// Each hidden node has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType16x4HorizontalBias0 =>
    [
        -1.71227F, 0.47291F, -0.97536F, -0.66216F, 0.11729F, -0.21451F, 2.75281F, 0.04318F,
        2.03965F, 0.14618F, -0.70483F, -0.24517F, 1.14048F, 0.33308F, -1.10886F, 0.41184F
    ];

    /// <summary>
    /// Gets the output weights of the 16x4 transform type model of the horizontal axis.
    /// Each of the four one-dimensional transform scores has one row of hidden node weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType16x4HorizontalWeights1 =>
    [
        -1.17079F, 0.19096F, -1.05753F, -0.30803F, -1.21680F, -0.67255F, 1.60115F, 0.05972F,
        1.44759F, -0.04068F, -0.26331F, 0.31400F, 0.96923F, 0.33443F, -0.77215F, -0.91316F,
        -1.78928F, 0.21483F, -1.24008F, -0.46190F, -0.12127F, -0.62144F, 1.37593F, 0.08373F,
        1.56215F, 0.00279F, -0.14556F, 0.38710F, 0.96228F, 0.66433F, -0.51798F, -0.80738F,
        -0.18539F, 0.19377F, -1.03090F, -1.51044F, -0.59485F, -0.62589F, 1.90742F, 0.09078F,
        1.49113F, 0.00205F, -0.15918F, 0.40827F, 1.08553F, 0.43431F, 0.33519F, -1.12669F,
        -1.10274F, 0.80004F, -1.83599F, -0.53134F, 2.00515F, -0.32670F, 1.37124F, 0.51136F,
        1.62563F, 0.24787F, 0.31757F, 0.81751F, 1.57262F, 0.83214F, 1.04661F, -0.43819F
    ];

    /// <summary>
    /// Gets the output biases of the 16x4 transform type model of the horizontal axis.
    /// Each of the four one-dimensional transform scores has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType16x4HorizontalBias1 =>
    [
        2.32575F, 2.75703F, 1.12304F, 2.15567F
    ];

    /// <summary>
    /// Gets the hidden layer weights of the 16x4 transform type model of the vertical axis.
    /// Each hidden node has one row of input feature weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType16x4VerticalWeights0 =>
    [
        0.26047F, 0.99930F, 1.16484F, -0.28196F, -2.67483F, -0.21456F, -0.16854F, 0.46375F,
        1.47951F, 1.13735F, 1.12356F, 0.27385F, 0.50978F, 2.09967F, -1.47386F, 0.01950F,
        -0.06362F, 0.26014F, 1.04544F, -0.03099F, 0.07478F, -0.39701F, 0.05545F, 2.73633F,
        -0.56305F, -0.02208F, -0.44517F, -0.00897F, -0.17967F, -0.96622F, 0.42635F, -1.04784F
    ];

    /// <summary>
    /// Gets the hidden layer biases of the 16x4 transform type model of the vertical axis.
    /// Each hidden node has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType16x4VerticalBias0 =>
    [
        -0.52088F, 0.52844F, -1.03655F, -0.30974F, 2.59952F, -1.93604F, 0.00000F, 2.51787F
    ];

    /// <summary>
    /// Gets the output weights of the 16x4 transform type model of the vertical axis.
    /// Each of the four one-dimensional transform scores has one row of hidden node weights.
    /// </summary>
    private static ReadOnlySpan<float> TransformType16x4VerticalWeights1 =>
    [
        0.10916F, -0.21219F, -0.51340F, 0.69161F, 1.45988F, -1.36942F, -0.40899F, 1.05136F,
        -0.08486F, 0.10008F, -0.55304F, 0.88012F, 1.61177F, -1.64507F, 0.63428F, 1.15130F,
        -0.17287F, -0.18592F, -0.01143F, 0.88293F, 1.73326F, -1.63624F, 0.09359F, 1.18393F,
        0.26531F, 0.22378F, 0.15170F, 1.06965F, 1.26814F, -1.93873F, -0.00768F, 1.58309F
    ];

    /// <summary>
    /// Gets the output biases of the 16x4 transform type model of the vertical axis.
    /// Each of the four one-dimensional transform scores has one bias.
    /// </summary>
    private static ReadOnlySpan<float> TransformType16x4VerticalBias1 =>
    [
        2.34713F, 1.68667F, 1.25488F, 1.69812F
    ];

    /// <summary>
    /// Gets the compare/exchange network that sorts up to eight retained scores from largest to smallest.
    /// Each two consecutive values are the score indices of one compare/exchange step. The steps apply in order.
    /// </summary>
    private static ReadOnlySpan<byte> TransformTypeSort8 =>
    [
        0, 1, 2, 3, 4, 5, 6, 7, 0, 2, 1, 3, 4, 6, 5, 7, 1, 2, 5, 6, 0, 4, 3, 7,
        1, 5, 2, 6, 1, 4, 3, 6, 2, 4, 3, 5, 3, 4
    ];

    /// <summary>
    /// Gets the compare/exchange network that sorts up to sixteen retained scores from largest to smallest.
    /// Each two consecutive values are the score indices of one compare/exchange step. The steps apply in order.
    /// </summary>
    private static ReadOnlySpan<byte> TransformTypeSort16 =>
    [
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 0, 2, 1, 3, 4, 6, 5, 7,
        8, 10, 9, 11, 12, 14, 13, 15, 1, 2, 5, 6, 0, 4, 3, 7, 9, 10, 13, 14, 8, 12, 11, 15,
        1, 5, 2, 6, 9, 13, 10, 14, 0, 8, 7, 15, 1, 4, 3, 6, 9, 12, 11, 14, 2, 4, 3, 5,
        10, 12, 11, 13, 1, 9, 6, 14, 3, 4, 11, 12, 1, 8, 2, 10, 5, 13, 7, 14, 3, 11, 2, 8,
        4, 12, 7, 13, 3, 10, 5, 12, 3, 9, 6, 12, 3, 8, 7, 12, 5, 9, 6, 10, 4, 8, 7, 11,
        5, 8, 7, 10, 6, 8, 7, 9, 7, 8
    ];

    /// <summary>
    /// Prunes and orders two-dimensional transform candidates from residual energy and correlation.
    /// </summary>
    /// <param name="residual">The residual samples.</param>
    /// <param name="stride">The residual row stride.</param>
    /// <param name="transformSize">The transform size.</param>
    /// <param name="transformSet">The transform set of the block.</param>
    /// <param name="pruningLevel">The pruning level, one to five.</param>
    /// <param name="allowedMask">The transform types that are allowed before the model runs.</param>
    /// <param name="order">Receives the kept transform types, most likely first.</param>
    /// <returns>The transform types that stay allowed, one bit per type.</returns>
    private static ushort PruneInterTransformTypes(
        ReadOnlySpan<short> residual,
        int stride,
        Av1TransformSize transformSize,
        Av1TransformSetType transformSet,
        int pruningLevel,
        ushort allowedMask,
        Span<Av1TransformType> order)
    {
        ReadOnlySpan<float> thresholds = transformSize switch
        {
            Av1TransformSize.Size4x4 =>
                [0.00549F, 0.01306F, 0.02039F, 0.02747F, 0.03406F, 0.04065F, 0.04724F, 0.05383F, 0.06067F, 0.06799F, 0.07605F, 0.08533F, 0.09778F, 0.11780F],
            Av1TransformSize.Size8x8 =>
                [0.00037F, 0.00183F, 0.00525F, 0.01038F, 0.01697F, 0.02502F, 0.03381F, 0.04333F, 0.05286F, 0.06287F, 0.07434F, 0.08850F, 0.10803F, 0.14124F],
            Av1TransformSize.Size16x16 =>
                [0.01404F, 0.02000F, 0.04211F, 0.05164F, 0.05798F, 0.06335F, 0.06897F, 0.07629F, 0.08875F, 0.11169F],
            Av1TransformSize.Size4x8 =>
                [0.00183F, 0.00745F, 0.01428F, 0.02185F, 0.02966F, 0.03723F, 0.04456F, 0.05188F, 0.05920F, 0.06702F, 0.07605F, 0.08704F, 0.10168F, 0.12585F],
            Av1TransformSize.Size8x4 =>
                [0.00085F, 0.00476F, 0.01135F, 0.01892F, 0.02698F, 0.03528F, 0.04358F, 0.05164F, 0.05994F, 0.06848F, 0.07849F, 0.09021F, 0.10583F, 0.13123F],
            Av1TransformSize.Size8x16 =>
                [0.00037F, 0.00232F, 0.00671F, 0.01257F, 0.01965F, 0.02722F, 0.03552F, 0.04382F, 0.05237F, 0.06189F, 0.07336F, 0.08728F, 0.10730F, 0.14221F],
            Av1TransformSize.Size16x8 =>
                [0.00061F, 0.00330F, 0.00818F, 0.01453F, 0.02185F, 0.02966F, 0.03772F, 0.04578F, 0.05383F, 0.06262F, 0.07288F, 0.08582F, 0.10339F, 0.13464F],
            Av1TransformSize.Size4x16 =>
                [0.00232F, 0.00671F, 0.01257F, 0.01941F, 0.02673F, 0.03430F, 0.04211F, 0.04968F, 0.05750F, 0.06580F, 0.07507F, 0.08655F, 0.10242F, 0.12878F],
            Av1TransformSize.Size16x4 =>
                [0.00110F, 0.00525F, 0.01208F, 0.01990F, 0.02795F, 0.03601F, 0.04358F, 0.05115F, 0.05896F, 0.06702F, 0.07629F, 0.08752F, 0.10217F, 0.12610F],
            _ => []
        };

        if (thresholds.IsEmpty ||
            transformSet is not (Av1TransformSetType.InterSet1 or Av1TransformSetType.InterSet2))
        {
            return allowedMask;
        }

        int width = transformSize.GetWidth();
        int height = transformSize.GetHeight();
        int energyWidth = width <= 8 ? width : width >> 1;
        int energyHeight = height <= 8 ? height : height >> 1;
        InlineArray16<float> horizontalFeatureStorage = default;
        InlineArray16<float> verticalFeatureStorage = default;
        Span<float> horizontalFeatures = horizontalFeatureStorage;
        Span<float> verticalFeatures = verticalFeatureStorage;
        GetEnergyDistribution(residual, stride, width, height, horizontalFeatures, verticalFeatures);

        // The last feature of each axis is the correlation of adjacent residuals. A constant signal gives one.
        Av1ResidualBuilder.GetHorizontalVerticalCorrelation(
            residual, stride, width, height, out horizontalFeatures[energyWidth - 1], out verticalFeatures[energyHeight - 1]);

        InlineArray4<float> horizontalScoreStorage = default;
        InlineArray4<float> verticalScoreStorage = default;
        Span<float> horizontalScores = horizontalScoreStorage;
        Span<float> verticalScores = verticalScoreStorage;
        EvaluateTransformAxis(transformSize, false, horizontalFeatures[..energyWidth], horizontalScores);
        EvaluateTransformAxis(transformSize, true, verticalFeatures[..energyHeight], verticalScores);
        InlineArray16<float> scoreStorage = default;
        Span<float> scores = scoreStorage;
        float maximum = float.MinValue;
        for (int vertical = 0; vertical < 4; vertical++)
        {
            for (int horizontal = 0; horizontal < 4; horizontal++)
            {
                float score = verticalScores[vertical] * horizontalScores[horizontal];
                scores[(vertical * 4) + horizontal] = score;
                maximum = MathF.Max(maximum, score);
            }
        }

        // The loop approximates each exponential through the IEEE exponent field, after it subtracts the maximum. The correction
        // calibrates this approximation. The clamp at -10 prevents underflow. The scaled value rounds to the nearest integer, ties to
        // even. The sixteen values sum in four lanes: lane j adds values j, j + 4, j + 8 and j + 12 in turn. Then lanes 0 and 2 and
        // lanes 1 and 3 add before the two sums add. This order gives the same float sum as a four-lane vector sum on x64.
        const float exponentScale = (1 << 23) / 0.69314718056F;
        const int exponentBias = 127 << 23;
        const int exponentialCorrection = 60801;
        InlineArray4<float> laneStorage = default;
        Span<float> lanes = laneStorage;
        for (int index = 0; index < 16; index++)
        {
            float normalized = MathF.Max(scores[index] - maximum, -10F);
            float score = BitConverter.Int32BitsToSingle((int)MathF.Round(normalized * exponentScale) + exponentBias - exponentialCorrection);
            scores[index] = score;
            lanes[index & 3] = index < 4 ? score : lanes[index & 3] + score;
        }

        float sum = (lanes[0] + lanes[2]) + (lanes[1] + lanes[3]);

        for (int index = 0; index < 16; index++)
        {
            scores[index] /= sum;
        }

        ReadOnlySpan<byte> aggressiveness = transformSet == Av1TransformSetType.InterSet1
            ? [4, 6, 9, 9, 12]
            : [1, 3, 6, 6, 9];

        float threshold = thresholds[aggressiveness[pruningLevel - 1]];
        ReadOnlySpan<Av1TransformType> modelOrder =
        [
            Av1TransformType.DctDct, Av1TransformType.DctAdst, Av1TransformType.DctFlipAdst, Av1TransformType.VerticalDct,
            Av1TransformType.AdstDct, Av1TransformType.AdstAdst, Av1TransformType.AdstFlipAdst, Av1TransformType.VerticalAdst,
            Av1TransformType.FlipAdstDct, Av1TransformType.FlipAdstAdst, Av1TransformType.FlipAdstFlipAdst, Av1TransformType.VerticalFlipAdst,
            Av1TransformType.HorizontalDct, Av1TransformType.HorizontalAdst, Av1TransformType.HorizontalFlipAdst, Av1TransformType.Identity
        ];

        InlineArray16<float> retainedScoreStorage = default;
        Span<float> retainedScores = retainedScoreStorage;
        retainedScores.Fill(-1);
        order.Fill(Av1TransformType.Invalid);
        float maximumAllowed = 0;
        int maximumIndex = 0;
        float retainedSum = 0;
        int retainedCount = 0;
        ushort retainedMask = 0;
        for (int index = 0; index < 16; index++)
        {
            Av1TransformType type = modelOrder[index];
            if ((allowedMask & (1 << (int)type)) == 0)
            {
                continue;
            }

            float score = scores[index];
            if (score > maximumAllowed)
            {
                maximumAllowed = score;
                maximumIndex = index;
            }

            if (score >= threshold)
            {
                retainedMask |= (ushort)(1 << (int)type);
                retainedScores[retainedCount] = score;
                order[retainedCount++] = type;
                retainedSum += score;
            }
        }

        Av1TransformType maximumType = modelOrder[maximumIndex];
        if ((retainedMask & (1 << (int)maximumType)) == 0)
        {
            modelOrder.CopyTo(order);
            return (ushort)(1 << (int)maximumType);
        }

        // Fixed compare/exchange networks preserve the prescribed ordering, including ties.
        ReadOnlySpan<byte> pairs = retainedCount <= 8 ? TransformTypeSort8 : TransformTypeSort16;
        for (int pair = 0; pair < pairs.Length; pair += 2)
        {
            int first = pairs[pair];
            int second = pairs[pair + 1];
            if (retainedScores[first] < retainedScores[second])
            {
                (retainedScores[first], retainedScores[second]) = (retainedScores[second], retainedScores[first]);
                (order[first], order[second]) = (order[second], order[first]);
            }
        }

        if (pruningLevel >= 4)
        {
            float accumulatedScore = 0;
            float percentage = 0;
            float inverseSum = 100F / retainedSum;
            int count = 0;
            while (count < retainedCount && (percentage <= 30F || count < 2))
            {
                accumulatedScore += retainedScores[count++];
                percentage = accumulatedScore * inverseSum;
            }

            for (int index = count; index < retainedCount; index++)
            {
                retainedMask &= (ushort)~(1 << (int)order[index]);
            }
        }

        return retainedMask;
    }

    /// <summary>
    /// Computes the normalized horizontal and vertical energy projections of a residual block. The residual is downscaled to at most
    /// an 8x8 grid of squared-sample sums, which stay integers. The projections sum the grid as floats in a fixed order. Each horizontal
    /// feature adds the rows top to bottom, and each vertical feature adds the columns left to right.
    /// </summary>
    /// <param name="residual">The residual samples.</param>
    /// <param name="stride">The residual row stride.</param>
    /// <param name="width">The block width: four, eight or sixteen.</param>
    /// <param name="height">The block height: four, eight or sixteen.</param>
    /// <param name="horizontalFeatures">Receives the grid width minus one horizontal features.</param>
    /// <param name="verticalFeatures">Receives the grid height minus one vertical features.</param>
    internal static void GetEnergyDistribution(
        ReadOnlySpan<short> residual,
        int stride,
        int width,
        int height,
        Span<float> horizontalFeatures,
        Span<float> verticalFeatures)
    {
        if (!Vector256.IsHardwareAccelerated)
        {
            GetEnergyDistributionScalar(residual, stride, width, height, horizontalFeatures, verticalFeatures);
            return;
        }

        int heightShift = height <= 8 ? 0 : 1;
        int energyWidth = width <= 8 ? width : width >> 1;
        int energyHeight = height >> heightShift;

        // Each grid row is one eight-lane vector. Lanes past the grid width stay zero. A cell holds at most four
        // squared twelve-bit samples, so the 32-bit lanes cannot overflow.
        InlineArray8<Vector256<int>> grid = default;
        ref short residualBase = ref MemoryMarshal.GetReference(residual);
        for (int y = 0; y < height; y++)
        {
            ref short row = ref Unsafe.Add(ref residualBase, y * stride);
            Vector256<int> cells;
            if (width == 16)
            {
                // Two horizontally adjacent squares share a cell, which is one multiply-add of the row with itself.
                Vector256<short> samples = Vector256.LoadUnsafe(ref row);
                cells = Vector256_.MultiplyAddAdjacent(samples, samples);
            }
            else if (width == 8)
            {
                Vector256<int> samples = Vector256_.Widen(Vector128.LoadUnsafe(ref row));
                cells = samples * samples;
            }
            else
            {
                Vector128<int> samples = Vector128.WidenLower(
                    Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<long>(ref Unsafe.As<short, byte>(ref row))).AsInt16());

                cells = Vector256.Create(samples * samples, Vector128<int>.Zero);
            }

            grid[y >> heightShift] += cells;
        }

        Vector256<ulong> total = Vector256<ulong>.Zero;
        for (int y = 0; y < energyHeight; y++)
        {
            (Vector256<ulong> lower, Vector256<ulong> upper) = Vector256.Widen(grid[y].AsUInt32());
            total += lower + upper;
        }

        ulong totalEnergy = Vector256.Sum(total);
        if (totalEnergy == 0)
        {
            horizontalFeatures[..(energyWidth - 1)].Fill(1F / energyWidth);
            verticalFeatures[..(energyHeight - 1)].Fill(1F / energyHeight);
            return;
        }

        // Each lane of the horizontal sum is one column, so adding the rows in order keeps the reference's
        // floating-point order. The transposed grid gives the vertical sums the same property.
        InlineArray8<Vector256<float>> cellValues = default;
        Vector256<float> horizontal = Vector256<float>.Zero;
        for (int y = 0; y < energyHeight; y++)
        {
            cellValues[y] = Vector256.ConvertToSingle(grid[y]);
            horizontal += cellValues[y];
        }

        SimdUtils.Transpose(
            ref Unsafe.As<Vector256<float>, Vector256<int>>(ref cellValues[0]),
            ref Unsafe.As<Vector256<float>, Vector256<int>>(ref cellValues[1]),
            ref Unsafe.As<Vector256<float>, Vector256<int>>(ref cellValues[2]),
            ref Unsafe.As<Vector256<float>, Vector256<int>>(ref cellValues[3]),
            ref Unsafe.As<Vector256<float>, Vector256<int>>(ref cellValues[4]),
            ref Unsafe.As<Vector256<float>, Vector256<int>>(ref cellValues[5]),
            ref Unsafe.As<Vector256<float>, Vector256<int>>(ref cellValues[6]),
            ref Unsafe.As<Vector256<float>, Vector256<int>>(ref cellValues[7]));

        Vector256<float> vertical = Vector256<float>.Zero;
        for (int x = 0; x < energyWidth; x++)
        {
            vertical += cellValues[x];
        }

        Vector256<float> reciprocal = Vector256.Create(1F / totalEnergy);
        InlineArray8<float> values = default;
        (horizontal * reciprocal).StoreUnsafe(ref values[0]);
        ((ReadOnlySpan<float>)values)[..(energyWidth - 1)].CopyTo(horizontalFeatures);
        (vertical * reciprocal).StoreUnsafe(ref values[0]);
        ((ReadOnlySpan<float>)values)[..(energyHeight - 1)].CopyTo(verticalFeatures);
    }

    /// <summary>
    /// Computes the energy projections of <see cref="GetEnergyDistribution"/> one cell at a time, for hardware
    /// without 256-bit vector acceleration.
    /// </summary>
    /// <remarks>
    /// The grid has the same integer cells as the vector form. Each feature adds the same values in the same order:
    /// a horizontal feature adds its column top to bottom, and a vertical feature adds its row left to right. The
    /// float results are thus the same as the vector form.
    /// </remarks>
    /// <param name="residual">The residual samples.</param>
    /// <param name="stride">The residual row stride.</param>
    /// <param name="width">The block width: four, eight or sixteen.</param>
    /// <param name="height">The block height: four, eight or sixteen.</param>
    /// <param name="horizontalFeatures">Receives the grid width minus one horizontal features.</param>
    /// <param name="verticalFeatures">Receives the grid height minus one vertical features.</param>
    private static void GetEnergyDistributionScalar(
        ReadOnlySpan<short> residual,
        int stride,
        int width,
        int height,
        Span<float> horizontalFeatures,
        Span<float> verticalFeatures)
    {
        int widthShift = width <= 8 ? 0 : 1;
        int heightShift = height <= 8 ? 0 : 1;
        int energyWidth = width >> widthShift;
        int energyHeight = height >> heightShift;

        // Cell (x, y) sums the squares of the samples that map to it. A cell holds at most four squared twelve-bit
        // samples, so the 32-bit cells cannot overflow.
        InlineArray8<InlineArray8<int>> grid = default;
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<short> row = residual.Slice(y * stride, width);
            ref InlineArray8<int> cells = ref grid[y >> heightShift];
            for (int x = 0; x < width; x++)
            {
                int sample = row[x];
                cells[x >> widthShift] += sample * sample;
            }
        }

        ulong totalEnergy = 0;
        for (int y = 0; y < energyHeight; y++)
        {
            for (int x = 0; x < energyWidth; x++)
            {
                totalEnergy += (uint)grid[y][x];
            }
        }

        if (totalEnergy == 0)
        {
            horizontalFeatures[..(energyWidth - 1)].Fill(1F / energyWidth);
            verticalFeatures[..(energyHeight - 1)].Fill(1F / energyHeight);
            return;
        }

        float reciprocal = 1F / totalEnergy;
        for (int x = 0; x < energyWidth - 1; x++)
        {
            float sum = 0F;
            for (int y = 0; y < energyHeight; y++)
            {
                sum += grid[y][x];
            }

            horizontalFeatures[x] = sum * reciprocal;
        }

        for (int y = 0; y < energyHeight - 1; y++)
        {
            float sum = 0F;
            for (int x = 0; x < energyWidth; x++)
            {
                sum += grid[y][x];
            }

            verticalFeatures[y] = sum * reciprocal;
        }
    }

    /// <summary>
    /// Evaluates the four one-dimensional transform scores for one axis.
    /// </summary>
    /// <param name="transformSize">The transform size, which selects the model.</param>
    /// <param name="vertical">Whether the scores are for the vertical axis.</param>
    /// <param name="features">The energy and correlation features of the axis.</param>
    /// <param name="scores">Receives the four rounded scores.</param>
    private static void EvaluateTransformAxis(
        Av1TransformSize transformSize,
        bool vertical,
        ReadOnlySpan<float> features,
        Span<float> scores)
    {
        ReadOnlySpan<float> weights;
        ReadOnlySpan<float> bias;
        ReadOnlySpan<float> outputWeights;
        ReadOnlySpan<float> outputBias;
        switch (transformSize)
        {
            case Av1TransformSize.Size4x4:
                weights = vertical ? TransformType4x4VerticalWeights0 : TransformType4x4HorizontalWeights0;
                bias = vertical ? TransformType4x4VerticalBias0 : TransformType4x4HorizontalBias0;
                outputWeights = vertical ? TransformType4x4VerticalWeights1 : TransformType4x4HorizontalWeights1;
                outputBias = vertical ? TransformType4x4VerticalBias1 : TransformType4x4HorizontalBias1;
                break;
            case Av1TransformSize.Size8x8:
                weights = vertical ? TransformType8x8VerticalWeights0 : TransformType8x8HorizontalWeights0;
                bias = vertical ? TransformType8x8VerticalBias0 : TransformType8x8HorizontalBias0;
                outputWeights = vertical ? TransformType8x8VerticalWeights1 : TransformType8x8HorizontalWeights1;
                outputBias = vertical ? TransformType8x8VerticalBias1 : TransformType8x8HorizontalBias1;
                break;
            case Av1TransformSize.Size4x8:
                weights = vertical ? TransformType4x8VerticalWeights0 : TransformType4x8HorizontalWeights0;
                bias = vertical ? TransformType4x8VerticalBias0 : TransformType4x8HorizontalBias0;
                outputWeights = vertical ? TransformType4x8VerticalWeights1 : TransformType4x8HorizontalWeights1;
                outputBias = vertical ? TransformType4x8VerticalBias1 : TransformType4x8HorizontalBias1;
                break;
            case Av1TransformSize.Size8x4:
                weights = vertical ? TransformType8x4VerticalWeights0 : TransformType8x4HorizontalWeights0;
                bias = vertical ? TransformType8x4VerticalBias0 : TransformType8x4HorizontalBias0;
                outputWeights = vertical ? TransformType8x4VerticalWeights1 : TransformType8x4HorizontalWeights1;
                outputBias = vertical ? TransformType8x4VerticalBias1 : TransformType8x4HorizontalBias1;
                break;
            case Av1TransformSize.Size8x16:
                weights = vertical ? TransformType8x16VerticalWeights0 : TransformType8x16HorizontalWeights0;
                bias = vertical ? TransformType8x16VerticalBias0 : TransformType8x16HorizontalBias0;
                outputWeights = vertical ? TransformType8x16VerticalWeights1 : TransformType8x16HorizontalWeights1;
                outputBias = vertical ? TransformType8x16VerticalBias1 : TransformType8x16HorizontalBias1;
                break;
            case Av1TransformSize.Size16x8:
                weights = vertical ? TransformType16x8VerticalWeights0 : TransformType16x8HorizontalWeights0;
                bias = vertical ? TransformType16x8VerticalBias0 : TransformType16x8HorizontalBias0;
                outputWeights = vertical ? TransformType16x8VerticalWeights1 : TransformType16x8HorizontalWeights1;
                outputBias = vertical ? TransformType16x8VerticalBias1 : TransformType16x8HorizontalBias1;
                break;
            case Av1TransformSize.Size4x16:
                weights = vertical ? TransformType4x16VerticalWeights0 : TransformType4x16HorizontalWeights0;
                bias = vertical ? TransformType4x16VerticalBias0 : TransformType4x16HorizontalBias0;
                outputWeights = vertical ? TransformType4x16VerticalWeights1 : TransformType4x16HorizontalWeights1;
                outputBias = vertical ? TransformType4x16VerticalBias1 : TransformType4x16HorizontalBias1;
                break;
            case Av1TransformSize.Size16x4:
                weights = vertical ? TransformType16x4VerticalWeights0 : TransformType16x4HorizontalWeights0;
                bias = vertical ? TransformType16x4VerticalBias0 : TransformType16x4HorizontalBias0;
                outputWeights = vertical ? TransformType16x4VerticalWeights1 : TransformType16x4HorizontalWeights1;
                outputBias = vertical ? TransformType16x4VerticalBias1 : TransformType16x4HorizontalBias1;
                break;
            default:
                weights = TransformType16x16Weights0;
                bias = TransformType16x16Bias0;
                outputWeights = TransformType16x16Weights1;
                outputBias = TransformType16x16Bias1;
                break;
        }

        Av1NeuralNetwork.Predict(features, weights, bias, outputWeights, outputBias, scores);
    }
}
