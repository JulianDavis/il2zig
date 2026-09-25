using System.Diagnostics;
using System.Text.RegularExpressions;
using Il2Zig.Cli;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Emit.Json;
using Il2Zig.Core.Model;
using Xunit.Abstractions;

namespace Il2Zig.Tests.Unit.Cli;

/// <summary>M3's gate command on the real game: <c>il2zig symbols --game &lt;Ethyrial&gt; --preset game</c>,
/// run end to end, and its output read back.</summary>
public sealed partial class RealGameSymbolsCommandTests(ITestOutputHelper output)
{
    /// <summary>…\Ethyrial Echoes of Yore, four levels above global-metadata.dat.</summary>
    private static readonly string GameDirectory = Path.GetFullPath(Path.Combine(
        Path.GetDirectoryName(TestPaths.RealEthyrialMetadataPath)!, "..", "..", ".."));

    [SkippableFact]
    public void Symbols_RealEthyrial_PresetGame_WritesACompleteModel()
    {
        Skip.IfNot(File.Exists(TestPaths.RealEthyrialMetadataPath) && File.Exists(Path.Combine(GameDirectory, "GameAssembly.dll")),
            $"Ethyrial: Echoes of Yore is not installed at '{GameDirectory}'.");

        var outPath = Path.Combine(Path.GetTempPath(), "il2zig-ethyrial-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var sw = Stopwatch.StartNew();
            var exit = SymbolsCommand.Run(["--game", GameDirectory, "--preset", "game", "-o", outPath], stdout, stderr);
            output.WriteLine($"exit {exit} in {sw.Elapsed.TotalSeconds:F1} s");
            output.WriteLine(stdout.ToString());
            output.WriteLine(stderr.ToString());

            Assert.Equal(0, exit);
            // Warnings are expected (A3's IL2222: 31 explicit-layout types); nothing worse.
            Assert.DoesNotContain("error IL", stderr.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("degraded IL", stderr.ToString(), StringComparison.Ordinal);

            SymbolModel model;
            using (var s = File.OpenRead(outPath))
            {
                model = SymbolsJson.Read(s);
            }

            // The metadata's own table sizes (docs/verified-games.md; RealGameSymbolModelBuilderTests
            // checks the model against the metadata row by row).
            Assert.Equal(162, model.Images.Length);
            Assert.Equal(20_999, model.Types.Length);
            Assert.Equal(135_617, model.Methods.Length);
            Assert.Equal(90_220, model.Fields.Length);
            Assert.Equal(119_263, model.Methods.Count(m => m.Rva is not null));

            var p = model.Provenance;
            Assert.Equal("GameAssembly.dll", p.BinaryFileName);
            Assert.Equal(0x180000000UL, p.ImageBase);
            Assert.Equal("39", p.MetadataVersion);
            Assert.Equal("v39", p.SchemaId);
            Assert.Equal(64, p.BinarySha256.Length);
            Assert.StartsWith("il2zig symbols --game ", p.CommandLine, StringComparison.Ordinal);

            Assert.DoesNotContain(model.Diagnostics, d => d.Severity is Severity.Error or Severity.Degraded);
            Assert.All(model.Types, t => Assert.False(string.IsNullOrEmpty(t.FlatName)));
            Assert.All(model.Methods, m => Assert.False(string.IsNullOrEmpty(m.EmitName)));

            // --preset game: some but not all types are emitted, and nothing is deleted.
            var full = model.Types.Count(t => t.Emit == Emission.Full);
            Assert.InRange(full, 1, model.Types.Length - 1);
            Assert.Contains(model.Types, t => t.Emit == Emission.None);

            // Offsets are in (M3 A3): a spot check that the layout pass reached the file.
            Assert.Contains(model.Types, t => t.Layout == LayoutStatus.Exact);
            Assert.Contains(model.Fields, f => f.Offset is not null);

            // Doc 06 §3.3's conversion-operator rule: report how many methods still need a
            // collision suffix (_2, _3, ...) after it.
            var nSuffixed = model.Methods.Where(m => NumericSuffix().IsMatch(m.EmitName!) && !NumericSuffix().IsMatch(m.Name)).ToArray();
            output.WriteLine($"methods with a _N collision suffix: {nSuffixed.Length} "
                + $"({nSuffixed.Count(m => m.Name is "op_Implicit" or "op_Explicit")} conversion operators)");
            foreach (var d in model.Diagnostics.Where(d => d.Code is "IL2240" or "IL2241"))
            {
                output.WriteLine($"{d.Code} {d.Message}");
            }
        }
        finally
        {
            File.Delete(outPath);
        }
    }

    [GeneratedRegex(@"_\d+$")]
    private static partial Regex NumericSuffix();
}
