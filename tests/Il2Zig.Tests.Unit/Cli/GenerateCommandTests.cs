using Il2Zig.Cli;
using Il2Zig.Fixtures;
using static Il2Zig.Fixtures.FixtureRefs;

namespace Il2Zig.Tests.Unit.Cli;

/// <summary><c>il2zig generate</c> (C-4) end to end over a fixture-forge game, in-process: the
/// project it writes, doc 08 §1.1's ownership rules on regeneration, doc 10 §7.4's safety gate and
/// tmp-swap, and that a failed emit leaves the previous tree intact. Whether the output compiles is
/// the compile gate's job (Il2Zig.Tests.Integration), not this class's.</summary>
public sealed class GenerateCommandTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "il2zig-generate-cli-" + Guid.NewGuid().ToString("N"));
    private readonly string _game;
    private readonly string _zhook;
    private readonly string _out;

    public GenerateCommandTests()
    {
        Directory.CreateDirectory(_dir);
        _game = WriteGameDirectory(StandardFixture());
        _zhook = Path.Combine(_dir, "zhook");
        Directory.CreateDirectory(_zhook);
        File.WriteAllText(Path.Combine(_zhook, "build.zig.zon"), ".{}\n"); // only its presence is checked
        _out = Path.Combine(_dir, "MyMod");
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed record Run(int Exit, string Stdout, string Stderr);

    private static Run Generate(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = GenerateCommand.Run(args, stdout, stderr);
        return new Run(exit, stdout.ToString(), stderr.ToString());
    }

    private Run FirstGeneration(params string[] extra) =>
        Generate(["--game", _game, "--out", _out, "--zhook", _zhook, .. extra]);

    private static Fixture StandardFixture() => new FixtureBuilder(schema: "v39")
        .Image("Game.dll", img => img
            .Type("Game", "Player", t => t
                .Field("hp", Prim.Int32, offset: 0x10)
                .Method("Hit", Prim.Void, rva: 0x1000, p => p.Param("damage", Prim.Int32))))
        .Build();

    private string WriteGameDirectory(Fixture fx)
    {
        var game = Path.Combine(_dir, "Some Game");
        var metadataDir = Path.Combine(game, "Some Game_Data", "il2cpp_data", "Metadata");
        Directory.CreateDirectory(metadataDir);
        File.WriteAllBytes(Path.Combine(game, "GameAssembly.dll"), [.. fx.GameAssemblyBytes]);
        File.WriteAllBytes(Path.Combine(metadataDir, "global-metadata.dat"), [.. fx.GlobalMetadataBytes]);
        return game;
    }

    private string P(string relative) => Path.Combine(_out, relative.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Every file under <paramref name="dir"/> by relative path, with its content.</summary>
    private static Dictionary<string, string> Snapshot(string dir) =>
        Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(dir, f), File.ReadAllText);

    private static bool IsOk(Run r) => r.Exit is 0 or 3; // 3: a degraded diagnostic, still written

    // ---- first generation -------------------------------------------------------------------------

    [Fact]
    public void FirstGeneration_WritesTheWholeProject()
    {
        var r = FirstGeneration();

        Assert.True(IsOk(r), r.Stderr);
        foreach (var f in new[]
        {
            "il2zig.toml", "README.md", "build.zig", "build.zig.zon", "src/main.zig", "src/mod.zig",
            "lib/il2cpp/il2cpp.zig", "lib/inject/main.zig", "gen/app.zig", "gen/symbols.json",
        })
        {
            Assert.True(File.Exists(P(f)), f);
        }

        Assert.False(Directory.Exists(P("gen.tmp")));
        Assert.False(Directory.Exists(P("gen.old")));
    }

    [Fact]
    public void NameAndProcess_DefaultFromTheGameExe_NameSanitisedToAZigIdentifier()
    {
        Assert.True(IsOk(FirstGeneration()));

        var toml = File.ReadAllText(P("il2zig.toml"));
        Assert.Contains("name = \"Some_Game\"", toml, StringComparison.Ordinal);
        Assert.Contains("process = \"Some Game.exe\"", toml, StringComparison.Ordinal);
    }

    [Fact]
    public void ZhookPath_IsRelativeToTheProject_NotToTheStagingDirectory()
    {
        Assert.True(IsOk(FirstGeneration()));

        Assert.Contains(".path = \"../zhook\"", File.ReadAllText(P("build.zig.zon")), StringComparison.Ordinal);
    }

    [Fact]
    public void ModZig_IsFilledWithARealCandidate()
    {
        Assert.True(IsOk(FirstGeneration()));

        var mod = File.ReadAllText(P("src/mod.zig"));
        Assert.Contains("const PC = app.Game_Player;", mod, StringComparison.Ordinal);
        Assert.Contains("PC.M.Hit.hook(&onHit)", mod, StringComparison.Ordinal);
        Assert.Contains("PC.M.Hit.original()(self, damage, method);", mod, StringComparison.Ordinal);
        Assert.DoesNotContain("MyMod", mod, StringComparison.Ordinal);
    }

    [Fact]
    public void ModZig_SkipsOneShotUnityMessages_AndPrefersPerFrameOnes()
    {
        WriteGameDirectory(new FixtureBuilder(schema: "v39")
            .Image("Game.dll", img => img
                .Type("Game", "Player", t => t
                    .Field("hp", Prim.Int32, offset: 0x10)
                    .Method("Awake", Prim.Void, rva: 0x1000)
                    .Method("Hit", Prim.Void, rva: 0x1010, p => p.Param("damage", Prim.Int32))
                    .Method("Update", Prim.Void, rva: 0x1020)))
            .Build());
        Assert.True(IsOk(FirstGeneration()));

        var mod = File.ReadAllText(P("src/mod.zig"));
        Assert.Contains("PC.M.Update.hook(&onUpdate)", mod, StringComparison.Ordinal);
        Assert.DoesNotContain("Awake", mod, StringComparison.Ordinal);
        Assert.Contains("if (!onUpdate_logged.swap(true, .monotonic))", mod, StringComparison.Ordinal);
    }

    [Fact]
    public void ModZig_Example1_CallsOnlyAPropertyGetter_NeverAPlainStaticMethod()
    {
        WriteGameDirectory(new FixtureBuilder(schema: "v39")
            .Image("Game.dll", img => img
                .Type("Game", "Player", t => t
                    .Field("hp", Prim.Int32, offset: 0x10)
                    .StaticMethod("GetWorkFromQueue", Ref("Game", "Player"), rva: 0x1000)
                    .StaticMethod("get_Instance", Ref("Game", "Player"), rva: 0x1010)
                    .Property("Instance", getMethodName: "get_Instance")
                    .Method("Update", Prim.Void, rva: 0x1020)))
            .Build());
        Assert.True(IsOk(FirstGeneration()));

        var mod = File.ReadAllText(P("src/mod.zig"));
        Assert.Contains("if (PC.get_Instance()) |instance|", mod, StringComparison.Ordinal);
        Assert.DoesNotContain("GetWorkFromQueue", mod, StringComparison.Ordinal);
    }

    [Fact]
    public void RelativeInputPaths_ArePersistedAbsolute()
    {
        var cwd = Directory.GetCurrentDirectory();
        try
        {
            Directory.SetCurrentDirectory(_dir);
            Assert.True(IsOk(Generate("--game", "Some Game", "--out", "MyMod", "--zhook", "zhook")));
        }
        finally
        {
            Directory.SetCurrentDirectory(cwd);
        }

        var toml = File.ReadAllText(P("il2zig.toml"));
        Assert.Contains($"game = '{_game}'", toml, StringComparison.Ordinal);
        Assert.Contains($"zhook = '{_zhook}'", toml, StringComparison.Ordinal);
    }

    // ---- regeneration -----------------------------------------------------------------------------

    [Fact]
    public void Regeneration_FromTheTomlAlone_KeepsSrcAndUserFiles_AndBacksUpSymbolsJson()
    {
        Assert.True(IsOk(FirstGeneration()));
        File.AppendAllText(P("src/mod.zig"), "// mine\n");
        File.AppendAllText(P("build.zig"), "// mine too\n");
        var genBefore = Snapshot(P("gen"));

        var r = Generate("--out", _out);

        Assert.True(IsOk(r), r.Stderr);
        Assert.EndsWith("// mine\n", File.ReadAllText(P("src/mod.zig")), StringComparison.Ordinal);
        Assert.EndsWith("// mine too\n", File.ReadAllText(P("build.zig")), StringComparison.Ordinal);
        Assert.True(File.Exists(P("build.zig.new")));   // the template differs from the user's edit
        Assert.False(File.Exists(P("build.zig.zon.new"))); // same fingerprint, so identical
        Assert.Equal(genBefore["symbols.json"], File.ReadAllText(P("gen/symbols.prev.json")));

        // Doc 10 §7.3: gen/ is byte-identical across runs, symbols.json included (C-7), even though
        // the first run had flags and this one had none. symbols.prev.json is new on this run.
        var genAfter = Snapshot(P("gen"));
        genAfter.Remove("symbols.prev.json");
        Assert.Equal(genBefore, genAfter);
    }

    [Fact]
    public void Idempotence_C7_RepeatedRegenerationIsByteIdentical()
    {
        Assert.True(IsOk(FirstGeneration()));
        Assert.True(IsOk(Generate("--out", _out)));
        var second = Snapshot(_out);

        Assert.True(IsOk(Generate("--out", _out)));
        var third = Snapshot(_out);

        // The whole project, not only gen/: toml, scaffold, lib/, src/ and symbols.prev.json too.
        // README.md is the one file allowed to change: it records when the run happened.
        second.Remove("README.md");
        third.Remove("README.md");
        Assert.Equal(second.Keys.Order(StringComparer.Ordinal), third.Keys.Order(StringComparer.Ordinal));
        foreach (var (path, content) in second)
        {
            Assert.True(content == third[path], $"{path} changed between two identical runs");
        }
    }

    [Fact]
    public void Idempotence_C7_SymbolsJsonProvenanceHasNoRunSpecificValues()
    {
        Assert.True(IsOk(FirstGeneration()));

        var p = Il2Zig.Core.Emit.Json.SymbolsJson.ReadFromString(File.ReadAllText(P("gen/symbols.json"))).Provenance;
        Assert.Null(p.GeneratedAtUtc);
        Assert.Equal("il2zig generate", p.CommandLine);
        Assert.Matches(@"\| Generated \| \d{4}-\d\d-\d\dT", File.ReadAllText(P("README.md")));
    }

    [Fact]
    public void Regeneration_CliFlagOverridesTheToml()
    {
        Assert.True(IsOk(FirstGeneration()));

        Assert.True(IsOk(Generate("--out", _out, "--process", "Other.exe")));

        var toml = File.ReadAllText(P("il2zig.toml"));
        Assert.Contains("process = \"Other.exe\"", toml, StringComparison.Ordinal);
        Assert.Contains("name = \"Some_Game\"", toml, StringComparison.Ordinal); // not given: kept
    }

    [Fact]
    public void Regeneration_KeepLib_LeavesLibAlone()
    {
        Assert.True(IsOk(FirstGeneration()));
        File.WriteAllText(P("lib/il2cpp/log.zig"), "// patched\n");

        Assert.True(IsOk(Generate("--out", _out, "--keep-lib")));
        Assert.Equal("// patched\n", File.ReadAllText(P("lib/il2cpp/log.zig")));

        Assert.True(IsOk(Generate("--out", _out))); // keep_lib was persisted to the toml
        Assert.Equal("// patched\n", File.ReadAllText(P("lib/il2cpp/log.zig")));
    }

    // ---- doc 10 §7.4 safety -------------------------------------------------------------------------

    [Fact]
    public void NonEmptyDirectoryWithoutToml_Exit1_IL2264_WritesNothing()
    {
        Directory.CreateDirectory(_out);
        File.WriteAllText(P("notes.txt"), "mine");

        var r = FirstGeneration();

        Assert.Equal(1, r.Exit);
        Assert.Contains("error IL2264: ", r.Stderr, StringComparison.Ordinal);
        Assert.Equal(["notes.txt"], Snapshot(_out).Keys);
    }

    [Fact]
    public void NonEmptyDirectoryWithoutToml_Force_Generates()
    {
        Directory.CreateDirectory(_out);
        File.WriteAllText(P("notes.txt"), "mine");

        var r = FirstGeneration("--force");

        Assert.True(IsOk(r), r.Stderr);
        Assert.True(File.Exists(P("il2zig.toml")));
        Assert.DoesNotContain("force", File.ReadAllText(P("il2zig.toml")), StringComparison.Ordinal);
    }

    [Fact]
    public void DryRun_WritesNothing()
    {
        var r = FirstGeneration("--dry-run");

        Assert.True(IsOk(r), r.Stderr);
        Assert.Contains("DRY RUN", r.Stdout, StringComparison.Ordinal);
        Assert.False(Directory.Exists(_out));
    }

    [Fact]
    public void FailureWhileWritingGen_Exit6_IL2300_PreviousProjectIntact()
    {
        Assert.True(IsOk(FirstGeneration()));
        File.Delete(P("gen/symbols.json"));
        var before = Snapshot(_out);
        File.WriteAllText(P("gen.tmp"), ""); // a file where gen.tmp/ must go: staging throws

        var r = Generate("--out", _out, "--process", "Other.exe");

        Assert.Equal(6, r.Exit);
        Assert.Contains("error IL2300: ", r.Stderr, StringComparison.Ordinal);
        File.Delete(P("gen.tmp"));
        Assert.Equal(before, Snapshot(_out)); // not even il2zig.toml or lib/ was touched
    }

    [Fact]
    public void InterruptedSwap_GenOldIsRestoredThenReplaced()
    {
        Assert.True(IsOk(FirstGeneration()));
        var symbols = File.ReadAllText(P("gen/symbols.json"));
        Directory.Move(P("gen"), P("gen.old")); // died between the two moves

        var r = Generate("--out", _out);

        Assert.True(IsOk(r), r.Stderr);
        Assert.False(Directory.Exists(P("gen.old")));
        Assert.Equal(symbols, File.ReadAllText(P("gen/symbols.prev.json")));
    }

    // ---- usage ------------------------------------------------------------------------------------

    [Fact]
    public void NoInputsAndNoToml_Exit1()
    {
        var r = Generate("--out", _out);

        Assert.Equal(1, r.Exit);
        Assert.False(Directory.Exists(_out));
    }

    [Fact]
    public void NoHooks_IsRefused_IL2000()
    {
        var r = FirstGeneration("--no-hooks");

        Assert.Equal(1, r.Exit);
        Assert.Contains("error IL2000: ", r.Stderr, StringComparison.Ordinal);
        Assert.False(Directory.Exists(_out));
    }

    [Fact]
    public void MissingZhook_Exit6_WritesNothing()
    {
        var r = Generate("--game", _game, "--out", _out, "--zhook", Path.Combine(_dir, "nope"));

        Assert.Equal(6, r.Exit);
        Assert.False(Directory.Exists(_out));
    }
}
