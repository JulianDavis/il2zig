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
    public void Load_RealV39Schema_PairsEachMetadataStructWithItsHeaderSection()
    {
        // doc 04 §2.1: the struct <-> header-section pairing is schema data ([struct.*].table),
        // not a naming rule — note methods/fields/images are not "<struct>Definitions".
        var path = Path.Combine(TestPaths.SchemasDirectory, "v39.toml");
        var schema = SchemaLoader.Load(File.ReadAllText(path), path).Unwrap();

        Assert.Equal("typeDefinitions", schema.GetStruct("Il2CppTypeDefinition").Table);
        Assert.Equal("methods", schema.GetStruct("Il2CppMethodDefinition").Table);
        Assert.Equal("fields", schema.GetStruct("Il2CppFieldDefinition").Table);
        Assert.Equal("parameters", schema.GetStruct("Il2CppParameterDefinition").Table);
        Assert.Equal("images", schema.GetStruct("Il2CppImageDefinition").Table);
        Assert.Equal("assemblies", schema.GetStruct("Il2CppAssemblyDefinition").Table);
        Assert.Equal("interfaceOffsets", schema.GetStruct("Il2CppInterfaceOffsetPair").Table);
        Assert.Equal("fieldRefs", schema.GetStruct("Il2CppFieldRef").Table);

        // Binary-side structs are never read from a header section.
        Assert.All(
            schema.Structs.Values.Where(s => s.Layout == StructLayout.Native),
            s => Assert.Null(s.Table));
    }

    private const string TableTestPrefix = """
        [meta]
        version = "39"
        unity = []
        derived_from = "manual"
        source_note = "x"
        verified_by = []

        [header]
        entry = "offset_size_count"
        fields = ["typeDefinitions", "methods", "interfaceOffsets"]

        """;

    private static int LineOf(string text, string needle) =>
        Array.FindIndex(text.Split('\n'), l => l.Contains(needle, StringComparison.Ordinal)) + 1;

    [Fact]
    public void Load_StructTableNamesUnknownSection_ReportsIL2008WithLineNumber()
    {
        // The likeliest porting mistake: a section renamed between Unity versions (v31 "string" vs
        // v39 "strings"), or a typo. The diagnostic must point at the exact line to fix.
        const string text = TableTestPrefix + """
            [struct.Il2CppTypeDefinition]
            table = "typeDefinitions"
            fields = [ { name = "nameIndex", type = "StringIndex" } ]

            [struct.Il2CppMethodDefinition]
            table = "methodDefinitions"
            fields = [ { name = "nameIndex", type = "StringIndex" } ]
            """;

        var result = SchemaLoader.Load(text, "test.toml");

        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal("IL2008", diag.Code);
        Assert.Contains("methodDefinitions", diag.Message, StringComparison.Ordinal);
        Assert.Contains("Il2CppMethodDefinition", diag.Message, StringComparison.Ordinal);
        Assert.Equal($"test.toml:{LineOf(text, "methodDefinitions")}:1", diag.Context);
        Assert.Contains("typeDefinitions, methods, interfaceOffsets", diag.Suggestion!, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_StructTableWrittenAsDottedKey_StillReportsItsLineNumber()
    {
        const string text = TableTestPrefix + """
            [struct]
            Il2CppMethodDefinition.fields = [ { name = "nameIndex", type = "StringIndex" } ]
            Il2CppMethodDefinition.table = "nope"
            """;

        var result = SchemaLoader.Load(text, "test.toml");

        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal("IL2008", diag.Code);
        Assert.Equal($"test.toml:{LineOf(text, "\"nope\"")}:1", diag.Context);
    }

    [Fact]
    public void Load_StructTableNotAString_ReportsIL2008WithLineNumber()
    {
        const string text = TableTestPrefix + """
            [struct.Il2CppMethodDefinition]
            table = 3
            fields = [ { name = "nameIndex", type = "StringIndex" } ]
            """;

        var result = SchemaLoader.Load(text, "test.toml");

        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal("IL2008", diag.Code);
        Assert.Equal($"test.toml:{LineOf(text, "table = 3")}:1", diag.Context);
    }

    [Fact]
    public void Load_NativeStructWithTable_ReportsIL2008()
    {
        const string text = TableTestPrefix + """
            [struct.Il2CppCodeRegistration]
            layout = "native"
            table = "methods"
            fields = [ { name = "codeGenModules", type = "ptr" } ]
            """;

        var result = SchemaLoader.Load(text, "test.toml");

        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal("IL2008", diag.Code);
        Assert.Contains("native", diag.Message, StringComparison.Ordinal);
        Assert.Equal($"test.toml:{LineOf(text, "table = \"methods\"")}:1", diag.Context);
    }

    [Fact]
    public void Load_TwoStructsClaimTheSameTable_ReportsIL2008()
    {
        const string text = TableTestPrefix + """
            [struct.Il2CppMethodDefinition]
            table = "methods"
            fields = [ { name = "nameIndex", type = "StringIndex" } ]

            [struct.Il2CppTypeDefinition]
            table = "methods"
            fields = [ { name = "nameIndex", type = "StringIndex" } ]
            """;

        var result = SchemaLoader.Load(text, "test.toml");

        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal("IL2008", diag.Code);
        Assert.Contains("Il2CppMethodDefinition", diag.Message, StringComparison.Ordinal);
        Assert.Contains("Il2CppTypeDefinition", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_InferFromTableDisagreesWithStructTable_ReportsIL2008()
    {
        // ADR-0008's infer_from entries name their table explicitly; when the struct also declares
        // one, the two must agree or the width would be solved from a different stride than the
        // struct is read with.
        const string text = TableTestPrefix + """
            [struct.Il2CppInterfaceOffsetPair]
            table = "interfaceOffsets"
            fields = [
              { name = "interfaceTypeIndex", type = "TypeIndex" },
              { name = "offset", type = "i32" },
            ]

            [compact_indices]
            TypeIndex = { infer_from = [ { struct = "Il2CppInterfaceOffsetPair", table = "methods" } ] }
            """;

        var result = SchemaLoader.Load(text, "test.toml");

        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal("IL2008", diag.Code);
        Assert.Contains("interfaceOffsets", diag.Message, StringComparison.Ordinal);
        Assert.Contains("methods", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_RealV39Schema_NamesTheStringBlobSection()
    {
        var schema = SchemaLoader.Load(File.ReadAllText(Path.Combine(TestPaths.SchemasDirectory, "v39.toml")), "v39.toml").Unwrap();

        Assert.Equal("strings", schema.Blobs.Strings);
    }

    [Fact]
    public void Load_BlobsStringsNamesUnknownSection_ReportsIL2008WithLineNumber()
    {
        // The v31 name in a v39 schema: exactly the stale-rename mistake the key exists to surface.
        const string text = TableTestPrefix + """
            [blobs]
            strings = "string"
            """;

        var result = SchemaLoader.Load(text, "test.toml");

        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal("IL2008", diag.Code);
        Assert.Contains("[blobs].strings", diag.Message, StringComparison.Ordinal);
        Assert.Contains("\"string\"", diag.Message, StringComparison.Ordinal);
        Assert.Equal($"test.toml:{LineOf(text, "strings = \"string\"")}:1", diag.Context);
        Assert.Contains("typeDefinitions, methods, interfaceOffsets", diag.Suggestion!, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_BlobsUnknownRole_ReportsIL2008WithLineNumber()
    {
        const string text = TableTestPrefix + """
            [blobs]
            string = "methods"
            """;

        var result = SchemaLoader.Load(text, "test.toml");

        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal("IL2008", diag.Code);
        Assert.Contains("\"string\"", diag.Message, StringComparison.Ordinal);
        Assert.Equal($"test.toml:{LineOf(text, "string = \"methods\"")}:1", diag.Context);
    }

    [Fact]
    public void Load_BlobsStringsNotAString_ReportsIL2008WithLineNumber()
    {
        const string text = TableTestPrefix + """
            [blobs]
            strings = 3
            """;

        var result = SchemaLoader.Load(text, "test.toml");

        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal("IL2008", diag.Code);
        Assert.Equal($"test.toml:{LineOf(text, "strings = 3")}:1", diag.Context);
    }

    [Fact]
    public void Load_BlobsStringsClaimsAStructTable_ReportsIL2008()
    {
        const string text = TableTestPrefix + """
            [struct.Il2CppMethodDefinition]
            table = "methods"
            fields = [ { name = "nameIndex", type = "StringIndex" } ]

            [blobs]
            strings = "methods"
            """;

        var result = SchemaLoader.Load(text, "test.toml");

        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal("IL2008", diag.Code);
        Assert.Contains("Il2CppMethodDefinition", diag.Message, StringComparison.Ordinal);
        Assert.Equal($"test.toml:{LineOf(text, "strings = \"methods\"")}:1", diag.Context);
    }

    [Fact]
    public void Load_SchemaWithoutBlobsTable_LoadsWithNoStringBlobSection()
    {
        // Absent [blobs] is a read-time IL2008 (the reader needs the string blob), not a load error.
        var result = SchemaLoader.Load(ValidSchema, "test.toml");

        Assert.False(result.Diagnostics.HasErrors);
        Assert.Null(result.Unwrap().Blobs.Strings);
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
    public void Load_SyntaxError_ReportsTheExactOneBasedLine()
    {
        var result = SchemaLoader.Load("[meta]\nversion = \"39\"\nunity = = 1\n", "bad.toml");

        // Tomlyn's positions are 0-based; this pins the conversion (it was once reported as line 2).
        Assert.NotEmpty(result.Diagnostics);
        Assert.All(result.Diagnostics, d =>
        {
            Assert.Equal("IL2007", d.Code);
            Assert.StartsWith("bad.toml:3:", d.Context!, StringComparison.Ordinal);
        });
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
