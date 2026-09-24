using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Metadata;
using Il2Zig.Core.Schema;
using Il2Zig.Fixtures;
using static Il2Zig.Fixtures.FixtureRefs;

namespace Il2Zig.Tests.Unit;

/// <summary>
/// M3 slice A1(a): binding <c>properties</c>, <c>events</c>, <c>nestedTypes</c> and <c>interfaces</c>
/// (doc 06 §1's IR needs these; this milestone only reads them into <see cref="MetadataFile"/>, not
/// yet into a <c>SymbolModel</c> — that's slice A2). Every fact here is cross-checked against the
/// fixture forge's own model (<see cref="Fixture"/>), which is built independently of
/// <see cref="MetadataReader"/> (doc 11 §2: "a test that imports the constant it is checking
/// verifies nothing").
/// </summary>
public class MetadataNewTablesTests
{
    private static SchemaSet LoadSchemas()
    {
        var result = SchemaSet.LoadDirectory(TestPaths.SchemasDirectory);
        Assert.False(result.Diagnostics.HasErrors);
        return result.Unwrap();
    }

    /// <summary>A type with a get/set property, an event, one nested type and one interface — every
    /// new table this slice binds, on one fixture.</summary>
    private static Fixture BuildFixture() => new FixtureBuilder(schema: "v39")
        .Image("Assembly-CSharp.dll", img => img
            .Type("Game", "PlayerController", t => t
                .Extends("UnityEngine", "MonoBehaviour")
                .Implements("Game", "IDamageable")
                .Field("_health", Prim.Single, offset: 0x18)
                .Method("get_Health", Prim.Single, rva: 0x1000)
                .Method("set_Health", Prim.Void, rva: 0x1010, p => p.Param("value", Prim.Single))
                .Method("add_Died", Prim.Void, rva: 0x1020, p => p.Param("value", Ref("Game", "DiedHandler")))
                .Method("remove_Died", Prim.Void, rva: 0x1030, p => p.Param("value", Ref("Game", "DiedHandler")))
                .Method("raise_Died", Prim.Void, rva: 0x1040)
                .Property("Health", getMethodName: "get_Health", setMethodName: "set_Health")
                .Event("Died", Ref("Game", "DiedHandler"), "add_Died", "remove_Died", "raise_Died")
                .NestedType("Game", "PlayerController+State", nested => nested
                    .Field("value", Prim.Int32, offset: 0x10))))
        .Build();

    [Fact]
    public void Read_ValidFixture_Succeeds_WithNoDiagnosticErrors()
    {
        var fx = BuildFixture();
        var result = MetadataReader.Read(fx.GlobalMetadataBytes.ToArray(), LoadSchemas());

        Assert.False(result.Diagnostics.HasErrors, string.Join("\n", result.Diagnostics));
        Assert.True(result.Ok);
    }

    [Fact]
    public void Read_ValidFixture_PropertyResolvesToItsGetterAndSetter()
    {
        var fx = BuildFixture();
        var file = MetadataReader.Read(fx.GlobalMetadataBytes.ToArray(), LoadSchemas()).Unwrap();

        var prop = Assert.Single(file.Properties, p => file.GetString(p.NameIndex) == "Health");
        var getter = file.Methods[prop.Get];
        var setter = file.Methods[prop.Set];
        Assert.Equal("get_Health", file.GetString(getter.NameIndex));
        Assert.Equal("set_Health", file.GetString(setter.NameIndex));
    }

    [Fact]
    public void Read_ValidFixture_EventResolvesToItsAccessorsAndType()
    {
        var fx = BuildFixture();
        var file = MetadataReader.Read(fx.GlobalMetadataBytes.ToArray(), LoadSchemas()).Unwrap();

        var evt = Assert.Single(file.Events, e => file.GetString(e.NameIndex) == "Died");
        Assert.Equal("add_Died", file.GetString(file.Methods[evt.Add].NameIndex));
        Assert.Equal("remove_Died", file.GetString(file.Methods[evt.Remove].NameIndex));
        Assert.Equal("raise_Died", file.GetString(file.Methods[evt.Raise].NameIndex));
        Assert.True(evt.TypeIndex >= 0); // resolves to the DiedHandler external stub's TypeIndex.
    }

    [Fact]
    public void Read_ValidFixture_NestedTypeAppearsInParentsNestedTypesRangeAndHasDeclaringTypeIndexSet()
    {
        var fx = BuildFixture();
        var file = MetadataReader.Read(fx.GlobalMetadataBytes.ToArray(), LoadSchemas()).Unwrap();

        var parent = file.TypeDefinitions.Single(t => file.GetString(t.NameIndex) == "PlayerController");
        var child = file.TypeDefinitions.Single(t => file.GetString(t.NameIndex) == "PlayerController+State");

        Assert.Equal(1, parent.NestedTypeCount);
        var childTypeDefIndex = file.NestedTypes[parent.NestedTypesStart];
        Assert.Equal(child, file.TypeDefinitions[childTypeDefIndex]);

        // declaringTypeIndex is a TypeIndex (byval-type-index space), not a TypeDefinitionIndex —
        // it must resolve back to the parent's own byvalTypeIndex.
        Assert.Equal(parent.ByvalTypeIndex, child.DeclaringTypeIndex);
    }

    [Fact]
    public void Read_ValidFixture_InterfaceAppearsInTypesInterfacesRange()
    {
        var fx = BuildFixture();
        var file = MetadataReader.Read(fx.GlobalMetadataBytes.ToArray(), LoadSchemas()).Unwrap();

        var t = file.TypeDefinitions.Single(t => file.GetString(t.NameIndex) == "PlayerController");
        Assert.Equal(1, t.InterfacesCount);
        Assert.True(file.Interfaces[t.InterfacesStart] >= 0);
    }

    [Fact]
    public void Read_ValidFixture_TableCountsMatchFixtureCrossSums()
    {
        var fx = BuildFixture();
        var file = MetadataReader.Read(fx.GlobalMetadataBytes.ToArray(), LoadSchemas()).Unwrap();

        Assert.Equal(file.TypeDefinitions.Sum(t => (long)t.PropertyCount), file.Properties.Length);
        Assert.Equal(file.TypeDefinitions.Sum(t => (long)t.EventCount), file.Events.Length);
        Assert.Equal(file.TypeDefinitions.Sum(t => (long)t.NestedTypeCount), file.NestedTypes.Length);
        Assert.Equal(file.TypeDefinitions.Sum(t => (long)t.InterfacesCount), file.Interfaces.Length);
    }

    [Fact]
    public void Read_PropertyWithNoSetter_SetIsMinusOne()
    {
        var fx = new FixtureBuilder(schema: "v39")
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "Thing", t => t
                    .Method("get_Name", Prim.Void, rva: 0x2000)
                    .Property("Name", getMethodName: "get_Name")))
            .Build();

        var file = MetadataReader.Read(fx.GlobalMetadataBytes.ToArray(), LoadSchemas()).Unwrap();
        var prop = Assert.Single(file.Properties);
        Assert.NotEqual(-1, prop.Get);
        Assert.Equal(-1, prop.Set);
    }

    // --- Deliberately corrupted fixtures: each new sanity check fires and nothing else breaks. ---

    [Fact]
    public void Read_CorruptedPropertyGetIndex_ReportsIL2025()
    {
        var fx = BuildFixture();
        var bytes = fx.GlobalMetadataBytes.ToArray();
        var schemas = LoadSchemas();
        var before = MetadataReader.Read(bytes, schemas).Unwrap();
        var propRow = before.Properties.Single(p => before.GetString(p.NameIndex) == "Health");

        // Corrupt the "get" MethodIndex field to a value far outside methods.Count. Properties are
        // fixed 20 bytes: nameIndex(0)/get(4)/set(8)/attrs(12)/token(16); find this record's byte
        // offset in the properties section and overwrite +0x04.
        var propertiesEntry = FindHeaderEntry(bytes, "properties");
        var recordIndex = before.Properties.IndexOf(propRow);
        var offset = propertiesEntry.Offset + (recordIndex * 20) + 4;
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset, 4), 999_999);

        var result = MetadataReader.Read(bytes, schemas);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.MethodIndexOutOfRange);
    }

    [Fact]
    public void Read_CorruptedNestedTypeIndex_ReportsIL2026()
    {
        var fx = BuildFixture();
        var bytes = fx.GlobalMetadataBytes.ToArray();
        var schemas = LoadSchemas();

        var nestedTypesEntry = FindHeaderEntry(bytes, "nestedTypes");
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(nestedTypesEntry.Offset, 4), -5);

        var result = MetadataReader.Read(bytes, schemas);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.NestedTypeIndexOutOfRange);
    }

    [Fact]
    public void Read_TruncatedPropertiesTable_ReportsIL2021CrossSumMismatch()
    {
        var fx = BuildFixture();
        var schemas = LoadSchemas();
        var bytes = fx.GlobalMetadataBytes.ToArray();

        // Zero out the properties section's declared size AND count in the header (so IL2010/IL2011's
        // stride/count checks stay clean — 0 % 20 == 0, 0 == 0 — and the reader legitimately reads
        // zero property records) without touching typeDefinitions' property_count. This isolates the
        // cross-sum check (IL2021) from the stride/count checks.
        var headerEntryOffset = HeaderEntryOffsetOf(bytes, "properties");
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(headerEntryOffset + 4, 4), 0); // size
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(headerEntryOffset + 8, 4), 0); // count

        var result = MetadataReader.Read(bytes, schemas);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.PropertyCountCrossSumMismatch);
    }

    // --- Small byte-level helpers, independent of MetadataReader's own header parsing. ---

    private static readonly string[] SectionOrder =
    [
        "stringLiterals", "stringLiteralData", "strings",
        "events", "properties", "methods",
        "parameterDefaultValues", "fieldDefaultValues", "fieldAndParameterDefaultValueData",
        "fieldMarshaledSizes", "parameters", "fields",
        "genericParameters", "genericParameterConstraints", "genericContainers",
        "nestedTypes", "interfaces", "vtableMethods", "interfaceOffsets",
        "typeDefinitions", "images", "assemblies",
        "fieldRefs", "referencedAssemblies",
        "attributeData", "attributeDataRanges",
        "unresolvedIndirectCallParameterTypes", "unresolvedIndirectCallParameterRanges",
        "windowsRuntimeTypeNames", "windowsRuntimeStrings",
        "exportedTypeDefinitions",
    ];

    private static int HeaderEntryOffsetOf(byte[] bytes, string section)
    {
        var index = Array.IndexOf(SectionOrder, section);
        Assert.True(index >= 0, $"unknown section '{section}'");
        return 8 + (index * 12);
    }

    private static (int Offset, int Size, int Count) FindHeaderEntry(byte[] bytes, string section)
    {
        var at = HeaderEntryOffsetOf(bytes, section);
        var span = bytes.AsSpan(at, 12);
        return (
            System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(span[..4]),
            System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(span[4..8]),
            System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(span[8..12]));
    }
}
