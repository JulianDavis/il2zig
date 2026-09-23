using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Il2Zig.Core.Emit.Project;

/// <summary>
/// Computes a real <c>build.zig.zon</c> <c>fingerprint</c> the only way that actually works (doc
/// 08 §3, confirmed by <c>docs/spikes/S-6-build-template.md</c>): run the pinned Zig against the
/// rendered project and read the value it suggests.
///
/// This is not a fallback of convenience — it's the *only* mechanism available. The fingerprint
/// format (<c>packed struct(u64) { id: u32, checksum: u32 }</c> in Zig's own terms) is validated
/// entirely inside the compiler binary; grepping every <c>.zig</c> file shipped under
/// <c>lib/std</c> and <c>lib/compiler</c> in the pinned 0.16.0 release for <c>fingerprint</c>
/// finds nothing (only unrelated hits like <c>hash_map.zig</c>'s load-factor comments) — the
/// validation logic lives in the compiler frontend, which Zig does not ship as source. There is no
/// formula to reimplement.
///
/// Measured while building this resolver: re-running <c>zig build --help</c> against an identical
/// project with the intentionally-wrong placeholder fingerprint from the checked-in template
/// suggested a *different* 64-bit value each time, while the high 32 bits (presumably the
/// name-derived <c>id</c> half) stayed the same across runs for the same package name. Whatever
/// the low 32 bits encode, it is not purely a function of the name — so even "compute it once and
/// hard-code it forever" is not an option; each rendered project's fingerprint has to be resolved
/// against that project's own rendered <c>build.zig.zon</c>. Once resolved and written, doc 08 §1.1
/// says it is preserved across regenerations — this resolver is only ever invoked on first write.
/// </summary>
public static class ZigFingerprintResolver
{
    private static readonly Regex SuggestionPattern = new(
        @"use this value:\s*(0x[0-9a-fA-F]+)",
        RegexOptions.Compiled);

    /// <summary>
    /// Runs <paramref name="zigExecutablePath"/> against <paramref name="projectDirectory"/> (which
    /// must already contain a <c>build.zig.zon</c> with *some* syntactically valid but wrong
    /// fingerprint) and returns the value Zig reports as correct for that manifest's <c>.name</c>.
    /// </summary>
    /// <exception cref="ZigFingerprintException">
    /// Zig could not be run, or its output didn't contain the expected suggestion — e.g. because
    /// the placeholder fingerprint happened to already be valid (vanishingly unlikely, but then
    /// there is nothing to resolve) or a real compile error unrelated to the fingerprint occurred
    /// first.
    /// </exception>
    public static ulong Resolve(string zigExecutablePath, string projectDirectory)
    {
        var psi = new ProcessStartInfo
        {
            FileName = zigExecutablePath,
            WorkingDirectory = projectDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        // `--help` is the cheapest command that still forces Zig to load and validate
        // build.zig.zon as the root package manifest — confirmed by running it against a
        // directory containing only build.zig + build.zig.zon (no src/, no gen/): the fingerprint
        // error surfaces before Zig ever tries to read build.zig itself.
        psi.ArgumentList.Add("build");
        psi.ArgumentList.Add("--help");

        using var process = Process.Start(psi)
            ?? throw new ZigFingerprintException($"could not start '{zigExecutablePath}'");
        var stderr = process.StandardError.ReadToEnd();
        var stdout = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        var match = SuggestionPattern.Match(stderr + "\n" + stdout);
        if (!match.Success)
        {
            throw new ZigFingerprintException(
                "zig did not report a suggested fingerprint (is the placeholder already valid, " +
                "or did a different error occur first?). stderr:\n" + stderr);
        }

        var hex = match.Groups[1].Value[2..]; // strip "0x"
        return ulong.Parse(hex, System.Globalization.NumberStyles.HexNumber);
    }
}

public sealed class ZigFingerprintException(string message) : Exception(message);
