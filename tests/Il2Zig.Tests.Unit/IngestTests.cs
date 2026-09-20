using Il2Zig.Core.Ingest;
using Il2Zig.Fixtures;

namespace Il2Zig.Tests.Unit;

/// <summary>
/// B-2 acceptance (doc 05 §8): finds inputs in 3 differently-named game dirs; rejects a non-x64 PE
/// with <c>IL2100</c>. Uses the fixture forge to synthesise both the game-directory layouts and the
/// deliberately-wrong PE image (task brief: "your PE writer from task 1 can synthesise both").
/// </summary>
public class IngestTests
{
    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "il2zig-ingest-test-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static Fixture SmallFixture() => new FixtureBuilder(schema: "v39")
        .Image("Assembly-CSharp.dll", img => img
            .Type("Game", "Marker", t => t.Method("Noop", Prim.Void, rva: 0x1000)))
        .Build();

    /// <summary>Lays out a game directory exactly as doc 05 §2 describes:
    /// <c>&lt;dir&gt;/GameAssembly.dll</c> + <c>&lt;dir&gt;/&lt;exeName&gt;_Data/il2cpp_data/Metadata/global-metadata.dat</c>,
    /// with a sibling <c>&lt;exeName&gt;.exe</c>.</summary>
    private static void LayOutGameDirectory(string gameDir, string exeName)
    {
        var fx = SmallFixture();
        fx.WriteTo(gameDir); // writes GameAssembly.dll + global-metadata.dat straight into gameDir...

        // ...but WriteTo's contract is "both files in one directory" (doc 11 §2); ingest wants the
        // metadata nested under <exeName>_Data/il2cpp_data/Metadata, so move it there and leave the
        // binary at the game root.
        var metadataDir = Path.Combine(gameDir, $"{exeName}_Data", "il2cpp_data", "Metadata");
        Directory.CreateDirectory(metadataDir);
        File.Move(Path.Combine(gameDir, "global-metadata.dat"), Path.Combine(metadataDir, "global-metadata.dat"));
        File.WriteAllBytes(Path.Combine(gameDir, $"{exeName}.exe"), [0x4D, 0x5A]); // just needs to exist
    }

    [Theory]
    [InlineData("SomeGame")]
    [InlineData("Ethyrial")]
    [InlineData("A Game With Spaces")]
    public void FromGameDirectory_FindsInputs_ForDifferentlyNamedGames(string exeName)
    {
        var gameDir = NewTempDir();
        try
        {
            LayOutGameDirectory(gameDir, exeName);

            var result = InputDiscovery.FromGameDirectory(gameDir);

            Assert.True(result.Ok, string.Join("; ", result.Diagnostics.Select(d => d.ToString())));
            var inputs = result.Unwrap();
            Assert.Equal(Path.Combine(gameDir, "GameAssembly.dll"), inputs.BinaryPath);
            Assert.Equal(
                Path.Combine(gameDir, $"{exeName}_Data", "il2cpp_data", "Metadata", "global-metadata.dat"),
                inputs.MetadataPath);
            Assert.True(inputs.BinarySizeBytes > 0);
            Assert.True(inputs.MetadataSizeBytes > 0);
            Assert.Equal(64, inputs.BinarySha256.Length);
            Assert.Equal(64, inputs.MetadataSha256.Length);
        }
        finally
        {
            Directory.Delete(gameDir, recursive: true);
        }
    }

    [Fact]
    public void FromGameDirectory_MultipleDataDirs_PicksTheOneMatchingSiblingExe()
    {
        var gameDir = NewTempDir();
        try
        {
            LayOutGameDirectory(gameDir, "RealGame");

            // A second, decoy *_Data directory with its own metadata but no matching .exe.
            var decoyMetadataDir = Path.Combine(gameDir, "DemoBuild_Data", "il2cpp_data", "Metadata");
            Directory.CreateDirectory(decoyMetadataDir);
            File.WriteAllBytes(Path.Combine(decoyMetadataDir, "global-metadata.dat"), [1, 2, 3]);

            var result = InputDiscovery.FromGameDirectory(gameDir);

            Assert.True(result.Ok, string.Join("; ", result.Diagnostics.Select(d => d.ToString())));
            var inputs = result.Unwrap();
            Assert.Equal(
                Path.Combine(gameDir, "RealGame_Data", "il2cpp_data", "Metadata", "global-metadata.dat"),
                inputs.MetadataPath);
        }
        finally
        {
            Directory.Delete(gameDir, recursive: true);
        }
    }

    [Fact]
    public void FromGameDirectory_MultipleDataDirs_NoneMatchSiblingExe_FailsWithCandidateList()
    {
        var gameDir = NewTempDir();
        try
        {
            File.WriteAllBytes(Path.Combine(gameDir, "GameAssembly.dll"), SmallFixture().GameAssemblyBytes.ToArray());

            foreach (var name in new[] { "First", "Second" })
            {
                var metadataDir = Path.Combine(gameDir, $"{name}_Data", "il2cpp_data", "Metadata");
                Directory.CreateDirectory(metadataDir);
                File.WriteAllBytes(Path.Combine(metadataDir, "global-metadata.dat"), [1, 2, 3]);
            }

            var result = InputDiscovery.FromGameDirectory(gameDir);

            Assert.False(result.Ok);
            Assert.Contains(result.Diagnostics, d => d.Code == "IL2103");
        }
        finally
        {
            Directory.Delete(gameDir, recursive: true);
        }
    }

    [Fact]
    public void FromGameDirectory_NoBinary_FailsWithIL2101()
    {
        var gameDir = NewTempDir();
        try
        {
            var result = InputDiscovery.FromGameDirectory(gameDir);
            Assert.False(result.Ok);
            Assert.Contains(result.Diagnostics, d => d.Code == "IL2101");
        }
        finally
        {
            Directory.Delete(gameDir, recursive: true);
        }
    }

    [Fact]
    public void FromGameDirectory_NoMetadata_FailsWithIL2102()
    {
        var gameDir = NewTempDir();
        try
        {
            File.WriteAllBytes(Path.Combine(gameDir, "GameAssembly.dll"), SmallFixture().GameAssemblyBytes.ToArray());
            var result = InputDiscovery.FromGameDirectory(gameDir);
            Assert.False(result.Ok);
            Assert.Contains(result.Diagnostics, d => d.Code == "IL2102");
        }
        finally
        {
            Directory.Delete(gameDir, recursive: true);
        }
    }

    [Fact]
    public void FromGameDirectory_NonX64Binary_RejectedWithIL2100()
    {
        var gameDir = NewTempDir();
        try
        {
            LayOutGameDirectory(gameDir, "SomeGame");

            // Overwrite the (valid) fixture binary with a deliberately-wrong PE32 (32-bit) image —
            // same trick PeImageTests uses for B-1's IL2100 test, reused here for B-2's.
            File.WriteAllBytes(Path.Combine(gameDir, "GameAssembly.dll"), PeImageTests.BuildMinimalPe32());

            var result = InputDiscovery.FromGameDirectory(gameDir);

            Assert.False(result.Ok);
            Assert.Contains(result.Diagnostics, d => d.Code == "IL2100");
        }
        finally
        {
            Directory.Delete(gameDir, recursive: true);
        }
    }

    [Fact]
    public void FromExplicitPaths_FindsInputs()
    {
        var dir = NewTempDir();
        try
        {
            SmallFixture().WriteTo(dir);
            var result = InputDiscovery.FromExplicitPaths(
                Path.Combine(dir, "GameAssembly.dll"),
                Path.Combine(dir, "global-metadata.dat"));

            Assert.True(result.Ok, string.Join("; ", result.Diagnostics.Select(d => d.ToString())));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void FromExplicitPaths_MissingBinary_FailsWithIL2104()
    {
        var dir = NewTempDir();
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "global-metadata.dat"), [1, 2, 3]);
            var result = InputDiscovery.FromExplicitPaths(
                Path.Combine(dir, "does-not-exist.dll"),
                Path.Combine(dir, "global-metadata.dat"));

            Assert.False(result.Ok);
            var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == "IL2104");
            Assert.False(string.IsNullOrWhiteSpace(diagnostic.Suggestion)); // coordinator review finding 3
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
