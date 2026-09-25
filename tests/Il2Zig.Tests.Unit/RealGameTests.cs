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
    }

    /// <summary>M3 slice A1(b)'s acceptance check.</summary>
    [SkippableFact]
    public void Read_RealEthyrialMetadata_GenericContainerCountMatchesRedux()
    {
        Skip.IfNot(File.Exists(TestPaths.RealEthyrialMetadataPath),
            $"'{TestPaths.RealEthyrialMetadataPath}' not found — Ethyrial: Echoes of Yore is not installed on this machine.");

        var schemas = SchemaSet.LoadDirectory(TestPaths.SchemasDirectory).Unwrap();
        var file = MetadataReader.Read(File.ReadAllBytes(TestPaths.RealEthyrialMetadataPath), schemas).Unwrap();

        Assert.Equal(4_402, file.GenericContainers.Length);
        Assert.Equal(file.GenericContainers.Sum(c => (long)c.TypeArgc), file.GenericParameters.Length);

        // Every generic parameter's ownerIndex resolves back to a container whose own
        // [genericParameterStart, genericParameterStart+type_argc) range actually contains it.
        for (var ci = 0; ci < file.GenericContainers.Length; ci++)
        {
            var c = file.GenericContainers[ci];
            for (var i = 0; i < c.TypeArgc; i++)
            {
                Assert.Equal(ci, file.GenericParameters[c.GenericParameterStart + i].OwnerIndex);
            }
        }
    }

    /// <summary>M3 slice A1(c)'s acceptance check: fieldDefaultValues/parameterDefaultValues bind
    /// and every row's fieldIndex/parameterIndex/dataIndex is in bounds on the real file (checked
    /// exhaustively by <see cref="MetadataReader.Read"/> itself — reaching <c>Ok</c> already proves
    /// it, since IL2028/IL2029/IL2030 are hard errors; this test additionally confirms the tables
    /// are non-empty and every dataIndex resolves into the real blob).</summary>
    [SkippableFact]
    public void Read_RealEthyrialMetadata_DefaultValueTablesBindAndResolve()
    {
        Skip.IfNot(File.Exists(TestPaths.RealEthyrialMetadataPath),
            $"'{TestPaths.RealEthyrialMetadataPath}' not found — Ethyrial: Echoes of Yore is not installed on this machine.");

        var schemas = SchemaSet.LoadDirectory(TestPaths.SchemasDirectory).Unwrap();
        var file = MetadataReader.Read(File.ReadAllBytes(TestPaths.RealEthyrialMetadataPath), schemas).Unwrap();

        Assert.True(file.FieldDefaultValues.Length > 0, "expected at least one field default value on a real game");
        Assert.True(file.ParameterDefaultValues.Length > 0, "expected at least one parameter default value on a real game");
        Assert.True(file.DefaultValueData.Length > 0);

        foreach (var v in file.FieldDefaultValues)
        {
            Assert.True(v.FieldIndex >= 0 && v.FieldIndex < file.Fields.Length);
            Assert.True(v.DataIndex == -1 || (v.DataIndex >= 0 && v.DataIndex < file.DefaultValueData.Length));
        }

        foreach (var v in file.ParameterDefaultValues)
        {
            Assert.True(v.ParameterIndex >= 0 && v.ParameterIndex < file.Parameters.Length);
            Assert.True(v.DataIndex == -1 || (v.DataIndex >= 0 && v.DataIndex < file.DefaultValueData.Length));
        }
    }

    /// <summary>
    /// M3 slice A1(a)'s exhaustive oracle (coordinator review, replacing a single hand-picked spot
    /// check after 9155213): for EVERY property/event on EVERY type in the real file, its
    /// get/set/add/remove/raise — resolved relative to the declaring type's own <c>methodStart</c>,
    /// per <c>GlobalMetadata.cpp</c>'s <c>GetPropertyInfo</c>/<c>GetEventInfo</c> — must name a
    /// method whose own name is exactly the accessor prefix + the property/event's simple name.
    /// This is the strongest cheap evidence available that both the struct layout AND the
    /// relative-index semantics are right at once: a wrong layout would misalign get/set/nameIndex
    /// against garbage bytes and this would fail near-universally, not for a handful of edge cases.
    /// </summary>
    [SkippableFact]
    public void Read_RealEthyrialMetadata_EveryPropertyAndEventAccessorNamesMatchItsOwnMethod()
    {
        Skip.IfNot(File.Exists(TestPaths.RealEthyrialMetadataPath),
            $"'{TestPaths.RealEthyrialMetadataPath}' not found — Ethyrial: Echoes of Yore is not installed on this machine.");

        var schemas = SchemaSet.LoadDirectory(TestPaths.SchemasDirectory).Unwrap();
        var file = MetadataReader.Read(File.ReadAllBytes(TestPaths.RealEthyrialMetadataPath), schemas).Unwrap();

        // Explicit interface implementations name both the property/event and its accessors with a
        // "Namespace.IFoo." prefix (e.g. property "Game.IDamageable.Health", getter
        // "Game.IDamageable.get_Health") — compare only the segment after the last '.' on both
        // sides, which is stable whether or not a prefix is present.
        static string Suffix(string s)
        {
            var dot = s.LastIndexOf('.');
            return dot < 0 ? s : s[(dot + 1)..];
        }

        var propertyMismatches = new List<string>();
        var eventMismatches = new List<string>();
        var propertiesChecked = 0;
        var eventsChecked = 0;

        foreach (var t in file.TypeDefinitions)
        {
            for (var i = 0; i < t.PropertyCount; i++)
            {
                var p = file.Properties[t.PropertyStart + i];
                var propName = Suffix(file.GetString(p.NameIndex));

                if (p.Get != -1)
                {
                    propertiesChecked++;
                    var getterName = file.GetString(file.Methods[t.MethodStart + p.Get].NameIndex);
                    if (Suffix(getterName) != "get_" + propName)
                    {
                        propertyMismatches.Add($"{file.GetString(t.NameIndex)}.{propName}.get -> '{getterName}'");
                    }
                }

                if (p.Set != -1)
                {
                    propertiesChecked++;
                    var setterName = file.GetString(file.Methods[t.MethodStart + p.Set].NameIndex);
                    if (Suffix(setterName) != "set_" + propName)
                    {
                        propertyMismatches.Add($"{file.GetString(t.NameIndex)}.{propName}.set -> '{setterName}'");
                    }
                }
            }

            for (var i = 0; i < t.EventCount; i++)
            {
                var e = file.Events[t.EventStart + i];
                var eventName = Suffix(file.GetString(e.NameIndex));

                void CheckAccessor(int relativeMethodIndex, string prefix)
                {
                    if (relativeMethodIndex == -1)
                    {
                        return;
                    }

                    eventsChecked++;
                    var accessorName = file.GetString(file.Methods[t.MethodStart + relativeMethodIndex].NameIndex);
                    if (Suffix(accessorName) != prefix + eventName)
                    {
                        eventMismatches.Add($"{file.GetString(t.NameIndex)}.{eventName}.{prefix.TrimEnd('_')} -> '{accessorName}'");
                    }
                }

                CheckAccessor(e.Add, "add_");
                CheckAccessor(e.Remove, "remove_");
                CheckAccessor(e.Raise, "raise_");
            }
        }

        Assert.True(propertiesChecked > 25_000, $"expected to check > 25,000 property accessors, checked {propertiesChecked}");
        Assert.True(eventsChecked > 500, $"expected to check > 500 event accessors, checked {eventsChecked}");
        Assert.True(propertyMismatches.Count == 0,
            $"{propertyMismatches.Count}/{propertiesChecked} property accessor name mismatches (relative-index resolution is wrong):\n"
                + string.Join('\n', propertyMismatches.Take(20)));
        Assert.True(eventMismatches.Count == 0,
            $"{eventMismatches.Count}/{eventsChecked} event accessor name mismatches:\n" + string.Join('\n', eventMismatches.Take(20)));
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
