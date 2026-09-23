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

        // Step 5: bind.
        var typeDefReader = StructReader.Bind(schema.GetStruct("Il2CppTypeDefinition"), compactWidths);
        var methodReader = StructReader.Bind(schema.GetStruct("Il2CppMethodDefinition"), compactWidths);
        var fieldReader = StructReader.Bind(schema.GetStruct("Il2CppFieldDefinition"), compactWidths);
        var paramReader = StructReader.Bind(schema.GetStruct("Il2CppParameterDefinition"), compactWidths);
        var imageReader = StructReader.Bind(schema.GetStruct("Il2CppImageDefinition"), compactWidths);
        var assemblyReader = StructReader.Bind(schema.GetStruct("Il2CppAssemblyDefinition"), compactWidths);

        // Step 6: read tables (IL2010/IL2011 per table).
        var typeDefCount = SanityChecks.CheckTableStride(bag, byName["typeDefinitions"], typeDefReader.Size, schema.Header.Entry);
        var methodCount = SanityChecks.CheckTableStride(bag, byName["methods"], methodReader.Size, schema.Header.Entry);
        var fieldCount = SanityChecks.CheckTableStride(bag, byName["fields"], fieldReader.Size, schema.Header.Entry);
        var paramCount = SanityChecks.CheckTableStride(bag, byName["parameters"], paramReader.Size, schema.Header.Entry);
        var imageCount = SanityChecks.CheckTableStride(bag, byName["images"], imageReader.Size, schema.Header.Entry);
        var assemblyCount = SanityChecks.CheckTableStride(bag, byName["assemblies"], assemblyReader.Size, schema.Header.Entry);

        if (typeDefCount is null || methodCount is null || fieldCount is null
            || paramCount is null || imageCount is null || assemblyCount is null)
        {
            // A struct-size mismatch makes every offset below unsafe to trust (doc 04 §3 step 6).
            return Result.Failure<MetadataFile>(bag);
        }

        var typeDefs = ReadTypeDefinitions(bytes, byName["typeDefinitions"], typeDefReader, typeDefCount.Value);
        var methods = ReadMethods(bytes, byName["methods"], methodReader, methodCount.Value);
        var fields = ReadFields(bytes, byName["fields"], fieldReader, fieldCount.Value);
        var parameters = ReadParameters(bytes, byName["parameters"], paramReader, paramCount.Value);
        var images = ReadImages(bytes, byName["images"], imageReader, imageCount.Value);
        var assemblies = ReadAssemblies(bytes, byName["assemblies"], assemblyReader, assemblyCount.Value);

        var stringsEntry = byName["strings"];
        var stringBlobBytes = bytes.Slice(stringsEntry.Offset, stringsEntry.Size);
        var capacityHint = (typeDefCount.Value * 2) + methodCount.Value + fieldCount.Value + paramCount.Value
            + imageCount.Value + assemblyCount.Value;
        var stringBlob = new StringBlob(stringBlobBytes, capacityHint, bag);

        // Step 7: validate (doc 04 §6).
        SanityChecks.CheckMethodCountCrossSum(bag, typeDefs, methodCount.Value);
        SanityChecks.CheckFieldCountCrossSum(bag, typeDefs, fieldCount.Value);
        SanityChecks.CheckParameterCountCrossSum(bag, methods, paramCount.Value);
        SanityChecks.CheckTypeCountCrossSum(bag, images, typeDefCount.Value);
        SanityChecks.CheckImageAssemblyCount(bag, imageCount.Value, assemblyCount.Value);
        ValidateRecords(bag, typeDefs, methods, fields, parameters, images, assemblies, stringsEntry.Size, stringBlob);

        if (bag.HasErrors)
        {
            return Result.Failure<MetadataFile>(bag);
        }

        var file = new MetadataFile(
            new MetadataVersion(versionNumber, null), schema, stringBlob,
            typeDefs, methods, fields, parameters, images, assemblies, compactWidths);
        return Result.Success(file, bag);
    }

    private static void ValidateRecords(
        DiagnosticBag bag,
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
            SanityChecks.CheckStringIndex(bag, "typeDefinitions", i, "nameIndex", t.NameIndex, stringBlobLength);
            SanityChecks.CheckStringIndex(bag, "typeDefinitions", i, "namespaceIndex", t.NamespaceIndex, stringBlobLength);
            SanityChecks.CheckTypeIndexSentinelOrNonNegative(bag, "typeDefinitions", i, "byvalTypeIndex", t.ByvalTypeIndex);
            SanityChecks.CheckTypeIndexSentinelOrNonNegative(bag, "typeDefinitions", i, "declaringTypeIndex", t.DeclaringTypeIndex);
            SanityChecks.CheckTypeIndexSentinelOrNonNegative(bag, "typeDefinitions", i, "parentIndex", t.ParentIndex);
            SanityChecks.CheckToken(bag, "typeDefinitions", i, t.Token);
        }

        for (var i = 0; i < methods.Length; i++)
        {
            var m = methods[i];
            SanityChecks.CheckStringIndex(bag, "methods", i, "nameIndex", m.NameIndex, stringBlobLength);
            SanityChecks.CheckTypeIndexSentinelOrNonNegative(bag, "methods", i, "returnType", m.ReturnType);
            SanityChecks.CheckToken(bag, "methods", i, m.Token);
        }

        for (var i = 0; i < fields.Length; i++)
        {
            var f = fields[i];
            SanityChecks.CheckStringIndex(bag, "fields", i, "nameIndex", f.NameIndex, stringBlobLength);
            SanityChecks.CheckTypeIndexSentinelOrNonNegative(bag, "fields", i, "typeIndex", f.TypeIndex);
            SanityChecks.CheckToken(bag, "fields", i, f.Token);
        }

        for (var i = 0; i < parameters.Length; i++)
        {
            var p = parameters[i];
            SanityChecks.CheckStringIndex(bag, "parameters", i, "nameIndex", p.NameIndex, stringBlobLength);
            SanityChecks.CheckTypeIndexSentinelOrNonNegative(bag, "parameters", i, "typeIndex", p.TypeIndex);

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
            SanityChecks.CheckStringIndex(bag, "images", i, "nameIndex", images[i].NameIndex, stringBlobLength);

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
                SanityChecks.CheckToken(bag, "images", i, images[i].Token);
            }
        }

        for (var i = 0; i < assemblies.Length; i++)
        {
            SanityChecks.CheckStringIndex(bag, "assemblies", i, "aname.nameIndex", assemblies[i].Name.NameIndex, stringBlobLength);
            if (!IsWithinStringBlob(assemblies[i].Name.NameIndex, stringBlobLength)
                || !IsGeneratedPseudoImageName(strings.Get(assemblies[i].Name.NameIndex)))
            {
                SanityChecks.CheckToken(bag, "assemblies", i, assemblies[i].Token);
                SanityChecks.CheckToken(bag, "assemblies", i, assemblies[i].ModuleToken);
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
}
