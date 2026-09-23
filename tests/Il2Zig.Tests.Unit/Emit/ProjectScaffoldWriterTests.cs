using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Emit.Project;

namespace Il2Zig.Tests.Unit.Emit;

public class ProjectScaffoldWriterTests
{
    private static void SkipIfEnvironmentMissing()
    {
        // No zig.exe requirement here any more: fingerprint computation is pure C# (ZigFingerprint)
        // since the coordinator's review corrected the "must run the compiler" premise — see
        // ZigFingerprintTests for that in isolation. These tests still need a real zhook checkout
        // to exercise ZhookPathResolver against real files.
        Skip.IfNot(ScaffoldTestEnvironment.ZhookDirectory is not null,
            "zhook checkout not found (checked $env:IL2ZIG_ZHOOK and C:\\Users\\Julian\\git\\zhook)");
    }

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "il2zig-scaffold-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void InvalidProjectName_FailsWithoutTouchingDisk()
    {
        var outDir = NewTempDir();
        try
        {
            var options = new ScaffoldOptions(
                ProjectName: "123-not-an-identifier",
                OutputDirectory: outDir,
                ZhookDirectory: @"C:\wherever");

            var result = ProjectScaffoldWriter.Write(options);

            Assert.False(result.Ok);
            Assert.Contains(result.Diagnostics, d => d.Code == "IL4001");
            Assert.Empty(Directory.EnumerateFileSystemEntries(outDir));
        }
        finally
        {
            Directory.Delete(outDir, recursive: true);
        }
    }

    [SkippableFact]
    public void Write_RendersEveryPlaceholder_AndProducesAValidFingerprint()
    {
        SkipIfEnvironmentMissing();
        var outDir = NewTempDir();
        try
        {
            var options = new ScaffoldOptions(
                ProjectName: "HealthMod",
                OutputDirectory: outDir,
                ZhookDirectory: ScaffoldTestEnvironment.ZhookDirectory!,
                ProcessName: "TotallyRealGame.exe");

            var result = ProjectScaffoldWriter.Write(options);

            Assert.True(result.Ok, string.Join("; ", result.Diagnostics));
            var scaffold = result.Unwrap();

            // Fingerprint: real (non-placeholder), and structurally a 64-bit value.
            Assert.NotEqual(0ul, scaffold.Fingerprint);
            var zon = File.ReadAllText(Path.Combine(outDir, "build.zig.zon"));
            Assert.DoesNotContain(ProjectScaffoldWriter.FingerprintPlaceholder, zon, StringComparison.Ordinal);
            Assert.Contains($"0x{scaffold.Fingerprint:x16}", zon, StringComparison.Ordinal);

            // Project name: replaced everywhere, not left over anywhere (build.zig.zon's
            // `.name = .HealthMod`, build.zig's `.name = "HealthMod"`, src/main.zig's log filename).
            Assert.Contains(".name = .HealthMod", zon, StringComparison.Ordinal);
            var buildZig = File.ReadAllText(Path.Combine(outDir, "build.zig"));
            Assert.Contains("\"HealthMod\"", buildZig, StringComparison.Ordinal);
            Assert.DoesNotContain("MyMod", buildZig, StringComparison.Ordinal);
            var mainZig = File.ReadAllText(Path.Combine(outDir, "src", "main.zig"));
            Assert.Contains("HealthMod.log", mainZig, StringComparison.Ordinal);
            Assert.DoesNotContain("MyMod", mainZig, StringComparison.Ordinal);

            // Process name: replaced in build.zig and the VS Code launch config.
            Assert.Contains("TotallyRealGame.exe", buildZig, StringComparison.Ordinal);
            Assert.DoesNotContain("SomeGame.exe", buildZig, StringComparison.Ordinal);
            var launchJson = File.ReadAllText(Path.Combine(outDir, ".vscode", "launch.json"));
            Assert.Contains("TotallyRealGame.exe", launchJson, StringComparison.Ordinal);

            // zhook path: a real relative path was substituted, not left as the doc's example.
            Assert.False(scaffold.ZhookVendored);
            Assert.NotNull(scaffold.ZhookRelativePath);
            Assert.Contains($".path = \"{scaffold.ZhookRelativePath}\"", zon, StringComparison.Ordinal);

            // Runtime library shipped alongside the templates.
            foreach (var name in TemplateManifest.RuntimeLibraryFiles)
            {
                Assert.True(File.Exists(Path.Combine(outDir, "lib", "il2cpp", name)), $"missing lib/il2cpp/{name}");
            }

            // gen/ is explicitly the caller's problem — the writer must not invent it.
            Assert.False(Directory.Exists(Path.Combine(outDir, "gen")));
        }
        finally
        {
            Directory.Delete(outDir, recursive: true);
        }
    }

    [SkippableFact]
    public void Write_WithExplicitPackageId_ProducesTheExactFingerprintAndEchoesTheIdBack()
    {
        // doc 08 §3: "generated once; preserved across regenerations" — a caller that persists
        // ScaffoldResult.PackageId and passes it back in as ScaffoldOptions.PackageId must get the
        // byte-identical fingerprint every time, which is what makes regeneration stable.
        SkipIfEnvironmentMissing();
        var outDir = NewTempDir();
        try
        {
            const uint id = 0x12345678;
            var options = new ScaffoldOptions(
                ProjectName: "StableMod",
                OutputDirectory: outDir,
                ZhookDirectory: ScaffoldTestEnvironment.ZhookDirectory!,
                PackageId: id);

            var result = ProjectScaffoldWriter.Write(options);

            Assert.True(result.Ok, string.Join("; ", result.Diagnostics));
            var scaffold = result.Unwrap();
            Assert.Equal(id, scaffold.PackageId);
            Assert.Equal((ulong)Crc32.Compute("StableMod") << 32 | id, scaffold.Fingerprint);
        }
        finally
        {
            Directory.Delete(outDir, recursive: true);
        }
    }

    [Fact]
    public void InvalidPackageId_FailsWithoutTouchingDisk()
    {
        var outDir = NewTempDir();
        try
        {
            var options = new ScaffoldOptions(
                ProjectName: "SomeMod",
                OutputDirectory: outDir,
                ZhookDirectory: @"C:\wherever",
                PackageId: 0);

            var result = ProjectScaffoldWriter.Write(options);

            Assert.False(result.Ok);
            Assert.Contains(result.Diagnostics, d => d.Code == "IL4003");
            Assert.Empty(Directory.EnumerateFileSystemEntries(outDir));
        }
        finally
        {
            Directory.Delete(outDir, recursive: true);
        }
    }

    [SkippableFact]
    public void Write_ProjectNamedExactlyMyMod_StillSucceeds()
    {
        // The one case where the placeholder literal and the real value coincide — the
        // "no leftover markers" check must treat this as correct output, not a bug.
        SkipIfEnvironmentMissing();
        var outDir = NewTempDir();
        try
        {
            var options = new ScaffoldOptions(
                ProjectName: "MyMod",
                OutputDirectory: outDir,
                ZhookDirectory: ScaffoldTestEnvironment.ZhookDirectory!);

            var result = ProjectScaffoldWriter.Write(options);

            Assert.True(result.Ok, string.Join("; ", result.Diagnostics));
        }
        finally
        {
            Directory.Delete(outDir, recursive: true);
        }
    }

    [SkippableFact]
    public void Write_CrossDriveZhook_VendorsInsteadOfRelativePath()
    {
        SkipIfEnvironmentMissing();
        Skip.IfNot(Directory.Exists(@"D:\"), "no D: drive on this machine to prove cross-drive vendoring end-to-end");

        var outDir = NewTempDir();
        var vendorSource = @"D:\il2zig-test-zhook-" + Guid.NewGuid();
        try
        {
            // Copy the real zhook to an actual D:\ path (outDir is on C:, via NewTempDir/%TEMP%)
            // so this exercises the writer's real cross-drive fallback, not a fake stand-in.
            CopyDirectory(ScaffoldTestEnvironment.ZhookDirectory!, vendorSource);

            var options = new ScaffoldOptions(
                ProjectName: "CrossDriveMod",
                OutputDirectory: outDir,
                ZhookDirectory: vendorSource);

            var result = ProjectScaffoldWriter.Write(options);

            Assert.True(result.Ok, string.Join("; ", result.Diagnostics));
            var scaffold = result.Unwrap();
            Assert.True(scaffold.ZhookVendored);
            Assert.Null(scaffold.ZhookRelativePath);
            Assert.True(File.Exists(Path.Combine(outDir, "lib", "zhook", "build.zig.zon")));
            var zon = File.ReadAllText(Path.Combine(outDir, "build.zig.zon"));
            Assert.Contains(".path = \"lib/zhook\"", zon, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(outDir, recursive: true);
            if (Directory.Exists(vendorSource))
            {
                Directory.Delete(vendorSource, recursive: true);
            }
        }
    }

    private static void CopyDirectory(string source, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(dest, Path.GetFileName(file)));
        }

        foreach (var dir in Directory.EnumerateDirectories(source))
        {
            var name = Path.GetFileName(dir);
            if (name is ".git" or ".zig-cache" or "zig-out")
            {
                continue;
            }

            CopyDirectory(dir, Path.Combine(dest, name));
        }
    }
}
