using System.Collections.Immutable;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Metadata;
using Il2Zig.Core.Schema;

namespace Il2Zig.Tests.Unit;

/// <summary>
/// ADR-0008 acceptance: width boundaries per compact index kind, the all-ones sentinel at each
/// width, the old i16-signedness bug (32768..65534 must decode positive, not negative), and
/// <c>infer_from</c> success/fallback/failure — all driven directly against
/// <see cref="CompactIndexResolver"/> and <see cref="StructReader"/> with hand-built schema/header
/// data, not through the fixture forge, so the exact boundary counts (255/256/65535/65536) are
/// cheap regardless of what the fluent DSL can build.
/// </summary>
public class CompactIndexResolverTests
{
    /// <summary>
    /// Builds a <see cref="VersionSchema"/> through the real <see cref="SchemaLoader"/> (some of its
    /// model types, e.g. <see cref="FeatureSet"/>, have internal constructors — going through the
    /// loader is also more representative of what a real schema file produces than hand-assembling
    /// the object graph would be). <paramref name="compactIndicesToml"/> and
    /// <paramref name="structsToml"/> are raw TOML fragments spliced into a minimal otherwise-valid
    /// schema.
    /// </summary>
    private static VersionSchema MakeSchema(string compactIndicesToml, string structsToml = "")
    {
        var text = $$"""
            [meta]
            version = "39"
            unity = ["test"]
            derived_from = "manual"
            source_note = "test"
            verified_by = []

            [header]
            entry = "offset_size_count"
            fields = ["typeDefinitions", "genericContainers", "parameters", "interfaceOffsets", "fieldRefs"]

            {{compactIndicesToml}}

            {{structsToml}}
            """;

        var result = SchemaLoader.Load(text, "test.toml");
        Assert.False(result.Diagnostics.HasErrors, string.Join("\n", result.Diagnostics));
        return result.Unwrap();
    }

    private const string InterfaceOffsetPairToml = """
        [struct.Il2CppInterfaceOffsetPair]
        fields = [
          { name = "interfaceTypeIndex", type = "TypeIndex" },
          { name = "offset", type = "i32" },
        ]
        """;

    private const string FieldRefToml = """
        [struct.Il2CppFieldRef]
        fields = [
          { name = "typeIndex", type = "TypeIndex" },
          { name = "fieldIndex", type = "FieldIndex" },
        ]
        """;

    private static Dictionary<string, HeaderEntry> HeaderByName(params HeaderEntry[] entries) =>
        entries.ToDictionary(e => e.Name);

    // --- GetIndexSize / count-based resolution: exact boundary literals (ADR-0008's own rule:
    // <=255 -> 1, <=65535 -> 2, else 4byte; "<=", not "<"). ---

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(255, 1)]
    [InlineData(256, 2)]
    [InlineData(65535, 2)]
    [InlineData(65536, 4)]
    [InlineData(1_000_000, 4)]
    public void GetIndexSize_MatchesUnitysBoundaries(int elementCount, int expectedWidth)
    {
        Assert.Equal(expectedWidth, CompactIndexResolver.GetIndexSize(elementCount));
    }

    [Theory]
    [InlineData(255, FieldKind.U8)]
    [InlineData(256, FieldKind.U16)]
    [InlineData(65535, FieldKind.U16)]
    [InlineData(65536, FieldKind.U32)]
    public void Resolve_CountSpec_ResolvesToExpectedFieldKind(int typeDefCount, FieldKind expected)
    {
        var schema = MakeSchema("""
            [compact_indices]
            TypeDefinitionIndex = { count = "typeDefinitions" }
            """);
        var header = HeaderByName(new HeaderEntry("typeDefinitions", 0, typeDefCount * 4, typeDefCount));

        var bag = new DiagnosticBag();
        var resolved = CompactIndexResolver.Resolve(bag, schema, header);

        Assert.False(bag.HasErrors);
        Assert.NotNull(resolved);
        Assert.Equal(expected, resolved![SemanticKind.TypeDefinitionIndex]);
    }

    // --- infer_from: success, fallback when the first struct is empty, failure -> IL2010. ---

    [Theory]
    [InlineData(1, FieldKind.U8)] // stride 5 -> width 1
    [InlineData(2, FieldKind.U16)] // stride 6 -> width 2
    [InlineData(4, FieldKind.U32)] // stride 8 -> width 4
    public void Resolve_InferFrom_SolvesWidthFromStride(int typeIndexWidth, FieldKind expected)
    {
        var schema = MakeSchema(
            """
            [compact_indices]
            TypeIndex = { infer_from = [ { struct = "Il2CppInterfaceOffsetPair", table = "interfaceOffsets" } ] }
            """,
            InterfaceOffsetPairToml);

        var stride = typeIndexWidth + 4; // TypeIndex field + fixed i32 "offset" field.
        var count = 10;
        var header = HeaderByName(new HeaderEntry("interfaceOffsets", 0, stride * count, count));

        var bag = new DiagnosticBag();
        var resolved = CompactIndexResolver.Resolve(bag, schema, header);

        Assert.False(bag.HasErrors);
        Assert.NotNull(resolved);
        Assert.Equal(expected, resolved![SemanticKind.TypeIndex]);
    }

    [Fact]
    public void Resolve_InferFrom_FallsBackToSecondStruct_WhenFirstIsEmpty()
    {
        var schema = MakeSchema(
            """
            [compact_indices]
            TypeIndex = { infer_from = [
              { struct = "Il2CppInterfaceOffsetPair", table = "interfaceOffsets" },
              { struct = "Il2CppFieldRef", table = "fieldRefs" },
            ] }
            """,
            InterfaceOffsetPairToml + "\n" + FieldRefToml);

        // interfaceOffsets is empty (count 0) — must fall through to fieldRefs, which implies width 4.
        var header = HeaderByName(
            new HeaderEntry("interfaceOffsets", 0, 0, 0),
            new HeaderEntry("fieldRefs", 0, 8 * 10, 10));

        var bag = new DiagnosticBag();
        var resolved = CompactIndexResolver.Resolve(bag, schema, header);

        Assert.False(bag.HasErrors);
        Assert.NotNull(resolved);
        Assert.Equal(FieldKind.U32, resolved![SemanticKind.TypeIndex]);
    }

    [Fact]
    public void Resolve_InferFrom_AllTablesEmpty_ReturnsNullWithIL2010()
    {
        var schema = MakeSchema(
            """
            [compact_indices]
            TypeIndex = { infer_from = [
              { struct = "Il2CppInterfaceOffsetPair", table = "interfaceOffsets" },
              { struct = "Il2CppFieldRef", table = "fieldRefs" },
            ] }
            """,
            InterfaceOffsetPairToml + "\n" + FieldRefToml);

        var header = HeaderByName(
            new HeaderEntry("interfaceOffsets", 0, 0, 0),
            new HeaderEntry("fieldRefs", 0, 0, 0));

        var bag = new DiagnosticBag();
        var resolved = CompactIndexResolver.Resolve(bag, schema, header);

        Assert.Null(resolved);
        Assert.True(bag.HasErrors);
        Assert.Contains(bag, d => d.Code == Il2Zig.Core.Metadata.DiagnosticCodes.TableSizeNotMultipleOfStructSize);
    }

    [Fact]
    public void Resolve_InferFrom_StrideImpliesInvalidWidth_ReturnsNullWithIL2010()
    {
        // stride - 4 = 3, not in {1, 2, 4} -> unsolvable.
        var schema = MakeSchema(
            """
            [compact_indices]
            TypeIndex = { infer_from = [ { struct = "Il2CppInterfaceOffsetPair", table = "interfaceOffsets" } ] }
            """,
            InterfaceOffsetPairToml);

        var header = HeaderByName(new HeaderEntry("interfaceOffsets", 0, 7 * 10, 10));

        var bag = new DiagnosticBag();
        var resolved = CompactIndexResolver.Resolve(bag, schema, header);

        Assert.Null(resolved);
        Assert.True(bag.HasErrors);
        Assert.Contains(bag, d => d.Code == Il2Zig.Core.Metadata.DiagnosticCodes.TableSizeNotMultipleOfStructSize);
    }

    // --- Schema without [compact_indices] resolves to an empty dictionary and never fails. ---

    [Fact]
    public void Resolve_NoCompactIndicesDeclared_ReturnsEmptyDictionary()
    {
        var schema = MakeSchema(compactIndicesToml: "");
        var bag = new DiagnosticBag();

        var resolved = CompactIndexResolver.Resolve(bag, schema, new Dictionary<string, HeaderEntry>());

        Assert.False(bag.HasErrors);
        Assert.NotNull(resolved);
        Assert.Empty(resolved!);
    }

    // --- StructReader.ReadIndex: sentinel decoding at each width, and the old i16-signedness bug. ---

    private static StructReader BindSingleCompactField(SemanticKind semantic, FieldKind width)
    {
        var def = new StructDef("Test", [new FieldDef("idx", FieldKind.I32, semantic)]);
        var widths = new Dictionary<SemanticKind, FieldKind> { [semantic] = width };
        return StructReader.Bind(def, widths);
    }

    [Theory]
    [InlineData(FieldKind.U8)]
    [InlineData(FieldKind.U16)]
    [InlineData(FieldKind.U32)]
    public void ReadIndex_AllOnesSentinel_DecodesToMinusOne(FieldKind width)
    {
        var reader = BindSingleCompactField(SemanticKind.TypeIndex, width);
        var buffer = new byte[reader.Size];
        for (var i = 0; i < buffer.Length; i++)
        {
            buffer[i] = 0xFF;
        }

        Assert.Equal(-1, reader.ReadIndex(buffer, reader.IndexOf("idx")));
    }

    /// <summary>
    /// The bug ADR-0008 exists to fix: a signed <c>i16</c> read of a value in 32768..65534
    /// (inclusive) would come back negative. Reading it correctly (unsigned, sentinel-aware, per
    /// ADR-0008) must decode it positive.
    /// </summary>
    [Theory]
    [InlineData(32768)]
    [InlineData(50000)]
    [InlineData(65534)]
    public void ReadIndex_ValueInOldI16BugRange_DecodesPositive_AtWidth2(int value)
    {
        var reader = BindSingleCompactField(SemanticKind.TypeDefinitionIndex, FieldKind.U16);
        var buffer = new byte[reader.Size];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(buffer, (ushort)value);

        Assert.Equal(value, reader.ReadIndex(buffer, reader.IndexOf("idx")));
    }

    [Theory]
    [InlineData(FieldKind.U8, 254)]
    [InlineData(FieldKind.U16, 65534)]
    [InlineData(FieldKind.U32, int.MaxValue)]
    public void ReadIndex_MaxNonSentinelValue_DecodesAsIs(FieldKind width, int maxValue)
    {
        var reader = BindSingleCompactField(SemanticKind.ParameterIndex, width);
        var buffer = new byte[reader.Size];
        switch (width)
        {
            case FieldKind.U8:
                buffer[0] = (byte)maxValue;
                break;
            case FieldKind.U16:
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(buffer, (ushort)maxValue);
                break;
            case FieldKind.U32:
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(buffer, (uint)maxValue);
                break;
        }

        Assert.Equal(maxValue, reader.ReadIndex(buffer, reader.IndexOf("idx")));
    }

    // --- StructReader.Bind: compact widths never apply to a native (binary-side) struct. ---

    [Fact]
    public void Bind_NativeLayout_IgnoresCompactIndexWidths()
    {
        var def = new StructDef(
            "Il2CppMetadataRegistrationLike",
            [
                new FieldDef("typeDefinitionsSizesCount", FieldKind.I32, SemanticKind.TypeDefinitionIndex),
                new FieldDef("ptrField", FieldKind.Ptr, SemanticKind.None),
            ],
            StructLayout.Native);

        // Even though TypeDefinitionIndex resolves to 1 byte on the metadata side, a native struct's
        // field must still bind at its declared i32 width and natural 4-byte alignment.
        var widths = new Dictionary<SemanticKind, FieldKind> { [SemanticKind.TypeDefinitionIndex] = FieldKind.U8 };
        var reader = StructReader.Bind(def, widths);

        Assert.Equal(FieldKind.I32, reader.Fields[0].Kind);
        Assert.Equal(0, reader.Fields[0].Offset);
        Assert.Equal(8, reader.Fields[1].Offset); // ptr is 8-byte aligned -> no overlap with the 4-byte-wide first field plus padding.
        Assert.Equal(16, reader.Size);
    }
}
