namespace Il2Zig.Core.Model;

/// <summary>
/// Naming, filtering/presets and <c>il2zig.toml</c> config diagnostics — doc 10 §6's
/// <c>IL2240</c>–<c>IL2299</c> sub-range of the symbol-model block (see the parent partial's
/// summary for the full <c>IL2200</c>–<c>IL2299</c> split). Every code below has a test that
/// triggers it (<c>tests/Il2Zig.Tests.Unit/Model/Naming/</c>, <c>…/Model/Select/</c>,
/// <c>…/Config/</c>).
/// </summary>
public static partial class DiagnosticCodes
{
    /// <summary>Doc 06 §3.5: an <c>Info</c> summary of how many symbols were renamed by collision
    /// resolution (flat-scope or member-scope), split into image-prefix (§3.5 step 1) vs. <c>_</c>/
    /// <c>_N</c> suffix (steps 2–3) renames — emitted once per naming run regardless of count.</summary>
    public const string NamingRenameSummary = "IL2240";

    /// <summary>
    /// Doc 06 §3.5: escalates <see cref="NamingRenameSummary"/> to a <c>Warning</c> when the
    /// <b><c>_</c>/<c>_N</c> suffix</b> rename count (doc 06 §3.5 steps 2–3, and every member-scope
    /// rename) exceeds 0.1% of all symbols — a rate that high suggests a systematic problem (a bad
    /// flat-name scheme, a schema mismatch) rather than the expected handful of honest collisions.
    /// <b>Image-prefix renames (step 1) are excluded from this count</b> (coordinator review, M3):
    /// the same full name existing in two assemblies, every image's own <c>&lt;Module&gt;</c>
    /// colliding with every other image's, and a vendored library shimming BCL type names (Sentry's
    /// <c>System.*</c> shims on Ethyrial) are the design's expected handling of a real, common
    /// phenomenon, not evidence of a bug — counting them here made this warning fire on every real
    /// multi-assembly game.
    /// </summary>
    public const string NamingRenameRateHigh = "IL2241";

    /// <summary>Doc 06 §3.1: a name contains a control character or a lone UTF-16 surrogate and was
    /// emitted using the <c>@"u_XXXX_…"</c> fallback form instead of its literal text
    /// (<see cref="Naming.ZigIdentifiers.Format"/>).</summary>
    public const string NamingFallbackEscape = "IL2242";

    /// <summary>Doc 10 §2 / §3: <c>--preset</c> or <c>[select].preset</c> named something other than
    /// <c>game</c>, <c>all</c> or <c>minimal</c>.</summary>
    public const string UnknownSelectPreset = "IL2243";

    /// <summary>Doc 10 §2 / §3: <c>--depth</c> or <c>[select].depth</c> named something other than
    /// <c>none</c>, <c>signatures</c> or <c>transitive</c>.</summary>
    public const string UnknownSelectDepth = "IL2244";

    /// <summary>Doc 10 §3: <c>il2zig.toml</c> is not syntactically valid TOML. Carries the parser's
    /// line/column in <see cref="Diagnostics.Diagnostic.Context"/>.</summary>
    public const string ConfigSyntaxError = "IL2260";

    /// <summary>Doc 10 §3: a key in <c>il2zig.toml</c> is not one this version of <c>il2zig</c>
    /// recognises — or (doc 10 §2) an unrecognised <c>--flag</c> on the command line, the CLI's
    /// equivalent mistake. Unknown keys/flags are rejected rather than silently ignored — the same
    /// reasoning as <see cref="Metadata.DiagnosticCodes.MalformedSchema"/> for schema TOML: a
    /// dropped key is how a stale flag ships unnoticed.</summary>
    public const string ConfigUnknownKey = "IL2261";

    /// <summary>Doc 10 §3 / §2: a key in <c>il2zig.toml</c>, or a command-line flag's argument, has
    /// the wrong type, or a string value that isn't one of its enum's legal spellings
    /// (<c>overload_naming</c>/<c>--overload-naming</c>, <c>depth</c>/<c>--depth</c>,
    /// <c>preset</c>/<c>--preset</c>, <c>--field-offset-mode</c>, …).</summary>
    public const string ConfigInvalidValue = "IL2262";

    /// <summary>Doc 10 §1/§2: a command is missing an argument it cannot run without. For
    /// <c>il2zig symbols</c> that is <c>-o &lt;file.json&gt;</c> and its inputs: <c>--game</c>, or both
    /// <c>--binary</c> and <c>--metadata</c> (<see cref="Config.ArgParser"/>). The CLI maps it to exit
    /// code 1, a usage error.</summary>
    public const string MissingRequiredArgument = "IL2263";

    /// <summary>Doc 10 §7.4: <c>il2zig generate --out &lt;dir&gt;</c> refuses to write into a
    /// non-empty directory that has no <c>il2zig.toml</c> — the one-time guard against generating
    /// into a source tree and clobbering an unrelated <c>gen/</c>/<c>lib/</c>. <c>--force</c>
    /// overrides it. The CLI maps it to exit code 1, a usage error.</summary>
    public const string OutputDirectoryNotEmpty = "IL2264";
}
