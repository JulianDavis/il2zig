using System.Collections.Immutable;
using Il2Zig.Core.Config;
using Il2Zig.Core.Model.Naming;
using Il2Zig.Core.Model.Select;

namespace Il2Zig.Tests.Unit.Config;

/// <summary>C-1: <c>il2zig.toml</c> round-trips every <see cref="GenerateOptions"/> field (doc 10
/// §2's "All of these are persisted to il2zig.toml on first generation").</summary>
public class TomlConfigTests
{
    private static GenerateOptions EveryFieldNonDefault() => new(
        Name: "MyMod",
        Process: "SomeGame.exe",
        Zig: "0.16.0",
        Fingerprint: "0x9e3f1a2b4c5d6e7f",
        Game: @"C:\Steam\steamapps\common\SomeGame",
        Binary: "GameAssembly.dll",
        Metadata: @"SomeGame_Data\il2cpp_data\Metadata\global-metadata.dat",
        Decrypt: "profileX",
        ForceVersion: "31",
        CodeRegistration: 0x1810B8A20,
        MetadataRegistration: 0x1810B4160,
        FieldOffsetMode: FieldOffsetMode.Values,
        AllowLowConfidence: true,
        Preset: SelectPreset.Minimal,
        Images: ["Game.dll", "RPGLibrary.dll"],
        Include: ["Game.*", "RPGLibrary.*"],
        Exclude: ["*.<>c*", "*__DisplayClass*", "*Test*"],
        Depth: SelectDepth.Transitive,
        Out: @"C:\Out\MyMod",
        MaxDeclsPerFile: 250,
        OverloadNaming: OverloadNaming.Always,
        Hooks: false,
        Zhook: @"C:\zhook",
        KeepLib: true,
        DryRun: true);

    private static void AssertSame(GenerateOptions expected, GenerateOptions actual)
    {
        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal(expected.Process, actual.Process);
        Assert.Equal(expected.Zig, actual.Zig);
        Assert.Equal(expected.Fingerprint, actual.Fingerprint);
        Assert.Equal(expected.Game, actual.Game);
        Assert.Equal(expected.Binary, actual.Binary);
        Assert.Equal(expected.Metadata, actual.Metadata);
        Assert.Equal(expected.Decrypt, actual.Decrypt);
        Assert.Equal(expected.ForceVersion, actual.ForceVersion);
        Assert.Equal(expected.CodeRegistration, actual.CodeRegistration);
        Assert.Equal(expected.MetadataRegistration, actual.MetadataRegistration);
        Assert.Equal(expected.FieldOffsetMode, actual.FieldOffsetMode);
        Assert.Equal(expected.AllowLowConfidence, actual.AllowLowConfidence);
        Assert.Equal(expected.Preset, actual.Preset);
        Assert.Equal(expected.Images?.ToArray(), actual.Images?.ToArray());
        Assert.Equal(expected.Include.ToArray(), actual.Include.ToArray());
        Assert.Equal(expected.Exclude.ToArray(), actual.Exclude.ToArray());
        Assert.Equal(expected.Depth, actual.Depth);
        Assert.Equal(expected.Out, actual.Out);
        Assert.Equal(expected.MaxDeclsPerFile, actual.MaxDeclsPerFile);
        Assert.Equal(expected.OverloadNaming, actual.OverloadNaming);
        Assert.Equal(expected.Hooks, actual.Hooks);
        Assert.Equal(expected.Zhook, actual.Zhook);
        Assert.Equal(expected.KeepLib, actual.KeepLib);
        Assert.Equal(expected.DryRun, actual.DryRun);
    }

    [Fact]
    public void RoundTrip_EveryField_Persists()
    {
        var options = EveryFieldNonDefault();
        var toml = TomlConfig.Write(options);
        var result = TomlConfig.Parse(toml, "il2zig.toml");

        Assert.True(result.Ok, string.Join("\n", result.Diagnostics));
        AssertSame(options, result.Value!);
    }

    [Fact]
    public void RoundTrip_Defaults_Persists()
    {
        var options = GenerateOptions.Default;
        var toml = TomlConfig.Write(options);
        var result = TomlConfig.Parse(toml, "il2zig.toml");

        Assert.True(result.Ok, string.Join("\n", result.Diagnostics));
        AssertSame(options, result.Value!);
    }

    [Fact]
    public void Write_MatchesDoc10Section3Shape()
    {
        var toml = TomlConfig.Write(EveryFieldNonDefault());
        Assert.Contains("[project]", toml);
        Assert.Contains("[input]", toml);
        Assert.Contains("[override]", toml);
        Assert.Contains("[select]", toml);
        Assert.Contains("[emit]", toml);
        Assert.StartsWith("# Written by il2zig.", toml);
    }

    [Fact]
    public void Write_PathWithBackslash_UsesLiteralString()
    {
        var toml = TomlConfig.Write(EveryFieldNonDefault());
        Assert.Contains(@"game = 'C:\Steam\steamapps\common\SomeGame'", toml);
    }

    [Fact]
    public void Parse_UnknownTopLevelKey_IsError()
    {
        var result = TomlConfig.Parse("[bogus]\nx = 1\n", "il2zig.toml");
        Assert.False(result.Ok);
        Assert.Contains(result.Diagnostics, d => d.Code == Il2Zig.Core.Model.DiagnosticCodes.ConfigUnknownKey);
    }

    [Fact]
    public void Parse_UnknownKeyInSection_IsError()
    {
        var result = TomlConfig.Parse("[project]\nbogus = \"x\"\n", "il2zig.toml");
        Assert.False(result.Ok);
        Assert.Contains(result.Diagnostics, d => d.Code == Il2Zig.Core.Model.DiagnosticCodes.ConfigUnknownKey);
    }

    [Fact]
    public void Parse_WrongType_IsError()
    {
        var result = TomlConfig.Parse("[emit]\nmax_decls_per_file = \"not a number\"\n", "il2zig.toml");
        Assert.False(result.Ok);
        Assert.Contains(result.Diagnostics, d => d.Code == Il2Zig.Core.Model.DiagnosticCodes.ConfigInvalidValue);
    }

    [Fact]
    public void Parse_InvalidPreset_IsSpecificCode()
    {
        var result = TomlConfig.Parse("[select]\npreset = \"nonsense\"\n", "il2zig.toml");
        Assert.False(result.Ok);
        Assert.Contains(result.Diagnostics, d => d.Code == Il2Zig.Core.Model.DiagnosticCodes.UnknownSelectPreset);
    }

    [Fact]
    public void Parse_MalformedSyntax_IsError()
    {
        var result = TomlConfig.Parse("[project\nname = \"x\"\n", "il2zig.toml");
        Assert.False(result.Ok);
        Assert.Contains(result.Diagnostics, d => d.Code == Il2Zig.Core.Model.DiagnosticCodes.ConfigSyntaxError);
    }

    [Fact]
    public void Parse_LastRunTable_IsAcceptedButIgnored()
    {
        var toml = TomlConfig.Write(GenerateOptions.Default) +
            "\n[last-run]\ntool_version = \"0.4.1\"\ngenerated = \"2026-09-20T09:14:02Z\"\n";
        var result = TomlConfig.Parse(toml, "il2zig.toml");
        Assert.True(result.Ok, string.Join("\n", result.Diagnostics));
    }

    [Fact]
    public void Parse_MissingImagesKey_LeavesImagesNull()
    {
        var toml = TomlConfig.Write(GenerateOptions.Default); // Images unset -> preset-derived
        var result = TomlConfig.Parse(toml, "il2zig.toml");
        Assert.True(result.Ok);
        Assert.Null(result.Value!.Images);
    }
}
