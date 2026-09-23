using Il2Zig.Core.Metadata;
using Il2Zig.Core.Schema;

namespace Il2Zig.Tests.Unit;

/// <summary>
/// M-1 acceptance (doc 04 §9): "Round-trips a hand-written v29.1 schema; rejects malformed with
/// line numbers." M1 targets v39 only, so this tests a hand-written v39-shaped schema plus the
/// real <c>schemas/v39.toml</c>, and a battery of deliberately malformed TOML snippets.
/// </summary>
public class SchemaLoaderTests
{
    private const string ValidSchema = """
        [meta]
        version = "39"
        unity = ["6000.3.11f1"]
        derived_from = "unity-header"
        source_note = "test fixture"
        verified_by = ["fixture:test"]

        [features]
        code_gen_modules = true
        metadata_usages = false
        type_bits_layout = "v27_2"

        [header]
        entry = "offset_size_count"
        fields = ["stringLiterals", "typeDefinitions", "methods"]

        [struct.Il2CppTypeDefinition]
        fields = [
          { name = "nameIndex", type = "StringIndex" },
          { name = "genericContainerIndex", type = "GenericContainerIndex:i16" },
          { name = "token", type = "Token" },
        ]

        [struct.Il2CppMethodDefinition]
        fields = [
          { name = "nameIndex", type = "StringIndex" },
          { name = "declaringType", type = "TypeDefinitionIndex:u16" },
        ]
        """;

    [Fact]
    public void Load_ValidSchema_RoundTripsMetaFeaturesHeaderAndStructs()
    {
        var result = SchemaLoader.Load(ValidSchema, "test.toml");

        Assert.False(result.Diagnostics.HasErrors);
        var schema = result.Unwrap();

        Assert.Equal("39", schema.Meta.Version);
        Assert.Equal("6000.3.11f1", Assert.Single(schema.Meta.Unity));
        Assert.Equal("unity-header", schema.Meta.DerivedFrom);
        Assert.Equal("fixture:test", Assert.Single(schema.Meta.VerifiedBy));

        Assert.True(schema.Features.Has("code_gen_modules"));
        Assert.False(schema.Features.Has("metadata_usages"));
        Assert.Equal("v27_2", schema.Features.GetEnum("type_bits_layout"));

        Assert.Equal(HeaderEntryShape.OffsetSizeCount, schema.Header.Entry);
        // .ToArray(): ImmutableArray<T> implements IEquatable<ImmutableArray<T>> by comparing the
        // underlying array *reference*, not elements — Assert.Equal prefers that overload over
        // element-wise comparison, so two independently-built ImmutableArrays never compare equal
        // without normalising to a plain array first.
        Assert.Equal(["stringLiterals", "typeDefinitions", "methods"], schema.Header.Fields.ToArray());

        var typeDef = schema.GetStruct("Il2CppTypeDefinition");
        Assert.Equal(3, typeDef.Fields.Length);
        Assert.Equal("nameIndex", typeDef.Fields[0].Name);
        Assert.Equal(FieldKind.I32, typeDef.Fields[0].Kind);
        Assert.Equal(SemanticKind.StringIndex, typeDef.Fields[0].Semantic);
        Assert.Equal(FieldKind.I16, typeDef.Fields[1].Kind);
        Assert.Equal(SemanticKind.GenericContainerIndex, typeDef.Fields[1].Semantic);

        var methodDef = schema.GetStruct("Il2CppMethodDefinition");
        Assert.Equal(FieldKind.U16, methodDef.Fields[1].Kind);
        Assert.Equal(SemanticKind.TypeDefinitionIndex, methodDef.Fields[1].Semantic);
    }

    [Fact]
    public void Load_RealV39Schema_ParsesAndProducesExpectedStructSizes()
    {
        var path = Path.Combine(TestPaths.SchemasDirectory, "v39.toml");
        var text = File.ReadAllText(path);

        var result = SchemaLoader.Load(text, path);

        Assert.False(result.Diagnostics.HasErrors);
        var schema = result.Unwrap();

        Assert.Equal("39", schema.Meta.Version);
        Assert.Equal(HeaderEntryShape.OffsetSizeCount, schema.Header.Entry);
        Assert.Equal(31, schema.Header.Fields.Length);

        // ADR-0008: struct sizes now depend on the per-file resolved compact-index widths, not a
        // fixed schema-declared width. Bind at Ethyrial's real, measured widths (TypeIndex=4,
        // TypeDefinitionIndex=2, GenericContainerIndex=2, ParameterIndex=4 — docs/verified-games.md)
        // and confirm the same struct sizes the ADR-0007 size/count oracle measured against the
        // real file (docs/appendix/metadata-version-matrix.md §v39).
        var ethyrialWidths = new Dictionary<SemanticKind, FieldKind>
        {
            [SemanticKind.TypeIndex] = FieldKind.U32,
            [SemanticKind.TypeDefinitionIndex] = FieldKind.U16,
            [SemanticKind.GenericContainerIndex] = FieldKind.U16,
            [SemanticKind.ParameterIndex] = FieldKind.U32,
        };

        Assert.Equal(82, StructReader.Bind(schema.GetStruct("Il2CppTypeDefinition"), ethyrialWidths).Size);
        Assert.Equal(32, StructReader.Bind(schema.GetStruct("Il2CppMethodDefinition"), ethyrialWidths).Size);
        Assert.Equal(12, StructReader.Bind(schema.GetStruct("Il2CppFieldDefinition"), ethyrialWidths).Size);
        Assert.Equal(12, StructReader.Bind(schema.GetStruct("Il2CppParameterDefinition"), ethyrialWidths).Size);
        Assert.Equal(36, StructReader.Bind(schema.GetStruct("Il2CppImageDefinition"), ethyrialWidths).Size);
        Assert.Equal(68, StructReader.Bind(schema.GetStruct("Il2CppAssemblyDefinition"), ethyrialWidths).Size);

        // The two new ADR-0008 structs [compact_indices].TypeIndex.infer_from needs.
        Assert.Equal(8, StructReader.Bind(schema.GetStruct("Il2CppInterfaceOffsetPair"), ethyrialWidths).Size);
        Assert.Equal(8, StructReader.Bind(schema.GetStruct("Il2CppFieldRef"), ethyrialWidths).Size);
    }

    [Fact]
    public void Load_RealV39Schema_ParsesCompactIndicesTable()
    {
        var path = Path.Combine(TestPaths.SchemasDirectory, "v39.toml");
        var text = File.ReadAllText(path);

        var schema = SchemaLoader.Load(text, path).Unwrap();

        Assert.Equal(4, schema.CompactIndices.Count);
        Assert.Equal(new CompactIndexSpec.Count("typeDefinitions"), schema.CompactIndices[SemanticKind.TypeDefinitionIndex]);
        Assert.Equal(new CompactIndexSpec.Count("genericContainers"), schema.CompactIndices[SemanticKind.GenericContainerIndex]);
        Assert.Equal(new CompactIndexSpec.Count("parameters"), schema.CompactIndices[SemanticKind.ParameterIndex]);
        var typeIndexSpec = Assert.IsType<CompactIndexSpec.InferFrom>(schema.CompactIndices[SemanticKind.TypeIndex]);
        Assert.Equal(
            [new InferFromCandidate("Il2CppInterfaceOffsetPair", "interfaceOffsets"), new InferFromCandidate("Il2CppFieldRef", "fieldRefs")],
            typeIndexSpec.Candidates.ToArray());
    }

    [Fact]
    public void Load_SchemaWithoutCompactIndicesTable_ResolvesToEmpty()
    {
        // ADR-0008: a schema that never declares [compact_indices] (every schema before v38) still
        // loads cleanly and behaves exactly as before — CompactIndices is simply empty.
        var result = SchemaLoader.Load(ValidSchema, "test.toml");

        Assert.False(result.Diagnostics.HasErrors);
        Assert.Empty(result.Unwrap().CompactIndices);
    }

    [Fact]
    public void Load_CompactIndicesUnknownSemanticKind_ReportsIL2008()
    {
        const string text = """
            [meta]
            version = "39"
            unity = []
            derived_from = "manual"
            source_note = "x"
            verified_by = []

            [header]
            entry = "offset_size_count"
            fields = ["typeDefinitions"]

            [compact_indices]
            NotARealSemanticKind = { count = "typeDefinitions" }
            """;

        var result = SchemaLoader.Load(text, "test.toml");

        Assert.True(result.Diagnostics.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Code == "IL2008");
    }

    [Fact]
    public void Load_CompactIndicesBothCountAndInferFrom_ReportsIL2008()
    {
        const string text = """
            [meta]
            version = "39"
            unity = []
            derived_from = "manual"
            source_note = "x"
            verified_by = []

            [header]
            entry = "offset_size_count"
            fields = ["typeDefinitions"]

            [struct.Foo]
            fields = [ { name = "typeIndex", type = "TypeIndex" } ]

            [compact_indices]
            TypeDefinitionIndex = { count = "typeDefinitions", infer_from = "Foo" }
            """;

        var result = SchemaLoader.Load(text, "test.toml");

        Assert.True(result.Diagnostics.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Code == "IL2008");
    }

    [Fact]
    public void Load_CompactIndicesNeitherCountNorInferFrom_ReportsIL2008()
    {
        const string text = """
            [meta]
            version = "39"
            unity = []
            derived_from = "manual"
            source_note = "x"
            verified_by = []

            [header]
            entry = "offset_size_count"
            fields = ["typeDefinitions"]

            [compact_indices]
            TypeDefinitionIndex = { unrelated_key = "oops" }
            """;

        var result = SchemaLoader.Load(text, "test.toml");

        Assert.True(result.Diagnostics.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Code == "IL2008");
    }

    [Fact]
    public void Load_CompactIndicesCountNamesUnknownSection_ReportsIL2008()
    {
        const string text = """
            [meta]
            version = "39"
            unity = []
            derived_from = "manual"
            source_note = "x"
            verified_by = []

            [header]
            entry = "offset_size_count"
            fields = ["typeDefinitions"]

            [compact_indices]
            TypeDefinitionIndex = { count = "notASection" }
            """;

        var result = SchemaLoader.Load(text, "test.toml");

        Assert.True(result.Diagnostics.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Code == "IL2008");
    }

    [Fact]
    public void Load_CompactIndicesInferFromNamesUnknownStruct_ReportsIL2008()
    {
        const string text = """
            [meta]
            version = "39"
            unity = []
            derived_from = "manual"
            source_note = "x"
            verified_by = []

            [header]
            entry = "offset_size_count"
            fields = ["typeDefinitions"]

            [compact_indices]
            TypeIndex = { infer_from = [ { struct = "NoSuchStruct", table = "typeDefinitions" } ] }
            """;

        var result = SchemaLoader.Load(text, "test.toml");

        Assert.True(result.Diagnostics.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Code == "IL2008");
    }

    [Fact]
    public void Load_CompactIndicesInferFromNamesUnknownTable_ReportsIL2008()
    {
        const string text = """
            [meta]
            version = "39"
            unity = []
            derived_from = "manual"
            source_note = "x"
            verified_by = []

            [header]
            entry = "offset_size_count"
            fields = ["typeDefinitions"]

            [struct.Foo]
            fields = [ { name = "typeIndex", type = "TypeIndex" } ]

            [compact_indices]
            TypeIndex = { infer_from = [ { struct = "Foo", table = "notASection" } ] }
            """;

        var result = SchemaLoader.Load(text, "test.toml");

        Assert.True(result.Diagnostics.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Code == "IL2008");
    }

    [Fact]
    public void Load_CompactIndicesInferFromNotAnArray_ReportsIL2008()
    {
        const string text = """
            [meta]
            version = "39"
            unity = []
            derived_from = "manual"
            source_note = "x"
            verified_by = []

            [header]
            entry = "offset_size_count"
            fields = ["typeDefinitions"]

            [compact_indices]
            TypeIndex = { infer_from = "Il2CppInterfaceOffsetPair" }
            """;

        var result = SchemaLoader.Load(text, "test.toml");

        Assert.True(result.Diagnostics.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Code == "IL2008");
    }

    [Fact]
    public void Load_CompactIndicesInferFromEntryMissingTableKey_ReportsIL2008()
    {
        const string text = """
            [meta]
            version = "39"
            unity = []
            derived_from = "manual"
            source_note = "x"
            verified_by = []

            [header]
            entry = "offset_size_count"
            fields = ["typeDefinitions"]

            [struct.Foo]
            fields = [ { name = "typeIndex", type = "TypeIndex" } ]

            [compact_indices]
            TypeIndex = { infer_from = [ { struct = "Foo" } ] }
            """;

        var result = SchemaLoader.Load(text, "test.toml");

        Assert.True(result.Diagnostics.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Code == "IL2008");
    }

    [Fact]
    public void Load_CompactIndicesNotATable_ReportsIL2008()
    {
        const string text = """
            compact_indices = "oops"

            [meta]
            version = "39"
            unity = []
            derived_from = "manual"
            source_note = "x"
            verified_by = []

            [header]
            entry = "offset_size_count"
            fields = ["typeDefinitions"]
            """;

        var result = SchemaLoader.Load(text, "test.toml");

        Assert.True(result.Diagnostics.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Code == "IL2008");
    }

    [Theory]
    [InlineData("[meta]\nversion = [1, 2\n")] // unterminated array -> syntax error
    [InlineData("this is not valid toml at all {{{\n")]
    public void Load_SyntaxError_ReportsIL2007WithLineNumber(string malformed)
    {
        var result = SchemaLoader.Load(malformed, "bad.toml");

        Assert.True(result.Diagnostics.HasErrors);
        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal("IL2007", diag.Code);
        Assert.NotNull(diag.Context);
        Assert.Matches(@"bad\.toml:\d+:\d+", diag.Context!);
    }

    [Fact]
    public void Load_UnknownTopLevelKey_ReportsIL2008()
    {
        const string text = """
            [meta]
            version = "39"
            unity = []
            derived_from = "manual"
            source_note = "x"
            verified_by = []

            [header]
            entry = "offset_size_count"
            fields = []

            [nonsense]
            whatever = 1
            """;

        var result = SchemaLoader.Load(text, "test.toml");

        Assert.True(result.Diagnostics.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Code == "IL2008");
    }

    [Fact]
    public void Load_UnknownKeyInMetaTable_ReportsIL2008()
    {
        const string text = """
            [meta]
            version = "39"
            unity = []
            derived_from = "manual"
            source_note = "x"
            verified_by = []
            surprise_key = "oops"

            [header]
            entry = "offset_size_count"
            fields = []
            """;

        var result = SchemaLoader.Load(text, "test.toml");

        Assert.True(result.Diagnostics.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Code == "IL2008");
    }

    [Fact]
    public void Load_MissingRequiredMetaKey_ReportsIL2008()
    {
        const string text = """
            [meta]
            version = "39"

            [header]
            entry = "offset_size_count"
            fields = []
            """;

        var result = SchemaLoader.Load(text, "test.toml");

        Assert.True(result.Diagnostics.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Code == "IL2008");
    }

    [Fact]
    public void Load_UnknownHeaderEntryShape_ReportsIL2008()
    {
        const string text = """
            [meta]
            version = "39"
            unity = []
            derived_from = "manual"
            source_note = "x"
            verified_by = []

            [header]
            entry = "something_else"
            fields = ["a"]
            """;

        var result = SchemaLoader.Load(text, "test.toml");

        Assert.True(result.Diagnostics.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Code == "IL2008");
    }

    [Fact]
    public void Load_UnknownFieldType_ReportsIL2009()
    {
        const string text = """
            [meta]
            version = "39"
            unity = []
            derived_from = "manual"
            source_note = "x"
            verified_by = []

            [header]
            entry = "offset_size_count"
            fields = ["a"]

            [struct.Foo]
            fields = [ { name = "bar", type = "NotAType" } ]
            """;

        var result = SchemaLoader.Load(text, "test.toml");

        Assert.True(result.Diagnostics.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Code == "IL2009");
    }

    [Fact]
    public void Load_UnknownKeyInStructFieldEntry_ReportsIL2008()
    {
        const string text = """
            [meta]
            version = "39"
            unity = []
            derived_from = "manual"
            source_note = "x"
            verified_by = []

            [header]
            entry = "offset_size_count"
            fields = ["a"]

            [struct.Foo]
            fields = [ { name = "bar", type = "i32", offset = 4 } ]
            """;

        var result = SchemaLoader.Load(text, "test.toml");

        Assert.True(result.Diagnostics.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Code == "IL2008");
    }

    [Theory]
    [InlineData("u8", FieldKind.U8)]
    [InlineData("i8", FieldKind.I8)]
    [InlineData("u16", FieldKind.U16)]
    [InlineData("i16", FieldKind.I16)]
    [InlineData("u32", FieldKind.U32)]
    [InlineData("i32", FieldKind.I32)]
    [InlineData("u64", FieldKind.U64)]
    [InlineData("i64", FieldKind.I64)]
    [InlineData("ptr", FieldKind.Ptr)]
    public void Load_RawPrimitiveTypes_ParseWithNoSemanticKind(string typeName, FieldKind expectedKind)
    {
        var text = $$"""
            [meta]
            version = "39"
            unity = []
            derived_from = "manual"
            source_note = "x"
            verified_by = []

            [header]
            entry = "offset_size_count"
            fields = ["a"]

            [struct.Foo]
            fields = [ { name = "bar", type = "{{typeName}}" } ]
            """;

        var result = SchemaLoader.Load(text, "test.toml");

        Assert.False(result.Diagnostics.HasErrors);
        var field = result.Unwrap().GetStruct("Foo").Fields[0];
        Assert.Equal(expectedKind, field.Kind);
        Assert.Equal(SemanticKind.None, field.Semantic);
    }
}
