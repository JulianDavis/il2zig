using Il2Zig.Core.Metadata;
using Il2Zig.Core.Schema;
using Il2Zig.Fixtures;
using static Il2Zig.Fixtures.FixtureRefs;

namespace Il2Zig.Tests.Unit;

/// <summary>M3 slice A1(b): binding <c>genericContainers</c> and <c>genericParameters</c>.</summary>
public class MetadataGenericTablesTests
{
    private static SchemaSet LoadSchemas()
    {
        var result = SchemaSet.LoadDirectory(TestPaths.SchemasDirectory).Unwrap();
        return result;
    }

    [Fact]
    public void Read_ValidFixture_Succeeds_WithNoDiagnosticErrors()
    {
        var fx = new FixtureBuilder(schema: "v39")
            .WithGenericContainerCount(3)
            .WithGenericParameters("T", "TKey", "TValue")
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "Thing", t => t.Field("x", Prim.Int32, offset: 0x18)))
            .Build();

        var result = MetadataReader.Read(fx.GlobalMetadataBytes.ToArray(), LoadSchemas());
        Assert.False(result.Diagnostics.HasErrors, string.Join("\n", result.Diagnostics));
        Assert.True(result.Ok);
    }

    [Fact]
    public void Read_ValidFixture_GenericContainerOwnsItsParametersContiguously()
    {
        var fx = new FixtureBuilder(schema: "v39")
            .WithGenericContainerCount(2)
            .WithGenericParameters("TKey", "TValue")
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "Thing", t => t.Field("x", Prim.Int32, offset: 0x18)))
            .Build();

        var file = MetadataReader.Read(fx.GlobalMetadataBytes.ToArray(), LoadSchemas()).Unwrap();

        Assert.Equal(2, file.GenericContainers.Length);
        var trivial = file.GenericContainers[0];
        Assert.Equal(0, trivial.TypeArgc);
        Assert.Equal(-1, trivial.GenericParameterStart);

        var real = file.GenericContainers[1];
        Assert.Equal(2, real.TypeArgc);
        Assert.Equal(0, real.GenericParameterStart);

        Assert.Equal(2, file.GenericParameters.Length);
        Assert.Equal("TKey", file.GetString(file.GenericParameters[real.GenericParameterStart + 0].NameIndex));
        Assert.Equal("TValue", file.GetString(file.GenericParameters[real.GenericParameterStart + 1].NameIndex));
        Assert.Equal(0, file.GenericParameters[real.GenericParameterStart + 0].Num);
        Assert.Equal(1, file.GenericParameters[real.GenericParameterStart + 1].Num);

        // Every parameter's ownerIndex resolves back to the container that claims it.
        Assert.Equal(1, file.GenericParameters[real.GenericParameterStart + 0].OwnerIndex);
        Assert.Equal(1, file.GenericParameters[real.GenericParameterStart + 1].OwnerIndex);
    }

    [Fact]
    public void Read_ValidFixture_CrossSumHolds()
    {
        var fx = new FixtureBuilder(schema: "v39")
            .WithGenericContainerCount(1)
            .WithGenericParameters("T")
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "Thing", t => t.Field("x", Prim.Int32, offset: 0x18)))
            .Build();

        var file = MetadataReader.Read(fx.GlobalMetadataBytes.ToArray(), LoadSchemas()).Unwrap();
        Assert.Equal(file.GenericContainers.Sum(c => (long)c.TypeArgc), file.GenericParameters.Length);
    }

    [Fact]
    public void Read_CorruptedGenericParameterCrossSum_ReportsIL2027()
    {
        var fx = new FixtureBuilder(schema: "v39")
            .WithGenericContainerCount(1)
            .WithGenericParameters("T", "U")
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "Thing", t => t.Field("x", Prim.Int32, offset: 0x18)))
            .Build();
        var bytes = fx.GlobalMetadataBytes.ToArray();
        var schemas = LoadSchemas();

        // Corrupt the (only) genericContainer's type_argc field (+0x04) so it disagrees with the
        // real genericParameters.count (2) without touching the genericParameters table itself.
        var entry = FindHeaderEntry(bytes, "genericContainers");
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(entry.Offset + 4, 4), 99);

        var result = MetadataReader.Read(bytes, schemas);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.GenericParameterCountCrossSumMismatch);
    }

    [Fact]
    public void Read_CorruptedGenericParameterOwnerIndex_ReportsIL2031()
    {
        var fx = new FixtureBuilder(schema: "v39")
            .WithGenericContainerCount(1)
            .WithGenericParameters("T")
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "Thing", t => t.Field("x", Prim.Int32, offset: 0x18)))
            .Build();
        var bytes = fx.GlobalMetadataBytes.ToArray();
        var schemas = LoadSchemas();

        // genericContainerIndexWidth resolves to 1 byte for a file with only 1 genericContainer
        // (GetIndexSize(1) == 1) — overwrite the first (and only) genericParameters record's
        // ownerIndex byte with an out-of-range value.
        var entry = FindHeaderEntry(bytes, "genericParameters");
        bytes[entry.Offset] = 200; // not the all-ones sentinel for width 1 (0xFF), and >= genericContainers.Count (1).

        var result = MetadataReader.Read(bytes, schemas);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.GenericParameterOwnerIndexOutOfRange);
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
