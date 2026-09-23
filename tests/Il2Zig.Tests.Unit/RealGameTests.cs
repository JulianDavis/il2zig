using Il2Zig.Core.Metadata;
using Il2Zig.Core.Schema;

namespace Il2Zig.Tests.Unit;

/// <summary>
/// The end-to-end check (M1 task 8): run the reader against the real
/// Ethyrial: Echoes of Yore metadata file and confirm the counts match
/// <c>docs/verified-games.md</c>. Reports a genuine <c>Skipped</c> result when the game isn't
/// installed, so the suite stays green on another machine without a test that asserted nothing
/// masquerading as one that passed — see <see cref="PeImageTests"/> for the full reasoning.
/// </summary>
public class RealGameTests
{
    [SkippableFact]
    public void Read_RealEthyrialMetadata_CountsMatchVerifiedGamesDoc()
    {
        Skip.IfNot(File.Exists(TestPaths.RealEthyrialMetadataPath),
            $"'{TestPaths.RealEthyrialMetadataPath}' not found — Ethyrial: Echoes of Yore is not installed on this machine.");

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

        // ADR-0008: resolved compact-index widths must match Il2CppInspectorRedux's independent
        // report for this exact file — "39.0-TypeDefinitionSize2_GenericContainerSize2_TypeSize4_
        // ParameterSize4" (ADR-0008's "Independently confirmed" note).
        Assert.Equal(4, file.GetIndexWidthBytes(SemanticKind.TypeIndex));
        Assert.Equal(2, file.GetIndexWidthBytes(SemanticKind.TypeDefinitionIndex));
        Assert.Equal(2, file.GetIndexWidthBytes(SemanticKind.GenericContainerIndex));
        Assert.Equal(4, file.GetIndexWidthBytes(SemanticKind.ParameterIndex));
    }
}
