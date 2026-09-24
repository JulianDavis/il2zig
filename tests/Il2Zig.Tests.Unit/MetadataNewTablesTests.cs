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

        // get/set are RELATIVE to the declaring type's own methodStart (GlobalMetadata.cpp:1218's
        // GetPropertyInfo: klass->methods[propertyDefinition->get]), not absolute indices into
        // `methods` — resolve via the declaring type, exactly as a real consumer must.
        var declaringType = file.TypeDefinitions.Single(t => file.GetString(t.NameIndex) == "PlayerController");
        var prop = file.Properties[declaringType.PropertyStart];
        Assert.Equal("Health", file.GetString(prop.NameIndex));
        var getter = file.Methods[declaringType.MethodStart + prop.Get];
        var setter = file.Methods[declaringType.MethodStart + prop.Set];
        Assert.Equal("get_Health", file.GetString(getter.NameIndex));
        Assert.Equal("set_Health", file.GetString(setter.NameIndex));
    }

    [Fact]
    public void Read_ValidFixture_EventResolvesToItsAccessorsAndType()
    {
        var fx = BuildFixture();
        var file = MetadataReader.Read(fx.GlobalMetadataBytes.ToArray(), LoadSchemas()).Unwrap();

        var declaringType = file.TypeDefinitions.Single(t => file.GetString(t.NameIndex) == "PlayerController");
        var evt = file.Events[declaringType.EventStart];
        Assert.Equal("Died", file.GetString(evt.NameIndex));
        Assert.Equal("add_Died", file.GetString(file.Methods[declaringType.MethodStart + evt.Add].NameIndex));
        Assert.Equal("remove_Died", file.GetString(file.Methods[declaringType.MethodStart + evt.Remove].NameIndex));
        Assert.Equal("raise_Died", file.GetString(file.Methods[declaringType.MethodStart + evt.Raise].NameIndex));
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

        // Corrupt the "get" MethodIndex field to a value far outside even the global methods.Count,
        // let alone the declaring type's own (much smaller) MethodCount. Properties are fixed 20
        // bytes: nameIndex(0)/get(4)/set(8)/attrs(12)/token(16); find this record's byte offset in
        // the properties section and overwrite +0x04.
        var propertiesEntry = FindHeaderEntry(bytes, "properties");
        var recordIndex = before.Properties.IndexOf(propRow);
        var offset = propertiesEntry.Offset + (recordIndex * 20) + 4;
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset, 4), 999_999);

        var result = MetadataReader.Read(bytes, schemas);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.MethodIndexOutOfRange);
    }

    /// <summary>
    /// The check IL2025 replaces (bounding against the global <c>methods.Count</c>) would have
    /// missed this: a value that is a valid absolute index into SOME other type's methods, but not
    /// a valid index relative to ITS OWN declaring type's (much smaller) <c>MethodCount</c>. This is
    /// exactly the class of bug the coordinator's review caught in 9155213 — reproduced here as a
    /// fixture so it can never silently regress.
    /// </summary>
    [Fact]
    public void Read_PropertyGetValidGloballyButInvalidRelativeToOwnType_ReportsIL2025()
    {
        // TypeA has 3 methods (global indices 0,1,2). TypeB has exactly 1 method (global index 3)
        // and a property whose real, correct "get" value is 0 (relative to TypeB's own
        // methodStart=3). global methods.Count is 4, so an absolute-bound check would accept "3" —
        // in range for the whole table — while the correct per-type check must reject it (TypeB's
        // own MethodCount is 1, so only 0 or -1 is valid).
        var fx = new FixtureBuilder(schema: "v39")
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "TypeA", t => t
                    .Method("M0", Prim.Void, rva: 0x3000)
                    .Method("M1", Prim.Void, rva: 0x3010)
                    .Method("M2", Prim.Void, rva: 0x3020))
                .Type("Game", "TypeB", t => t
                    .Method("get_Value", Prim.Int32, rva: 0x3030)
                    .Property("Value", getMethodName: "get_Value")))
            .Build();

        var bytes = fx.GlobalMetadataBytes.ToArray();
        var schemas = LoadSchemas();
        var before = MetadataReader.Read(bytes, schemas).Unwrap(); // throws if the fixture itself has errors — sanity: correct as built.
        var typeB = before.TypeDefinitions.Single(t => before.GetString(t.NameIndex) == "TypeB");
        Assert.Equal(1, typeB.MethodCount);
        var propRow = before.Properties[typeB.PropertyStart];
        Assert.Equal(0, propRow.Get); // relative, not the absolute global index (3).

        var propertiesEntry = FindHeaderEntry(bytes, "properties");
        var recordIndex = typeB.PropertyStart;
        var offset = propertiesEntry.Offset + (recordIndex * 20) + 4;
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset, 4), 3); // valid globally, not relative to TypeB.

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
