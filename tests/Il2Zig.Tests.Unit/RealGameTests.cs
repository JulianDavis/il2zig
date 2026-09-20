using Il2Zig.Core.Metadata;
using Il2Zig.Core.Schema;

namespace Il2Zig.Tests.Unit;

/// <summary>
/// The end-to-end check (M1 task 8): run the reader against the real
/// Ethyrial: Echoes of Yore metadata file and confirm the counts match
/// <c>docs/verified-games.md</c>. Skips gracefully (passes without asserting anything) when the
/// file is absent, so the suite still passes on a machine without the game — see
/// <see cref="TestPaths.RealEthyrialMetadataPath"/>.
/// </summary>
public class RealGameTests
{
    [Fact]
    public void Read_RealEthyrialMetadata_CountsMatchVerifiedGamesDoc()
    {
        if (!File.Exists(TestPaths.RealEthyrialMetadataPath))
        {
            return; // Not this machine's problem — see the remarks on TestPaths.RealEthyrialMetadataPath.
        }

        var schemas = SchemaSet.LoadDirectory(TestPaths.SchemasDirectory).Unwrap();
        var bytes = File.ReadAllBytes(TestPaths.RealEthyrialMetadataPath);

        var result = MetadataReader.Read(bytes, schemas);

        Assert.True(result.Ok, string.Join("\n", result.Diagnostics));
        var file = result.Unwrap();

        Assert.Equal(39, file.Version.Major);

        // docs/verified-games.md's table, measured against this exact file.
        Assert.Equal(20_999, file.TypeDefinitions.Length);
        Assert.Equal(135_617, file.Methods.Length);
        Assert.Equal(90_220, file.Fields.Length);
        Assert.Equal(142_611, file.Parameters.Length);
        Assert.Equal(162, file.Images.Length);
        Assert.Equal(162, file.Assemblies.Length);

        Assert.Equal("<Module>", file.GetString(file.TypeDefinitions[0].NameIndex));
    }
}
