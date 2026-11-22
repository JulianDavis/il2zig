using Il2Zig.Core.Config;
using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Naming;
using Il2Zig.Core.Model.Select;

namespace Il2Zig.Tests.Unit.Config;

/// <summary>C-1: <see cref="ArgParser"/> covers every doc 10 §2 <c>generate</c>/<c>symbols</c> flag.</summary>
public class ArgParserTests
{
    [Fact]
    public void Parse_Inputs()
    {
        var r = ArgParser.Parse(["--game", @"C:\Games\Foo", "--binary", "GameAssembly.dll", "--metadata", "global-metadata.dat", "--decrypt", "profileX"]);
        Assert.True(r.Ok);
        Assert.Equal(@"C:\Games\Foo", r.Value!.Game);
        Assert.Equal("GameAssembly.dll", r.Value.Binary);
        Assert.Equal("global-metadata.dat", r.Value.Metadata);
        Assert.Equal("profileX", r.Value.Decrypt);
    }

    [Fact]
    public void Parse_VersionAndDiscoveryOverrides()
    {
        var r = ArgParser.Parse([
            "--force-version", "31",
            "--code-registration", "0x1810B8A20",
            "--metadata-registration", "0x1810B4160",
            "--field-offset-mode", "values",
            "--allow-low-confidence",
        ]);
        Assert.True(r.Ok);
        Assert.Equal("31", r.Value!.ForceVersion);
        Assert.Equal(0x1810B8A20UL, r.Value.CodeRegistration);
        Assert.Equal(0x1810B4160UL, r.Value.MetadataRegistration);
        Assert.Equal(FieldOffsetMode.Values, r.Value.FieldOffsetMode);
        Assert.True(r.Value.AllowLowConfidence);
    }

    [Fact]
    public void Parse_SelectFilters()
    {
        var r = ArgParser.Parse([
            "--preset", "minimal",
            "--images", "Game.dll,RPGLibrary.dll",
            "--include", "Game.*,RPGLibrary.*",
            "--exclude", "*.<>c*",
            "--depth", "transitive",
        ]);
        Assert.True(r.Ok);
        Assert.Equal(SelectPreset.Minimal, r.Value!.Preset);
        Assert.Equal(["Game.dll", "RPGLibrary.dll"], r.Value.Images!.Value.ToArray());
        Assert.Equal(["Game.*", "RPGLibrary.*"], r.Value.Include.ToArray());
        Assert.Equal(["*.<>c*"], r.Value.Exclude.ToArray());
        Assert.Equal(SelectDepth.Transitive, r.Value.Depth);
    }

    [Fact]
    public void Parse_OutputFlags()
    {
        var r = ArgParser.Parse([
            "--out", @"C:\Out",
            "--name", "MyMod",
            "--process", "SomeGame.exe",
            "--max-decls-per-file", "250",
            "--overload-naming", "always",
            "--no-hooks",
            "--zhook", @"C:\zhook",
            "--keep-lib",
            "--dry-run",
        ]);
        Assert.True(r.Ok);
        Assert.Equal(@"C:\Out", r.Value!.Out);
        Assert.Equal("MyMod", r.Value.Name);
        Assert.Equal("SomeGame.exe", r.Value.Process);
        Assert.Equal(250, r.Value.MaxDeclsPerFile);
        Assert.Equal(OverloadNaming.Always, r.Value.OverloadNaming);
        Assert.False(r.Value.Hooks);
        Assert.Equal(@"C:\zhook", r.Value.Zhook);
        Assert.True(r.Value.KeepLib);
        Assert.True(r.Value.DryRun);
    }

    [Fact]
    public void Defaults_MatchDoc10Section2()
    {
        var r = ArgParser.Parse([]);
        Assert.True(r.Ok);
        Assert.Equal(SelectPreset.Game, r.Value!.Preset);
        Assert.Equal(SelectDepth.Signatures, r.Value.Depth);
        Assert.Equal(400, r.Value.MaxDeclsPerFile);
        Assert.Equal(OverloadNaming.Auto, r.Value.OverloadNaming);
        Assert.True(r.Value.Hooks);
    }

    [Fact]
    public void UnknownFlag_IsError()
    {
        var r = ArgParser.Parse(["--not-a-real-flag"]);
        Assert.False(r.Ok);
        Assert.Contains(r.Diagnostics, d => d.Code == Il2Zig.Core.Model.DiagnosticCodes.ConfigUnknownKey);
    }

    [Fact]
    public void UnknownPreset_IsSpecificCode()
    {
        var r = ArgParser.Parse(["--preset", "nonsense"]);
        Assert.False(r.Ok);
        Assert.Contains(r.Diagnostics, d => d.Code == Il2Zig.Core.Model.DiagnosticCodes.UnknownSelectPreset);
    }

    [Fact]
    public void UnknownDepth_IsSpecificCode()
    {
        var r = ArgParser.Parse(["--depth", "nonsense"]);
        Assert.False(r.Ok);
        Assert.Contains(r.Diagnostics, d => d.Code == Il2Zig.Core.Model.DiagnosticCodes.UnknownSelectDepth);
    }

    [Fact]
    public void MissingValue_IsError()
    {
        var r = ArgParser.Parse(["--game"]);
        Assert.False(r.Ok);
        Assert.Contains(r.Diagnostics, d => d.Code == Il2Zig.Core.Model.DiagnosticCodes.ConfigInvalidValue);
    }

    [Fact]
    public void NonIntegerMaxDecls_IsError()
    {
        var r = ArgParser.Parse(["--max-decls-per-file", "not-a-number"]);
        Assert.False(r.Ok);
        Assert.Contains(r.Diagnostics, d => d.Code == Il2Zig.Core.Model.DiagnosticCodes.ConfigInvalidValue);
    }

    // ---- --preset supplies the include/exclude/depth defaults of doc 06 §6.1 ------------------------

    [Fact]
    public void PresetAll_ImpliesTransitiveDepthAndNoExcludes()
    {
        var r = ArgParser.Parse(["--preset", "all"]);
        Assert.True(r.Ok);
        Assert.Equal(SelectDepth.Transitive, r.Value!.Depth);
        Assert.Empty(r.Value.Exclude);
        Assert.Equal(SelectOptions.All, r.Value.ToSelectOptions());
    }

    [Fact]
    public void PresetMinimal_ImpliesDepthNone()
    {
        var r = ArgParser.Parse(["--preset", "minimal"]);
        Assert.True(r.Ok);
        Assert.Equal(SelectDepth.None, r.Value!.Depth);
        Assert.Equal(SelectOptions.DefaultExcludes, r.Value.Exclude);
    }

    [Fact]
    public void NoPreset_IsTheGamePreset()
    {
        var r = ArgParser.Parse([]);
        Assert.True(r.Ok);
        var select = r.Value!.ToSelectOptions();
        Assert.Equal(SelectOptions.Game.Preset, select.Preset);
        Assert.Null(select.ImageGlobs);
        Assert.Equal(SelectOptions.Game.Include, select.Include);
        Assert.Equal(SelectOptions.Game.Exclude, select.Exclude);
        Assert.Equal(SelectOptions.Game.Depth, select.Depth);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExplicitDepthAndExclude_WinOverThePreset_InEitherOrder(bool depthFirst)
    {
        string[] depthAndPreset = depthFirst
            ? ["--depth", "none", "--preset", "all"]
            : ["--preset", "all", "--depth", "none"];
        var r = ArgParser.Parse([.. depthAndPreset, "--exclude", "Foo*"]);
        Assert.True(r.Ok);
        Assert.Equal(SelectPreset.All, r.Value!.Preset);
        Assert.Equal(SelectDepth.None, r.Value.Depth);
        Assert.Equal(["Foo*"], r.Value.Exclude.ToArray());
    }

    [Fact]
    public void PresetCustom_WithoutImages_IsError_WithImages_IsFine()
    {
        var bad = ArgParser.Parse(["--preset", "custom"]);
        Assert.False(bad.Ok);
        var d = Assert.Single(bad.Diagnostics);
        Assert.Equal(Il2Zig.Core.Model.DiagnosticCodes.UnknownSelectPreset, d.Code);
        Assert.False(string.IsNullOrWhiteSpace(d.Suggestion));

        var good = ArgParser.Parse(["--preset", "custom", "--images", "Game"]);
        Assert.True(good.Ok);
        Assert.Equal(["Game"], good.Value!.ToSelectOptions().ImageGlobs!.Value.ToArray());
    }

    // ---- ArgCommand.Symbols -----------------------------------------------------------------------

    [Fact]
    public void Symbols_AcceptsDashO_AndItsSubset()
    {
        var r = ArgParser.Parse(
            ["--game", @"C:\G", "-o", "out.json", "--preset", "minimal", "--overload-naming", "always", "--field-offset-mode", "pointers"],
            ArgCommand.Symbols);
        Assert.True(r.Ok);
        Assert.Equal("out.json", r.Value!.Out);
        Assert.Equal(OverloadNaming.Always, r.Value.ToNamingOptions().OverloadNaming);
        Assert.Equal(FieldOffsetMode.Pointers, r.Value.FieldOffsetMode);
    }

    [Fact]
    public void Generate_DoesNotAcceptDashO()
    {
        var r = ArgParser.Parse(["-o", "out.json"]);
        Assert.False(r.Ok);
        Assert.Contains(r.Diagnostics, d => d.Code == Il2Zig.Core.Model.DiagnosticCodes.ConfigUnknownKey);
    }

    [Fact]
    public void Generate_RejectsPositionalArgument_SuggestingGame()
    {
        var r = ArgParser.Parse([@"C:\SomeGame"]);
        Assert.False(r.Ok);
        var d = Assert.Single(r.Diagnostics);
        Assert.Equal(Il2Zig.Core.Model.DiagnosticCodes.ConfigUnknownKey, d.Code);
        Assert.Contains("positional", d.Message, StringComparison.Ordinal);
        Assert.Contains("--game", d.Suggestion, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--name", "MyMod")]
    [InlineData("--process", "Game.exe")]
    [InlineData("--max-decls-per-file", "10")]
    [InlineData("--zhook", @"C:\zhook")]
    [InlineData("--no-hooks", null)]
    [InlineData("--keep-lib", null)]
    [InlineData("--dry-run", null)]
    public void Symbols_RejectsEachGenerateOnlyFlag_Once(string flag, string? value)
    {
        string[] args = value is null ? [flag, "-o", "x.json", "--game", "G"] : [flag, value, "-o", "x.json", "--game", "G"];
        var r = ArgParser.Parse(args, ArgCommand.Symbols);
        Assert.False(r.Ok);
        var d = Assert.Single(r.Diagnostics); // its value is not reported as a second unknown flag
        Assert.Equal(Il2Zig.Core.Model.DiagnosticCodes.ConfigUnknownKey, d.Code);
        Assert.Contains(flag, d.Message, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(d.Suggestion));
    }

    [Theory]
    [InlineData(new string[0], 2)]                                               // no -o, no inputs
    [InlineData(new[] { "--game", "G" }, 1)]                                     // no -o
    [InlineData(new[] { "-o", "x.json" }, 1)]                                    // no inputs
    [InlineData(new[] { "-o", "x.json", "--binary", "b.dll" }, 1)]               // no metadata
    [InlineData(new[] { "-o", "x.json", "--metadata", "m.dat" }, 1)]             // no binary
    public void Symbols_MissingOutputOrInputs_IsIL2263(string[] args, int expectedCount)
    {
        var r = ArgParser.Parse(args, ArgCommand.Symbols);
        Assert.False(r.Ok);
        Assert.Equal(expectedCount, r.Diagnostics.Count);
        Assert.All(r.Diagnostics, d =>
        {
            Assert.Equal(Il2Zig.Core.Model.DiagnosticCodes.MissingRequiredArgument, d.Code);
            Assert.False(string.IsNullOrWhiteSpace(d.Suggestion));
        });
    }

    [Theory]
    [InlineData("--game", "G", null, null)]
    [InlineData(null, null, "--binary", "b.dll")] // with --metadata below
    public void Symbols_GameAlone_OrBinaryPlusMetadata_IsEnough(string? f1, string? v1, string? f2, string? v2)
    {
        List<string> args = ["-o", "x.json"];
        if (f1 is not null)
        {
            args.AddRange([f1, v1!]);
        }

        if (f2 is not null)
        {
            args.AddRange([f2, v2!, "--metadata", "m.dat"]);
        }

        Assert.True(ArgParser.Parse(args, ArgCommand.Symbols).Ok);
    }

    [Fact]
    public void NonHexCodeRegistration_IsError()
    {
        var r = ArgParser.Parse(["--code-registration", "not-an-address"]);
        Assert.False(r.Ok);
        Assert.Contains(r.Diagnostics, d => d.Code == Il2Zig.Core.Model.DiagnosticCodes.ConfigInvalidValue);
    }
}
