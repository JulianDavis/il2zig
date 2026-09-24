using Il2Zig.Core.Metadata;
using Il2Zig.Core.Schema;
using Il2Zig.Fixtures;
using static Il2Zig.Fixtures.FixtureRefs;

namespace Il2Zig.Tests.Unit;

/// <summary>
/// M3 slice A1(c): binding <c>fieldDefaultValues</c>, <c>parameterDefaultValues</c> and the raw
/// <c>fieldAndParameterDefaultValueData</c> blob. This slice binds ROWS only — decoding
/// <c>dataIndex</c> into a typed <c>ConstantValue</c> is item 8, a separate track.
/// </summary>
public class MetadataDefaultValueTablesTests
{
    private static SchemaSet LoadSchemas() => SchemaSet.LoadDirectory(TestPaths.SchemasDirectory).Unwrap();

    private static Fixture BuildFixture() => new FixtureBuilder(schema: "v39")
        .Image("Assembly-CSharp.dll", img => img
            .Type("Game", "Thing", t => t
                .ConstField("MaxHealth", Prim.Int32, [0x64, 0x00, 0x00, 0x00]) // arbitrary raw bytes; not decoded this slice.
                .Method("DoStuff", Prim.Void, rva: 0x1000, p => p
                    .Param("required", Prim.Int32)
                    .ParamWithDefault("optional", Prim.Int32, [0x2A, 0x00, 0x00, 0x00]))))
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
    public void Read_ValidFixture_FieldDefaultValueRowResolvesToItsFieldAndRawBytes()
    {
        var fx = BuildFixture();
        var file = MetadataReader.Read(fx.GlobalMetadataBytes.ToArray(), LoadSchemas()).Unwrap();

        var row = Assert.Single(file.FieldDefaultValues);
        var field = file.Fields[row.FieldIndex];
        Assert.Equal("MaxHealth", file.GetString(field.NameIndex));
        Assert.NotEqual(-1, row.DataIndex);
        Assert.Equal([0x64, 0x00, 0x00, 0x00], file.DefaultValueData.Skip(row.DataIndex).Take(4));
    }

    [Fact]
    public void Read_ValidFixture_ParameterDefaultValueRowResolvesToItsParameterAndRawBytes()
    {
        var fx = BuildFixture();
        var file = MetadataReader.Read(fx.GlobalMetadataBytes.ToArray(), LoadSchemas()).Unwrap();

        var row = Assert.Single(file.ParameterDefaultValues);
        var param = file.Parameters[row.ParameterIndex];
        Assert.Equal("optional", file.GetString(param.NameIndex));
        Assert.Equal([0x2A, 0x00, 0x00, 0x00], file.DefaultValueData.Skip(row.DataIndex).Take(4));

        // The "required" parameter has no default value row at all.
        Assert.DoesNotContain(file.ParameterDefaultValues, r => file.GetString(file.Parameters[r.ParameterIndex].NameIndex) == "required");
    }

    [Fact]
    public void Read_CorruptedFieldIndex_ReportsIL2028()
    {
        var fx = BuildFixture();
        var bytes = fx.GlobalMetadataBytes.ToArray();
        var schemas = LoadSchemas();

        var entry = FindHeaderEntry(bytes, "fieldDefaultValues");
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(entry.Offset, 4), 999_999);

        var result = MetadataReader.Read(bytes, schemas);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.FieldDefaultValueFieldIndexOutOfRange);
    }

    [Fact]
    public void Read_CorruptedParameterIndex_ReportsIL2029()
    {
        var fx = BuildFixture();
        var bytes = fx.GlobalMetadataBytes.ToArray();
        var schemas = LoadSchemas();

        var entry = FindHeaderEntry(bytes, "parameterDefaultValues");
        // parameterIndex is compact-width — for this fixture's parameters.Count (2), GetIndexSize
        // resolves to 1 byte. Write 0xFE: not the all-ones sentinel (0xFF -> -1) but still
        // out-of-range for parameters.Count == 2.
        bytes[entry.Offset] = 0xFE;

        var result = MetadataReader.Read(bytes, schemas);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.ParameterDefaultValueParameterIndexOutOfRange);
    }

    [Fact]
    public void Read_CorruptedDataIndex_ReportsIL2030()
    {
        var fx = BuildFixture();
        var bytes = fx.GlobalMetadataBytes.ToArray();
        var schemas = LoadSchemas();
        var before = MetadataReader.Read(bytes, schemas).Unwrap();

        // fieldDefaultValues record layout: fieldIndex(4) + TypeIndex(compact width) + dataIndex(4).
        var entry = FindHeaderEntry(bytes, "fieldDefaultValues");
        var typeIndexWidth = before.GetIndexWidthBytes(SemanticKind.TypeIndex);
        var dataIndexOffset = entry.Offset + 4 + typeIndexWidth;
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(dataIndexOffset, 4), 999_999); // way past the tiny blob.

        var result = MetadataReader.Read(bytes, schemas);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.DefaultValueDataIndexOutOfRange);
    }

    [Fact]
    public void Read_NoDefaultValues_TablesAreEmpty_NotAnError()
    {
        var fx = new FixtureBuilder(schema: "v39")
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "Plain", t => t.Field("x", Prim.Int32, offset: 0x18)))
            .Build();

        var file = MetadataReader.Read(fx.GlobalMetadataBytes.ToArray(), LoadSchemas()).Unwrap();
        Assert.Empty(file.FieldDefaultValues);
        Assert.Empty(file.ParameterDefaultValues);
        Assert.Empty(file.DefaultValueData);
    }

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

    private static (int Offset, int Size, int Count) FindHeaderEntry(byte[] bytes, string section)
    {
        var index = Array.IndexOf(SectionOrder, section);
        Assert.True(index >= 0, $"unknown section '{section}'");
        var at = 8 + (index * 12);
        var span = bytes.AsSpan(at, 12);
        return (
            System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(span[..4]),
            System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(span[4..8]),
            System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(span[8..12]));
    }
}
