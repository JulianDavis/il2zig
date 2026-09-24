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

    /// <summary>
    /// M3 slice A1(a)'s acceptance check: the four new tables' row counts against the counts
    /// Il2CppInspectorRedux independently reported for this exact file (coordinator-supplied,
    /// re-derived here from our own schema-driven reader, not copied from the reader's own output).
    /// </summary>
    [SkippableFact]
    public void Read_RealEthyrialMetadata_NewTableCountsMatchRedux()
    {
        Skip.IfNot(File.Exists(TestPaths.RealEthyrialMetadataPath),
            $"'{TestPaths.RealEthyrialMetadataPath}' not found — Ethyrial: Echoes of Yore is not installed on this machine.");

        var schemas = SchemaSet.LoadDirectory(TestPaths.SchemasDirectory).Unwrap();
        var file = MetadataReader.Read(File.ReadAllBytes(TestPaths.RealEthyrialMetadataPath), schemas).Unwrap();

        Assert.Equal(25_945, file.Properties.Length);
        Assert.Equal(505, file.Events.Length);
        Assert.Equal(7_403, file.NestedTypes.Length);
        Assert.Equal(7_232, file.Interfaces.Length);

        // Cross-sums must hold on the real file too, not just fixtures.
        Assert.Equal(file.TypeDefinitions.Sum(t => (long)t.PropertyCount), file.Properties.Length);
        Assert.Equal(file.TypeDefinitions.Sum(t => (long)t.EventCount), file.Events.Length);
        Assert.Equal(file.TypeDefinitions.Sum(t => (long)t.NestedTypeCount), file.NestedTypes.Length);
        Assert.Equal(file.TypeDefinitions.Sum(t => (long)t.InterfacesCount), file.Interfaces.Length);

        // Spot check (coordinator's brief): pick a known type and confirm its property/getter/
        // setter decode to sensible, ECMA-consistent method names — not just in-bounds indices.
        // Vector3 (mscorlib-adjacent UnityEngine.CoreModule struct) always ships with a settable
        // "x"/"y"/"z"-backed API in every Unity build; use any type that has >= 1 property with
        // both a getter and a setter as the sample instead of hardcoding a name that could rename
        // across a game update.
        var sampleType = file.TypeDefinitions.First(t => t.PropertyCount > 0);
        var sampleProp = file.Properties[sampleType.PropertyStart];
        Assert.StartsWith("get_", file.GetString(file.Methods[sampleProp.Get].NameIndex), StringComparison.Ordinal);
        if (sampleProp.Set != -1)
        {
            Assert.StartsWith("set_", file.GetString(file.Methods[sampleProp.Set].NameIndex), StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Doc 12's M1 gate: a second tool agrees with the reader on the metadata itself, not just
    /// its counts. The full-table comparison (every row of all six tables, 0 differences) is
    /// recorded in docs/verified-games.md; this keeps a sampled 140 rows of it as a regression
    /// check. Each row is rendered here in the dump's column layout and compared as a string.
    /// </summary>
    [SkippableFact]
    public void Read_RealEthyrialMetadata_RowsMatchIl2CppInspectorReduxDump()
    {
        Skip.IfNot(File.Exists(TestPaths.RealEthyrialMetadataPath),
            $"'{TestPaths.RealEthyrialMetadataPath}' not found — Ethyrial: Echoes of Yore is not installed on this machine.");

        var schemas = SchemaSet.LoadDirectory(TestPaths.SchemasDirectory).Unwrap();
        var file = MetadataReader.Read(File.ReadAllBytes(TestPaths.RealEthyrialMetadataPath), schemas).Unwrap();

        var expected = File.ReadAllLines(TestPaths.RealEthyrialMetadataRowsPath)
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .ToList();
        Assert.Equal(140, expected.Count);

        foreach (var line in expected)
        {
            var table = line[..line.IndexOf('\t')];
            var index = int.Parse(line.Split('\t')[1]);
            Assert.Equal(line, $"{table}\t{RenderRow(file, table, index)}");
        }
    }

    private static string RenderRow(MetadataFile md, string table, int i)
    {
        string S(int index) => index < 0 ? "<-1>" : md.GetString(index);

        switch (table)
        {
            case "types":
                var t = md.TypeDefinitions[i];
                return $"{i}\t{S(t.NamespaceIndex)}\t{S(t.NameIndex)}\t{t.ByvalTypeIndex}\t{t.DeclaringTypeIndex}\t{t.ParentIndex}\t{t.GenericContainerIndex}\t{t.Flags}"
                    + $"\t{t.FieldStart}\t{t.FieldCount}\t{t.MethodStart}\t{t.MethodCount}\t{t.EventStart}\t{t.EventCount}\t{t.PropertyStart}\t{t.PropertyCount}"
                    + $"\t{t.NestedTypesStart}\t{t.NestedTypeCount}\t{t.InterfacesStart}\t{t.InterfacesCount}\t{t.VtableStart}\t{t.VtableCount}\t{t.InterfaceOffsetsStart}\t{t.InterfaceOffsetsCount}"
                    + $"\t{t.Bitfield}\t0x{t.Token:X8}";
            case "methods":
                var m = md.Methods[i];
                return $"{i}\t{S(m.NameIndex)}\t{m.DeclaringType}\t{m.ReturnType}\t0x{m.ReturnParameterToken:X8}\t{m.ParameterStart}\t{m.GenericContainerIndex}\t0x{m.Token:X8}\t{m.Flags}\t{m.Iflags}\t{m.Slot}\t{m.ParameterCount}";
            case "fields":
                var f = md.Fields[i];
                return $"{i}\t{S(f.NameIndex)}\t{f.TypeIndex}\t0x{f.Token:X8}";
            case "params":
                var p = md.Parameters[i];
                return $"{i}\t{S(p.NameIndex)}\t{p.TypeIndex}\t0x{p.Token:X8}";
            case "images":
                var im = md.Images[i];
                return $"{i}\t{S(im.NameIndex)}\t{im.AssemblyIndex}\t{im.TypeStart}\t{im.TypeCount}\t{im.ExportedTypeStart}\t{im.ExportedTypeCount}\t{im.EntryPointIndex}\t0x{im.Token:X8}\t{im.CustomAttributeStart}\t{im.CustomAttributeCount}";
            case "assemblies":
                var a = md.Assemblies[i];
                var n = a.Name;
                return $"{i}\t{a.ImageIndex}\t0x{a.Token:X8}\t0x{a.ModuleToken:X8}\t{a.ReferencedAssemblyStart}\t{a.ReferencedAssemblyCount}\t{S(n.NameIndex)}\t{S(n.CultureIndex)}\t{n.PublicKeyIndex}\t{n.HashAlg}\t{n.HashLen}\t{n.Flags}\t{n.Major}.{n.Minor}.{n.Build}.{n.Revision}\t{Convert.ToHexString(BitConverter.GetBytes(n.PublicKeyToken))}";
            default:
                throw new InvalidOperationException($"unknown table '{table}' in the Redux dump");
        }
    }
}
