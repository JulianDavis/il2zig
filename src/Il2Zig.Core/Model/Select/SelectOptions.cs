using System.Collections.Immutable;

namespace Il2Zig.Core.Model.Select;

/// <summary>Doc 06 §6's <c>depth</c>: what happens to a type referenced by an included symbol's
/// fields/signatures but not itself included.</summary>
public enum SelectDepth
{
    /// <summary>Referenced-but-excluded types stay <see cref="Emission.None"/> — a
    /// <see cref="TypeRef.Definition"/> pointing at one becomes <c>*anyopaque</c> in signatures.</summary>
    None,

    /// <summary>Such types are pulled in as <see cref="Emission.LayoutOnly"/>: name and field
    /// layout, no methods. The default.</summary>
    Signatures,

    /// <summary>Pull in the full transitive closure as <see cref="Emission.Full"/>.</summary>
    Transitive,
}

/// <summary>Doc 10 §2's <c>--preset</c>. <see cref="Custom"/> means the caller supplied explicit
/// <see cref="SelectOptions.ImageGlobs"/> (<c>--images</c>) rather than using a built-in preset's
/// image-selection rule.</summary>
public enum SelectPreset
{
    Custom,
    Game,
    All,
    Minimal,
}

/// <summary>
/// The resolved <c>[select]</c> configuration (doc 06 §6, doc 10 §2/§3) that
/// <see cref="FilterPass"/> consumes. <see cref="ImageGlobs"/> is <see langword="null"/> for the
/// three built-in presets (<see cref="SelectPreset.Game"/>/<see cref="SelectPreset.All"/>/
/// <see cref="SelectPreset.Minimal"/>) — Q4's "every non-framework image" rule is a computed
/// property of the actual set of images in a given <see cref="SymbolModel"/>, not a fixed glob
/// list, so <see cref="FilterPass"/> resolves it against the model. <c>--images</c> overrides a
/// preset with an explicit glob list (<see cref="SelectPreset.Custom"/>).
/// </summary>
public sealed record SelectOptions(
    SelectPreset Preset,
    ImmutableArray<string>? ImageGlobs,
    ImmutableArray<string> Include,
    ImmutableArray<string> Exclude,
    SelectDepth Depth)
{
    /// <summary>
    /// Doc 06 §6's default excludes: compiler-generated closures/iterators/anonymous types, which
    /// are numerous, meaningless to call directly, and would otherwise dominate the type list.
    /// </summary>
    /// <remarks>
    /// <c>*&lt;&gt;c*</c>, not <c>*.&lt;&gt;c*</c> (fixed after coordinator review, M3): a
    /// compiler-generated closure class is <b>always nested</b> inside the method/type that
    /// declares it, and doc 06's <see cref="TypeSymbol.FullName"/> format joins a nested type onto
    /// its declaring type with <c>+</c>, not <c>.</c> (<c>"Game.Outer+&lt;&gt;c"</c>) — a leading
    /// <c>*.</c> pattern never matches that <c>+</c>, so the original pattern excluded nothing on
    /// any real, non-synthetic type name. <c>GlobMatcherTests</c> in the test suite documents this
    /// exact boundary.
    /// </remarks>
    public static readonly ImmutableArray<string> DefaultExcludes = ["*<>c*", "*__DisplayClass*"];

    public static readonly ImmutableArray<string> MatchEverything = ["*"];

    /// <summary>
    /// Doc 06 §6 / Q4 (doc 13, decided M3 2026-09-24): every non-framework image, plus
    /// <c>UnityEngine.CoreModule</c> explicitly (it is otherwise classified as a framework image —
    /// see <see cref="FrameworkImages"/>), <c>depth = signatures</c>, default excludes. This is the
    /// tool's default (<c>il2zig generate</c> with no <c>--preset</c>).
    /// </summary>
    public static SelectOptions Game { get; } = new(SelectPreset.Game, null, MatchEverything, DefaultExcludes, SelectDepth.Signatures);

    /// <summary>Doc 06 §6 / Q4: the same non-framework images as <see cref="Game"/>, <b>without</b>
    /// the <c>UnityEngine.CoreModule</c> carve-out, <c>depth = none</c>.</summary>
    public static SelectOptions Minimal { get; } = new(SelectPreset.Minimal, null, MatchEverything, DefaultExcludes, SelectDepth.None);

    /// <summary>Every image, every type, full transitive closure, no excludes — the complete,
    /// unfiltered dump doc 06 §6 lists as the third preset.</summary>
    public static SelectOptions All { get; } = new(SelectPreset.All, null, MatchEverything, [], SelectDepth.Transitive);

    public static SelectOptions ForPreset(SelectPreset preset) => preset switch
    {
        SelectPreset.Game => Game,
        SelectPreset.All => All,
        SelectPreset.Minimal => Minimal,
        _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, "not a built-in preset; use the record constructor for Custom"),
    };
}

/// <summary>
/// Q4's framework-image classification (doc 13 Q4, decided M3 2026-09-24): the glob list that
/// decides whether an image counts as "framework" (BCL/Unity-runtime) for
/// <see cref="SelectPreset.Game"/>/<see cref="SelectPreset.Minimal"/>'s "every non-framework image"
/// rule. Matched against the image name with its extension stripped
/// (<see cref="ImageNames.WithoutExtension"/>).
/// </summary>
public static class FrameworkImages
{
    /// <summary>
    /// Justification per entry (S-1's M3 finding: <c>Assembly-CSharp*</c> can't be the rule because
    /// asmdef-split projects like Ethyrial have no such image):
    /// <list type="bullet">
    /// <item><c>mscorlib</c>, <c>netstandard</c> — the .NET Framework/.NET Standard BCL image
    /// names IL2CPP ships verbatim; never game code.</item>
    /// <item><c>System</c>, <c>System.*</c> — the rest of the BCL (<c>System.Core</c>,
    /// <c>System.Xml</c>, …) and, by the same prefix, <c>System.Private.CoreLib</c> on newer
    /// runtimes.</item>
    /// <item><c>Mono.*</c> — Mono runtime support assemblies (<c>Mono.Security</c>, …) bundled by
    /// IL2CPP's Mono-compatible base class library, not game code.</item>
    /// <item><c>Microsoft.*</c> — BCL-adjacent Microsoft assemblies (<c>Microsoft.CSharp</c>,
    /// dependency-injection/logging packages some games reference) — none of them are the game's
    /// own code, and a game assembly named <c>Microsoft.*</c> would be exceedingly unusual.</item>
    /// <item><c>Unity.*</c> — Unity package manager packages (<c>Unity.TextMeshPro</c>,
    /// <c>Unity.Burst</c>, <c>Unity.Mathematics</c>, …): framework in the same sense as
    /// <c>UnityEngine.*</c>, just a different naming convention Unity's package system uses.</item>
    /// <item><c>UnityEngine</c>, <c>UnityEngine.*</c> — the engine runtime and its per-module
    /// assemblies (<c>UnityEngine.CoreModule</c>, <c>UnityEngine.PhysicsModule</c>, …).
    /// <c>UnityEngine.CoreModule</c> is carved back in explicitly for <c>--preset game</c> because
    /// every game references <c>GameObject</c>/<c>Transform</c>/<c>MonoBehaviour</c> from it, and
    /// without it a generated mod can't even declare a <c>MonoBehaviour</c> subclass signature.</item>
    /// </list>
    /// </summary>
    public static readonly ImmutableArray<string> Globs =
    [
        "mscorlib",
        "netstandard",
        "System",
        "System.*",
        "Mono.*",
        "Microsoft.*",
        "Unity.*",
        "UnityEngine",
        "UnityEngine.*",
    ];

    public static bool IsFramework(string imageNameNoExtension) => GlobMatcher.MatchesAny(imageNameNoExtension, Globs);
}
