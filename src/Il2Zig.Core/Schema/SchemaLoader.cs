using System.Collections.Immutable;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Metadata;
using Tomlyn.Model;
using Tomlyn.Parsing;
using Tomlyn.Syntax;

namespace Il2Zig.Core.Schema;

/// <summary>
/// Parses one <c>schemas/*.toml</c> file into a <see cref="VersionSchema"/> (doc 04 §2, M-1).
/// Never throws on malformed input — every failure becomes a <see cref="Diagnostic"/> with a line
/// number, because M-1's acceptance criterion is "rejects malformed with line numbers" (doc
/// 04 §9), and because an unrecognised key is how a wrong offset ships silently — it must be an
/// error, not something this loader ignores.
/// </summary>
/// <remarks>
/// <b>TOML library note:</b> uses Tomlyn 2.10.1's syntax API —
/// <see cref="SyntaxParser.Parse(string,string,bool)"/> for a <see cref="DocumentSyntax"/>, which
/// carries line/column-accurate diagnostics for syntax errors. This project's brief named
/// <c>Toml.Parse</c> → <c>DocumentSyntax</c>, <c>Toml.ToModel(doc)</c> → <c>TomlTable</c>, and said
/// to use only that syntax/model pairing, never the reflection-based <c>Toml.ToModel&lt;T&gt;()</c>
/// binder (<c>Directory.Build.props</c> sets <c>IsAotCompatible</c>). Neither the static
/// <c>Toml</c> facade nor a <c>DocumentSyntax → TomlTable</c> conversion exists in the pinned
/// 2.10.1 release — the only model-building entry point is
/// <c>Tomlyn.TomlSerializer.Deserialize&lt;T&gt;</c>, and unlike the older API that method is
/// itself blanket-annotated <c>[RequiresUnreferencedCode]</c>/<c>[RequiresDynamicCode]</c>
/// regardless of <c>T</c> (2.10.1 restructured Tomlyn around source-generated serialization; the
/// untyped-model path stopped being the reflection-free case it used to be). So this loader
/// preserves the brief's actual intent — parse for diagnostics, then get an untyped, AOT-safe
/// model — by building the <see cref="TomlTable"/> tree itself from the <see cref="DocumentSyntax"/>
/// (<see cref="TomlModelBuilder"/>), never calling <c>TomlSerializer.Deserialize</c> at all. This
/// substitution is noted in the M1 report as a decision the brief's API names didn't anticipate.
/// </remarks>
public static class SchemaLoader
{
    private static readonly string[] TopLevelKeys = ["meta", "features", "header", "struct", "compact_indices", "blobs"];
    private static readonly string[] MetaKeys = ["version", "unity", "derived_from", "source_note", "verified_by"];
    private static readonly string[] HeaderKeys = ["entry", "fields"];
    private static readonly string[] StructKeys = ["fields", "layout", "table"];
    private static readonly string[] StructFieldKeys = ["name", "type"];
    private static readonly string[] CompactIndexEntryKeys = ["count", "infer_from"];

    /// <summary>Parses <paramref name="tomlText"/> (from <paramref name="sourcePath"/>, used only
    /// in diagnostic messages) into a <see cref="VersionSchema"/>.</summary>
    public static Result<VersionSchema> Load(string tomlText, string sourcePath)
    {
        var bag = new DiagnosticBag();

        var syntax = SyntaxParser.Parse(tomlText, sourcePath);
        if (syntax.HasErrors)
        {
            foreach (var d in syntax.Diagnostics)
            {
                if (d.Kind != DiagnosticMessageKind.Error)
                {
                    continue;
                }

                // Tomlyn positions are 0-based in both line and column; normalise to 1-based/1-based
                // for a conventional "line:column" reading (doc 04 §9's "line numbers" criterion).
                bag.Add(
                    Severity.Error,
                    DiagnosticCodes.SchemaSyntaxError,
                    $"malformed schema TOML: {d.Message}",
                    context: $"{sourcePath}:{d.Span.Start.Line + 1}:{d.Span.Start.Column + 1}",
                    suggestion: "fix the TOML syntax at the indicated line/column.");
            }

            return Result.Failure<VersionSchema>(bag);
        }

        TomlTable root;
        try
        {
            root = TomlModelBuilder.Build(syntax);
        }
        catch (SchemaSyntaxException ex)
        {
            // Syntax already validated above; this is a shape TomlModelBuilder doesn't support
            // (e.g. a table-array or a float/date-time value — none of which the schema format
            // uses). No line/column is available for this path (doc 04 §9's "line numbers"
            // criterion covers the syntax-error path above; see the remarks on this type).
            bag.Add(
                Severity.Error,
                DiagnosticCodes.SchemaSyntaxError,
                $"malformed schema TOML: {ex.Message}",
                context: sourcePath,
                suggestion: "fix the TOML structure and retry.");
            return Result.Failure<VersionSchema>(bag);
        }

        RejectUnknownKeys(bag, root, TopLevelKeys, sourcePath, "top level");
        if (bag.HasErrors)
        {
            return Result.Failure<VersionSchema>(bag);
        }

        var meta = LoadMeta(bag, root, sourcePath);
        var features = LoadFeatures(root);
        var header = LoadHeader(bag, root, sourcePath);
        var structs = LoadStructs(bag, root, syntax, sourcePath);

        if (bag.HasErrors || meta is null || header is null)
        {
            return Result.Failure<VersionSchema>(bag);
        }

        ValidateStructTables(bag, syntax, sourcePath, header, structs);

        var compactIndices = LoadCompactIndices(bag, root, syntax, sourcePath, header, structs);
        var blobs = LoadBlobs(bag, root, syntax, sourcePath, header, structs);

        if (bag.HasErrors)
        {
            return Result.Failure<VersionSchema>(bag);
        }

        return Result.Success(new VersionSchema(meta, features, header, structs, compactIndices, blobs), bag);
    }

    /// <summary>
    /// Parses <c>[blobs]</c> (doc 04 §2.1), e.g. <c>strings = "strings"</c>: each key is a blob role
    /// the reader knows (<see cref="BlobSections.Roles"/>), each value the <c>[header].fields</c>
    /// section holding that blob. Absent entirely is not an error here; the reader reports a role it
    /// needs and can't find. An unknown role, a non-string value, a value that isn't a header
    /// section, or a section some <c>[struct.*].table</c> already claims (a section holds either
    /// records or a blob, not both) is <c>IL2008</c> with the key's <c>file:line:column</c>.
    /// </summary>
    private static BlobSections LoadBlobs(
        DiagnosticBag bag, TomlTable root, DocumentSyntax syntax, string sourcePath, HeaderSchema header,
        ImmutableDictionary<string, StructDef> structs)
    {
        if (!TryGetTable(bag, root, "blobs", sourcePath, required: false, out var blobsTable) || blobsTable is null)
        {
            return BlobSections.None;
        }

        string? strings = null;
        string? defaultValueData = null;
        foreach (var (role, value) in blobsTable)
        {
            var context = KeyContext(syntax, sourcePath, "blobs", role);
            if (!BlobSections.Roles.Contains(role, StringComparer.Ordinal))
            {
                bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                    $"""[blobs] has an unrecognised key "{role}".""",
                    context: context,
                    suggestion: $"remove it, or fix the typo. Recognised keys here: {string.Join(", ", BlobSections.Roles)}.");
                continue;
            }

            if (value is not string section)
            {
                bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                    $"[blobs].{role} must be a string naming a [header].fields section.", context: context);
                continue;
            }

            if (!header.Fields.Contains(section, StringComparer.Ordinal))
            {
                bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                    $"""[blobs].{role} = "{section}" does not name a section in [header].fields.""",
                    context: context,
                    suggestion: $"known sections: {string.Join(", ", header.Fields)}.");
                continue;
            }

            if (structs.Values.FirstOrDefault(s => s.Table == section) is { } owner)
            {
                bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                    $"""[blobs].{role} = "{section}" is already the table of [struct.{owner.Name}]; a header section holds either struct records or a blob, not both.""",
                    context: context);
                continue;
            }

            if (role == "strings")
            {
                strings = section;
            }
            else if (role == "defaultValueData")
            {
                defaultValueData = section;
            }
        }

        return new BlobSections(strings, defaultValueData);
    }

    /// <summary>
    /// Parses <c>[compact_indices]</c> (ADR-0008), e.g.:
    /// <code>
    /// [compact_indices]
    /// TypeDefinitionIndex = { count = "typeDefinitions" }
    /// TypeIndex = { infer_from = [
    ///   { struct = "Il2CppInterfaceOffsetPair", table = "interfaceOffsets" },
    ///   { struct = "Il2CppFieldRef", table = "fieldRefs" },
    /// ] }
    /// </code>
    /// Absent entirely for a schema that doesn't opt in (every schema before v38) — returns an
    /// empty dictionary in that case, never an error. Every shape problem (unknown semantic-kind
    /// key, a value that isn't exactly one of <c>count</c>/<c>infer_from</c>, a <c>count</c> that
    /// doesn't name a declared <c>[header].fields</c> section, an <c>infer_from</c> candidate whose
    /// <c>struct</c> isn't a declared <c>[struct.*]</c> or whose <c>table</c> isn't a declared
    /// <c>[header].fields</c> section) is <c>IL2008</c>, matching every other schema-shape error in
    /// this loader. Each candidate names its own table explicitly — an earlier draft of this loader
    /// hardcoded the struct-to-table pairing in C# (the ADR's own TOML syntax named only the
    /// struct); that was schema-version debt this shape removes. When the candidate's struct also
    /// declares its own <c>[struct.*].table</c> (doc 04 §2.1), the two must agree (<c>IL2008</c>).
    /// </summary>
    private static ImmutableDictionary<SemanticKind, CompactIndexSpec> LoadCompactIndices(
        DiagnosticBag bag, TomlTable root, DocumentSyntax syntax, string sourcePath, HeaderSchema header,
        ImmutableDictionary<string, StructDef> structs)
    {
        var builder = ImmutableDictionary.CreateBuilder<SemanticKind, CompactIndexSpec>();
        if (!root.TryGetValue("compact_indices", out var value))
        {
            return builder.ToImmutable();
        }

        if (value is not TomlTable table)
        {
            bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema, "[compact_indices] must be a table.", context: sourcePath);
            return builder.ToImmutable();
        }

        foreach (var (kindName, specValue) in table)
        {
            if (!FieldTypeVocabulary.TryParseSemanticKindName(kindName, out var semantic))
            {
                bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                    $"""[compact_indices].{kindName}: "{kindName}" is not a recognised semantic index type.""",
                    context: sourcePath,
                    suggestion: "use one of the semantic index aliases from doc 04 §2.3 (e.g. TypeIndex, TypeDefinitionIndex, GenericContainerIndex, ParameterIndex).");
                continue;
            }

            if (specValue is not TomlTable specTable)
            {
                bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                    $"""[compact_indices].{kindName} must be a table (count = "..." or infer_from = "...").""",
                    context: sourcePath);
                continue;
            }

            RejectUnknownKeys(bag, specTable, CompactIndexEntryKeys, sourcePath, $"[compact_indices].{kindName}");

            var hasCount = specTable.TryGetValue("count", out var countValue);
            var hasInferFrom = specTable.TryGetValue("infer_from", out var inferFromValue);

            if (hasCount == hasInferFrom)
            {
                bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                    $"""[compact_indices].{kindName} must have exactly one of "count" or "infer_from".""",
                    context: sourcePath);
                continue;
            }

            if (hasCount)
            {
                if (countValue is not string section)
                {
                    bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                        $"[compact_indices].{kindName}.count must be a string.", context: sourcePath);
                    continue;
                }

                if (!header.Fields.Contains(section, StringComparer.Ordinal))
                {
                    bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                        $"""[compact_indices].{kindName}.count = "{section}" does not name a section in [header].fields.""",
                        context: sourcePath,
                        suggestion: $"known sections: {string.Join(", ", header.Fields)}.");
                    continue;
                }

                builder[semantic] = new CompactIndexSpec.Count(section);
                continue;
            }

            if (inferFromValue is not TomlArray arr)
            {
                bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                    $"[compact_indices].{kindName}.infer_from must be an array of "
                        + """{ struct = "...", table = "..." } entries.""",
                    context: sourcePath);
                continue;
            }

            var candidates = ImmutableArray.CreateBuilder<InferFromCandidate>(arr.Count);
            var ok = true;
            foreach (var item in arr)
            {
                if (item is not TomlTable candidateTable)
                {
                    bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                        $"""[compact_indices].{kindName}.infer_from entries must be tables (struct = "...", table = "...").""",
                        context: sourcePath);
                    ok = false;
                    continue;
                }

                RejectUnknownKeys(bag, candidateTable, ["struct", "table"], sourcePath, $"[compact_indices].{kindName}.infer_from entry");

                var structName = GetRequiredString(bag, candidateTable, "struct", $"[compact_indices].{kindName}.infer_from entry", sourcePath);
                var tableName = GetRequiredString(bag, candidateTable, "table", $"[compact_indices].{kindName}.infer_from entry", sourcePath);
                if (structName is null || tableName is null)
                {
                    ok = false;
                    continue;
                }

                if (!structs.ContainsKey(structName))
                {
                    bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                        $"""[compact_indices].{kindName}.infer_from names struct "{structName}", which has no [struct.{structName}] block.""",
                        context: sourcePath);
                    ok = false;
                    continue;
                }

                if (!header.Fields.Contains(tableName, StringComparer.Ordinal))
                {
                    bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                        $"""[compact_indices].{kindName}.infer_from names table "{tableName}", which is not a section in [header].fields.""",
                        context: sourcePath,
                        suggestion: $"known sections: {string.Join(", ", header.Fields)}.");
                    ok = false;
                    continue;
                }

                // The candidate names its table explicitly (ADR-0008's shape), and the struct may
                // also declare one (doc 04 §2.1). Two sources for one fact must agree, or the
                // stride this solves from is not the stride the struct is read with.
                if (structs[structName].Table is { } declaredTable && declaredTable != tableName)
                {
                    bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                        $"""[compact_indices].{kindName}.infer_from pairs struct "{structName}" with table "{tableName}", but [struct.{structName}].table = "{declaredTable}".""",
                        context: KeyContext(syntax, sourcePath, "struct", structName, "table"),
                        suggestion: "make the two agree — they name the same header section.");
                    ok = false;
                    continue;
                }

                candidates.Add(new InferFromCandidate(structName, tableName));
            }

            if (!ok)
            {
                continue;
            }

            if (candidates.Count == 0)
            {
                bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                    $"[compact_indices].{kindName}.infer_from must name at least one struct/table candidate.", context: sourcePath);
                continue;
            }

            builder[semantic] = new CompactIndexSpec.InferFrom(candidates.ToImmutable());
        }

        return builder.ToImmutable();
    }

    private static SchemaMeta? LoadMeta(DiagnosticBag bag, TomlTable root, string sourcePath)
    {
        if (!TryGetTable(bag, root, "meta", sourcePath, required: true, out var meta) || meta is null)
        {
            return null;
        }

        RejectUnknownKeys(bag, meta, MetaKeys, sourcePath, "[meta]");

        var version = GetRequiredString(bag, meta, "version", "[meta]", sourcePath);
        var unity = GetStringArray(bag, meta, "unity", "[meta]", sourcePath, required: false, ok: out _);
        var derivedFrom = GetRequiredString(bag, meta, "derived_from", "[meta]", sourcePath);
        var sourceNote = GetRequiredString(bag, meta, "source_note", "[meta]", sourcePath);
        var verifiedBy = GetStringArray(bag, meta, "verified_by", "[meta]", sourcePath, required: false, ok: out _);

        if (version is null || derivedFrom is null || sourceNote is null)
        {
            return null;
        }

        return new SchemaMeta(version, unity, derivedFrom, sourceNote, verifiedBy);
    }

    private static FeatureSet LoadFeatures(TomlTable root)
    {
        // [features] keys are open-ended by design (doc 04 §2.1, ADR-0002) — a schema is free to
        // name whatever predicates its version needs, so no unknown-key check applies here. Only
        // [meta]/[header]/struct-field shapes are fixed.
        var builder = ImmutableDictionary.CreateBuilder<string, object>();
        if (root.TryGetValue("features", out var value) && value is TomlTable features)
        {
            foreach (var (key, v) in features)
            {
                if (v is bool or string)
                {
                    builder[key] = v;
                }
            }
        }

        return new FeatureSet(builder.ToImmutable());
    }

    private static HeaderSchema? LoadHeader(DiagnosticBag bag, TomlTable root, string sourcePath)
    {
        if (!TryGetTable(bag, root, "header", sourcePath, required: true, out var header) || header is null)
        {
            return null;
        }

        RejectUnknownKeys(bag, header, HeaderKeys, sourcePath, "[header]");

        var entryStr = GetRequiredString(bag, header, "entry", "[header]", sourcePath);
        var fields = GetStringArray(bag, header, "fields", "[header]", sourcePath, required: true, ok: out var fieldsOk);

        HeaderEntryShape? shape = entryStr switch
        {
            "offset_size" => HeaderEntryShape.OffsetSize,
            "offset_size_count" => HeaderEntryShape.OffsetSizeCount,
            _ => null,
        };

        if (entryStr is not null && shape is null)
        {
            bag.Add(
                Severity.Error,
                DiagnosticCodes.MalformedSchema,
                $"""[header] entry = "{entryStr}" is not a recognised header entry shape.""",
                context: sourcePath,
                suggestion: """use "offset_size" (v31 and earlier) or "offset_size_count" (v39+, ADR-0007).""");
        }

        if (shape is null || !fieldsOk)
        {
            return null;
        }

        return new HeaderSchema(shape.Value, fields);
    }

    private static ImmutableDictionary<string, StructDef> LoadStructs(DiagnosticBag bag, TomlTable root, DocumentSyntax syntax, string sourcePath)
    {
        var builder = ImmutableDictionary.CreateBuilder<string, StructDef>();
        if (!root.TryGetValue("struct", out var value))
        {
            return builder.ToImmutable();
        }

        if (value is not TomlTable structTable)
        {
            bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema, "[struct] must be a table of struct definitions.", context: sourcePath);
            return builder.ToImmutable();
        }

        foreach (var (structName, structValue) in structTable)
        {
            if (structValue is not TomlTable structDefTable)
            {
                bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                    $"[struct.{structName}] must be a table.", context: sourcePath);
                continue;
            }

            RejectUnknownKeys(bag, structDefTable, StructKeys, sourcePath, $"[struct.{structName}]");

            var layout = StructLayout.Packed;
            if (structDefTable.TryGetValue("layout", out var layoutValue))
            {
                if (layoutValue is not string layoutStr || layoutStr != "native")
                {
                    bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                        $"""[struct.{structName}].layout = "{layoutValue}" is not a recognised layout.""",
                        context: sourcePath,
                        suggestion: """omit "layout" for the metadata-side default (packed, no padding), or use "native" for a binary-side C struct (MSVC x64 natural alignment, doc 04 §2.1).""");
                }
                else
                {
                    layout = StructLayout.Native;
                }
            }

            string? table = null;
            if (structDefTable.TryGetValue("table", out var tableValue))
            {
                if (tableValue is not string tableStr)
                {
                    bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                        $"[struct.{structName}].table must be a string naming a [header].fields section.",
                        context: KeyContext(syntax, sourcePath, "struct", structName, "table"));
                }
                else if (layout == StructLayout.Native)
                {
                    bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                        $"""[struct.{structName}] has layout = "native" and table = "{tableStr}"; a binary-side struct is not read from a metadata header section.""",
                        context: KeyContext(syntax, sourcePath, "struct", structName, "table"),
                        suggestion: """remove "table" (binary-side structs are located by registration discovery, doc 05), or remove layout = "native" if this is really a metadata-side struct.""");
                }
                else
                {
                    table = tableStr;
                }
            }

            if (!structDefTable.TryGetValue("fields", out var fieldsValue) || fieldsValue is not TomlArray fieldsArray)
            {
                bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                    $"[struct.{structName}] is missing a 'fields' array.", context: sourcePath,
                    suggestion: "add fields = [ { name = \"...\", type = \"...\" }, ... ].");
                continue;
            }

            var fields = ImmutableArray.CreateBuilder<FieldDef>();
            foreach (var item in fieldsArray)
            {
                if (item is not TomlTable fieldTable)
                {
                    bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                        $"[struct.{structName}] has a field entry that is not a table.", context: sourcePath);
                    continue;
                }

                RejectUnknownKeys(bag, fieldTable, StructFieldKeys, sourcePath, $"[struct.{structName}] field");

                var name = GetRequiredString(bag, fieldTable, "name", $"[struct.{structName}] field", sourcePath);
                var typeStr = GetRequiredString(bag, fieldTable, "type", $"[struct.{structName}] field", sourcePath);
                if (name is null || typeStr is null)
                {
                    continue;
                }

                if (!FieldTypeVocabulary.TryParse(typeStr, out var kind, out var semantic, out var error))
                {
                    bag.Add(Severity.Error, DiagnosticCodes.UnknownFieldType,
                        $"""[struct.{structName}].{name}: unrecognised field type "{typeStr}" ({error}).""",
                        context: sourcePath,
                        suggestion: "see doc 04 §2.3 for the type vocabulary (primitives, semantic index "
                            + "aliases, and an optional \":<width>\" override for a narrower on-disk index).");
                    continue;
                }

                fields.Add(new FieldDef(name, kind, semantic));
            }

            builder[structName] = new StructDef(structName, fields.ToImmutable(), layout, table);
        }

        return builder.ToImmutable();
    }

    /// <summary>
    /// Checks every <c>[struct.*].table</c> against the header (doc 04 §2.1): it must name a
    /// <c>[header].fields</c> section, and no two structs may claim the same section (a section holds
    /// records of exactly one struct). Both are <c>IL2008</c> with the <c>table</c> key's line, so a
    /// typo'd or stale section name — the likeliest mistake when porting a schema to a Unity version
    /// that renamed sections — points straight at the line to fix.
    /// </summary>
    private static void ValidateStructTables(
        DiagnosticBag bag, DocumentSyntax syntax, string sourcePath, HeaderSchema header, ImmutableDictionary<string, StructDef> structs)
    {
        var claimedBy = new Dictionary<string, string>(StringComparer.Ordinal);

        // Ordered so a duplicate claim always reports the same (second-by-name) struct.
        foreach (var def in structs.Values.OrderBy(s => s.Name, StringComparer.Ordinal))
        {
            if (def.Table is not { } table)
            {
                continue;
            }

            if (!header.Fields.Contains(table, StringComparer.Ordinal))
            {
                bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                    $"""[struct.{def.Name}].table = "{table}" does not name a section in [header].fields.""",
                    context: KeyContext(syntax, sourcePath, "struct", def.Name, "table"),
                    suggestion: $"known sections: {string.Join(", ", header.Fields)}.");
                continue;
            }

            if (claimedBy.TryGetValue(table, out var other))
            {
                bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                    $"""[struct.{def.Name}].table = "{table}" is already the table of [struct.{other}]; a header section holds records of exactly one struct.""",
                    context: KeyContext(syntax, sourcePath, "struct", def.Name, "table"));
                continue;
            }

            claimedBy[table] = def.Name;
        }
    }

    /// <summary>A diagnostic context of <c>path:line:column</c> for the key at
    /// <paramref name="keyPath"/> when the source spells it somewhere
    /// <see cref="TomlModelBuilder.FindKeyPosition"/> can find, else the bare source path.</summary>
    private static string KeyContext(DocumentSyntax syntax, string sourcePath, params string[] keyPath) =>
        TomlModelBuilder.FindKeyPosition(syntax, keyPath) is { } pos ? $"{sourcePath}:{pos.Line}:{pos.Column}" : sourcePath;

    private static bool TryGetTable(DiagnosticBag bag, TomlTable parent, string key, string sourcePath, bool required, out TomlTable? table)
    {
        if (!parent.TryGetValue(key, out var value))
        {
            table = null;
            if (required)
            {
                bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema, $"schema is missing a required [{key}] section.", context: sourcePath);
            }

            return !required;
        }

        if (value is not TomlTable t)
        {
            bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema, $"[{key}] must be a table.", context: sourcePath);
            table = null;
            return false;
        }

        table = t;
        return true;
    }

    private static void RejectUnknownKeys(DiagnosticBag bag, TomlTable table, IReadOnlyCollection<string> known, string sourcePath, string where)
    {
        foreach (var key in table.Keys)
        {
            if (!known.Contains(key))
            {
                bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                    $"""{where} has an unrecognised key "{key}".""",
                    context: sourcePath,
                    suggestion: $"remove it, or fix the typo. Recognised keys here: {string.Join(", ", known)}.");
            }
        }
    }

    private static string? GetRequiredString(DiagnosticBag bag, TomlTable table, string key, string where, string sourcePath)
    {
        if (!table.TryGetValue(key, out var value))
        {
            bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema, $"{where} is missing required key \"{key}\".", context: sourcePath);
            return null;
        }

        if (value is not string s)
        {
            bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema, $"{where}.{key} must be a string.", context: sourcePath);
            return null;
        }

        return s;
    }

    private static ImmutableArray<string> GetStringArray(
        DiagnosticBag bag, TomlTable table, string key, string where, string sourcePath, bool required, out bool ok)
    {
        if (!table.TryGetValue(key, out var value))
        {
            ok = !required;
            if (required)
            {
                bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema, $"{where} is missing required key \"{key}\".", context: sourcePath);
            }

            return [];
        }

        if (value is not TomlArray array)
        {
            bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema, $"{where}.{key} must be an array of strings.", context: sourcePath);
            ok = false;
            return [];
        }

        var result = ImmutableArray.CreateBuilder<string>(array.Count);
        ok = true;
        foreach (var item in array)
        {
            if (item is string s)
            {
                result.Add(s);
            }
            else
            {
                bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema, $"{where}.{key} must contain only strings.", context: sourcePath);
                ok = false;
            }
        }

        return result.ToImmutable();
    }
}

/// <summary>
/// Parses the doc 04 §2.3 field-type vocabulary, extended with an explicit-width override for
/// semantic index aliases (see the remarks below) — used only by <see cref="SchemaLoader"/>.
/// </summary>
/// <remarks>
/// Doc 04 §2.3 states semantic aliases (<c>TypeIndex</c>, <c>MethodIndex</c>, ...) are always
/// <c>i32</c>. That is true through v31. It stops being true at v39: the vendor header's own
/// comment (<c>GlobalMetadataFileInternals.h</c>) says index width is chosen per file, "the
/// smallest possible representation... to minimize the size of the serialized metadata", and the
/// real v39 game file measurably does this — e.g. <c>Il2CppTypeDefinition.genericContainerIndex</c>
/// is serialized as <c>i16</c>, confirmed both by the ADR-0007 <c>size / count</c> oracle (exactly
/// 82 bytes/record) and independently by <c>Il2Zig.Fixtures.Layout.MetadataStructs</c>' byte-level
/// evidence. ADR-0002 forbids version-range branching in code, not extending the schema's own type
/// vocabulary to say what a given version's file actually contains — so this adds one optional
/// <c>":&lt;width&gt;"</c> suffix to a semantic type name (e.g. <c>"GenericContainerIndex:i16"</c>,
/// <c>"TypeDefinitionIndex:u16"</c> for <c>Il2CppMethodDefinition.declaringType</c>) rather than
/// silently widening every record read. This is a decision the docs did not make explicitly; it is
/// flagged here, in the schema (<c>schemas/v39.toml</c>), and in the M1 report.
/// </remarks>
internal static class FieldTypeVocabulary
{
    private static readonly Dictionary<string, FieldKind> RawKinds = new(StringComparer.Ordinal)
    {
        ["u8"] = FieldKind.U8,
        ["i8"] = FieldKind.I8,
        ["u16"] = FieldKind.U16,
        ["i16"] = FieldKind.I16,
        ["u32"] = FieldKind.U32,
        ["i32"] = FieldKind.I32,
        ["u64"] = FieldKind.U64,
        ["i64"] = FieldKind.I64,
        ["ptr"] = FieldKind.Ptr,
    };

    private static readonly Dictionary<string, (SemanticKind Semantic, FieldKind DefaultKind)> SemanticTypes = new(StringComparer.Ordinal)
    {
        ["StringIndex"] = (SemanticKind.StringIndex, FieldKind.I32),
        ["TypeIndex"] = (SemanticKind.TypeIndex, FieldKind.I32),
        ["TypeDefinitionIndex"] = (SemanticKind.TypeDefinitionIndex, FieldKind.I32),
        ["FieldIndex"] = (SemanticKind.FieldIndex, FieldKind.I32),
        ["MethodIndex"] = (SemanticKind.MethodIndex, FieldKind.I32),
        ["ParameterIndex"] = (SemanticKind.ParameterIndex, FieldKind.I32),
        ["EventIndex"] = (SemanticKind.EventIndex, FieldKind.I32),
        ["PropertyIndex"] = (SemanticKind.PropertyIndex, FieldKind.I32),
        ["NestedTypeIndex"] = (SemanticKind.NestedTypeIndex, FieldKind.I32),
        ["InterfacesIndex"] = (SemanticKind.InterfacesIndex, FieldKind.I32),
        ["VTableIndex"] = (SemanticKind.VTableIndex, FieldKind.I32),
        ["GenericContainerIndex"] = (SemanticKind.GenericContainerIndex, FieldKind.I32),
        ["ImageIndex"] = (SemanticKind.ImageIndex, FieldKind.I32),
        ["AssemblyIndex"] = (SemanticKind.AssemblyIndex, FieldKind.I32),
        ["Token"] = (SemanticKind.Token, FieldKind.U32),
    };

    /// <summary>
    /// Resolves a bare semantic-type name (e.g. <c>"TypeDefinitionIndex"</c>) to its
    /// <see cref="SemanticKind"/> — used by <see cref="SchemaLoader"/>'s <c>[compact_indices]</c>
    /// parsing (ADR-0008), which keys entries by semantic kind name, not by a field's <c>type</c>
    /// string. Does not accept raw primitive names (<c>"u8"</c>, ...) or the <c>":&lt;width&gt;"</c>
    /// suffix — <c>[compact_indices]</c> keys are always a bare semantic name.
    /// </summary>
    public static bool TryParseSemanticKindName(string name, out SemanticKind kind)
    {
        if (SemanticTypes.TryGetValue(name, out var entry))
        {
            kind = entry.Semantic;
            return true;
        }

        kind = default;
        return false;
    }

    public static bool TryParse(string raw, out FieldKind kind, out SemanticKind semantic, out string error)
    {
        var colon = raw.IndexOf(':', StringComparison.Ordinal);
        var baseName = colon < 0 ? raw : raw[..colon];

        if (colon < 0)
        {
            if (RawKinds.TryGetValue(baseName, out var rawKind))
            {
                kind = rawKind;
                semantic = SemanticKind.None;
                error = "";
                return true;
            }

            if (SemanticTypes.TryGetValue(baseName, out var semanticType))
            {
                kind = semanticType.DefaultKind;
                semantic = semanticType.Semantic;
                error = "";
                return true;
            }

            kind = default;
            semantic = default;
            error = $"unknown base type \"{baseName}\"";
            return false;
        }

        // "<SemanticName>:<width>" — an explicit narrower/wider on-disk width for a semantic alias.
        var widthName = raw[(colon + 1)..];
        if (!SemanticTypes.TryGetValue(baseName, out var semanticOverride))
        {
            kind = default;
            semantic = default;
            error = $"width override ':{widthName}' used on non-semantic or unknown type '{baseName}'";
            return false;
        }

        if (!RawKinds.TryGetValue(widthName, out var widthKind))
        {
            kind = default;
            semantic = default;
            error = $"unknown width override \"{widthName}\"";
            return false;
        }

        kind = widthKind;
        semantic = semanticOverride.Semantic;
        error = "";
        return true;
    }
}
