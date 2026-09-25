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

    [Fact]
    public void NonHexCodeRegistration_IsError()
    {
        var r = ArgParser.Parse(["--code-registration", "not-an-address"]);
        Assert.False(r.Ok);
        Assert.Contains(r.Diagnostics, d => d.Code == Il2Zig.Core.Model.DiagnosticCodes.ConfigInvalidValue);
    }
}
