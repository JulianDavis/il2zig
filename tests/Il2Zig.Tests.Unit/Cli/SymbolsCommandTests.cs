using System.Security.Cryptography;
using Il2Zig.Cli;
using Il2Zig.Core.Emit.Json;
using Il2Zig.Core.Model;
using Il2Zig.Fixtures;
using static Il2Zig.Fixtures.FixtureRefs;

namespace Il2Zig.Tests.Unit.Cli;

/// <summary><c>il2zig symbols</c> end to end over fixture-forge games, run in-process with its
/// stdout/stderr captured: output, provenance, every exit code of doc 10 §5 it can reach, that the
/// flags change the output, and that a failed run never leaves a partial or clobbered file.</summary>
public sealed class SymbolsCommandTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "il2zig-symbols-cli-" + Guid.NewGuid().ToString("N"));

    public SymbolsCommandTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed record Run(int Exit, string Stdout, string Stderr);

    private static Run Symbols(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = SymbolsCommand.Run(args, stdout, stderr);
        return new Run(exit, stdout.ToString(), stderr.ToString());
    }

    /// <summary>A framework image (mscorlib), a game image, and the forge's external-stub image
    /// (MonoBehaviour), so presets select visibly different sets.</summary>
    private static Fixture StandardFixture() => new FixtureBuilder(schema: "v39")
        .Image("mscorlib.dll", img => img
            .Type("System", "Console", t => t
                .Field("x", Prim.Int32, offset: 0x10)
                .Method("WriteLine", Prim.Void, rva: 0x3000, p => p.Param("v", Prim.Int32))))
        .Image("Game.dll", img => img
            .Type("Game", "Player", t => t
                .Extends("UnityEngine", "MonoBehaviour")
                .Field("hp", Prim.Int32, offset: 0x10)
                .Method("Hit", Prim.Void, rva: 0x1000, p => p.Param("damage", Prim.Int32))
                .Method("Hit", Prim.Void, rva: 0x1010, p => p.Param("damage", Prim.Single))
                .Method("Heal", Prim.Void, rva: 0x1020)))
        .Build();

    private (string Binary, string Metadata) WriteFixture(Fixture fx, string name = "game")
    {
        var dir = Path.Combine(_dir, name);
        fx.WriteTo(dir);
        return (Path.Combine(dir, "GameAssembly.dll"), Path.Combine(dir, "global-metadata.dat"));
    }

    private string OutPath(string name = "symbols.json") => Path.Combine(_dir, "out", name);

    private static SymbolModel ReadBack(string path)
    {
        using var s = File.OpenRead(path);
        return SymbolsJson.Read(s);
    }

    private static string Sha256Hex(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    // ---- success ----------------------------------------------------------------------------------

    [Fact]
    public void Success_WritesJsonThatReadsBack_WithRealProvenance()
    {
        var fx = StandardFixture();
        var (bin, md) = WriteFixture(fx);
        var outPath = OutPath();
        var before = DateTimeOffset.UtcNow;

        var r = Symbols("--binary", bin, "--metadata", md, "-o", outPath);

        Assert.True(r.Exit == 0, r.Stderr);
        Assert.Equal("", r.Stderr);
        var model = ReadBack(outPath);
        Assert.Equal(fx.Types.Length, model.Types.Length);
        Assert.Equal(fx.Methods.Length, model.Methods.Length);
        Assert.Equal(fx.Fields.Length, model.Fields.Length);
        Assert.All(model.Types, t => Assert.False(string.IsNullOrEmpty(t.FlatName)));
        Assert.All(model.Methods, m => Assert.False(string.IsNullOrEmpty(m.EmitName)));
        Assert.Contains(model.Methods, m => m.EmitName == "Hit__Int32");

        var p = model.Provenance;
        Assert.Equal(SymbolsCommand.ToolVersion(), p.ToolVersion);
        Assert.NotEqual("unknown", p.ToolVersion);
        Assert.Equal(Sha256Hex(bin), p.BinarySha256);
        Assert.Equal(Sha256Hex(md), p.MetadataSha256);
        Assert.Equal("GameAssembly.dll", p.BinaryFileName);
        Assert.Equal(fx.Binary.ImageBase, p.ImageBase);
        Assert.Equal("39", p.MetadataVersion);
        Assert.Equal("v39", p.SchemaId);
        Assert.False(string.IsNullOrEmpty(p.DiscoveryStrategy));
        Assert.NotNull(p.GeneratedAtUtc); // `symbols` records the time; `generate` doesn't (C-7)
        Assert.InRange(p.GeneratedAtUtc.Value, before.AddSeconds(-1), DateTimeOffset.UtcNow.AddSeconds(1));
        Assert.Equal(TimeSpan.Zero, p.GeneratedAtUtc.Value.Offset);
        Assert.Equal($"il2zig symbols --binary {bin} --metadata {md} -o {outPath}", p.CommandLine);

        // Every diagnostic of the run is in the file, Info included (IL2160 comes from the resolver,
        // IL2240 from naming — neither is the builder's own).
        Assert.Contains(model.Diagnostics, d => d.Code == "IL2160");
        Assert.Contains(model.Diagnostics, d => d.Code == "IL2240");

        Assert.Contains("OUTPUT", r.Stdout, StringComparison.Ordinal);
        Assert.Contains(outPath, r.Stdout, StringComparison.Ordinal);
        Assert.Contains("layout    exact", r.Stdout, StringComparison.Ordinal);
        Assert.Equal([outPath], Directory.GetFiles(Path.GetDirectoryName(outPath)!)); // no temp left
    }

    [Fact]
    public void Success_FromAGameDirectory()
    {
        var fx = StandardFixture();
        var game = Path.Combine(_dir, "SomeGame");
        var metadataDir = Path.Combine(game, "SomeGame_Data", "il2cpp_data", "Metadata");
        Directory.CreateDirectory(metadataDir);
        File.WriteAllBytes(Path.Combine(game, "GameAssembly.dll"), [.. fx.GameAssemblyBytes]);
        File.WriteAllBytes(Path.Combine(metadataDir, "global-metadata.dat"), [.. fx.GlobalMetadataBytes]);

        var r = Symbols("--game", game, "-o", OutPath());

        Assert.True(r.Exit == 0, r.Stderr);
        Assert.Equal(fx.Types.Length, ReadBack(OutPath()).Types.Length);
    }

    [Fact]
    public void CommandLine_QuotesArgumentsWithSpaces()
        => Assert.Equal("il2zig symbols --game \"C:\\A B\" -o x.json \"\"",
            SymbolsCommand.FormatCommandLine(["--game", @"C:\A B", "-o", "x.json", ""]));

    // ---- flags change the output ------------------------------------------------------------------

    [Fact]
    public void Preset_All_And_Minimal_SelectDifferentEmissions()
    {
        var (bin, md) = WriteFixture(StandardFixture());

        Assert.Equal(0, Symbols("--binary", bin, "--metadata", md, "-o", OutPath("all.json"), "--preset", "all").Exit);
        Assert.Equal(0, Symbols("--binary", bin, "--metadata", md, "-o", OutPath("min.json"), "--preset", "minimal").Exit);
        var all = ReadBack(OutPath("all.json"));
        var min = ReadBack(OutPath("min.json"));

        Assert.All(all.Types, t => Assert.Equal(Emission.Full, t.Emit));
        var console = min.Types.Single(t => t.FullName == "System.Console");
        Assert.Equal(Emission.None, console.Emit); // mscorlib is a framework image
        Assert.Equal(Emission.Full, min.Types.Single(t => t.FullName == "Game.Player").Emit);
        Assert.True(min.Types.Count(t => t.Emit == Emission.Full) < all.Types.Count(t => t.Emit == Emission.Full));

        // Filtering never changes names (doc 06 §2: names over the unfiltered set).
        Assert.Equal(all.Methods.Select(m => m.EmitName), min.Methods.Select(m => m.EmitName));
    }

    [Fact]
    public void Images_OverridesThePresetsImageRule()
    {
        var (bin, md) = WriteFixture(StandardFixture());

        Assert.Equal(0, Symbols("--binary", bin, "--metadata", md, "-o", OutPath(), "--images", "mscorlib", "--depth", "none").Exit);
        var model = ReadBack(OutPath());

        Assert.Equal(Emission.Full, model.Types.Single(t => t.FullName == "System.Console").Emit);
        Assert.Equal(Emission.None, model.Types.Single(t => t.FullName == "Game.Player").Emit);
    }

    [Fact]
    public void OverloadNamingAlways_SuffixesUniqueNames()
    {
        var (bin, md) = WriteFixture(StandardFixture());

        Assert.Equal(0, Symbols("--binary", bin, "--metadata", md, "-o", OutPath("auto.json")).Exit);
        Assert.Equal(0, Symbols("--binary", bin, "--metadata", md, "-o", OutPath("always.json"), "--overload-naming", "always").Exit);

        Assert.Contains(ReadBack(OutPath("auto.json")).Methods, m => m.EmitName == "Heal");
        Assert.Contains(ReadBack(OutPath("always.json")).Methods, m => m.EmitName == "Heal__");
    }

    [Fact]
    public void FieldOffsetMode_IsPassedToTheResolver()
    {
        // The fixture is Pointers-mode; forcing Values makes validation reject the candidate, which
        // is only observable if the flag actually reached discovery.
        var (bin, md) = WriteFixture(StandardFixture());

        Assert.Equal(0, Symbols("--binary", bin, "--metadata", md, "-o", OutPath(), "--field-offset-mode", "pointers").Exit);
        Assert.Equal(5, Symbols("--binary", bin, "--metadata", md, "-o", OutPath("v.json"), "--field-offset-mode", "values").Exit);
    }

    // ---- exit 1: usage ----------------------------------------------------------------------------

    [Theory]
    [InlineData("IL2263")]                                   // no -o, no inputs
    [InlineData("IL2261", "--not-a-flag")]
    [InlineData("IL2261", "--name", "MyMod")]                // a generate-only flag
    [InlineData("IL2243", "--preset", "nonsense")]
    [InlineData("IL2000", "--force-version", "31")]          // accepted by doc 10, not implemented
    [InlineData("IL2000", "--decrypt", "xor-test")]
    [InlineData("IL2000", "--code-registration", "0x180001000")]
    [InlineData("IL2000", "--metadata-registration", "0x180001000")]
    public void UsageErrors_Exit1_WriteNothing_AndPrintDoc10Format(string code, params string[] extra)
    {
        var (bin, md) = WriteFixture(StandardFixture());
        string[] args = code == "IL2263" ? [] : ["--binary", bin, "--metadata", md, "-o", OutPath(), .. extra];

        var r = Symbols(args);

        Assert.Equal(1, r.Exit);
        Assert.Contains($"error {code}: ", r.Stderr, StringComparison.Ordinal);
        Assert.False(File.Exists(OutPath()));
    }

    [Fact]
    public void AllowLowConfidence_IsAccepted()
    {
        var (bin, md) = WriteFixture(StandardFixture());
        Assert.Equal(0, Symbols("--binary", bin, "--metadata", md, "-o", OutPath(), "--allow-low-confidence").Exit);
    }

    // ---- exit 2: input ----------------------------------------------------------------------------

    [Fact]
    public void MissingInputFile_Exit2_IL2104()
    {
        var (bin, _) = WriteFixture(StandardFixture());

        var r = Symbols("--binary", bin, "--metadata", Path.Combine(_dir, "nope.dat"), "-o", OutPath());

        Assert.Equal(2, r.Exit);
        Assert.Contains("error IL2104: ", r.Stderr, StringComparison.Ordinal);
        Assert.False(File.Exists(OutPath()));
    }

    [Fact]
    public void BinaryNotAPe_Exit2_IL2100()
    {
        var (bin, md) = WriteFixture(StandardFixture());
        File.WriteAllBytes(bin, new byte[4096]);

        var r = Symbols("--binary", bin, "--metadata", md, "-o", OutPath());

        Assert.Equal(2, r.Exit);
        Assert.Contains("error IL2100: ", r.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void GameDirectoryWithoutABinary_Exit2_IL2101()
    {
        var r = Symbols("--game", _dir, "-o", OutPath());
        Assert.Equal(2, r.Exit);
        Assert.Contains("error IL2101: ", r.Stderr, StringComparison.Ordinal);
    }

    // ---- exit 4: metadata -------------------------------------------------------------------------

    [Fact]
    public void UnreadableMetadata_Exit4_IL2001()
    {
        var (bin, md) = WriteFixture(StandardFixture());
        File.WriteAllBytes(md, new byte[256]); // wrong sanity value

        var r = Symbols("--binary", bin, "--metadata", md, "-o", OutPath());

        Assert.Equal(4, r.Exit);
        Assert.Contains("error IL2001: ", r.Stderr, StringComparison.Ordinal);
        Assert.False(File.Exists(OutPath()));
    }

    // ---- exit 5: discovery ------------------------------------------------------------------------

    [Fact]
    public void BinaryFromAnotherGame_Exit5_IL2140_AndKeepsAPreviousOutput()
    {
        var (_, md) = WriteFixture(StandardFixture(), "a");
        var (otherBin, _) = WriteFixture(new FixtureBuilder("v39")
            .Image("Solo.dll", img => img.Type("Solo", "OnlyType", t => t.Method("DoNothing", Prim.Void, rva: 0x1000)))
            .Build(), "b");
        Directory.CreateDirectory(Path.GetDirectoryName(OutPath())!);
        File.WriteAllText(OutPath(), "previous run");

        var r = Symbols("--binary", otherBin, "--metadata", md, "-o", OutPath());

        Assert.Equal(5, r.Exit);
        Assert.Contains("error IL2140: ", r.Stderr, StringComparison.Ordinal);
        Assert.Equal("previous run", File.ReadAllText(OutPath()));
    }

    // ---- exit 3: degraded -------------------------------------------------------------------------

    [Fact]
    public void DegradedDiagnostics_Exit3_ButTheFileIsWritten()
    {
        // An enum with no System.Enum anywhere in the metadata: its base type degrades to Opaque.
        var fx = new FixtureBuilder(schema: "v39")
            .Image("Game.dll", img => img
                .Type("Game", "Color", t => t.AsEnum(Prim.Int32).Field("value__", Prim.Int32, offset: 0x10))
                .Type("Game", "Player", t => t.Field("hp", Prim.Int32, offset: 0x10).Method("Hit", Prim.Void, rva: 0x1000)))
            .Build();
        var (bin, md) = WriteFixture(fx);

        var r = Symbols("--binary", bin, "--metadata", md, "-o", OutPath());

        Assert.Equal(3, r.Exit);
        Assert.Contains("degraded IL2200: ", r.Stderr, StringComparison.Ordinal);
        var model = ReadBack(OutPath());
        Assert.Contains(model.Diagnostics, d => d.Code == "IL2200" && d.Severity == Core.Diagnostics.Severity.Degraded);
        Assert.IsType<Il2Zig.Core.Model.TypeRef.Opaque>(model.Types.Single(t => t.FullName == "Game.Color").BaseType);
    }

    // ---- exit 6: write failure, atomically --------------------------------------------------------

    [Fact]
    public void OutputIsADirectory_Exit6_IL2300_NoTempLeft()
    {
        var (bin, md) = WriteFixture(StandardFixture());
        var outPath = OutPath();
        Directory.CreateDirectory(outPath);

        var r = Symbols("--binary", bin, "--metadata", md, "-o", outPath);

        Assert.Equal(6, r.Exit);
        Assert.Contains("error IL2300: ", r.Stderr, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(outPath)!));
        Assert.Equal("", r.Stdout); // no summary claiming an output
    }

    [Fact]
    public void OutputLockedByAnotherProcess_Exit6_PreviousFileIntact()
    {
        var (bin, md) = WriteFixture(StandardFixture());
        var outPath = OutPath();
        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        File.WriteAllText(outPath, "previous complete symbols.json");

        Run r;
        using (new FileStream(outPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            r = Symbols("--binary", bin, "--metadata", md, "-o", outPath);
        }

        Assert.Equal(6, r.Exit);
        Assert.Equal("previous complete symbols.json", File.ReadAllText(outPath));
        Assert.Equal([outPath], Directory.GetFiles(Path.GetDirectoryName(outPath)!));
    }
}
