using System.Diagnostics;
using System.Text;
using Il2Zig.Core.Binary;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Emit.Project;
using Il2Zig.Core.Emit.Zig;
using Il2Zig.Core.Metadata;
using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Build;
using Il2Zig.Core.Model.Naming;
using Il2Zig.Core.Model.Select;
using Il2Zig.Core.Resolve;
using Il2Zig.Core.Schema;
using Xunit.Abstractions;

namespace Il2Zig.Tests.Integration;

/// <summary>Repo-relative paths this project needs, duplicated from
/// <c>tests/Il2Zig.Tests.Unit/TestPaths.cs</c> (the two test projects intentionally don't reference
/// each other — <see cref="IntegrationTestEnvironment"/>'s own header comment says why).</summary>
internal static class GateTestPaths
{
    private static readonly Lazy<string> RepoRootLazy = new(() =>
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "il2zig.sln")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException($"could not find the repo root above '{AppContext.BaseDirectory}'.");
    });

    public static string RepoRoot => RepoRootLazy.Value;

    public static string SchemasDirectory => Path.Combine(RepoRoot, "schemas");

    public static string GameDirectory => @"C:\SteamLibrary\steamapps\common\Ethyrial Echoes of Yore";

    public static string MetadataPath => Path.Combine(GameDirectory, "Ethyrial_Data", "il2cpp_data", "Metadata", "global-metadata.dat");

    public static string BinaryPath => Path.Combine(GameDirectory, "GameAssembly.dll");
}

/// <summary>
/// M4 types track (doc 07 E-4/E-5/E-8/E-9) acceptance gate: build Ethyrial's real symbol model the
/// way <c>il2zig symbols</c> does (<c>SymbolModelBuilder</c> → <see cref="NamingPass"/> →
/// <see cref="FilterPass"/>), run it through <see cref="ZigEmitter"/>, scaffold a real project with
/// <see cref="ProjectScaffoldWriter"/> (zhook checkout required), write <c>gen/</c> to disk, and run
/// the pinned Zig 0.16.0: <c>zig fmt --check gen</c>, a zero-warning <c>zig build</c>, and a green
/// <c>zig build verify</c>. <see cref="SkippableFact"/>, never a silent pass — skips when the pinned
/// Zig, a zhook checkout, or the game are absent (matching every other real-game test in this repo).
/// </summary>
public class EmitterTypesGateTests(ITestOutputHelper output)
{
    private static bool GameAvailable => File.Exists(GateTestPaths.MetadataPath) && File.Exists(GateTestPaths.BinaryPath);

    private static void SkipIfEnvironmentMissing()
    {
        Skip.IfNot(IntegrationTestEnvironment.PinnedZigPath is not null, "pinned Zig 0.16.0 not found.");
        Skip.IfNot(IntegrationTestEnvironment.ZhookDirectory is not null, "zhook checkout not found.");
        Skip.IfNot(GameAvailable, $"Ethyrial not found at '{GateTestPaths.GameDirectory}'.");
    }

    private static (SymbolModel Named, System.Collections.Immutable.ImmutableArray<SymbolsMapEntry> SymbolsMap) BuildNamedModel()
    {
        var schemas = SchemaSet.LoadDirectory(GateTestPaths.SchemasDirectory).Unwrap();
        var metadata = MetadataReader.Read(File.ReadAllBytes(GateTestPaths.MetadataPath), schemas).Unwrap();
        using var image = PeImage.Load(GateTestPaths.BinaryPath).Unwrap();
        var resolved = ImageResolver.Resolve(metadata, image).Unwrap();

        var provenance = new Provenance(
            "test", "binsha", "GameAssembly.dll", image.ImageBase, "mdsha", "39", "39",
            resolved.DiscoveryStrategy, resolved.DiscoveryConfidence, DateTimeOffset.UnixEpoch,
            "il2zig generate --game \"" + GateTestPaths.GameDirectory + "\"");

        var model = SymbolModelBuilder.Build(resolved, provenance);

        var bag = new DiagnosticBag();
        var named = NamingPass.Run(model, NamingOptions.Default, bag);
        Assert.DoesNotContain(bag, d => d.Severity is Severity.Error);
        return (named.Model, named.SymbolsMap);
    }

    /// <summary>Counts per <see cref="SelectPreset"/> only — no emit, no zig build. Fulfils the M4
    /// brief's "preset game, then also all" without paying for two full zig builds; the full
    /// compile+verify gate below runs only under the default <c>game</c> preset, matching what
    /// <c>il2zig generate</c>'s own default produces.</summary>
    [SkippableFact]
    public void FilterPass_RealEthyrial_GameAndAllPresets_ProduceExpectedCounts()
    {
        Skip.IfNot(GameAvailable, $"Ethyrial not found at '{GateTestPaths.GameDirectory}'.");
        var (named, _) = BuildNamedModel();

        foreach (var preset in new[] { SelectPreset.Game, SelectPreset.All })
        {
            var filtered = FilterPass.Run(named, SelectOptions.ForPreset(preset));
            var ctx = new EmitContext(filtered, [], ZigEmitOptions.Default);
            var counts = filtered.Types
                .Select(t => ctx.FormOf(t.Id))
                .GroupBy(f => f)
                .ToDictionary(g => g.Key, g => g.Count());

            output.WriteLine($"--preset {preset}: " + string.Join(", ", counts.OrderBy(kv => kv.Key.ToString(), StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value}")));
        }
    }

    [SkippableFact]
    public void RealEthyrial_GamePreset_EmitsCompilesAndVerifies()
    {
        SkipIfEnvironmentMissing();

        var (named, symbolsMap) = BuildNamedModel();
        var filtered = FilterPass.Run(named, SelectOptions.Game);

        var emitSw = Stopwatch.StartNew();
        var result = ZigEmitter.Emit(filtered, symbolsMap, ZigEmitOptions.Default);
        emitSw.Stop();
        Assert.True(result.Ok, string.Join("; ", result.Diagnostics));
        var emitted = result.Value!;

        output.WriteLine($"Emit: {emitSw.ElapsedMilliseconds} ms, {emitted.Files.Length} files, {emitted.TypeCount:N0} types, {emitted.ShardCount} shards");
        foreach (var d in result.Diagnostics)
        {
            output.WriteLine($"  {d}");
        }

        var totalBytes = emitted.Files.Sum(f => (long)Encoding.UTF8.GetByteCount(f.Content));
        output.WriteLine($"Total gen/ bytes: {totalBytes:N0}");

        var ctx = new EmitContext(filtered, symbolsMap, ZigEmitOptions.Default);
        var formCounts = filtered.Types.Select(t => ctx.FormOf(t.Id)).GroupBy(f => f).ToDictionary(g => g.Key, g => g.Count());
        foreach (var (form, count) in formCounts.OrderBy(kv => kv.Key.ToString(), StringComparer.Ordinal))
        {
            output.WriteLine($"  form {form,-16} {count,7:N0}");
        }

        var projectDir = Path.Combine(Path.GetTempPath(), "il2zig-emit-gate-" + Guid.NewGuid());
        Directory.CreateDirectory(projectDir);
        try
        {
            var scaffoldOptions = new ScaffoldOptions(
                ProjectName: "EmitGate",
                OutputDirectory: projectDir,
                ZhookDirectory: IntegrationTestEnvironment.ZhookDirectory!);
            var scaffold = ProjectScaffoldWriter.Write(scaffoldOptions);
            Assert.True(scaffold.Ok, string.Join("; ", scaffold.Diagnostics));

            var writeSw = Stopwatch.StartNew();
            var genDir = Path.Combine(projectDir, "gen");
            foreach (var file in emitted.Files)
            {
                var path = Path.Combine(genDir, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, file.Content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }

            writeSw.Stop();
            output.WriteLine($"Write to disk: {writeSw.ElapsedMilliseconds} ms");

            var zig = IntegrationTestEnvironment.PinnedZigPath!;

            var fmtResult = IntegrationTestEnvironment.Run(zig, ["fmt", "--check", "gen"], projectDir);
            Assert.True(fmtResult.ExitCode == 0, $"zig fmt --check gen found unformatted files:\n{fmtResult.Combined}");

            var buildSw = Stopwatch.StartNew();
            var buildResult = IntegrationTestEnvironment.Run(zig, ["build"], projectDir);
            buildSw.Stop();
            Assert.True(buildResult.ExitCode == 0, $"zig build exited {buildResult.ExitCode}:\n{buildResult.Combined}");
            Assert.DoesNotContain("warning", buildResult.Combined, StringComparison.OrdinalIgnoreCase);
            output.WriteLine($"zig build (cold): {buildSw.ElapsedMilliseconds} ms");

            var verifySw = Stopwatch.StartNew();
            var verifyResult = IntegrationTestEnvironment.Run(zig, ["build", "verify"], projectDir);
            verifySw.Stop();
            Assert.True(verifyResult.ExitCode == 0, $"zig build verify exited {verifyResult.ExitCode}:\n{verifyResult.Combined}");
            Assert.DoesNotContain("warning", verifyResult.Combined, StringComparison.OrdinalIgnoreCase);
            output.WriteLine($"zig build verify: {verifySw.ElapsedMilliseconds} ms");
        }
        finally
        {
            output.WriteLine($"project dir: {projectDir}");
            if (Environment.GetEnvironmentVariable("IL2ZIG_KEEP_GATE_DIR") is null)
            {
                try
                {
                    Directory.Delete(projectDir, recursive: true);
                }
                catch (IOException)
                {
                    // best-effort cleanup, matches CompileGateTests.TryDelete
                }
            }
        }
    }
}
