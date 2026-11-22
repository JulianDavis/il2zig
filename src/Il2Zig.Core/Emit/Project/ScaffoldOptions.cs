namespace Il2Zig.Core.Emit.Project;

/// <summary>
/// Everything <see cref="ProjectScaffoldWriter"/> needs to render the static part of a generated
/// project (doc 08). This is the "templates" half of <c>il2zig generate</c> — it knows nothing
/// about a game's symbols; <c>gen/**</c> is entirely the caller's problem (M5's emitter).
/// </summary>
/// <param name="ProjectName">
/// The Zig package/DLL name (doc 08 §2/§3 — <c>MyMod</c> in the templates). Must be a valid Zig
/// identifier: <see cref="ProjectScaffoldWriter"/> rejects anything else up front rather than
/// emitting a project that fails to compile on the first `.name = .&lt;this&gt;` line.
/// </param>
/// <param name="OutputDirectory">Directory to write into. Created if it doesn't exist.</param>
/// <param name="ZhookDirectory">
/// Absolute path to the zhook package root (the directory containing zhook's own
/// <c>build.zig.zon</c>). Used to compute the relative <c>.path</c> dependency (doc 08 §3).
/// </param>
/// <param name="ProcessName">
/// The target game's executable name, filled into <c>run_inject.addArg(...)</c> and the VS Code
/// attach-launch config (doc 08 §2, §6).
/// </param>
/// <param name="PackageId">
/// The low 32 bits of the <c>build.zig.zon</c> fingerprint (<see cref="ZigFingerprint"/>) — doc 08
/// §3: "generated once; preserved across regenerations". Pass the value a previous scaffold wrote
/// (once <c>il2zig.toml</c> exists to hold it, per C-4/M5) so a regenerated project's fingerprint
/// never changes; leave it <see langword="null"/> to generate a fresh random one, which is what
/// every *first* scaffold of a project should do. Must not be <c>0</c> or <c>0xFFFFFFFF</c> —
/// both reserved by Zig — if supplied.
/// </param>
/// <param name="ProjectDirectory">
/// The directory the project will finally live in, when <paramref name="OutputDirectory"/> is only a
/// staging area that gets copied there afterwards (<c>il2zig generate</c> does this). zhook's
/// relative <c>.path</c> — and whether it must be vendored — is computed from this directory, not
/// from the staging one. <see langword="null"/> means <paramref name="OutputDirectory"/> is final.
/// </param>
public sealed record ScaffoldOptions(
    string ProjectName,
    string OutputDirectory,
    string ZhookDirectory,
    string ProcessName = "SomeGame.exe",
    uint? PackageId = null,
    string? ProjectDirectory = null);
