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
/// <param name="ZigExecutablePath">
/// Path to the pinned <c>zig.exe</c> (doc 08 §7). Required: the fingerprint Zig 0.16 accepts for a
/// given package name is not derivable from anything shipped in <c>lib/std</c> — grepped, it isn't
/// there; it lives in the compiler binary itself, which is not distributed as source. The only
/// approach doc 08 §3 sanctions (and <c>docs/spikes/S-6-build-template.md</c> confirms as the only
/// one that actually works) is to run the compiler once and read the value it suggests. See
/// <see cref="ZigFingerprintResolver"/>.
/// </param>
public sealed record ScaffoldOptions(
    string ProjectName,
    string OutputDirectory,
    string ZhookDirectory,
    string ZigExecutablePath,
    string ProcessName = "SomeGame.exe");
