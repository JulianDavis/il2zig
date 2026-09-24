using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Schema;

namespace Il2Zig.Core.Metadata;

/// <summary>
/// Reads a <c>global-metadata.dat</c> file into a <see cref="MetadataFile"/>, per doc 04 §3's
/// eight-step algorithm. The only public entry point of the M1 metadata reader (M-3).
/// </summary>
public static class MetadataReader
{
    private const uint ExpectedSanity = 0xFAB11BAF;

    /// <summary>Doc 04 §3: sniff → read version → select schema → bind → read tables → validate
    /// → return. Never throws for malformed input; every failure is a <see cref="Diagnostic"/> in
    /// the returned <see cref="Result{T}"/>.</summary>
    public static Result<MetadataFile> Read(ReadOnlyMemory<byte> bytes, SchemaSet schemas, ReadOptions opts = default)
    {
        _ = opts; // reserved for --force-version once M-6 lands (see ReadOptions' remarks).
        var bag = new DiagnosticBag();
        var span = bytes.Span;

        // Step 1: sniff.
        if (span.Length < 8)
        {
            bag.Add(Severity.Error, DiagnosticCodes.SanityCheckFailed,
                $"file too short to contain a sanity/version header ({span.Length} bytes)",
                suggestion: "this is not a global-metadata.dat file.");
            return Result.Failure<MetadataFile>(bag);
        }

        var sanity = BinaryPrimitives.ReadUInt32LittleEndian(span[..4]);
        if (sanity != ExpectedSanity)
        {
            var dumpLength = Math.Min(32, span.Length);
            bag.Add(Severity.Error, DiagnosticCodes.SanityCheckFailed,
                $"metadata sanity check failed: expected 0x{ExpectedSanity:X8}, got 0x{sanity:X8}",
                context: $"first {dumpLength} bytes: {Convert.ToHexString(span[..dumpLength])}",
                suggestion: "the file may be encrypted — see doc 03 §5.2 and try --decrypt <profile>.");
            return Result.Failure<MetadataFile>(bag);
        }

        // Step 2: version.
        var versionNumber = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(4, 4));

        // Step 3/4: candidate schemas + select. M1 only ever has one schema per major version
        // (v39) — no minor-version inference (doc 04 §5, M-6, out of scope for M1).
        var schema = schemas.Find(versionNumber);
        if (schema is null)
        {
            bag.Add(Severity.Error, DiagnosticCodes.UnsupportedVersion,
                $"no schema found for metadata version {versionNumber.ToString(CultureInfo.InvariantCulture)}",
                suggestion: "this build only ships schemas/v39.toml — point --schemas at a directory that has "
                    + "a schema for this version, or run 'il2zig schema import' once that command exists (doc 04 §8).");
            return Result.Failure<MetadataFile>(bag);
        }

        // Header.
        var entries = HeaderReader.Read(span, schema.Header, bag);
        if (entries is null || bag.HasErrors)
        {
            return Result.Failure<MetadataFile>(bag);
        }

        SanityChecks.CheckSectionsDoNotOverlap(bag, entries);
        var byName = entries.ToDictionary(e => e.Name, StringComparer.Ordinal);

        // ADR-0008: resolve every [compact_indices] semantic kind's per-file width from the header
        // alone, before any struct is bound. A schema without a [compact_indices] table (everything
        // before v38) resolves to an empty dictionary, and StructReader.Bind below is then a no-op
        // override — every field binds at its schema-declared default, exactly as before ADR-0008.
        var compactWidths = CompactIndexResolver.Resolve(bag, schema, byName);
        if (compactWidths is null)
        {
            return Result.Failure<MetadataFile>(bag);
        }

        // Step 5: bind. Which header section holds each struct's records is schema data
        // ([struct.*].table, doc 04 §2.1), never a name this reader knows — sections are renamed
        // across Unity versions, and non-negotiable #3 makes that a schema edit, not a code change.
        var typeDef = BindTable(bag, schema, byName, "Il2CppTypeDefinition", compactWidths);
        var method = BindTable(bag, schema, byName, "Il2CppMethodDefinition", compactWidths);
        var field = BindTable(bag, schema, byName, "Il2CppFieldDefinition", compactWidths);
        var param = BindTable(bag, schema, byName, "Il2CppParameterDefinition", compactWidths);
        var image = BindTable(bag, schema, byName, "Il2CppImageDefinition", compactWidths);
        var assembly = BindTable(bag, schema, byName, "Il2CppAssemblyDefinition", compactWidths);

        // M3 slice A1(a): the four "simple" new tables.
        var property = BindTable(bag, schema, byName, "Il2CppPropertyDefinition", compactWidths);
        var evt = BindTable(bag, schema, byName, "Il2CppEventDefinition", compactWidths);
        var nestedType = BindTable(bag, schema, byName, "Il2CppNestedTypeIndex", compactWidths);
        var iface = BindTable(bag, schema, byName, "Il2CppInterfaceIndex", compactWidths);

        // M3 slice A1(b).
        var genericContainer = BindTable(bag, schema, byName, "Il2CppGenericContainer", compactWidths);
        var genericParameter = BindTable(bag, schema, byName, "Il2CppGenericParameter", compactWidths);

        // M3 slice A1(c).
        var fieldDefaultValue = BindTable(bag, schema, byName, "Il2CppFieldDefaultValue", compactWidths);
        var parameterDefaultValue = BindTable(bag, schema, byName, "Il2CppParameterDefaultValue", compactWidths);

        // The string blob's section is schema data too ([blobs].strings, doc 04 §2.1): v31 calls it
        // "string", v39 "strings".
        var stringBlobEntry = FindStringBlob(bag, schema, byName);

        // M3 slice A1(c): same pairing pattern as the string blob, for the raw default-value bytes.
        var defaultValueDataEntry = FindDefaultValueDataBlob(bag, schema, byName);

        if (typeDef is not { } typeDefT || method is not { } methodT || field is not { } fieldT
            || param is not { } paramT || image is not { } imageT || assembly is not { } assemblyT
            || stringBlobEntry is not { } stringsEntry
            || property is not { } propertyT || evt is not { } eventT
            || nestedType is not { } nestedTypeT || iface is not { } ifaceT
            || genericContainer is not { } genericContainerT || genericParameter is not { } genericParameterT
            || fieldDefaultValue is not { } fieldDefaultValueT || parameterDefaultValue is not { } parameterDefaultValueT
            || defaultValueDataEntry is not { } defaultValueDataSection)
        {
            return Result.Failure<MetadataFile>(bag);
        }

        // Step 6: read tables (IL2010/IL2011 per table).
        var typeDefCount = SanityChecks.CheckTableStride(bag, typeDefT.Entry, typeDefT.Reader.Size, schema.Header.Entry);
        var methodCount = SanityChecks.CheckTableStride(bag, methodT.Entry, methodT.Reader.Size, schema.Header.Entry);
        var fieldCount = SanityChecks.CheckTableStride(bag, fieldT.Entry, fieldT.Reader.Size, schema.Header.Entry);
        var paramCount = SanityChecks.CheckTableStride(bag, paramT.Entry, paramT.Reader.Size, schema.Header.Entry);
        var imageCount = SanityChecks.CheckTableStride(bag, imageT.Entry, imageT.Reader.Size, schema.Header.Entry);
        var assemblyCount = SanityChecks.CheckTableStride(bag, assemblyT.Entry, assemblyT.Reader.Size, schema.Header.Entry);
        var propertyCount = SanityChecks.CheckTableStride(bag, propertyT.Entry, propertyT.Reader.Size, schema.Header.Entry);
        var eventCount = SanityChecks.CheckTableStride(bag, eventT.Entry, eventT.Reader.Size, schema.Header.Entry);
        var nestedTypeCount = SanityChecks.CheckTableStride(bag, nestedTypeT.Entry, nestedTypeT.Reader.Size, schema.Header.Entry);
        var interfaceCount = SanityChecks.CheckTableStride(bag, ifaceT.Entry, ifaceT.Reader.Size, schema.Header.Entry);
        var genericContainerCount = SanityChecks.CheckTableStride(bag, genericContainerT.Entry, genericContainerT.Reader.Size, schema.Header.Entry);
        var genericParameterCount = SanityChecks.CheckTableStride(bag, genericParameterT.Entry, genericParameterT.Reader.Size, schema.Header.Entry);
        var fieldDefaultValueCount = SanityChecks.CheckTableStride(bag, fieldDefaultValueT.Entry, fieldDefaultValueT.Reader.Size, schema.Header.Entry);
        var parameterDefaultValueCount = SanityChecks.CheckTableStride(bag, parameterDefaultValueT.Entry, parameterDefaultValueT.Reader.Size, schema.Header.Entry);

        if (typeDefCount is null || methodCount is null || fieldCount is null
            || paramCount is null || imageCount is null || assemblyCount is null
            || propertyCount is null || eventCount is null || nestedTypeCount is null || interfaceCount is null
            || genericContainerCount is null || genericParameterCount is null
            || fieldDefaultValueCount is null || parameterDefaultValueCount is null)
        {
            // A struct-size mismatch makes every offset below unsafe to trust (doc 04 §3 step 6).
            return Result.Failure<MetadataFile>(bag);
        }

        var typeDefs = ReadTypeDefinitions(bytes, typeDefT.Entry, typeDefT.Reader, typeDefCount.Value);
        var methods = ReadMethods(bytes, methodT.Entry, methodT.Reader, methodCount.Value);
        var fields = ReadFields(bytes, fieldT.Entry, fieldT.Reader, fieldCount.Value);
        var parameters = ReadParameters(bytes, paramT.Entry, paramT.Reader, paramCount.Value);
        var images = ReadImages(bytes, imageT.Entry, imageT.Reader, imageCount.Value);
        var assemblies = ReadAssemblies(bytes, assemblyT.Entry, assemblyT.Reader, assemblyCount.Value);
        var properties = ReadProperties(bytes, propertyT.Entry, propertyT.Reader, propertyCount.Value);
        var events = ReadEvents(bytes, eventT.Entry, eventT.Reader, eventCount.Value);
        var nestedTypes = ReadIndexArray(bytes, nestedTypeT.Entry, nestedTypeT.Reader, nestedTypeCount.Value);
        var interfaces = ReadIndexArray(bytes, ifaceT.Entry, ifaceT.Reader, interfaceCount.Value);
        var genericContainers = ReadGenericContainers(bytes, genericContainerT.Entry, genericContainerT.Reader, genericContainerCount.Value);
        var genericParameters = ReadGenericParameters(bytes, genericParameterT.Entry, genericParameterT.Reader, genericParameterCount.Value);
        var fieldDefaultValues = ReadFieldDefaultValues(bytes, fieldDefaultValueT.Entry, fieldDefaultValueT.Reader, fieldDefaultValueCount.Value);
        var parameterDefaultValues = ReadParameterDefaultValues(bytes, parameterDefaultValueT.Entry, parameterDefaultValueT.Reader, parameterDefaultValueCount.Value);

        var stringBlobBytes = bytes.Slice(stringsEntry.Offset, stringsEntry.Size);
        var capacityHint = (typeDefCount.Value * 2) + methodCount.Value + fieldCount.Value + paramCount.Value
            + imageCount.Value + assemblyCount.Value;
        var stringBlob = new StringBlob(stringBlobBytes, capacityHint, bag);
        var defaultValueData = bytes.Slice(defaultValueDataSection.Offset, defaultValueDataSection.Size).ToArray();

        // Step 7: validate (doc 04 §6).
        SanityChecks.CheckMethodCountCrossSum(bag, typeDefs, methodCount.Value);
        SanityChecks.CheckFieldCountCrossSum(bag, typeDefs, fieldCount.Value);
        SanityChecks.CheckParameterCountCrossSum(bag, methods, paramCount.Value);
        SanityChecks.CheckTypeCountCrossSum(bag, images, typeDefCount.Value);
        SanityChecks.CheckImageAssemblyCount(bag, imageCount.Value, assemblyCount.Value);
        SanityChecks.CheckPropertyCountCrossSum(bag, typeDefs, propertyCount.Value);
        SanityChecks.CheckEventCountCrossSum(bag, typeDefs, eventCount.Value);
        SanityChecks.CheckNestedTypeCountCrossSum(bag, typeDefs, nestedTypeCount.Value);
        SanityChecks.CheckInterfacesCountCrossSum(bag, typeDefs, interfaceCount.Value);
        SanityChecks.CheckGenericParameterCountCrossSum(bag, genericContainers, genericParameterCount.Value);
        var tables = new TableNames(
            typeDefT.Entry.Name, methodT.Entry.Name, fieldT.Entry.Name, paramT.Entry.Name, imageT.Entry.Name, assemblyT.Entry.Name);
        ValidateRecords(bag, tables, typeDefs, methods, fields, parameters, images, assemblies, stringsEntry.Size, stringBlob);
        ValidateNewTables(bag, typeDefs, properties, events, nestedTypes, typeDefCount.Value, stringsEntry.Size);
        ValidateGenericTables(bag, genericParameters, genericContainerCount.Value, stringsEntry.Size);
        ValidateDefaultValueTables(bag, fieldDefaultValues, parameterDefaultValues, fieldCount.Value, paramCount.Value, defaultValueData.Length);

        if (bag.HasErrors)
        {
            return Result.Failure<MetadataFile>(bag);
        }

        var file = new MetadataFile(
            new MetadataVersion(versionNumber, null), schema, stringBlob,
            typeDefs, methods, fields, parameters, images, assemblies, compactWidths,
            properties, events, nestedTypes, interfaces, genericContainers, genericParameters,
            fieldDefaultValues, parameterDefaultValues, defaultValueData);
        return Result.Success(file, bag);
    }

    /// <summary>M3 slice A1(c): bound-checks for <c>fieldDefaultValues</c>/<c>parameterDefaultValues</c>.
    /// <c>fieldIndex</c>/<c>parameterIndex</c> always name a real field/parameter (no -1 sentinel —
    /// every row in these tables exists because that field/parameter has a default value);
    /// <c>dataIndex</c> legitimately IS -1 (<c>kDefaultValueIndexNull</c>, "no data") or a valid
    /// offset into the raw blob.</summary>
    private static void ValidateDefaultValueTables(
        DiagnosticBag bag,
        ImmutableArray<Il2CppFieldDefaultValue> fieldDefaultValues,
        ImmutableArray<Il2CppParameterDefaultValue> parameterDefaultValues,
        int fieldsCount,
        int parametersCount,
        int defaultValueDataLength)
    {
        for (var i = 0; i < fieldDefaultValues.Length; i++)
        {
            var v = fieldDefaultValues[i];
            SanityChecks.CheckFieldDefaultValueFieldIndexBound(bag, i, v.FieldIndex, fieldsCount);
            SanityChecks.CheckTypeIndexSentinelOrNonNegative(bag, "fieldDefaultValues", i, "typeIndex", v.TypeIndex);
            SanityChecks.CheckDefaultValueDataIndexBound(bag, "fieldDefaultValues", i, v.DataIndex, defaultValueDataLength);
        }

        for (var i = 0; i < parameterDefaultValues.Length; i++)
        {
            var v = parameterDefaultValues[i];
            SanityChecks.CheckParameterDefaultValueParameterIndexBound(bag, i, v.ParameterIndex, parametersCount);
            SanityChecks.CheckTypeIndexSentinelOrNonNegative(bag, "parameterDefaultValues", i, "typeIndex", v.TypeIndex);
            SanityChecks.CheckDefaultValueDataIndexBound(bag, "parameterDefaultValues", i, v.DataIndex, defaultValueDataLength);
        }
    }

    /// <summary>M3 slice A1(b): <c>genericParameters[*].ownerIndex</c> must be a valid index into
    /// <c>genericContainers</c> — every generic parameter belongs to exactly one container, so
    /// unlike a <c>TypeIndex</c> there is no -1 "no owner" sentinel here.</summary>
    private static void ValidateGenericTables(
        DiagnosticBag bag, ImmutableArray<Il2CppGenericParameter> genericParameters, int genericContainersCount, int stringBlobLength)
    {
        for (var i = 0; i < genericParameters.Length; i++)
        {
            var gp = genericParameters[i];
            SanityChecks.CheckStringIndex(bag, "genericParameters", i, "nameIndex", gp.NameIndex, stringBlobLength);
            SanityChecks.CheckGenericParameterOwnerIndexBound(bag, i, gp.OwnerIndex, genericContainersCount);
        }
    }

    /// <summary>M3 slice A1(a)'s per-record checks for properties/events/nestedTypes. <c>interfaces</c>
    /// gets only the weak sentinel-or-non-negative <c>TypeIndex</c> check (like every other TypeIndex
    /// field in M1 — no binary-side <c>types</c> array to bound against yet), applied inline where
    /// it's read rather than here.</summary>
    /// <remarks>
    /// Coordinator review correction (after 9155213): a property's <c>get</c>/<c>set</c> and an
    /// event's <c>add</c>/<c>remove</c>/<c>raise</c> are indices into the DECLARING TYPE's own
    /// method range, not the global <c>methods</c> table — confirmed directly against
    /// GlobalMetadata.cpp's <c>GetPropertyInfo</c>/<c>GetEventInfo</c>, both of which resolve them
    /// as <c>klass->methods[propertyDefinition->get]</c> (a per-class array, 0-based), never
    /// <c>methods[...]</c>. So the bound check below is driven per <c>Il2CppTypeDefinition</c>,
    /// walking each type's own <c>[propertyStart, propertyStart+property_count)</c>/
    /// <c>[eventStart, eventStart+event_count)</c> range and checking each accessor against THAT
    /// type's <c>MethodCount</c> — never the global method count, which would accept a wildly wrong
    /// value from a mis-laid field as long as it was small enough to be some OTHER type's method
    /// index.
    /// </remarks>
    private static void ValidateNewTables(
        DiagnosticBag bag,
        ImmutableArray<Il2CppTypeDefinition> typeDefs,
        ImmutableArray<Il2CppPropertyDefinition> properties,
        ImmutableArray<Il2CppEventDefinition> events,
        ImmutableArray<int> nestedTypes,
        int typeDefinitionsCount,
        int stringBlobLength)
    {
        for (var i = 0; i < properties.Length; i++)
        {
            var p = properties[i];
            SanityChecks.CheckStringIndex(bag, "properties", i, "nameIndex", p.NameIndex, stringBlobLength);
            SanityChecks.CheckToken(bag, "properties", i, p.Token);
        }

        for (var i = 0; i < events.Length; i++)
        {
            var e = events[i];
            SanityChecks.CheckStringIndex(bag, "events", i, "nameIndex", e.NameIndex, stringBlobLength);
            SanityChecks.CheckTypeIndexSentinelOrNonNegative(bag, "events", i, "typeIndex", e.TypeIndex);
            SanityChecks.CheckToken(bag, "events", i, e.Token);
        }

        // Per-type: get/set/add/remove/raise are relative to THIS type's own MethodCount.
        for (var ti = 0; ti < typeDefs.Length; ti++)
        {
            var t = typeDefs[ti];
            for (var j = 0; j < t.PropertyCount; j++)
            {
                var propertyIndex = t.PropertyStart + j;
                if (propertyIndex < 0 || propertyIndex >= properties.Length)
                {
                    continue; // already reported by the property/event count cross-sum check.
                }

                var p = properties[propertyIndex];
                SanityChecks.CheckMethodIndexSentinelOrBound(bag, "properties", propertyIndex, "get", p.Get, t.MethodCount);
                SanityChecks.CheckMethodIndexSentinelOrBound(bag, "properties", propertyIndex, "set", p.Set, t.MethodCount);
            }

            for (var j = 0; j < t.EventCount; j++)
            {
                var eventIndex = t.EventStart + j;
                if (eventIndex < 0 || eventIndex >= events.Length)
                {
                    continue;
                }

                var e = events[eventIndex];
                SanityChecks.CheckMethodIndexSentinelOrBound(bag, "events", eventIndex, "add", e.Add, t.MethodCount);
                SanityChecks.CheckMethodIndexSentinelOrBound(bag, "events", eventIndex, "remove", e.Remove, t.MethodCount);
                SanityChecks.CheckMethodIndexSentinelOrBound(bag, "events", eventIndex, "raise", e.Raise, t.MethodCount);
            }
        }

        for (var i = 0; i < nestedTypes.Length; i++)
        {
            SanityChecks.CheckNestedTypeIndexBound(bag, i, nestedTypes[i], typeDefinitionsCount);
        }
    }

    /// <summary>A bound struct plus the header section its records live in.</summary>
    private readonly record struct BoundTable(StructReader Reader, HeaderEntry Entry);

    /// <summary>The header section names the six bound tables came from — used only to label
    /// diagnostics with the schema's own section names.</summary>
    private sealed record TableNames(
        string TypeDefinitions, string Methods, string Fields, string Parameters, string Images, string Assemblies);

    /// <summary>
    /// Binds <paramref name="structName"/> and looks up its header section from the schema's
    /// <c>[struct.*].table</c> key (doc 04 §2.1). A schema that doesn't declare the struct, or
    /// declares it without a table, is <c>IL2008</c> here rather than an exception: a schema is
    /// user-suppliable (<c>--schemas</c>), and this reader never throws on bad input. The table
    /// itself always names a <c>[header].fields</c> section — <see cref="SchemaLoader"/> rejects
    /// any other at load time — but a programmatically built schema skips the loader, so that is
    /// checked too.
    /// </summary>
    private static BoundTable? BindTable(
        DiagnosticBag bag,
        VersionSchema schema,
        Dictionary<string, HeaderEntry> byName,
        string structName,
        IReadOnlyDictionary<SemanticKind, FieldKind> compactWidths)
    {
        if (!schema.Structs.TryGetValue(structName, out var def))
        {
            bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                $"schema '{schema.Meta.Version}' has no [struct.{structName}], which the metadata reader needs.",
                suggestion: $"add a [struct.{structName}] block with its fields and table = \"<header section>\" (doc 04 §2.1).");
            return null;
        }

        if (def.Table is null)
        {
            bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                $"schema '{schema.Meta.Version}' [struct.{structName}] has no table key, so the metadata reader "
                    + "cannot tell which header section holds its records.",
                suggestion: $"add table = \"<header section>\" to [struct.{structName}] (doc 04 §2.1).");
            return null;
        }

        if (!byName.TryGetValue(def.Table, out var entry))
        {
            bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                $"""schema '{schema.Meta.Version}' [struct.{structName}].table = "{def.Table}" does not name a header section.""");
            return null;
        }

        return new BoundTable(StructReader.Bind(def, compactWidths), entry);
    }

    /// <summary>
    /// Looks up the string blob's header section from the schema's <c>[blobs].strings</c> key
    /// (doc 04 §2.1). A schema without the key is <c>IL2008</c> here, not an exception, for the same
    /// reason as <see cref="BindTable"/>; a section missing from the header is checked too, because
    /// a programmatically built schema skips <see cref="SchemaLoader"/>.
    /// </summary>
    private static HeaderEntry? FindStringBlob(DiagnosticBag bag, VersionSchema schema, Dictionary<string, HeaderEntry> byName)
    {
        if (schema.Blobs.Strings is not { } section)
        {
            bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                $"schema '{schema.Meta.Version}' has no [blobs].strings key, so the metadata reader cannot tell "
                    + "which header section holds the string blob.",
                suggestion: "add [blobs] with strings = \"<header section>\" (doc 04 §2.1).");
            return null;
        }

        if (!byName.TryGetValue(section, out var entry))
        {
            bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                $"""schema '{schema.Meta.Version}' [blobs].strings = "{section}" does not name a header section.""");
            return null;
        }

        return entry;
    }

    /// <summary>M3 slice A1(c): same pairing pattern as <see cref="FindStringBlob"/>, for
    /// <c>[blobs].defaultValueData</c>.</summary>
    private static HeaderEntry? FindDefaultValueDataBlob(DiagnosticBag bag, VersionSchema schema, Dictionary<string, HeaderEntry> byName)
    {
        if (schema.Blobs.DefaultValueData is not { } section)
        {
            bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                $"schema '{schema.Meta.Version}' has no [blobs].defaultValueData key, so the metadata reader cannot tell "
                    + "which header section holds the default-value data blob.",
                suggestion: "add [blobs] with defaultValueData = \"<header section>\" (doc 04 §2.1).");
            return null;
        }

        if (!byName.TryGetValue(section, out var entry))
        {
            bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                $"""schema '{schema.Meta.Version}' [blobs].defaultValueData = "{section}" does not name a header section.""");
            return null;
        }

        return entry;
    }

    private static void ValidateRecords(
        DiagnosticBag bag,
        TableNames tables,
        ImmutableArray<Il2CppTypeDefinition> typeDefs,
        ImmutableArray<Il2CppMethodDefinition> methods,
        ImmutableArray<Il2CppFieldDefinition> fields,
        ImmutableArray<Il2CppParameterDefinition> parameters,
        ImmutableArray<Il2CppImageDefinition> images,
        ImmutableArray<Il2CppAssemblyDefinition> assemblies,
        int stringBlobLength,
        StringBlob strings)
    {
        for (var i = 0; i < typeDefs.Length; i++)
        {
            var t = typeDefs[i];
            SanityChecks.CheckStringIndex(bag, tables.TypeDefinitions, i, "nameIndex", t.NameIndex, stringBlobLength);
            SanityChecks.CheckStringIndex(bag, tables.TypeDefinitions, i, "namespaceIndex", t.NamespaceIndex, stringBlobLength);
            SanityChecks.CheckTypeIndexSentinelOrNonNegative(bag, tables.TypeDefinitions, i, "byvalTypeIndex", t.ByvalTypeIndex);
            SanityChecks.CheckTypeIndexSentinelOrNonNegative(bag, tables.TypeDefinitions, i, "declaringTypeIndex", t.DeclaringTypeIndex);
            SanityChecks.CheckTypeIndexSentinelOrNonNegative(bag, tables.TypeDefinitions, i, "parentIndex", t.ParentIndex);
            SanityChecks.CheckToken(bag, tables.TypeDefinitions, i, t.Token);
        }

        for (var i = 0; i < methods.Length; i++)
        {
            var m = methods[i];
            SanityChecks.CheckStringIndex(bag, tables.Methods, i, "nameIndex", m.NameIndex, stringBlobLength);
            SanityChecks.CheckTypeIndexSentinelOrNonNegative(bag, tables.Methods, i, "returnType", m.ReturnType);
            SanityChecks.CheckToken(bag, tables.Methods, i, m.Token);
        }

        for (var i = 0; i < fields.Length; i++)
        {
            var f = fields[i];
            SanityChecks.CheckStringIndex(bag, tables.Fields, i, "nameIndex", f.NameIndex, stringBlobLength);
            SanityChecks.CheckTypeIndexSentinelOrNonNegative(bag, tables.Fields, i, "typeIndex", f.TypeIndex);
            SanityChecks.CheckToken(bag, tables.Fields, i, f.Token);
        }

        for (var i = 0; i < parameters.Length; i++)
        {
            var p = parameters[i];
            SanityChecks.CheckStringIndex(bag, tables.Parameters, i, "nameIndex", p.NameIndex, stringBlobLength);
            SanityChecks.CheckTypeIndexSentinelOrNonNegative(bag, tables.Parameters, i, "typeIndex", p.TypeIndex);

            // NOT checked with CheckToken, deliberately: doc 04 §6's IL2019 rule ("every token has
            // rid >= 1") has a real, confirmed exception here. On the real v39 Ethyrial file, 173
            // of 142,611 parameters (0.12%) have token = 0x08000000 (rid 0) AND an empty name —
            // compiler-generated parameters with no corresponding ECMA-335 Param row at all. This
            // is the same "absent" encoding doc 04's own Il2CppMethodDefinition.returnParameterToken
            // uses (rid 0 there is documented as "no explicit return-parameter row", not corrupt
            // data); it turns out to apply to genuine Il2CppParameterDefinition.token values too,
            // not just the method-level reference field. Flagged in the M1 report as a doc
            // correction, not silently special-cased.
        }

        for (var i = 0; i < images.Length; i++)
        {
            SanityChecks.CheckStringIndex(bag, tables.Images, i, "nameIndex", images[i].NameIndex, stringBlobLength);

            // "__Generated" is not checked with CheckToken: it's IL2CPP's own synthetic pseudo-
            // image (holding reverse-P/Invoke and COM/WinRT interop glue), confirmed present on
            // the real v39 Ethyrial file as images[161]/assemblies[161] with token = 0x00000000
            // and moduleToken = 0x00000000 — a genuine "no ECMA module/assembly" sentinel for a
            // module that was never compiled from C#, not corrupt data. Every other image/assembly
            // on that file has a normal rid-1 token, so this stays a hard gate for everything else.
            //
            // IsGeneratedPseudoImageName only ever resolves the name when nameIndex already passed
            // CheckStringIndex above — StringBlob.Get throws on an out-of-range offset (by design;
            // doc 03 §4.3 treats a bad offset reaching it as a reader bug, not user data), and a
            // corrupt/out-of-bounds nameIndex must still produce a clean IL2016 diagnostic rather
            // than crash the whole read (doc 11 §2.1's fuzzing requirement: never throw on bad input).
            if (!IsWithinStringBlob(images[i].NameIndex, stringBlobLength)
                || !IsGeneratedPseudoImageName(strings.Get(images[i].NameIndex)))
            {
                SanityChecks.CheckToken(bag, tables.Images, i, images[i].Token);
            }
        }

        for (var i = 0; i < assemblies.Length; i++)
        {
            SanityChecks.CheckStringIndex(bag, tables.Assemblies, i, "aname.nameIndex", assemblies[i].Name.NameIndex, stringBlobLength);
            if (!IsWithinStringBlob(assemblies[i].Name.NameIndex, stringBlobLength)
                || !IsGeneratedPseudoImageName(strings.Get(assemblies[i].Name.NameIndex)))
            {
                SanityChecks.CheckToken(bag, tables.Assemblies, i, assemblies[i].Token);
                SanityChecks.CheckToken(bag, tables.Assemblies, i, assemblies[i].ModuleToken);
            }
        }
    }

    private static bool IsWithinStringBlob(int index, int stringBlobLength) => index >= 0 && index < stringBlobLength;

    /// <summary>See the remarks at its call sites in <see cref="ValidateRecords"/>.</summary>
    private static bool IsGeneratedPseudoImageName(string name) => name == "__Generated";

    private static ImmutableArray<Il2CppTypeDefinition> ReadTypeDefinitions(
        ReadOnlyMemory<byte> bytes, HeaderEntry entry, StructReader reader, int count)
    {
        int iName = reader.IndexOf("nameIndex"), iNs = reader.IndexOf("namespaceIndex"),
            iByval = reader.IndexOf("byvalTypeIndex"), iDeclaring = reader.IndexOf("declaringTypeIndex"),
            iParent = reader.IndexOf("parentIndex"), iGeneric = reader.IndexOf("genericContainerIndex"),
            iFlags = reader.IndexOf("flags"), iFieldStart = reader.IndexOf("fieldStart"),
            iMethodStart = reader.IndexOf("methodStart"), iEventStart = reader.IndexOf("eventStart"),
            iPropStart = reader.IndexOf("propertyStart"), iNestedStart = reader.IndexOf("nestedTypesStart"),
            iIfaceStart = reader.IndexOf("interfacesStart"), iVtableStart = reader.IndexOf("vtableStart"),
            iIfaceOffStart = reader.IndexOf("interfaceOffsetsStart"), iMethodCount = reader.IndexOf("method_count"),
            iPropCount = reader.IndexOf("property_count"), iFieldCount = reader.IndexOf("field_count"),
            iEventCount = reader.IndexOf("event_count"), iNestedCount = reader.IndexOf("nested_type_count"),
            iVtableCount = reader.IndexOf("vtable_count"), iIfaceCount = reader.IndexOf("interfaces_count"),
            iIfaceOffCount = reader.IndexOf("interface_offsets_count"), iBitfield = reader.IndexOf("bitfield"),
            iToken = reader.IndexOf("token");

        var span = bytes.Span;
        var result = ImmutableArray.CreateBuilder<Il2CppTypeDefinition>(count);
        for (var i = 0; i < count; i++)
        {
            var rec = span.Slice(entry.Offset + (i * reader.Size), reader.Size);
            result.Add(new Il2CppTypeDefinition(
                NameIndex: (int)reader.ReadSigned(rec, iName),
                NamespaceIndex: (int)reader.ReadSigned(rec, iNs),
                ByvalTypeIndex: reader.ReadIndex(rec, iByval),
                DeclaringTypeIndex: reader.ReadIndex(rec, iDeclaring),
                ParentIndex: reader.ReadIndex(rec, iParent),
                GenericContainerIndex: reader.ReadIndex(rec, iGeneric),
                Flags: (uint)reader.ReadUnsigned(rec, iFlags),
                FieldStart: (int)reader.ReadSigned(rec, iFieldStart),
                MethodStart: (int)reader.ReadSigned(rec, iMethodStart),
                EventStart: (int)reader.ReadSigned(rec, iEventStart),
                PropertyStart: (int)reader.ReadSigned(rec, iPropStart),
                NestedTypesStart: (int)reader.ReadSigned(rec, iNestedStart),
                InterfacesStart: (int)reader.ReadSigned(rec, iIfaceStart),
                VtableStart: (int)reader.ReadSigned(rec, iVtableStart),
                InterfaceOffsetsStart: (int)reader.ReadSigned(rec, iIfaceOffStart),
                MethodCount: (int)reader.ReadUnsigned(rec, iMethodCount),
                PropertyCount: (int)reader.ReadUnsigned(rec, iPropCount),
                FieldCount: (int)reader.ReadUnsigned(rec, iFieldCount),
                EventCount: (int)reader.ReadUnsigned(rec, iEventCount),
                NestedTypeCount: (int)reader.ReadUnsigned(rec, iNestedCount),
                VtableCount: (int)reader.ReadUnsigned(rec, iVtableCount),
                InterfacesCount: (int)reader.ReadUnsigned(rec, iIfaceCount),
                InterfaceOffsetsCount: (int)reader.ReadUnsigned(rec, iIfaceOffCount),
                Bitfield: (uint)reader.ReadUnsigned(rec, iBitfield),
                Token: (uint)reader.ReadUnsigned(rec, iToken)));
        }

        return result.MoveToImmutable();
    }

    private static ImmutableArray<Il2CppMethodDefinition> ReadMethods(
        ReadOnlyMemory<byte> bytes, HeaderEntry entry, StructReader reader, int count)
    {
        int iName = reader.IndexOf("nameIndex"), iDeclType = reader.IndexOf("declaringType"),
            iReturnType = reader.IndexOf("returnType"), iReturnParamToken = reader.IndexOf("returnParameterToken"),
            iParamStart = reader.IndexOf("parameterStart"), iGeneric = reader.IndexOf("genericContainerIndex"),
            iToken = reader.IndexOf("token"), iFlags = reader.IndexOf("flags"), iIflags = reader.IndexOf("iflags"),
            iSlot = reader.IndexOf("slot"), iParamCount = reader.IndexOf("parameterCount");

        var span = bytes.Span;
        var result = ImmutableArray.CreateBuilder<Il2CppMethodDefinition>(count);
        for (var i = 0; i < count; i++)
        {
            var rec = span.Slice(entry.Offset + (i * reader.Size), reader.Size);
            result.Add(new Il2CppMethodDefinition(
                NameIndex: (int)reader.ReadSigned(rec, iName),
                DeclaringType: reader.ReadIndex(rec, iDeclType),
                ReturnType: reader.ReadIndex(rec, iReturnType),
                ReturnParameterToken: (uint)reader.ReadUnsigned(rec, iReturnParamToken),
                ParameterStart: reader.ReadIndex(rec, iParamStart),
                GenericContainerIndex: reader.ReadIndex(rec, iGeneric),
                Token: (uint)reader.ReadUnsigned(rec, iToken),
                Flags: (int)reader.ReadUnsigned(rec, iFlags),
                Iflags: (int)reader.ReadUnsigned(rec, iIflags),
                Slot: (int)reader.ReadUnsigned(rec, iSlot),
                ParameterCount: (int)reader.ReadUnsigned(rec, iParamCount)));
        }

        return result.MoveToImmutable();
    }

    private static ImmutableArray<Il2CppFieldDefinition> ReadFields(
        ReadOnlyMemory<byte> bytes, HeaderEntry entry, StructReader reader, int count)
    {
        int iName = reader.IndexOf("nameIndex"), iType = reader.IndexOf("typeIndex"), iToken = reader.IndexOf("token");
        var span = bytes.Span;
        var result = ImmutableArray.CreateBuilder<Il2CppFieldDefinition>(count);
        for (var i = 0; i < count; i++)
        {
            var rec = span.Slice(entry.Offset + (i * reader.Size), reader.Size);
            result.Add(new Il2CppFieldDefinition(
                (int)reader.ReadSigned(rec, iName), reader.ReadIndex(rec, iType), (uint)reader.ReadUnsigned(rec, iToken)));
        }

        return result.MoveToImmutable();
    }

    private static ImmutableArray<Il2CppParameterDefinition> ReadParameters(
        ReadOnlyMemory<byte> bytes, HeaderEntry entry, StructReader reader, int count)
    {
        int iName = reader.IndexOf("nameIndex"), iToken = reader.IndexOf("token"), iType = reader.IndexOf("typeIndex");
        var span = bytes.Span;
        var result = ImmutableArray.CreateBuilder<Il2CppParameterDefinition>(count);
        for (var i = 0; i < count; i++)
        {
            var rec = span.Slice(entry.Offset + (i * reader.Size), reader.Size);
            result.Add(new Il2CppParameterDefinition(
                (int)reader.ReadSigned(rec, iName), (uint)reader.ReadUnsigned(rec, iToken), reader.ReadIndex(rec, iType)));
        }

        return result.MoveToImmutable();
    }

    private static ImmutableArray<Il2CppImageDefinition> ReadImages(
        ReadOnlyMemory<byte> bytes, HeaderEntry entry, StructReader reader, int count)
    {
        int iName = reader.IndexOf("nameIndex"), iAsm = reader.IndexOf("assemblyIndex"),
            iTypeStart = reader.IndexOf("typeStart"), iTypeCount = reader.IndexOf("typeCount"),
            iExpStart = reader.IndexOf("exportedTypeStart"), iExpCount = reader.IndexOf("exportedTypeCount"),
            iEntry = reader.IndexOf("entryPointIndex"), iToken = reader.IndexOf("token"),
            iCustomStart = reader.IndexOf("customAttributeStart"), iCustomCount = reader.IndexOf("customAttributeCount");

        var span = bytes.Span;
        var result = ImmutableArray.CreateBuilder<Il2CppImageDefinition>(count);
        for (var i = 0; i < count; i++)
        {
            var rec = span.Slice(entry.Offset + (i * reader.Size), reader.Size);
            result.Add(new Il2CppImageDefinition(
                NameIndex: (int)reader.ReadSigned(rec, iName),
                AssemblyIndex: (int)reader.ReadSigned(rec, iAsm),
                TypeStart: reader.ReadIndex(rec, iTypeStart),
                TypeCount: (uint)reader.ReadUnsigned(rec, iTypeCount),
                ExportedTypeStart: reader.ReadIndex(rec, iExpStart),
                ExportedTypeCount: (uint)reader.ReadUnsigned(rec, iExpCount),
                EntryPointIndex: (int)reader.ReadSigned(rec, iEntry),
                Token: (uint)reader.ReadUnsigned(rec, iToken),
                CustomAttributeStart: (int)reader.ReadSigned(rec, iCustomStart),
                CustomAttributeCount: (uint)reader.ReadUnsigned(rec, iCustomCount)));
        }

        return result.MoveToImmutable();
    }

    private static ImmutableArray<Il2CppAssemblyDefinition> ReadAssemblies(
        ReadOnlyMemory<byte> bytes, HeaderEntry entry, StructReader reader, int count)
    {
        int iImage = reader.IndexOf("imageIndex"), iToken = reader.IndexOf("token"), iModuleToken = reader.IndexOf("moduleToken"),
            iRefStart = reader.IndexOf("referencedAssemblyStart"), iRefCount = reader.IndexOf("referencedAssemblyCount"),
            iAName = reader.IndexOf("aname.nameIndex"), iACulture = reader.IndexOf("aname.cultureIndex"),
            iAPubKeyIdx = reader.IndexOf("aname.publicKeyIndex"), iAHashAlg = reader.IndexOf("aname.hashAlg"),
            iAHashLen = reader.IndexOf("aname.hashLen"), iAFlags = reader.IndexOf("aname.flags"),
            iAMajor = reader.IndexOf("aname.major"), iAMinor = reader.IndexOf("aname.minor"),
            iABuild = reader.IndexOf("aname.build"), iARevision = reader.IndexOf("aname.revision"),
            iAPubKeyToken = reader.IndexOf("aname.publicKeyToken");

        var span = bytes.Span;
        var result = ImmutableArray.CreateBuilder<Il2CppAssemblyDefinition>(count);
        for (var i = 0; i < count; i++)
        {
            var rec = span.Slice(entry.Offset + (i * reader.Size), reader.Size);
            var name = new Il2CppAssemblyName(
                NameIndex: (int)reader.ReadSigned(rec, iAName),
                CultureIndex: (int)reader.ReadSigned(rec, iACulture),
                PublicKeyIndex: (int)reader.ReadSigned(rec, iAPubKeyIdx),
                HashAlg: (uint)reader.ReadUnsigned(rec, iAHashAlg),
                HashLen: (int)reader.ReadSigned(rec, iAHashLen),
                Flags: (uint)reader.ReadUnsigned(rec, iAFlags),
                Major: (int)reader.ReadSigned(rec, iAMajor),
                Minor: (int)reader.ReadSigned(rec, iAMinor),
                Build: (int)reader.ReadSigned(rec, iABuild),
                Revision: (int)reader.ReadSigned(rec, iARevision),
                PublicKeyToken: reader.ReadUnsigned(rec, iAPubKeyToken));

            result.Add(new Il2CppAssemblyDefinition(
                ImageIndex: (int)reader.ReadSigned(rec, iImage),
                Token: (uint)reader.ReadUnsigned(rec, iToken),
                ModuleToken: (uint)reader.ReadUnsigned(rec, iModuleToken),
                ReferencedAssemblyStart: (int)reader.ReadSigned(rec, iRefStart),
                ReferencedAssemblyCount: (int)reader.ReadSigned(rec, iRefCount),
                Name: name));
        }

        return result.MoveToImmutable();
    }

    private static ImmutableArray<Il2CppPropertyDefinition> ReadProperties(
        ReadOnlyMemory<byte> bytes, HeaderEntry entry, StructReader reader, int count)
    {
        int iName = reader.IndexOf("nameIndex"), iGet = reader.IndexOf("get"), iSet = reader.IndexOf("set"),
            iAttrs = reader.IndexOf("attrs"), iToken = reader.IndexOf("token");

        var span = bytes.Span;
        var result = ImmutableArray.CreateBuilder<Il2CppPropertyDefinition>(count);
        for (var i = 0; i < count; i++)
        {
            var rec = span.Slice(entry.Offset + (i * reader.Size), reader.Size);
            result.Add(new Il2CppPropertyDefinition(
                NameIndex: (int)reader.ReadSigned(rec, iName),
                Get: (int)reader.ReadSigned(rec, iGet),
                Set: (int)reader.ReadSigned(rec, iSet),
                Attrs: (uint)reader.ReadUnsigned(rec, iAttrs),
                Token: (uint)reader.ReadUnsigned(rec, iToken)));
        }

        return result.MoveToImmutable();
    }

    private static ImmutableArray<Il2CppEventDefinition> ReadEvents(
        ReadOnlyMemory<byte> bytes, HeaderEntry entry, StructReader reader, int count)
    {
        int iName = reader.IndexOf("nameIndex"), iType = reader.IndexOf("typeIndex"), iAdd = reader.IndexOf("add"),
            iRemove = reader.IndexOf("remove"), iRaise = reader.IndexOf("raise"), iToken = reader.IndexOf("token");

        var span = bytes.Span;
        var result = ImmutableArray.CreateBuilder<Il2CppEventDefinition>(count);
        for (var i = 0; i < count; i++)
        {
            var rec = span.Slice(entry.Offset + (i * reader.Size), reader.Size);
            result.Add(new Il2CppEventDefinition(
                NameIndex: (int)reader.ReadSigned(rec, iName),
                TypeIndex: reader.ReadIndex(rec, iType),
                Add: (int)reader.ReadSigned(rec, iAdd),
                Remove: (int)reader.ReadSigned(rec, iRemove),
                Raise: (int)reader.ReadSigned(rec, iRaise),
                Token: (uint)reader.ReadUnsigned(rec, iToken)));
        }

        return result.MoveToImmutable();
    }

    /// <summary>Reads a raw single-column index table (<c>nestedTypes</c>, <c>interfaces</c>) — a
    /// synthetic one-field <c>[struct.*]</c> binding (schema remarks explain why) rather than a real
    /// Unity struct. Reads the one field unsigned via <see cref="StructReader.ReadIndex"/>, which is
    /// correct for both cases: a fixed-i32 field decodes exactly like a plain signed read (no width
    /// is ever narrow enough to hit the sentinel-decoding branches), and a compact <c>TypeIndex</c>
    /// field gets ADR-0008's -1-sentinel handling.</summary>
    private static ImmutableArray<int> ReadIndexArray(ReadOnlyMemory<byte> bytes, HeaderEntry entry, StructReader reader, int count)
    {
        var iValue = reader.IndexOf("value");
        var span = bytes.Span;
        var result = ImmutableArray.CreateBuilder<int>(count);
        for (var i = 0; i < count; i++)
        {
            var rec = span.Slice(entry.Offset + (i * reader.Size), reader.Size);
            result.Add(reader.ReadIndex(rec, iValue));
        }

        return result.MoveToImmutable();
    }

    private static ImmutableArray<Il2CppGenericContainer> ReadGenericContainers(
        ReadOnlyMemory<byte> bytes, HeaderEntry entry, StructReader reader, int count)
    {
        int iOwner = reader.IndexOf("ownerIndex"), iArgc = reader.IndexOf("type_argc"),
            iIsMethod = reader.IndexOf("is_method"), iParamStart = reader.IndexOf("genericParameterStart");

        var span = bytes.Span;
        var result = ImmutableArray.CreateBuilder<Il2CppGenericContainer>(count);
        for (var i = 0; i < count; i++)
        {
            var rec = span.Slice(entry.Offset + (i * reader.Size), reader.Size);
            result.Add(new Il2CppGenericContainer(
                OwnerIndex: (int)reader.ReadSigned(rec, iOwner),
                TypeArgc: (int)reader.ReadSigned(rec, iArgc),
                IsMethod: (int)reader.ReadSigned(rec, iIsMethod),
                GenericParameterStart: (int)reader.ReadSigned(rec, iParamStart)));
        }

        return result.MoveToImmutable();
    }

    private static ImmutableArray<Il2CppGenericParameter> ReadGenericParameters(
        ReadOnlyMemory<byte> bytes, HeaderEntry entry, StructReader reader, int count)
    {
        int iOwner = reader.IndexOf("ownerIndex"), iName = reader.IndexOf("nameIndex"),
            iConstraintsStart = reader.IndexOf("constraintsStart"), iConstraintsCount = reader.IndexOf("constraintsCount"),
            iNum = reader.IndexOf("num"), iFlags = reader.IndexOf("flags");

        var span = bytes.Span;
        var result = ImmutableArray.CreateBuilder<Il2CppGenericParameter>(count);
        for (var i = 0; i < count; i++)
        {
            var rec = span.Slice(entry.Offset + (i * reader.Size), reader.Size);
            result.Add(new Il2CppGenericParameter(
                OwnerIndex: reader.ReadIndex(rec, iOwner),
                NameIndex: (int)reader.ReadSigned(rec, iName),
                ConstraintsStart: (short)reader.ReadSigned(rec, iConstraintsStart),
                ConstraintsCount: (short)reader.ReadSigned(rec, iConstraintsCount),
                Num: (ushort)reader.ReadUnsigned(rec, iNum),
                Flags: (ushort)reader.ReadUnsigned(rec, iFlags)));
        }

        return result.MoveToImmutable();
    }

    private static ImmutableArray<Il2CppFieldDefaultValue> ReadFieldDefaultValues(
        ReadOnlyMemory<byte> bytes, HeaderEntry entry, StructReader reader, int count)
    {
        int iField = reader.IndexOf("fieldIndex"), iType = reader.IndexOf("typeIndex"), iData = reader.IndexOf("dataIndex");
        var span = bytes.Span;
        var result = ImmutableArray.CreateBuilder<Il2CppFieldDefaultValue>(count);
        for (var i = 0; i < count; i++)
        {
            var rec = span.Slice(entry.Offset + (i * reader.Size), reader.Size);
            result.Add(new Il2CppFieldDefaultValue(
                FieldIndex: (int)reader.ReadSigned(rec, iField),
                TypeIndex: reader.ReadIndex(rec, iType),
                DataIndex: (int)reader.ReadSigned(rec, iData)));
        }

        return result.MoveToImmutable();
    }

    private static ImmutableArray<Il2CppParameterDefaultValue> ReadParameterDefaultValues(
        ReadOnlyMemory<byte> bytes, HeaderEntry entry, StructReader reader, int count)
    {
        int iParam = reader.IndexOf("parameterIndex"), iType = reader.IndexOf("typeIndex"), iData = reader.IndexOf("dataIndex");
        var span = bytes.Span;
        var result = ImmutableArray.CreateBuilder<Il2CppParameterDefaultValue>(count);
        for (var i = 0; i < count; i++)
        {
            var rec = span.Slice(entry.Offset + (i * reader.Size), reader.Size);
            result.Add(new Il2CppParameterDefaultValue(
                ParameterIndex: reader.ReadIndex(rec, iParam),
                TypeIndex: reader.ReadIndex(rec, iType),
                DataIndex: (int)reader.ReadSigned(rec, iData)));
        }

        return result.MoveToImmutable();
    }
}
