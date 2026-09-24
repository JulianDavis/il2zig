namespace Il2Zig.Core.Metadata;

/// <summary>
/// Every diagnostic code this milestone (M1 — the metadata reader and its schema loader) can
/// produce. Doc 10 §6 reserves <c>IL2001</c>–<c>IL2099</c> for metadata reading; every constant
/// below appears at exactly one <c>DiagnosticBag.Add</c> call site in the codebase, and this class
/// exists so that invariant is easy to audit in one place.
/// </summary>
/// <remarks>
/// Codes <c>IL2001</c>–<c>IL2003</c>, <c>IL2010</c>, <c>IL2012</c>–<c>IL2019</c> are exactly the
/// codes doc 04 §6's table assigns; their numbering is not renumbered here (doc 10 §6: "never
/// renumber a code that has shipped" — and these are the ones the design already committed to).
/// The rest (<c>IL2004</c>, <c>IL2006</c>–<c>IL2009</c>, <c>IL2011</c>) fill gaps the doc's table
/// left unnumbered for needs doc 04 itself calls out but doesn't assign a code to: an unsupported
/// metadata version, ADR-0007's header-length structural check, schema-loading failures (M-1's own
/// acceptance criterion), and ADR-0007's <c>count</c> cross-check ("IL2011-adjacent; allocate a
/// code when this lands in M1" — this is that allocation).
/// </remarks>
public static class DiagnosticCodes
{
    /// <summary>Doc 04 §6: <c>sanity == 0xFAB11BAF</c>.</summary>
    public const string SanityCheckFailed = "IL2001";

    /// <summary>Doc 04 §6: every header entry's <c>offset + size &lt;= fileLength</c>.</summary>
    public const string OffsetOutOfRange = "IL2002";

    /// <summary>Doc 04 §6: no two tables overlap.</summary>
    public const string SectionsOverlap = "IL2003";

    /// <summary>No schema in the <see cref="Schema.SchemaSet"/> matches the file's metadata
    /// version — doc 04 §3 step 3/4 has nothing to select. Not in doc 04 §6's table (which assumes
    /// a schema was found); a real gap the reader has to handle.</summary>
    public const string UnsupportedVersion = "IL2004";

    /// <summary>ADR-0007's free structural check: <c>8 + fields.Length * entrySize</c> must equal
    /// the first section's offset.</summary>
    public const string HeaderLengthMismatch = "IL2006";

    /// <summary>M-1: a schema TOML file fails to parse (syntax error). Carries a line/column in
    /// <see cref="Diagnostics.Diagnostic.Context"/> — doc 04 §9's "rejects malformed with line
    /// numbers" acceptance criterion.</summary>
    public const string SchemaSyntaxError = "IL2007";

    /// <summary>M-1: a schema TOML file has a key the loader does not recognise, is missing a
    /// required key, or has a key/section of the wrong shape or type. "A schema key the loader
    /// does not recognise is an error, not something to ignore — an unknown key silently dropped
    /// is how a wrong offset ships."</summary>
    public const string MalformedSchema = "IL2008";

    /// <summary>M-1: a <c>[struct.*]</c> field's <c>type</c> string doesn't resolve against doc
    /// 04 §2.3's vocabulary (see <see cref="Schema.FieldTypeVocabulary"/> for the extension over
    /// the doc's literal table).</summary>
    public const string UnknownFieldType = "IL2009";

    /// <summary>Doc 04 §6 / §3 step 6 — "the single highest-value check in the entire reader":
    /// <c>size % structSize == 0</c> for a fixed-stride table. ADR-0008 reuses this same code for
    /// a <c>[compact_indices]</c> <c>infer_from</c> entry that could not be solved to a width of 1,
    /// 2 or 4 byte(s) from any struct in its list (<see cref="CompactIndexResolver.Resolve"/>) — the
    /// same class of failure (a stride that doesn't decompose the way the schema expects), just
    /// caught before any struct binds rather than after.</summary>
    public const string TableSizeNotMultipleOfStructSize = "IL2010";

    /// <summary>
    /// ADR-0007's <c>count</c> cross-check: for a fixed-stride table, the schema-computed
    /// <c>size / structSize</c> must equal the header entry's own declared <c>count</c>. Only
    /// applies to schemas using <see cref="Schema.HeaderEntryShape.OffsetSizeCount"/>. "An
    /// excellent wrong-schema detector — arguably better than <c>size % structSize == 0</c>,
    /// because it catches a schema whose struct size is wrong by a factor that happens to divide
    /// evenly."
    /// </summary>
    public const string TableCountMismatch = "IL2011";

    /// <summary>Doc 04 §6: Σ <c>typeDef.method_count</c> == <c>methods.Count</c>.</summary>
    public const string MethodCountCrossSumMismatch = "IL2012";

    /// <summary>Doc 04 §6: Σ <c>typeDef.field_count</c> == <c>fields.Count</c>.</summary>
    public const string FieldCountCrossSumMismatch = "IL2013";

    /// <summary>Doc 04 §6: Σ <c>method.parameterCount</c> == <c>parameters.Count</c>.</summary>
    public const string ParameterCountCrossSumMismatch = "IL2014";

    /// <summary>Doc 04 §6: Σ <c>image.typeCount</c> == <c>typeDefinitions.Count</c>.</summary>
    public const string TypeCountCrossSumMismatch = "IL2015";

    /// <summary>Doc 04 §6: every <c>StringIndex &lt; stringBlob.Length</c>.</summary>
    public const string StringIndexOutOfRange = "IL2016";

    /// <summary>Doc 04 §6: every <c>TypeIndex &lt; types.Count</c> or <c>== -1</c>.</summary>
    public const string TypeIndexOutOfRange = "IL2017";

    /// <summary>Doc 04 §6: <c>images.Count == assemblies.Count</c> (v24+).</summary>
    public const string ImageAssemblyCountMismatch = "IL2018";

    /// <summary>Doc 04 §6: every token has <c>rid &gt;= 1</c>.</summary>
    public const string TokenRidInvalid = "IL2019";

    /// <summary>Doc 04 §3.1: non-UTF8 identifier in the string blob, reported once per 100
    /// occurrences (not once per string).</summary>
    public const string NonUtf8String = "IL2020";

    // --- M3 slice A1(a)/(b)/(c): the new metadata tables (nestedTypes, interfaces, properties,
    // events, genericContainers, genericParameters, fieldDefaultValues, parameterDefaultValues). ---

    /// <summary>Σ <c>typeDef.property_count</c> == <c>properties.Count</c>.</summary>
    public const string PropertyCountCrossSumMismatch = "IL2021";

    /// <summary>Σ <c>typeDef.event_count</c> == <c>events.Count</c>.</summary>
    public const string EventCountCrossSumMismatch = "IL2022";

    /// <summary>Σ <c>typeDef.nested_type_count</c> == <c>nestedTypes.Count</c>.</summary>
    public const string NestedTypeCountCrossSumMismatch = "IL2023";

    /// <summary>Σ <c>typeDef.interfaces_count</c> == <c>interfaces.Count</c>.</summary>
    public const string InterfacesCountCrossSumMismatch = "IL2024";

    /// <summary>A <c>MethodIndex</c> field (property <c>get</c>/<c>set</c>, event
    /// <c>add</c>/<c>remove</c>/<c>raise</c>) is neither <c>-1</c> (no accessor) nor a valid index
    /// into <c>methods</c>.</summary>
    public const string MethodIndexOutOfRange = "IL2025";

    /// <summary>A <c>nestedTypes[*].value</c> entry is not a valid (non-negative, in-range) index
    /// into <c>typeDefinitions</c> — unlike a <c>TypeIndex</c>, a nested-type entry has no -1
    /// sentinel; every slot in the array is a real nested type.</summary>
    public const string NestedTypeIndexOutOfRange = "IL2026";

    /// <summary>Σ <c>genericContainers[*].type_argc</c> == <c>genericParameters.Count</c> — every
    /// generic container's parameters occupy a contiguous run in <c>genericParameters</c>
    /// starting at its own <c>genericParameterStart</c>, so their total count must equal the
    /// table's own count.</summary>
    public const string GenericParameterCountCrossSumMismatch = "IL2027";

    /// <summary>A <c>fieldDefaultValues[*].fieldIndex</c> is out of range for <c>fields</c>.</summary>
    public const string FieldDefaultValueFieldIndexOutOfRange = "IL2028";

    /// <summary>A <c>parameterDefaultValues[*].parameterIndex</c> is out of range for
    /// <c>parameters</c> (sentinel <c>-1</c> or a valid index — ADR-0008 compact).</summary>
    public const string ParameterDefaultValueParameterIndexOutOfRange = "IL2029";

    /// <summary>A <c>*DefaultValues[*].dataIndex</c> is out of range for the
    /// <c>fieldAndParameterDefaultValueData</c> blob.</summary>
    public const string DefaultValueDataIndexOutOfRange = "IL2030";

    /// <summary>A <c>genericParameters[*].ownerIndex</c> is out of range for
    /// <c>genericContainers</c> — every generic parameter belongs to exactly one container, so
    /// unlike a <c>TypeIndex</c> there is no -1 sentinel here.</summary>
    public const string GenericParameterOwnerIndexOutOfRange = "IL2031";
}
