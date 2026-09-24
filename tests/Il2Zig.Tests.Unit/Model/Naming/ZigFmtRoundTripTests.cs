using System.Diagnostics;
using System.Text;
using Il2Zig.Core.Model.Naming;
using Il2Zig.Tests.Unit.Emit;

namespace Il2Zig.Tests.Unit.Model.Naming;

/// <summary>
/// T-6 (doc 11 §5): every name in the hostile-name corpus, formatted through
/// <see cref="ZigIdentifiers.Format"/>, must survive as a real Zig declaration — <c>zig fmt --check</c>
/// accepts it (proves it tokenises/parses and is already canonically formatted) and
/// <c>zig ast-check</c> accepts it (proves it's valid Zig source, a cheaper full compile-gate
/// stand-in). Skips (not fails) when the pinned Zig 0.16.0 isn't on this machine, matching every
/// other Zig-dependent test in this repo (<see cref="ScaffoldTestEnvironment"/>).
/// </summary>
public class ZigFmtRoundTripTests
{
    [SkippableFact]
    public void NastyNamesCorpus_EmittedAsDeclarations_PassesZigFmtCheck()
    {
        var zig = ScaffoldTestEnvironment.PinnedZigPath;
        Skip.IfNot(zig is not null, "pinned Zig 0.16.0 not found on this machine.");

        var file = WriteZigFile();
        try
        {
            var fmt = RunZig(zig!, ["fmt", "--check", file]);
            Assert.True(fmt.ExitCode == 0, $"zig fmt --check failed:\n{fmt.Output}");
        }
        finally
        {
            File.Delete(file);
        }
    }

    [SkippableFact]
    public void NastyNamesCorpus_EmittedAsDeclarations_PassesZigAstCheck()
    {
        var zig = ScaffoldTestEnvironment.PinnedZigPath;
        Skip.IfNot(zig is not null, "pinned Zig 0.16.0 not found on this machine.");

        var file = WriteZigFile();
        try
        {
            var astCheck = RunZig(zig!, ["ast-check", file]);
            Assert.True(astCheck.ExitCode == 0, $"zig ast-check failed:\n{astCheck.Output}");
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static string WriteZigFile()
    {
        var sb = new StringBuilder();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var i = 0;

        foreach (var name in NastyNamesCorpus.Load())
        {
            // Control-character/lone-surrogate names hit the @"u_XXXX_…" fallback, which is
            // already exercised directly in ZigIdentifiersTests; the corpus file is plain text
            // read line-by-line, so it cannot carry those bytes anyway.
            var escaped = ZigIdentifiers.Format(name);
            if (!seen.Add(escaped))
            {
                continue; // two source names can legitimately escape to the same Zig spelling
            }

            sb.Append("pub const ").Append(escaped).Append(" = ").Append(i).Append(";\n");
            i++;
        }

        var path = Path.Combine(Path.GetTempPath(), $"il2zig-nasty-{Guid.NewGuid():N}.zig");
        // zig fmt always normalises to LF-only (this repo pins generated output to LF too — see
        // "Generated output is always LF" in git log); StringBuilder.AppendLine would use CRLF on
        // Windows and every line would then look "unformatted" to `zig fmt --check`.
        File.WriteAllText(path, sb.ToString());
        return path;
    }

    private static (int ExitCode, string Output) RunZig(string zigExe, IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo(zigExe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        using var process = Process.Start(psi) ?? throw new InvalidOperationException($"failed to start '{zigExe}'.");
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, stdout + stderr);
    }
}
