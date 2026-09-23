using Il2Zig.Core.Emit.Project;

namespace Il2Zig.Tests.Integration;

/// <summary>
/// T-5, doc 11 §3: "the single most valuable test in the project." Scaffolds a real project with
/// <see cref="ProjectScaffoldWriter"/>, adds a hand-written stub <c>gen/</c> (the emitter itself
/// is M5 and doesn't exist yet), and runs the pinned Zig over it exactly the way
/// <c>scripts/compile-gate.ps1</c> does: <c>zig fmt --check gen</c>, <c>zig build</c> with ZERO
/// warnings, <c>zig build verify</c>, and confirms the injector built too.
///
/// <see cref="SkippableFact"/>, never an early return: skips (never silently "passes") when the
/// pinned Zig or a zhook checkout isn't present on this machine, matching
/// <c>RealGameDiscoveryTests</c>'s own pattern elsewhere in this repo.
///
/// Deliberately NOT part of `dotnet test il2zig.sln`'s default run — these are real `zig build`
/// invocations (multi-second, hundreds of MB of RSS per S-6's own measurements) and doc 11 §7's
/// budget for <c>test.ps1</c> with no flags is "everything, in under two minutes". `test.ps1 -Gate`
/// runs this project explicitly (see the repo root `test.ps1`).
/// </summary>
public class CompileGateTests
{
    private static void SkipIfEnvironmentMissing()
    {
        Skip.IfNot(IntegrationTestEnvironment.PinnedZigPath is not null,
            "pinned Zig 0.16.0 not found (checked $env:IL2ZIG_ZIG and C:\\zig-x86_64-windows-0.16.0\\zig.exe)");
        Skip.IfNot(IntegrationTestEnvironment.ZhookDirectory is not null,
            "zhook checkout not found (checked $env:IL2ZIG_ZHOOK and C:\\Users\\Julian\\git\\zhook)");
    }

    private static string NewTempDir(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), prefix + "-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>
    /// C# raw string literals don't include a trailing newline after the last content line (it
    /// belongs to the closing delimiter's own line) — but `zig fmt` always wants one, so a literal
    /// copied in verbatim reads as "unformatted" for a reason that has nothing to do with the
    /// actual formatting. This is what makes <see cref="WriteStubGen"/>'s stub content agree with
    /// `zig fmt --check` without fighting C#'s raw-string trailing-newline rule file by file.
    /// </summary>
    private static void WriteZig(string path, string content) => File.WriteAllText(path, content.ReplaceLineEndings("\n") + "\n"); // raw literals inherit this file's checkout line endings

    /// <summary>
    /// A tiny, hand-written stand-in for what the M5 emitter will eventually produce: one type
    /// with a `Fields` struct, an `M` namespace with a real `Method` and a `NoCode`, matching doc
    /// 07 §4/§5's shape closely enough to exercise the real build graph. Not real generator
    /// output — there is no generator yet.
    /// </summary>
    private static void WriteStubGen(string projectDir)
    {
        var genDir = Path.Combine(projectDir, "gen");
        var typesDir = Path.Combine(genDir, "types");
        Directory.CreateDirectory(typesDir);

        WriteZig(Path.Combine(genDir, "app.zig"),
            """
            //! Stub barrel for the compile gate — not real generator output (M5 doesn't exist yet).
            pub const Spike_Example = @import("types/t0000.zig").Spike_Example;
            """);

        WriteZig(Path.Combine(typesDir, "t0000.zig"),
            """
            const il2cpp = @import("il2cpp");

            pub const Spike_Example = extern struct {
                pub const Self = @This();

                klass: *il2cpp.Il2CppClass,
                monitor: ?*anyopaque,
                fields: Fields,

                pub const Fields = extern struct {
                    health: f32,
                    target: ?*anyopaque,
                };

                pub const M = struct {
                    pub const TakeDamage = il2cpp.Method(0x1230, fn (
                        self: *Self,
                        amount: f32,
                        method: ?*const il2cpp.MethodInfo,
                    ) callconv(.c) void);

                    pub const Abstract = il2cpp.NoCode("abstract method has no implementation");
                };

                var _klass: ?*il2cpp.Il2CppClass = null;
                pub fn klassOf() *il2cpp.Il2CppClass {
                    if (_klass) |k| return k;
                    const k = il2cpp.classFromName("Assembly-CSharp.dll", "Spike", "Example") orelse
                        @panic("il2zig: class not found");
                    _klass = k;
                    return k;
                }
            };
            """);

        // doc 09 §5's load-bearing identity test, plus @offsetOf checks (doc 07 §7).
        WriteZig(Path.Combine(genDir, "verify.zig"),
            """
            const std = @import("std");
            const app = @import("app.zig");
            const il2cpp = @import("il2cpp");

            test "Spike.Example layout" {
                const T = app.Spike_Example;
                try std.testing.expectEqual(@as(usize, 0x10), @offsetOf(T, "fields"));
                try std.testing.expectEqual(@as(usize, 0x00), @offsetOf(T.Fields, "health"));
                try std.testing.expectEqual(@as(usize, 0x08), @offsetOf(T.Fields, "target"));
            }

            test "distinct RVAs produce distinct hook storage" {
                const Sig = fn (c_int) callconv(.c) c_int;
                try std.testing.expect(il2cpp.Method(0x1000, Sig) != il2cpp.Method(0x2000, Sig));
            }
            """);
    }

    private static void AssertZeroWarnings(string label, IntegrationTestEnvironment.ProcessOutput output)
    {
        Assert.True(output.ExitCode == 0, $"{label} exited {output.ExitCode}:\n{output.Combined}");
        // "Zero warnings, not 'no errors'" (doc 11 §3) — a clean exit code is not enough.
        Assert.DoesNotContain("warning", output.Combined, StringComparison.OrdinalIgnoreCase);
    }

    [SkippableFact]
    public void ScaffoldedProject_WithStubGen_CompilesCleanAndVerifies()
    {
        SkipIfEnvironmentMissing();
        var projectDir = NewTempDir("il2zig-gate");
        try
        {
            var options = new ScaffoldOptions(
                ProjectName: "GateSmoke",
                OutputDirectory: projectDir,
                ZhookDirectory: IntegrationTestEnvironment.ZhookDirectory!);

            var scaffold = ProjectScaffoldWriter.Write(options);
            Assert.True(scaffold.Ok, string.Join("; ", scaffold.Diagnostics));

            WriteStubGen(projectDir);

            var zig = IntegrationTestEnvironment.PinnedZigPath!;

            // zig fmt --check gen — the emitter must produce formatted output (doc 11 §3). Only
            // `gen/` is checked, never `lib/` — doc 11 §3's own gate pseudocode says
            // `zig fmt --check <tmp>/gen`, not the whole tree, and the vendored runtime library
            // (doc 09, owned by a concurrent track) is not this test's to reformat or judge.
            var fmtResult = IntegrationTestEnvironment.Run(zig, ["fmt", "--check", "gen"], projectDir);
            Assert.True(fmtResult.ExitCode == 0, $"zig fmt --check gen found unformatted files:\n{fmtResult.Combined}");

            var buildResult = IntegrationTestEnvironment.Run(zig, ["build"], projectDir);
            AssertZeroWarnings("zig build", buildResult);

            var verifyResult = IntegrationTestEnvironment.Run(zig, ["build", "verify"], projectDir);
            AssertZeroWarnings("zig build verify", verifyResult);

            // The DLL and the injector are both installed by the default `zig build` step
            // (build.zig's b.installArtifact for each) — confirm both artifacts actually exist
            // rather than only trusting the exit code.
            Assert.True(File.Exists(Path.Combine(projectDir, "zig-out", "bin", "GateSmoke.dll")),
                "zig build did not produce zig-out/bin/GateSmoke.dll");
            Assert.True(File.Exists(Path.Combine(projectDir, "zig-out", "bin", "inject.exe")),
                "zig build did not produce zig-out/bin/inject.exe");
        }
        finally
        {
            TryDelete(projectDir);
        }
    }

    private static void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup — a .zig-cache file locked by a lingering child process must
            // not fail an otherwise-passing test.
        }
    }
}
