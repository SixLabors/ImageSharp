// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.InteropServices;
using SixLabors.ImageSharp.Formats.Heif.Av1.Tiling;

namespace SixLabors.ImageSharp.Formats.Heif.Av1.Pipeline;

/// <content>
/// Provides rectangular partition classification from unsplit costs and source variance.
/// </content>
internal static partial class Av1IntraSuperblockEncoder
{
    /// <summary>
    /// Gets the 8-sample classifier's hidden weights.
    /// </summary>
    private static ReadOnlySpan<float> Rectangle8Weights0 =>
    [
        0.22151F, 0.99424F, 0.23415F, -1.13841F, -0.11277F, 0.09530F, 0.14769F, -1.18895F,
        -0.96640F, -0.21421F, -0.13974F, 0.03236F, 0.15777F, -0.03176F, 0.02729F, -0.37344F,
        -0.01727F, -0.05469F, 0.19402F, -3.45508F, 0.90106F, -2.91557F, 0.19379F, 0.14356F,
        -0.13291F, 0.05734F, -0.03032F, -0.13060F, 0.35744F, 1.31630F, -1.54493F, -0.20749F,
        -0.24413F, -0.04524F, -0.12400F, 1.08305F, -0.21596F, 0.76244F, 1.10616F, -1.71706F,
        0.05768F, 0.10966F, 0.00949F, -0.12680F, 0.00699F, -0.11522F, -0.38566F, 0.34283F,
        -0.35266F, -0.40643F, -0.22462F, 0.32300F, -0.39737F, -0.20587F, -0.16096F, 1.07543F,
        0.30314F, -1.35659F, -0.38212F, 0.45857F, 0.76615F, 0.16819F, -1.24459F, 0.39677F,
        0.87436F, -2.33757F, 1.27471F, 0.27488F, 0.01019F, -0.01221F, -0.07461F, -0.14577F,
        -0.01231F, -0.64426F, -1.02733F, -1.96242F, 0.95143F, -0.06777F, -1.13868F, 0.01354F,
        -0.75590F, -0.78222F, -0.07453F, 0.61788F, 0.56899F, 1.17144F, 0.70899F, 0.48568F,
        0.11266F, 0.81579F, -0.03929F, 0.01088F, 0.33599F, -0.22401F, -0.49654F, -0.02598F,
        0.04509F, -0.08217F, -0.30687F, 0.19851F, -2.96860F, -2.30698F, 0.01848F, 0.11801F,
        0.06614F, 0.01673F, -0.11002F, -0.08168F, 0.09204F, -0.06379F, 0.27972F, -0.31716F,
        -0.00566F, -0.13651F, -0.37276F, 0.01511F, -0.23697F, 0.21696F, -0.19480F, 0.60758F,
        -0.43506F, -0.02247F, -1.45073F, 0.84442F, -0.94018F, 0.32550F, 0.03985F, -0.06581F,
        0.21665F, 0.79472F, -2.41080F, 0.04788F, -0.09492F, -0.10677F, 0.07250F, 0.14329F,
        -0.37319F, 0.53043F, -0.49108F, 0.25792F, -0.36569F, -0.28669F, -0.18416F, -0.52385F,
        -1.17081F, -1.32153F, -1.13403F, -0.26196F, 0.93379F, 0.72115F, 0.54464F, 0.27642F,
        0.04757F, 2.01629F, 1.55787F, -0.11665F, 1.00722F, -0.24352F, 0.53308F, 0.57719F,
        0.39344F, 0.19174F, 0.06339F, -0.02530F, 0.07724F, -0.32416F, -0.26992F, -0.35887F,
        -0.35285F, -0.33379F, -0.37475F, -0.77335F, 1.70027F, -1.52153F, -0.26503F, 0.97552F,
        -2.96705F, -0.91220F, -0.11827F, 0.00406F, -0.14514F, 0.18417F, -0.20874F, 0.27293F,
        -0.34072F, -0.34838F, -0.19054F, -0.29806F, -0.27960F, -0.19293F, -0.18275F, -0.05902F,
        0.58625F, -0.05470F, -0.48814F, -0.45382F, -0.05959F, 2.01250F, -0.30014F, 0.69546F,
        -1.24180F, 1.34923F, 0.20337F, 0.16850F, 0.07187F, 0.72630F, -0.15380F, -2.40973F,
        -2.73561F, -1.71375F, -1.61695F, 0.50052F, 0.09730F, 0.00579F, 0.06133F, -0.06512F,
        -0.61439F, -1.16173F, -0.58716F, 1.60438F, 0.23242F, 0.91847F, 0.49041F, -0.16277F,
        -0.02574F, -0.64593F, 1.17028F, 0.46852F, 0.14926F, 0.73853F, -0.78521F, 0.05959F,
        -0.35590F, 0.02039F, 0.10812F, -0.28650F, 1.34038F, -0.72188F, 0.62385F, -0.35271F,
        -0.39599F, 0.41543F, 0.53124F, -0.23510F, -0.15480F, -0.05066F, -0.33529F, 0.05238F,
        -0.35311F, -0.26983F, -0.39764F, 0.01085F, 0.26593F, -0.18411F, -0.29945F, 0.50090F,
        -0.03397F, 0.78562F, -0.33068F, 1.21308F, -2.23273F, -0.33366F, -0.15164F, -1.13270F,
        0.17394F, 0.65567F, 0.76496F, 0.44325F, 0.01368F, -0.33619F, -0.64256F, 0.64478F,
        0.84553F, 1.74183F, 0.22563F, -0.14550F, -0.16258F, 0.03010F, 0.49922F, 0.64575F,
        -0.29187F, -0.10348F, -1.43619F, -0.56540F, -0.14779F, 0.04616F, 0.87411F, -1.08228F
    ];

    /// <summary>
    /// Gets the 8-sample classifier's hidden biases.
    /// </summary>
    private static ReadOnlySpan<float> Rectangle8Bias0 =>
    [
        0.33919F, -0.03003F, 0.79073F, -0.18508F, 0.00668F, -0.12017F, 0.35362F, -0.51642F,
        0.06536F, 0.41668F, -0.06509F, 0.94606F, -0.15385F, 0.14936F, 1.46274F, -0.06961F,
        2.82537F, -1.95576F, -0.09457F, 0.02042F, -0.07480F, -0.55083F, 0.26170F, 4.39883F,
        0.33999F, -0.10502F, 0.70884F, -0.06992F, -0.22638F, 1.40940F, -0.09309F, 0.05828F
    ];

    /// <summary>
    /// Gets the 8-sample classifier's output weights.
    /// </summary>
    private static ReadOnlySpan<float> Rectangle8Weights1 =>
    [
        0.09209F, 0.26236F, 0.62136F, 0.76324F, -1.14678F, 0.42289F, -0.08895F, -0.97267F,
        2.05958F, 0.00843F, 0.35335F, 1.12096F, -0.11679F, 0.07350F, -1.23231F, -0.61990F,
        1.51379F, -1.99450F, 0.22441F, 2.41974F, -0.30488F, -0.37869F, 0.47168F, -3.70132F,
        0.00061F, 0.19432F, 0.11512F, 0.26200F, -0.35285F, 0.37985F, 0.90571F, 0.27344F,
        0.74840F, -0.17965F, -2.51433F, 0.59235F, 1.16670F, -0.53446F, 0.67897F, 0.04505F,
        -0.86874F, 0.45361F, -0.35033F, 1.21283F, 0.31426F, -0.20841F, 0.56757F, 0.45909F,
        -1.23683F, 0.09835F, -0.17214F, -0.96323F, 0.01138F, -0.50233F, 0.30104F, 2.01814F,
        1.15821F, -0.11947F, 0.74574F, -0.30714F, -0.39646F, -1.30086F, -0.88541F, -0.12259F,
        -0.54977F, 0.30069F, 1.84299F, -0.95141F, -0.65887F, -0.25888F, -0.63265F, 1.29531F,
        -0.56672F, 0.10837F, -0.21297F, -2.19131F, 0.01156F, 0.51912F, 0.46704F, 0.42810F,
        -0.59271F, 0.98469F, -0.17914F, -1.91163F, -0.32807F, 0.48199F, -0.99525F, 1.67108F,
        -0.87631F, -0.60258F, -0.78731F, -0.32877F, 0.44237F, 0.01087F, 0.07489F, -0.28224F
    ];

    /// <summary>
    /// Gets the 8-sample classifier's output biases.
    /// </summary>
    private static ReadOnlySpan<float> Rectangle8Bias1 =>
    [
        1.70665F, -0.77954F, -0.92709F
    ];

    /// <summary>
    /// Gets the 16-sample classifier's hidden weights.
    /// </summary>
    private static ReadOnlySpan<float> Rectangle16Weights0 =>
    [
        -0.18480F, -0.05410F, -0.18957F, 0.15451F, -0.38649F, -0.26162F, -0.22727F, -0.38555F,
        -0.36738F, 0.74384F, -1.85999F, 0.98491F, -0.72119F, 1.77321F, 0.39983F, 0.96314F,
        0.23695F, 0.30200F, 0.30629F, -0.47617F, -1.43320F, -1.81730F, 0.36554F, -0.07142F,
        -1.27242F, -1.27697F, 0.00110F, -0.32179F, 0.27460F, 0.45428F, 0.15308F, -0.73906F,
        -0.28577F, -0.01238F, -0.16958F, -0.85390F, 1.05484F, -1.62812F, 0.77632F, -0.27327F,
        -0.32527F, 0.32726F, 1.73255F, 0.53763F, 0.59121F, -0.39068F, -0.32451F, -0.31869F,
        0.17777F, 0.07519F, -0.18066F, -0.11250F, -0.14616F, -0.16882F, -0.04099F, -0.67959F,
        0.39674F, -0.08596F, 0.18587F, -2.04097F, -1.73993F, 1.57212F, 1.42410F, -1.36762F,
        -0.41485F, -1.12103F, 0.56959F, 0.11500F, 0.48945F, -0.13585F, 1.22125F, 0.67071F,
        -1.11812F, -0.20660F, -0.52856F, 0.70663F, 0.74382F, 0.61114F, -0.11454F, 1.14687F,
        0.80322F, -0.45965F, -0.44466F, -0.05830F, 0.13206F, -0.53750F, -0.11324F, -0.37971F,
        -0.13491F, -0.21268F, 1.93407F, 1.34433F, 2.49427F, 2.91955F, 1.71730F, 0.03295F,
        0.03587F, -0.14550F, 0.08189F, -0.38655F, -0.35432F, -0.62706F, -0.01849F, -0.57882F,
        -0.60438F, -1.01334F, -0.57302F, 0.22592F, 0.05916F, -0.05305F, -0.89824F, -0.52969F,
        -0.24542F, 0.27029F, -0.40924F, -0.82452F, -0.60665F, -5.03025F, 0.83302F, 1.83695F,
        2.19716F, 2.31001F, 0.03657F, 0.00063F, -0.04379F, 0.05835F, -0.08623F, 0.20557F,
        -0.17791F, 0.07874F, -0.25456F, -0.19513F, -0.27753F, -0.31982F, 0.00245F, -0.33183F,
        0.26059F, -0.22165F, 0.37582F, -0.30411F, -0.22639F, -0.14739F, -0.20201F, -0.37507F,
        -1.30653F, 0.49570F, 1.03673F, 0.66139F, 0.44941F, -0.44461F, -0.50376F, -0.49664F,
        0.18608F, -0.26175F, 0.14844F, 0.78715F, -0.70344F, -0.87624F, -0.98535F, -0.35346F,
        0.37094F, -0.43135F, -0.22571F, 3.46263F, 3.13580F, -1.33203F, -0.15247F, -0.15866F,
        -0.11214F, 0.12211F, 0.03964F, -1.87597F, -4.81597F, -4.80195F, -4.98096F, -5.62336F,
        -0.05337F, -0.00943F, 0.00792F, 0.02742F, 1.05679F, 2.41455F, 0.85382F, 1.42504F,
        0.58096F, 0.21443F, 1.02694F, 1.06746F, 1.20242F, 0.60767F, 1.98667F, -0.80879F,
        -0.63495F, 1.95508F, 0.23952F, -0.15019F, -0.16097F, 0.30155F, -3.42407F, -1.34998F,
        9.07689F, -2.22559F, 2.22562F, -0.03348F, -0.05229F, 0.05931F, 0.03042F, -0.18068F,
        -0.05732F, -0.33010F, -0.32279F, -0.26607F, -0.02723F, -0.04067F, 0.08700F, -0.16366F,
        -0.24935F, -0.69124F, 0.58508F, 0.50654F, 0.04492F, 1.38340F, -1.51487F, 1.72889F,
        -1.95618F, -3.65013F, -1.38525F, -3.05516F, -2.40448F, 2.47467F, 0.03784F, 0.08052F,
        -0.01971F, -0.08918F, -0.84997F, -0.55302F, -1.07861F, -0.62626F, 0.61751F, -0.11012F,
        -0.24185F, -0.39201F, -1.85390F, -0.31261F, -0.11927F, 0.15671F, -0.23450F, -0.14916F,
        -0.31715F, -0.19350F, 0.01795F, -0.11533F, -0.05799F, -0.03142F, 0.20218F, -0.39499F,
        -0.33859F, -0.13201F, -0.19527F, -0.28459F, -0.20346F, 0.89457F, -2.22103F, -2.37455F,
        -2.00221F, 2.44553F, 0.33915F, 0.50047F, -0.34625F, -0.19667F, -0.56333F, -0.84328F,
        1.25767F, -1.70297F, 1.00482F, -0.00103F, -1.40813F, 0.21311F, 0.39230F, -0.07302F,
        -3.49100F, 1.60675F, -2.90692F, 0.11022F, 0.13507F, -0.13308F, 0.15201F, -0.05573F
    ];

    /// <summary>
    /// Gets the 16-sample classifier's hidden biases.
    /// </summary>
    private static ReadOnlySpan<float> Rectangle16Bias0 =>
    [
        -0.16783F, -0.16023F, 0.52215F, -0.04109F, 2.00122F, -0.11633F, 0.25535F, 1.80638F,
        1.69273F, -0.25998F, -6.83550F, -0.79682F, -1.03466F, 1.42721F, 0.00000F, -0.00000F,
        -0.11665F, -0.12047F, -1.01497F, 7.27181F, -0.78548F, -1.39335F, -5.42248F, -0.10388F,
        0.07634F, 2.81012F, -0.57429F, -0.15629F, -0.12044F, 1.65478F, -0.75153F, 1.18441F
    ];

    /// <summary>
    /// Gets the 16-sample classifier's output weights.
    /// </summary>
    private static ReadOnlySpan<float> Rectangle16Weights1 =>
    [
        -0.26407F, 0.06322F, 0.87932F, 0.17772F, 0.71686F, -0.12283F, 0.08454F, 0.20098F,
        -0.31763F, -0.33178F, -4.59535F, -0.04367F, 0.17099F, 3.80486F, 0.16750F, 0.29218F,
        0.57234F, -0.96550F, -0.10599F, -4.91130F, -0.14658F, 0.95803F, -4.13925F, 0.24567F,
        0.25708F, 1.60547F, -1.03251F, -0.31053F, -0.05659F, -0.94121F, -0.68926F, -0.24738F,
        -0.38019F, 0.98950F, 0.13689F, 0.24504F, 0.49623F, 0.19980F, 0.38349F, 0.37481F,
        0.54540F, -0.02198F, 3.43385F, 1.02543F, -0.40921F, -3.07235F, 0.02996F, 0.00323F,
        -0.35414F, 0.71099F, 1.39334F, 2.43741F, -1.11007F, -0.22739F, -4.21757F, 0.11905F,
        0.00353F, -1.69637F, 0.45944F, -0.19884F, 0.03624F, 0.25729F, 0.23659F, -2.08405F,
        0.08573F, -0.53393F, -1.28103F, -0.53970F, -0.65465F, 0.31821F, -0.09884F, -0.69026F,
        -0.37284F, 0.04622F, 1.32973F, -0.15414F, 0.19138F, -0.67927F, -0.17658F, 0.36008F,
        -0.51832F, 0.09887F, -1.94414F, 2.95227F, 1.76937F, -0.26687F, 8.50976F, 0.26247F,
        0.60262F, -0.27910F, 0.30061F, -0.05117F, 0.16018F, 0.71195F, 0.57871F, 1.57794F
    ];

    /// <summary>
    /// Gets the 16-sample classifier's output biases.
    /// </summary>
    private static ReadOnlySpan<float> Rectangle16Bias1 =>
    [
        2.68750F, -1.31894F, -1.36768F
    ];

    /// <summary>
    /// Gets the 32-sample classifier's hidden weights.
    /// </summary>
    private static ReadOnlySpan<float> Rectangle32Weights0 =>
    [
        -0.54654F, -0.43537F, -0.10620F, -0.48051F, -0.43543F, -0.22737F, -0.15429F, -0.09858F,
        -0.09438F, 0.37306F, 0.23934F, -1.86375F, -1.18307F, -0.32995F, -0.09745F, 0.05431F,
        -0.13799F, 0.14734F, -0.33219F, 0.18057F, -0.23792F, -0.28126F, 0.02977F, -0.07431F,
        0.07860F, 0.00067F, -0.01927F, 1.01841F, -0.57739F, 0.08412F, -1.33843F, -1.05563F,
        -0.28693F, -0.39425F, -0.69572F, -0.16703F, 0.02808F, 0.11994F, -0.26267F, 0.19706F,
        -0.29707F, -0.25305F, -0.07050F, -0.02704F, -0.31528F, -0.42301F, 0.22496F, -0.37001F,
        -0.23319F, -0.11139F, -0.30513F, 0.04213F, -0.12550F, 0.02504F, 0.33245F, 0.01102F,
        -0.35950F, -0.05949F, -0.19590F, -0.27457F, -0.28339F, -0.15676F, -0.21538F, 0.65066F,
        0.28443F, -1.24943F, -3.00246F, -1.01897F, 0.09304F, 0.70052F, -0.12877F, 0.21120F,
        -0.37476F, 0.23261F, -0.28401F, 0.09837F, 0.00020F, -0.12106F, -0.32354F, -0.02472F,
        -0.19772F, 1.01886F, 0.16596F, -0.06532F, 1.72938F, 1.57754F, 0.55963F, 0.33246F,
        -0.20023F, 0.30715F, 0.08629F, 0.18945F, -0.45988F, -1.22610F, -0.05152F, -0.48859F,
        -1.02104F, -0.27315F, -0.57698F, 0.04157F, -0.92428F, -1.31268F, 1.78210F, 0.10291F,
        1.55042F, -1.26793F, 1.39042F, -1.43729F, 0.25600F, 5.21263F, 5.31955F, 5.19316F,
        5.43430F, 0.00294F, -0.00970F, -0.02333F, 0.00250F, 1.17672F, 6.27544F, 4.95973F,
        3.54009F, 4.51269F, 0.30750F, 0.78780F, -0.44741F, -0.76442F, 0.75050F, 0.58799F,
        0.03400F, -2.09859F, 1.67313F, 0.12503F, 0.28609F, 1.15809F, 2.46530F, -0.04898F,
        0.23072F, -0.12635F, -0.82097F, -0.63827F, 2.16779F, 1.77132F, 0.15434F, -1.06427F,
        0.06206F, -0.87732F, -0.61897F, -0.44593F, -0.77131F, -0.15979F, -0.02282F, -0.74381F,
        0.66052F, -0.22992F, 1.74638F, 1.29199F, -0.55464F, 0.98316F, 0.06665F, 0.50254F,
        -0.66292F, 0.17113F, -0.32633F, -1.85803F, -0.92759F, 4.44965F, 1.33057F, 0.02135F,
        -0.27446F, -0.26018F, -0.12613F, -0.14470F, -0.23355F, -0.09717F, -0.24123F, -0.05535F,
        -0.19146F, -0.36222F, -0.30458F, -0.40323F, 0.21779F, 0.14248F, -0.48630F, 0.18840F,
        0.11040F, 0.17287F, -0.51880F, 1.12466F, -0.38888F, -0.16421F, -0.31784F, -0.36112F,
        -0.25386F, -0.01636F, 0.10029F, -0.26881F, -0.17051F, -0.30903F, -0.08573F, -0.28774F,
        -0.01173F, -0.09706F, -0.23089F, -0.12922F, -0.17463F, -0.12433F, -0.23074F, 0.15220F,
        1.29826F, 0.23788F, 0.04189F, 2.66416F, 0.48815F, -0.06803F, 0.96742F, 1.27165F,
        -0.70348F, -0.09941F, -0.42948F, -0.20243F, -0.02364F, -0.26689F, -0.40629F, -0.68217F,
        -0.48073F, 2.43657F, -2.60191F, -1.82837F, 0.50440F, 0.71829F, 0.76491F, 0.28293F,
        0.20568F, 0.92642F, -0.02496F, 1.43637F, -0.24474F, -1.21030F, 0.54084F, 1.05130F,
        1.29572F, 0.03750F, -0.36894F, 0.74548F, -1.33857F, -0.84858F, 1.35230F, 0.80175F,
        0.66136F, 1.06473F, 0.18701F, 1.42413F, 0.04661F, -0.07820F, 0.64990F, -0.43595F,
        1.18304F, -0.11437F, -0.06365F, 0.03558F, 0.78260F, -1.74890F, 1.56217F, -1.23424F,
        4.59193F, -3.35072F, 0.01180F, -0.18296F, -0.20870F, 0.04510F, 1.52595F, -1.37402F,
        -0.33123F, -0.85957F, 0.80598F, 0.03743F, 0.02354F, 0.37707F, 1.62095F, -0.29627F,
        -0.31778F, -0.45789F, -0.14906F, 0.25315F, -0.10817F, -0.32610F, -0.40890F, 0.33984F
    ];

    /// <summary>
    /// Gets the 32-sample classifier's hidden biases.
    /// </summary>
    private static ReadOnlySpan<float> Rectangle32Bias0 =>
    [
        -0.17482F, 0.39042F, 0.00000F, 1.69677F, 0.08792F, -0.09301F, 0.13809F, 4.84061F,
        0.00000F, 0.40515F, 0.46246F, 0.20644F, -5.77478F, -1.54510F, 0.05660F, -0.32013F,
        0.23649F, 0.03778F, -2.53710F, -0.27869F, 0.45623F, -0.04155F, -0.18445F, -0.73405F,
        -0.50243F, 2.23191F, 1.93272F, -1.07032F, -0.27602F, -1.98063F, 0.20816F, -0.01315F
    ];

    /// <summary>
    /// Gets the 32-sample classifier's output weights.
    /// </summary>
    private static ReadOnlySpan<float> Rectangle32Weights1 =>
    [
        0.02827F, 1.02560F, -0.07137F, -0.31911F, 0.11365F, 0.13684F, -0.07816F, -5.23036F,
        -0.34340F, 0.84526F, -1.51845F, 0.07017F, -8.12570F, 6.24061F, 0.35739F, -0.09937F,
        -0.30978F, 0.22032F, 0.74968F, -0.34557F, 0.45547F, -0.16512F, 0.07118F, 1.66415F,
        0.41320F, -1.81533F, -1.96004F, 1.04666F, 0.84049F, 4.31009F, 0.68850F, 0.26322F,
        -0.24634F, -1.25889F, 0.31952F, 0.63632F, 0.05801F, -0.10664F, -0.21992F, 2.44386F,
        0.19526F, -0.09838F, 1.53049F, -0.26630F, 3.54126F, -3.40574F, 0.72730F, 0.04557F,
        0.92652F, 0.15522F, 2.35895F, -0.13347F, 0.56907F, 0.15352F, 0.01823F, -0.73939F,
        0.43104F, 1.90321F, 0.31267F, -0.51972F, 0.50094F, -3.98372F, -3.41518F, -0.48183F,
        0.26661F, 0.64146F, 0.14500F, -0.01695F, 0.16653F, -0.37846F, 0.08412F, 2.69714F,
        -0.20258F, -0.75786F, 0.11201F, 0.61878F, 4.22231F, -3.55330F, -1.14137F, -0.37722F,
        -0.28000F, -0.72581F, -2.62827F, -0.19448F, -0.59398F, -0.30136F, -0.17725F, -0.69630F,
        -0.41132F, 0.12208F, 2.11441F, -1.08794F, -1.41694F, 0.02620F, 2.18792F, 0.04271F
    ];

    /// <summary>
    /// Gets the 32-sample classifier's output biases.
    /// </summary>
    private static ReadOnlySpan<float> Rectangle32Bias1 =>
    [
        2.47332F, -1.65756F, -0.81573F
    ];

    /// <summary>
    /// Gets the 64-sample classifier's hidden weights.
    /// </summary>
    private static ReadOnlySpan<float> Rectangle64Weights0 =>
    [
        0.08972F, 4.09095F, -0.31398F, -2.43631F, -0.74767F, 1.42471F, 1.60926F, 1.44721F,
        1.88259F, 2.35375F, 1.88299F, 2.01109F, 0.98679F, 2.24131F, 0.06279F, -0.08315F,
        0.32107F, 0.91334F, -0.36569F, 5.55049F, 5.44943F, 5.20471F, 5.39099F, -0.01943F,
        -0.00284F, 0.02203F, -0.01309F, 1.41917F, 6.68460F, -6.15986F, 6.41341F, -3.20630F,
        -0.00567F, -0.00038F, 0.05960F, 0.04308F, 0.95366F, 3.48535F, 2.98266F, 4.11784F,
        3.44255F, 0.61630F, 0.71405F, 0.63945F, -0.00713F, 0.39193F, 1.91621F, 3.32755F,
        0.71674F, -0.11647F, 2.07090F, 2.64191F, 0.07949F, -0.05023F, 0.99935F, 0.83145F,
        0.75898F, -0.98764F, -0.58731F, 1.21734F, -0.08076F, -3.26780F, 1.66278F, 0.04189F,
        -0.33177F, -1.58648F, 1.00883F, -0.56132F, -2.34877F, 0.67056F, -2.32297F, -0.91641F,
        -1.02909F, 4.19781F, 3.87484F, 4.32778F, -1.97171F, -0.24734F, 0.00822F, 0.05892F,
        0.12697F, -3.62915F, -2.93127F, 7.94856F, -3.29311F, 3.26001F, -0.02231F, 0.02741F,
        0.05919F, 0.08190F, -1.49344F, -0.64475F, -0.24627F, 4.03324F, -1.14799F, -0.18465F,
        -0.17829F, 0.10394F, 0.08580F, -5.74721F, 4.42467F, 3.63964F, 3.00258F, -1.22744F,
        -0.29408F, 0.00767F, 0.12305F, 0.05249F, -0.17166F, -0.20120F, -0.32941F, -0.31901F,
        0.04628F, -0.35249F, -0.18272F, 0.03956F, -0.19329F, -0.33564F, 0.09856F, -0.00173F,
        -0.31751F, -0.05702F, -0.20558F, -0.31464F, -0.02488F, -0.00729F, -0.35854F, -0.14762F,
        -0.34897F, -0.12746F, 0.04011F, -0.24918F, -0.53516F, -0.28440F, -0.36789F, -1.34889F,
        -9.10044F, -9.19238F, 4.48042F, 6.54429F, -0.00226F, 0.00430F, 0.00321F, 0.00442F,
        0.87551F, -0.16224F, -0.22832F, -0.60640F, -0.28738F, 0.18062F, 0.22008F, -0.47406F,
        0.80302F, 0.12149F, 1.49530F, 1.05069F, -2.02985F, -0.92833F, 0.25616F, 0.12852F,
        3.51840F, 0.25226F, -2.63283F, -4.04386F, 8.46300F, -2.93408F, 0.44069F, 0.08276F,
        0.34482F, -0.22615F, 0.28666F, 3.02962F, -1.20055F, -1.04832F, -0.97632F, -0.99530F,
        1.44196F, 1.68550F, 0.49360F, 1.08155F, -0.26059F, -0.02876F, -0.27492F, -0.06205F,
        -0.09496F, -0.12314F, -0.30228F, -0.07453F, -0.38857F, 1.17443F, 2.41497F, 1.90537F,
        2.37716F, 2.91495F, -0.44455F, -0.51176F, 0.48195F, 0.53032F, 0.23696F, -1.06211F,
        1.47459F, -0.89029F, 0.29521F, 0.66291F, -0.42653F, 1.82308F, -1.30372F, -0.36192F,
        -3.40388F, -1.61476F, -2.29745F, -0.66886F, -2.08252F, -0.54552F, -4.06849F, 0.02948F,
        0.27297F, -4.81472F, 4.60404F, -0.11053F, 0.14765F, 0.02826F, -0.14688F, -0.07066F,
        -0.01224F, 1.20377F, 7.02725F, -6.02627F, 6.87255F, -3.14257F, 0.01074F, 0.02397F,
        -0.02359F, 0.01901F, 0.14956F, -1.67671F, 2.26714F, 2.57043F, -0.45888F, -1.60265F,
        -2.11475F, -2.74029F, -2.74658F, -0.35630F, -2.63013F, -2.14814F, -0.67266F, -1.56850F,
        0.57137F, -1.14428F, -0.34265F, -0.12521F, 0.01220F, -0.74906F, -0.19270F, 0.68110F,
        -0.24737F, -0.70568F, -1.64826F, -0.35847F, -0.15984F, -1.17932F, -8.72306F, -8.72834F,
        3.93701F, 6.17812F, -0.03191F, -0.00104F, 0.01402F, -0.00046F, -0.94517F, 1.51266F,
        -0.56318F, 0.72260F, -0.09253F, -0.09069F, -2.16695F, -0.23653F, 0.24418F, 2.21148F,
        -1.47954F, -1.01439F, 0.31536F, 0.77238F, -0.85083F, -0.15758F, -0.50886F, 0.09101F
    ];

    /// <summary>
    /// Gets the 64-sample classifier's hidden biases.
    /// </summary>
    private static ReadOnlySpan<float> Rectangle64Bias0 =>
    [
        0.91706F, -1.31328F, -5.16196F, 1.13191F, -0.98044F, -1.61122F, 1.03039F, -0.98537F,
        -4.45568F, -4.34802F, -0.92116F, 0.66836F, -0.10752F, -0.13065F, -0.35567F, -0.35693F,
        1.74941F, 1.17379F, -3.45555F, 5.66321F, -0.24917F, -1.11940F, -0.73656F, -0.19299F,
        -0.04181F, 1.11010F, -2.97859F, -0.16774F, 0.59835F, -0.31269F, -0.30585F, -1.66212F
    ];

    /// <summary>
    /// Gets the 64-sample classifier's output weights.
    /// </summary>
    private static ReadOnlySpan<float> Rectangle64Weights1 =>
    [
        0.58963F, 4.20320F, -8.62465F, -6.54014F, 5.41108F, 2.33581F, -0.10354F, -1.17753F,
        -3.45909F, -2.24722F, 2.20881F, 3.21971F, -0.09087F, -0.21624F, 0.16529F, -8.40985F,
        -1.60205F, -1.41538F, 4.41826F, -4.63069F, -0.27742F, 4.08710F, 0.26439F, -1.46028F,
        0.51234F, 6.25212F, -3.35650F, -1.21348F, 1.37201F, 8.89151F, 0.28859F, -0.97328F,
        -0.36196F, -2.71701F, 4.54196F, -0.62476F, -2.43814F, -1.34209F, 0.12850F, 1.73859F,
        3.09809F, -4.42434F, -1.82552F, -3.66420F, -0.31535F, 0.00968F, -0.02019F, 9.66824F,
        0.58835F, 1.50425F, 2.84487F, 2.55522F, 0.01409F, -2.27594F, -0.31800F, 0.91076F,
        -0.66808F, 0.33120F, -0.12460F, 0.64457F, -0.36416F, -10.30843F, 1.51013F, 2.06861F,
        -0.20989F, -0.87119F, 3.68642F, 7.33662F, -2.88037F, -0.52414F, -0.35036F, -0.45947F,
        -0.07406F, 6.46346F, -0.16031F, 0.27071F, 0.38845F, -0.21940F, 0.08583F, -1.39526F,
        0.50554F, 0.45279F, -6.61856F, 1.84069F, -0.19149F, -1.77235F, 0.75136F, 1.11797F,
        0.32677F, -7.10427F, 3.82908F, 1.04238F, -0.91435F, 1.93317F, -1.84946F, -0.48909F
    ];

    /// <summary>
    /// Gets the 64-sample classifier's output biases.
    /// </summary>
    private static ReadOnlySpan<float> Rectangle64Bias1 =>
    [
        0.32215F, -0.57522F, 0.25314F
    ];

    /// <summary>
    /// Gets the 128-sample classifier's hidden weights.
    /// </summary>
    private static ReadOnlySpan<float> Rectangle128Weights0 =>
    [
        -0.70901F, -3.03481F, 3.30604F, -1.28803F, -0.08610F, -0.33320F, -0.30716F, 0.25100F,
        0.14323F, -0.98422F, -0.89084F, -0.24508F, -1.10785F, -0.82524F, 0.11766F, -0.42777F,
        1.08965F, 4.35125F, -1.19388F, 4.22042F, 4.96306F, 6.32406F, 3.29899F, -0.90768F,
        0.05203F, 0.38467F, 1.74257F, -0.19918F, -0.11335F, 0.00140F, -0.42303F, -0.04419F,
        0.03583F, -0.05441F, -0.19586F, 0.01484F, -1.19964F, 0.25497F, 3.04502F, 0.05446F,
        -0.23253F, 0.00266F, 0.07117F, -2.78986F, -4.62953F, 1.45331F, 0.43923F, 0.92298F,
        -0.47736F, 1.49165F, 0.45942F, -1.99787F, 3.33510F, 0.17234F, 0.04024F, -1.42780F,
        0.23566F, -0.90970F, 1.18041F, -1.45865F, 2.30878F, -1.28507F, 1.87290F, 1.91186F,
        4.74826F, -3.70735F, 4.49808F, -4.72275F, -0.02696F, -0.02642F, -0.06093F, -0.01121F,
        -0.70683F, 2.69737F, -1.88563F, 2.48637F, 1.10922F, 0.74624F, 0.40308F, 2.06396F,
        1.39289F, 0.00909F, -2.05271F, -1.53539F, -1.38323F, 0.83303F, -0.32250F, 0.51172F,
        3.91249F, 1.66373F, 1.13184F, -2.22874F, -1.13448F, -0.11185F, 0.19387F, 0.36770F,
        -0.58933F, 0.22789F, 1.17307F, 0.77461F, 0.20817F, 0.33417F, 0.54037F, 0.32961F,
        -0.18456F, -9.78171F, -0.17216F, -3.44703F, -2.42158F, 0.51946F, 4.35949F, -0.73335F,
        -1.61515F, -0.29622F, -0.37617F, -0.42316F, 0.74922F, 1.44386F, 3.92704F, -3.76274F,
        4.19775F, -3.86958F, 0.00074F, -0.02418F, -0.12944F, 0.05857F, -0.85507F, 5.42546F,
        5.40338F, 5.54347F, 5.59791F, -0.01611F, 0.01618F, -0.01654F, -0.00270F, -0.39608F,
        -0.40410F, -0.24551F, 0.09124F, -0.34413F, -0.11504F, 0.12793F, -0.31523F, 0.09148F,
        -0.08567F, -0.05140F, -0.13310F, -0.81200F, 0.06882F, -0.52537F, -12.74048F, -0.45395F,
        -4.04775F, -1.84887F, -1.02573F, 0.32788F, 1.06828F, -1.25503F, -0.42693F, 2.01413F,
        -2.29103F, 0.62271F, 1.11764F, -1.83113F, -1.32325F, -1.65651F, -2.87826F, 1.46910F,
        0.60885F, 0.16079F, 0.00171F, -0.25658F, -0.25465F, -0.14149F, 0.19497F, -0.07866F,
        -0.37080F, -0.05778F, -0.08870F, -0.20491F, 0.84521F, -0.18214F, -1.38441F, -1.08932F,
        -1.76627F, 0.73172F, 0.05967F, 1.28057F, 3.42722F, 1.69287F, 0.77169F, 0.44528F,
        1.85513F, 0.07840F, 1.31252F, 2.89948F, 1.49489F, 0.15281F, 0.54708F, -1.14185F,
        -2.51063F, 0.36618F, -0.55322F, 0.96671F, 1.59470F, 1.38252F, 1.99697F, 0.03266F,
        -0.23200F, -0.01127F, -0.18918F, -0.37598F, -0.03119F, -0.36039F, -0.21192F, -0.11565F,
        -4.22635F, 1.41252F, 0.56608F, -0.08867F, 3.11924F, -0.54597F, -0.12504F, -0.05289F,
        -0.28665F, -0.58297F, -1.18362F, -0.76201F, -1.22011F, -0.58756F, 0.14740F, 1.43971F,
        0.98381F, -0.02998F, -0.40678F, -0.23047F, -0.12979F, 0.04003F, -0.22081F, -0.09294F,
        -0.15955F, -0.10379F, -0.10192F, -1.51316F, 2.39482F, -1.69975F, 3.58976F, -0.91032F,
        -0.03498F, 0.48982F, -0.13418F, 0.76256F, 1.61003F, -2.01676F, -1.24430F, -3.25763F,
        1.12314F, 2.00740F, 0.04613F, -0.14746F, -0.57374F, 3.44511F, -0.56767F, -4.08432F,
        -2.04894F, 2.35951F, -0.00458F, 0.18512F, 0.09916F, -0.04084F, -1.56207F, 1.38034F,
        4.17302F, -1.47326F, -2.03530F, -0.00210F, 0.27469F, -0.17423F, 0.86860F, 2.76195F,
        2.43269F, -3.57331F, 2.08715F, -1.44171F, -0.17389F, 2.26157F, -0.07852F, 2.02519F
    ];

    /// <summary>
    /// Gets the 128-sample classifier's hidden biases.
    /// </summary>
    private static ReadOnlySpan<float> Rectangle128Bias0 =>
    [
        2.53427F, 1.66678F, -0.84914F, -0.15070F, -1.74769F, 0.45218F, -0.26067F, 2.05916F,
        0.08978F, 5.30984F, 2.66243F, -1.62740F, 0.70018F, 1.96403F, -4.97152F, -0.05425F,
        -3.84474F, -1.28006F, 3.47490F, -0.08373F, 0.00225F, -1.40692F, -0.27569F, -0.30253F,
        0.77377F, -0.67636F, -0.26379F, 1.82348F, 0.66120F, 0.61119F, -1.42293F, 0.32676F
    ];

    /// <summary>
    /// Gets the 128-sample classifier's output weights.
    /// </summary>
    private static ReadOnlySpan<float> Rectangle128Weights1 =>
    [
        1.53453F, -0.23707F, 7.88368F, 0.33340F, 0.97523F, 1.38538F, -0.16746F, 4.42070F,
        3.18678F, -5.03545F, -2.27029F, -3.75719F, -0.26850F, -4.93432F, -8.75673F, 0.27398F,
        -5.77882F, -0.91616F, -2.62725F, -0.23961F, 0.31249F, 3.32134F, 0.25375F, -0.00394F,
        2.30213F, -0.14183F, 0.14544F, -1.42830F, 1.31101F, 3.99389F, -0.00017F, -2.90184F,
        -2.11444F, 2.16734F, -3.05133F, 0.39206F, 4.61489F, -2.88181F, -0.47745F, 2.86649F,
        -1.20621F, 3.70550F, 1.58029F, -4.58731F, -2.29350F, -0.76930F, 5.19135F, -0.22521F,
        -5.08782F, 2.17316F, 1.30563F, 0.16777F, -2.17767F, -2.09904F, 1.37001F, 0.25091F,
        -1.76743F, 1.57940F, 0.30544F, -2.39895F, -0.08532F, -1.77122F, 1.84010F, -0.88449F,
        0.79299F, -1.35368F, -4.54110F, 0.02244F, -5.11580F, 1.60883F, 0.29352F, -6.47042F,
        -1.81426F, 1.24013F, 0.90980F, 7.93977F, 2.12555F, 5.24720F, 4.19508F, 0.21499F,
        11.06045F, -0.74752F, 0.89396F, 0.26422F, 1.72332F, -1.25113F, -1.71136F, 0.13676F,
        -0.07867F, -0.96929F, 0.19911F, 3.58233F, -0.76470F, -2.24162F, -2.87465F, 3.18736F
    ];

    /// <summary>
    /// Gets the 128-sample classifier's output biases.
    /// </summary>
    private static ReadOnlySpan<float> Rectangle128Bias1 =>
    [
        1.09014F, -0.53317F, -0.55668F
    ];

    internal partial struct ModeDecision<TSample, TOperator>
        where TSample : unmanaged
        where TOperator : struct, IBlockEncodingOperator<TSample, TOperator>
    {
        /// <summary>
        /// Classifies horizontal and vertical partition searches after the square candidates.
        /// </summary>
        /// <param name="sourceLuma">The samples of the complete source luma plane, read once per frame pass.</param>
        /// <param name="sourceBlue">The samples of the complete source blue-difference plane, read once per frame pass.</param>
        /// <param name="sourceRed">The samples of the complete source red-difference plane, read once per frame pass.</param>
        /// <param name="midpoint">Storage for one row of mid-gray samples of the source variance.</param>
        /// <param name="blockOrigin">The luma block origin.</param>
        /// <param name="blockSize">The block size.</param>
        /// <param name="bestCost">The best partition cost of the block.</param>
        /// <param name="noneCost">The cost of the unsplit block.</param>
        /// <param name="sourceVariance">The source variance of the block.</param>
        /// <param name="splitNoneCosts">The unsplit costs of the four split children.</param>
        /// <param name="pruneHorizontal">Whether the horizontal partitions are dropped.</param>
        /// <param name="pruneVertical">Whether the vertical partitions are dropped.</param>
        private void PruneRectangularPartitions(
            ReadOnlySpan<TSample> sourceLuma,
            ReadOnlySpan<TSample> sourceBlue,
            ReadOnlySpan<TSample> sourceRed,
            Span<TSample> midpoint,
            Point blockOrigin,
            Av1BlockSize blockSize,
            long bestCost,
            long noneCost,
            int sourceVariance,
            ReadOnlySpan<long> splitNoneCosts,
            out bool pruneHorizontal,
            out bool pruneVertical)
        {
            SearchControl control = TOperator.CreateSearchControl(ref this);

            control.PruneRectangularPartitions(
                MemoryMarshal.AsBytes(sourceLuma),
                MemoryMarshal.AsBytes(sourceBlue),
                MemoryMarshal.AsBytes(sourceRed),
                MemoryMarshal.AsBytes(midpoint),
                blockOrigin,
                blockSize,
                bestCost,
                noneCost,
                sourceVariance,
                splitNoneCosts,
                out pruneHorizontal,
                out pruneVertical);
        }
    }

    /// <summary>Shares search decisions while typed workers process the native samples.</summary>
    internal readonly ref partial struct SearchControl
    {
        /// <summary>
        /// Classifies horizontal and vertical partition searches after the square candidates.
        /// </summary>
        /// <param name="sourceLuma">The samples of the complete source luma plane, read once per frame pass.</param>
        /// <param name="sourceBlue">The samples of the complete source blue-difference plane, read once per frame pass.</param>
        /// <param name="sourceRed">The samples of the complete source red-difference plane, read once per frame pass.</param>
        /// <param name="midpoint">Storage for one row of mid-gray samples of the source variance.</param>
        /// <param name="blockOrigin">The luma block origin.</param>
        /// <param name="blockSize">The block size.</param>
        /// <param name="bestCost">The best partition cost of the block.</param>
        /// <param name="noneCost">The cost of the unsplit block.</param>
        /// <param name="sourceVariance">The source variance of the block.</param>
        /// <param name="splitNoneCosts">The unsplit costs of the four split children.</param>
        /// <param name="pruneHorizontal">Whether the horizontal partitions are dropped.</param>
        /// <param name="pruneVertical">Whether the vertical partitions are dropped.</param>
        public void PruneRectangularPartitions(
            ReadOnlySpan<byte> sourceLuma,
            ReadOnlySpan<byte> sourceBlue,
            ReadOnlySpan<byte> sourceRed,
            Span<byte> midpoint,
            Point blockOrigin,
            Av1BlockSize blockSize,
            long bestCost,
            long noneCost,
            int sourceVariance,
            ReadOnlySpan<long> splitNoneCosts,
            out bool pruneHorizontal,
            out bool pruneVertical)
        {
            pruneHorizontal = false;
            pruneVertical = false;
            if (blockSize < Av1BlockSize.Block8x8 || bestCost >= 1000000000)
            {
                return;
            }

            // The cost ratios divide by a best cost of at least one, so a zero cost cannot make them infinite.
            bestCost = Math.Max(bestCost, 1);
            Span<float> features = stackalloc float[9];
            features[..5].Fill(1);
            if (noneCost > 0 && noneCost < 1000000000)
            {
                features[0] = (float)noneCost / bestCost;
            }

            for (int child = 0; child < 4; child++)
            {
                long cost = splitNoneCosts[child];
                if (cost > 0 && cost < 1000000000)
                {
                    features[child + 1] = (float)cost / bestCost;
                }
            }

            // The centered variance of each quarter is normalized against the complete block. Padded samples stay part of the coded
            // geometry. A crop to the visible image changes the features.
            int wholeVariance = Math.Max(sourceVariance, 1);
            Av1BlockSize childSize = Av1PartitionType.Split.GetBlockSubSize(blockSize);
            int halfWidth = blockSize.GetWidth() >> 1;
            for (int child = 0; child < 4; child++)
            {
                Point origin = new(blockOrigin.X + ((child & 1) * halfWidth), blockOrigin.Y + ((child >> 1) * halfWidth));
                features[child + 5] = (float)this.GetSourceVariance(sourceLuma, sourceBlue, sourceRed, midpoint, origin, childSize) / wholeVariance;
            }

            ReadOnlySpan<float> weights;
            ReadOnlySpan<float> biases;
            ReadOnlySpan<float> outputWeights;
            ReadOnlySpan<float> outputBiases;
            float threshold;
            switch (blockSize)
            {
                case Av1BlockSize.Block8x8:
                    weights = Rectangle8Weights0;
                    biases = Rectangle8Bias0;
                    outputWeights = Rectangle8Weights1;
                    outputBiases = Rectangle8Bias1;
                    threshold = 0.01F;
                    break;
                case Av1BlockSize.Block16x16:
                    weights = Rectangle16Weights0;
                    biases = Rectangle16Bias0;
                    outputWeights = Rectangle16Weights1;
                    outputBiases = Rectangle16Bias1;
                    threshold = 0.01F;
                    break;
                case Av1BlockSize.Block32x32:
                    weights = Rectangle32Weights0;
                    biases = Rectangle32Bias0;
                    outputWeights = Rectangle32Weights1;
                    outputBiases = Rectangle32Bias1;
                    threshold = 0.004F;
                    break;
                case Av1BlockSize.Block64x64:
                    weights = Rectangle64Weights0;
                    biases = Rectangle64Bias0;
                    outputWeights = Rectangle64Weights1;
                    outputBiases = Rectangle64Bias1;
                    threshold = 0.002F;
                    break;
                default:
                    weights = Rectangle128Weights0;
                    biases = Rectangle128Bias0;
                    outputWeights = Rectangle128Weights1;
                    outputBiases = Rectangle128Bias1;
                    threshold = 0.002F;
                    break;
            }

            InlineArray3<float> scoreStorage = default;
            Span<float> scores = scoreStorage;
            Av1NeuralNetwork.Predict(features, weights, biases, outputWeights, outputBiases, scores);

            // Subtract the largest score before exponentiation, then bound the negative tail.
            // The three classes represent neither direction, horizontal, and vertical respectively.
            float maximum = Math.Max(scores[0], Math.Max(scores[1], scores[2]));
            float sum = 0;
            for (int output = 0; output < 3; output++)
            {
                scores[output] = Numerics.Exp(Math.Max(scores[output] - maximum, -10F));
                sum += scores[output];
            }

            pruneHorizontal = scores[1] / sum <= threshold;
            pruneVertical = scores[2] / sum <= threshold;
        }
    }
}
