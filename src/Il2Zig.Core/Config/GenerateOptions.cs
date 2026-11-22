using System.Collections.Immutable;
using Il2Zig.Core.Model.Naming;
using Il2Zig.Core.Model.Select;

namespace Il2Zig.Core.Config;

/// <summary>Doc 10 §2's <c>--field-offset-mode</c>: overrides doc 03 §6's heuristic for whether
/// field offsets in the metadata are raw values or pointers to values.</summary>
public enum FieldOffsetMode
{
    Pointers,
    Values,
}

/// <summary>
/// C-1: every <c>generate</c>/<c>symbols</c> flag from doc 10 §2, in one options model, plus the
/// <c>[project]</c>/<c>[last-run]</c> fields doc 10 §3's <c>il2zig.toml</c> also carries. This is
/// the type both <see cref="ArgParser"/> (CLI → options) and <see cref="TomlConfig"/>
/// (<c>il2zig.toml</c> ↔ options) produce/consume, so a flag typed on the command line and the same
/// flag read back from <c>il2zig.toml</c> end up as the identical value doc 10 §2's "All of these
/// are persisted to <c>il2zig.toml</c> on first generation" promises.
/// </summary>
/// <remarks>
/// <see cref="DryRun"/> and <see cref="AllowLowConfidence"/> are safety/inspection toggles doc 10 §2
/// still lists as ordinary flags, so they persist like every other field here (the doc's own words
/// leave no carve-out) — orchestration (C-4, out of this track's scope) decides whether a
/// regeneration run should actually honour a persisted <c>dry_run = true</c> or treat it as
/// CLI-only; that policy call is deliberately not made in this record.
/// </remarks>
public sealed record GenerateOptions(
    // [project]
    string? Name,
    string? Process,
    string Zig,
    string? Fingerprint,

    // [input]
    string? Game,
    string? Binary,
    string? Metadata,
    string? Decrypt,

    // Version & discovery overrides (doc 10 §2) — not in the doc 10 §3 sample's [project]/[input]
    // tables, so this track adds an [override] table for them (doc 13 lists no existing home).
    string? ForceVersion,
    ulong? CodeRegistration,
    ulong? MetadataRegistration,
    FieldOffsetMode? FieldOffsetMode,
    bool AllowLowConfidence,

    // [select] (doc 06 §6)
    SelectPreset Preset,
    ImmutableArray<string>? Images,
    ImmutableArray<string> Include,
    ImmutableArray<string> Exclude,
    SelectDepth Depth,

    // [emit] / output (doc 10 §2's "Output" table)
    string? Out,
    int MaxDeclsPerFile,
    OverloadNaming OverloadNaming,
    bool Hooks,
    string? Zhook,
    bool KeepLib,
    bool DryRun,

    // C-4: doc 10 §7.4's safety gate. CLI-only — never read from or written to il2zig.toml (a
    // one-time override of a safety check, not a project setting worth persisting).
    bool Force = false)
{
    /// <summary>The tool's every-flag-at-default starting point (doc 10 §2's stated defaults:
    /// <c>--preset game</c>, <c>--depth signatures</c> (via the game preset), <c>--max-decls-per-file 400</c>,
    /// <c>--overload-naming auto</c>, hooks on).</summary>
    public static GenerateOptions Default { get; } = new(
        Name: null,
        Process: null,
        Zig: "0.16.0",
        Fingerprint: null,
        Game: null,
        Binary: null,
        Metadata: null,
        Decrypt: null,
        ForceVersion: null,
        CodeRegistration: null,
        MetadataRegistration: null,
        FieldOffsetMode: null,
        AllowLowConfidence: false,
        Preset: SelectPreset.Game,
        Images: null,
        Include: SelectOptions.MatchEverything,
        Exclude: SelectOptions.DefaultExcludes,
        Depth: SelectDepth.Signatures,
        Out: null,
        MaxDeclsPerFile: 400,
        OverloadNaming: OverloadNaming.Auto,
        Hooks: true,
        Zhook: null,
        KeepLib: false,
        DryRun: false);

    /// <summary>The <c>[select]</c> half of these options, as <see cref="FilterPass"/> consumes it.
    /// <see cref="Images"/>, when set, replaces the preset's image rule (doc 06 §6.1).</summary>
    public SelectOptions ToSelectOptions() => new(Preset, Images, Include, Exclude, Depth);

    public NamingOptions ToNamingOptions() => new(OverloadNaming);
}
