using System.Buffers.Binary;
using Il2Zig.Core.Diagnostics;

namespace Il2Zig.Fixtures;

/// <summary>
/// Walks a produced <c>global-metadata.dat</c> byte array and checks every hard gate in doc
/// 04-metadata-reader.md §6 (IL2001–IL2019) that applies to a v39 file with no real reader yet.
/// </summary>
/// <remarks>
/// <para>
/// <b>Deliberately independent of the writer.</b> Every constant and offset in this file is
/// re-typed from the same v39 derivation recorded in <c>Layout/MetadataStructs.cs</c> and
/// <c>Layout/MetadataConstants.cs</c> — this file does not reference
/// <see cref="Il2Zig.Fixtures.Layout.MetadataConstants"/> or any <c>Layout/*Record</c> type, and
/// must not start to. If it did, a bug in the writer's layout constants would verify itself: the
/// whole point of doc 11 §2's fixture forge is that a fixture is ground truth, which requires a
/// real second opinion, not the same arithmetic read twice. ADR-0008's compact-index width
/// resolution (<see cref="GetIndexSize"/> below) is re-typed here for exactly the same reason — it
/// must not call <c>Il2Zig.Core.Metadata.CompactIndexResolver</c> or
/// <c>Il2Zig.Fixtures.Layout.CompactIndexSizing</c>.
/// </para>
/// <para>
/// <b>What this cannot check without the M1 reader:</b> global-metadata.dat's header has no
/// "types" table (doc 04 has no `types` header entry either, and the real v39 file confirms it —
/// see the remarks on <see cref="TypeRefEntry"/>). Every <c>TypeIndex</c>-typed field
/// (<c>byvalTypeIndex</c>, <c>parentIndex</c>, a field/parameter/return type's <c>typeIndex</c>)
/// therefore cannot be bounds-checked against a real table from these bytes alone — the true
/// IL2017 check needs the binary-side <c>Il2CppMetadataRegistration.types</c> array, which is
/// T-2's PE, not this file. This verifier's IL2017 check is weakened accordingly: it only asserts
/// every such value is <c>-1</c> or non-negative, never that it is in bounds.
/// </para>
/// </remarks>
public static class FixtureVerifier
{
    private const uint ExpectedSanity = 0xFAB11BAF;
    private const int ExpectedVersion = 39;
    private const int SectionCount = 31;
    private const int HeaderEntrySize = 12; // Il2CppSectionMetadata { int32 offset, size, count; } — ADR-0007.
    private const int FixedHeaderSize = 8; // sanity:u32 + version:i32
    private const int HeaderSize = FixedHeaderSize + (SectionCount * HeaderEntrySize); // 380

    // Section order re-typed from the v39 derivation (docs/appendix/metadata-version-matrix.md
    // §v39 / ADR-0007), independently of Layout/MetadataConstants.TableOrder.
    private static readonly string[] SectionNames =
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

    private const int ParametersIndex = 10;
    private const int GenericContainersIndex = 14;
    private const int InterfaceOffsetsIndex = 18;
    private const int TypeDefinitionsIndex = 19;
    private const int ImagesIndex = 20;
    private const int AssembliesIndex = 21;
    private const int MethodsIndex = 5;
    private const int FieldsIndex = 11;
    private const int StringsIndex = 2;

    // Fixed (non-compact) field byte-offsets within one Il2CppAssemblyDefinition record (68 bytes
    // regardless of any compact width — nothing in this struct is compact, ADR-0008).
    private const int AssemblyDefinitionSize = 68;
    private const int Assembly_Token = 0x04;

    // Il2CppGenericContainer: 4×i32, fixed regardless of any compact width — this struct is not in
    // MetadataDeserialization.cpp at all (GlobalMetadataFileInternals.h declares it as four plain
    // int32_t fields), so ADR-0008 never narrows it. Re-typed independently of
    // Layout/MetadataStructs.cs's Il2CppGenericContainerRecord.
    private const int GenericContainerSize = 16;

    /// <summary>
    /// ADR-0008's <c>GetIndexSize</c>, re-typed independently a THIRD time (the reader has one, the
    /// writer has one, this is the verifier's own) — 1 byte if <paramref name="elementCount"/>
    /// &lt;= 255, 2 if &lt;= 65535, else 4.
    /// </summary>
    private static int GetIndexSize(int elementCount) => elementCount <= 255 ? 1 : elementCount <= 65535 ? 2 : 4;

    public static DiagnosticBag Verify(ReadOnlySpan<byte> data)
    {
        var bag = new DiagnosticBag();

        if (data.Length < FixedHeaderSize)
        {
            bag.Add(Severity.Error, "IL2001", "file too short to contain a sanity/version header",
                $"length={data.Length}");
            return bag;
        }

        var sanity = BinaryPrimitives.ReadUInt32LittleEndian(data[..4]);
        if (sanity != ExpectedSanity)
        {
            bag.Add(Severity.Error, "IL2001",
                $"metadata sanity check failed: expected 0x{ExpectedSanity:X8}, got 0x{sanity:X8}",
                suggestion: "check for encrypted metadata (doc 03 §5.2)");
        }

        var version = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(4, 4));
        if (version != ExpectedVersion)
        {
            bag.Add(Severity.Error, "IL2001",
                $"unexpected metadata version: expected {ExpectedVersion}, got {version}");
        }

        if (data.Length < HeaderSize)
        {
            bag.Add(Severity.Error, "IL2002",
                $"file too short to contain the {SectionCount}-entry header",
                $"length={data.Length}, need >= {HeaderSize}");
            return bag;
        }

        var sections = new (int Offset, int Size, int Count)[SectionCount];
        for (var i = 0; i < SectionCount; i++)
        {
            var b = FixedHeaderSize + (i * HeaderEntrySize);
            var offset = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(b, 4));
            var size = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(b + 4, 4));
            var count = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(b + 8, 4));
            sections[i] = (offset, size, count);

            if (offset < 0 || size < 0 || offset > data.Length || (long)offset + size > data.Length)
            {
                bag.Add(Severity.Error, "IL2002",
                    $"section '{SectionNames[i]}' offset+size exceeds file length",
                    $"offset={offset} size={size} fileLength={data.Length}");
            }
        }

        // IL2003: no two non-empty sections overlap.
        var nonEmpty = sections
            .Select((s, i) => (s.Offset, s.Size, Name: SectionNames[i]))
            .Where(s => s.Size > 0)
            .OrderBy(s => s.Offset)
            .ToArray();
        for (var i = 1; i < nonEmpty.Length; i++)
        {
            if (nonEmpty[i].Offset < nonEmpty[i - 1].Offset + nonEmpty[i - 1].Size)
            {
                bag.Add(Severity.Error, "IL2003",
                    $"sections '{nonEmpty[i - 1].Name}' and '{nonEmpty[i].Name}' overlap",
                    $"{nonEmpty[i - 1].Name}=[{nonEmpty[i - 1].Offset},{nonEmpty[i - 1].Offset + nonEmpty[i - 1].Size}) "
                    + $"{nonEmpty[i].Name}=[{nonEmpty[i].Offset},{nonEmpty[i].Offset + nonEmpty[i].Size})");
            }
        }

        // ADR-0008: resolve every compact index kind's width, independently of both the reader and
        // the writer, from the same header entries a real reader would use.
        var typeDefinitionIndexWidth = GetIndexSize(sections[TypeDefinitionsIndex].Count);
        var genericContainerIndexWidth = GetIndexSize(sections[GenericContainersIndex].Count);
        var parameterIndexWidth = GetIndexSize(sections[ParametersIndex].Count);
        var typeIndexWidth = InferTypeIndexWidth(bag, sections[InterfaceOffsetsIndex]);
        if (typeIndexWidth is null)
        {
            // IL2010 already added by InferTypeIndexWidth — nothing further can be trusted.
            return bag;
        }

        var typeDefinitionSize = 8 + (3 * typeIndexWidth.Value) + genericContainerIndexWidth + 4 + 32 + 16 + 8;
        var methodDefinitionSize = 4 + typeDefinitionIndexWidth + typeIndexWidth.Value + 4 + parameterIndexWidth + genericContainerIndexWidth + 4 + 8;
        var fieldDefinitionSize = 4 + typeIndexWidth.Value + 4;
        var parameterDefinitionSize = 4 + 4 + typeIndexWidth.Value;
        var imageDefinitionSize = 4 + typeDefinitionIndexWidth + 4 + typeDefinitionIndexWidth + 4 + 4 + 4 + 4 + 4 + 4;

        // IL2010: size % structSize == 0 for every fixed-stride table this fixture forge writes.
        CheckStride(bag, sections, TypeDefinitionsIndex, typeDefinitionSize);
        CheckStride(bag, sections, MethodsIndex, methodDefinitionSize);
        CheckStride(bag, sections, FieldsIndex, fieldDefinitionSize);
        CheckStride(bag, sections, ParametersIndex, parameterDefinitionSize);
        CheckStride(bag, sections, ImagesIndex, imageDefinitionSize);
        CheckStride(bag, sections, AssembliesIndex, AssemblyDefinitionSize);
        CheckStride(bag, sections, GenericContainersIndex, GenericContainerSize);

        // ADR-0008: the header's own count must also agree with size/structSize for
        // genericContainers — same "ground truth" requirement doc 11 §2 makes of every other
        // table, now that the forge writes real records here instead of a bare count.
        var (_, genericContainersSize, genericContainersCount) = sections[GenericContainersIndex];
        if (genericContainersSize % GenericContainerSize == 0 && genericContainersSize / GenericContainerSize != genericContainersCount)
        {
            bag.Add(Severity.Error, "IL2011",
                $"table 'genericContainers': size/structSize = {genericContainersSize / GenericContainerSize}, "
                    + $"but the file's own header count is {genericContainersCount}");
        }

        if (bag.HasErrors)
        {
            // A broken header or a struct-size mismatch makes every offset below unsafe to trust —
            // stop here rather than reading garbage as if it were records.
            return bag;
        }

        var (typeDefOffset, typeDefSize, _) = sections[TypeDefinitionsIndex];
        var (methodsOffset, methodsSize, _) = sections[MethodsIndex];
        var (fieldsOffset, fieldsSize, _) = sections[FieldsIndex];
        var (paramsOffset, paramsSize, _) = sections[ParametersIndex];
        var (imagesOffset, imagesSize, _) = sections[ImagesIndex];
        var (assembliesOffset, assembliesSize, _) = sections[AssembliesIndex];
        var (stringsOffset, stringsSize, _) = sections[StringsIndex];
        _ = stringsOffset;

        var typeDefCount = typeDefSize / typeDefinitionSize;
        var methodCount = methodsSize / methodDefinitionSize;
        var fieldCount = fieldsSize / fieldDefinitionSize;
        var paramCount = paramsSize / parameterDefinitionSize;
        var imageCount = imagesSize / imageDefinitionSize;
        var assemblyCount = assembliesSize / AssemblyDefinitionSize;

        // IL2018: images.Count == assemblies.Count (v24+).
        if (imageCount != assemblyCount)
        {
            bag.Add(Severity.Error, "IL2018",
                $"images.Count ({imageCount}) != assemblies.Count ({assemblyCount})");
        }

        // Il2CppTypeDefinition field offsets (ADR-0008: byvalTypeIndex/declaringTypeIndex/
        // parentIndex/genericContainerIndex are all compact, so their offsets depend on the
        // resolved widths above, not fixed constants).
        var typeDef_ByvalTypeIndex = 8;
        var typeDef_MethodCount = 8 + (3 * typeIndexWidth.Value) + genericContainerIndexWidth + 4 + 32;
        var typeDef_FieldCount = typeDef_MethodCount + 2 + 2;
        var typeDef_Token = typeDefinitionSize - 4;

        // IL2012/IL2013: Σ typeDef.method_count == methods.Count, Σ typeDef.field_count == fields.Count.
        long methodCountSum = 0;
        long fieldCountSum = 0;
        for (var i = 0; i < typeDefCount; i++)
        {
            var rec = data.Slice(typeDefOffset + (i * typeDefinitionSize), typeDefinitionSize);
            methodCountSum += BinaryPrimitives.ReadUInt16LittleEndian(rec.Slice(typeDef_MethodCount, 2));
            fieldCountSum += BinaryPrimitives.ReadUInt16LittleEndian(rec.Slice(typeDef_FieldCount, 2));

            CheckStringIndex(bag, "IL2016", "typeDefinitions", i, "nameIndex",
                BinaryPrimitives.ReadInt32LittleEndian(rec.Slice(0, 4)), stringsSize);
            CheckStringIndex(bag, "IL2016", "typeDefinitions", i, "namespaceIndex",
                BinaryPrimitives.ReadInt32LittleEndian(rec.Slice(4, 4)), stringsSize);
            CheckTypeIndex(bag, "typeDefinitions", i, "byvalTypeIndex",
                ReadIndex(rec, typeDef_ByvalTypeIndex, typeIndexWidth.Value));
            CheckTypeIndex(bag, "typeDefinitions", i, "parentIndex",
                ReadIndex(rec, 8 + (2 * typeIndexWidth.Value), typeIndexWidth.Value));
            CheckToken(bag, "typeDefinitions", i,
                BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(typeDef_Token, 4)));
        }

        if (methodCountSum != methodCount)
        {
            bag.Add(Severity.Error, "IL2012",
                $"Σ typeDef.method_count ({methodCountSum}) != methods.Count ({methodCount})");
        }

        if (fieldCountSum != fieldCount)
        {
            bag.Add(Severity.Error, "IL2013",
                $"Σ typeDef.field_count ({fieldCountSum}) != fields.Count ({fieldCount})");
        }

        // Il2CppMethodDefinition field offsets.
        var method_ReturnType = 4 + typeDefinitionIndexWidth;
        var method_Token = method_ReturnType + typeIndexWidth.Value + 4 + parameterIndexWidth + genericContainerIndexWidth;
        var method_ParameterCount = methodDefinitionSize - 2;

        // IL2014: Σ method.parameterCount == parameters.Count.
        long parameterCountSum = 0;
        for (var i = 0; i < methodCount; i++)
        {
            var rec = data.Slice(methodsOffset + (i * methodDefinitionSize), methodDefinitionSize);
            parameterCountSum += BinaryPrimitives.ReadUInt16LittleEndian(rec.Slice(method_ParameterCount, 2));

            CheckStringIndex(bag, "IL2016", "methods", i, "nameIndex",
                BinaryPrimitives.ReadInt32LittleEndian(rec.Slice(0, 4)), stringsSize);
            CheckTypeIndex(bag, "methods", i, "returnType",
                ReadIndex(rec, method_ReturnType, typeIndexWidth.Value));
            CheckToken(bag, "methods", i,
                BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(method_Token, 4)));
        }

        if (parameterCountSum != paramCount)
        {
            bag.Add(Severity.Error, "IL2014",
                $"Σ method.parameterCount ({parameterCountSum}) != parameters.Count ({paramCount})");
        }

        // Il2CppImageDefinition field offsets: nameIndex(4), assemblyIndex(4), typeStart(W), ...
        var image_TypeCount = 8 + typeDefinitionIndexWidth;

        // IL2015: Σ image.typeCount == typeDefinitions.Count.
        long typeCountSum = 0;
        for (var i = 0; i < imageCount; i++)
        {
            var rec = data.Slice(imagesOffset + (i * imageDefinitionSize), imageDefinitionSize);
            typeCountSum += BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(image_TypeCount, 4));
            CheckStringIndex(bag, "IL2016", "images", i, "nameIndex",
                BinaryPrimitives.ReadInt32LittleEndian(rec.Slice(0, 4)), stringsSize);
        }

        if (typeCountSum != typeDefCount)
        {
            bag.Add(Severity.Error, "IL2015",
                $"Σ image.typeCount ({typeCountSum}) != typeDefinitions.Count ({typeDefCount})");
        }

        // Il2CppFieldDefinition: nameIndex(4), typeIndex(W), token(4).
        for (var i = 0; i < fieldCount; i++)
        {
            var rec = data.Slice(fieldsOffset + (i * fieldDefinitionSize), fieldDefinitionSize);
            CheckStringIndex(bag, "IL2016", "fields", i, "nameIndex",
                BinaryPrimitives.ReadInt32LittleEndian(rec.Slice(0, 4)), stringsSize);
            CheckTypeIndex(bag, "fields", i, "typeIndex", ReadIndex(rec, 4, typeIndexWidth.Value));
            CheckToken(bag, "fields", i,
                BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(4 + typeIndexWidth.Value, 4)));
        }

        // Il2CppParameterDefinition: nameIndex(4), token(4), typeIndex(W).
        for (var i = 0; i < paramCount; i++)
        {
            var rec = data.Slice(paramsOffset + (i * parameterDefinitionSize), parameterDefinitionSize);
            CheckStringIndex(bag, "IL2016", "parameters", i, "nameIndex",
                BinaryPrimitives.ReadInt32LittleEndian(rec.Slice(0, 4)), stringsSize);
            CheckTypeIndex(bag, "parameters", i, "typeIndex", ReadIndex(rec, 8, typeIndexWidth.Value));
            CheckToken(bag, "parameters", i,
                BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(4, 4)));
        }

        for (var i = 0; i < assemblyCount; i++)
        {
            var rec = data.Slice(assembliesOffset + (i * AssemblyDefinitionSize), AssemblyDefinitionSize);
            CheckToken(bag, "assemblies", i,
                BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(Assembly_Token, 4)));
        }

        return bag;
    }

    /// <summary>
    /// ADR-0008's <c>infer_from</c>, re-typed independently: solves <c>TypeIndex</c>'s width from
    /// <c>interfaceOffsets</c>' own stride (<c>Il2CppInterfaceOffsetPair</c> is <c>{ TypeIndex,
    /// i32 }</c>, so width = stride - 4). Adds <c>IL2010</c> and returns <c>null</c> if the table is
    /// empty or the solved width isn't 1, 2 or 4 — the forge always writes exactly one dummy
    /// interfaceOffsets record (see <c>MetadataWriter.WriteInterfaceOffsets</c>), so an empty table
    /// here means the fixture itself is broken, not a normal "try the next struct" case.
    /// </summary>
    private static int? InferTypeIndexWidth(DiagnosticBag bag, (int Offset, int Size, int Count) interfaceOffsets)
    {
        if (interfaceOffsets.Count <= 0 || interfaceOffsets.Size % interfaceOffsets.Count != 0)
        {
            bag.Add(Severity.Error, "IL2010",
                "interfaceOffsets is empty or not evenly divisible; cannot infer TypeIndex's width.");
            return null;
        }

        var stride = interfaceOffsets.Size / interfaceOffsets.Count;
        var width = stride - 4;
        if (width is 1 or 2 or 4)
        {
            return width;
        }

        bag.Add(Severity.Error, "IL2010",
            $"interfaceOffsets stride {stride} does not imply a valid TypeIndex width (stride - 4 = {width}).");
        return null;
    }

    /// <summary>Reads a compact index field at <paramref name="offset"/>/<paramref name="width"/>,
    /// unsigned, with the all-ones sentinel for that width decoding to -1 — Unity's own
    /// <c>ReadIndex&lt;T&gt;</c> convention, re-typed independently (see remarks at the top of this
    /// class).</summary>
    private static int ReadIndex(ReadOnlySpan<byte> rec, int offset, int width) => width switch
    {
        1 => rec[offset] == 0xFF ? -1 : rec[offset],
        2 => BinaryPrimitives.ReadUInt16LittleEndian(rec.Slice(offset, 2)) is 0xFFFF ? -1 : BinaryPrimitives.ReadUInt16LittleEndian(rec.Slice(offset, 2)),
        4 => BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(offset, 4)) == 0xFFFFFFFF ? -1 : (int)BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(offset, 4)),
        _ => throw new ArgumentOutOfRangeException(nameof(width), width, "compact index width must be 1, 2 or 4."),
    };

    private static void CheckStride(DiagnosticBag bag, (int Offset, int Size, int Count)[] sections, int sectionIndex, int structSize)
    {
        var (_, size, _) = sections[sectionIndex];
        if (size % structSize != 0)
        {
            bag.Add(Severity.Error, "IL2010",
                $"table '{SectionNames[sectionIndex]}' size {size} is not a multiple of struct size {structSize}",
                suggestion: "wrong metadata version?");
        }
    }

    /// <summary>IL2016: every StringIndex must be within the string blob.</summary>
    private static void CheckStringIndex(DiagnosticBag bag, string code, string table, int recordIndex, string field, int value, int stringsSize)
    {
        if (value < 0 || value >= stringsSize)
        {
            bag.Add(Severity.Error, code,
                $"{table}[{recordIndex}].{field} = {value} is out of range for the string blob (size {stringsSize})");
        }
    }

    /// <summary>
    /// IL2017, weakened: without the binary-side <c>types</c> array (see the remarks at the top of
    /// this class), the best this verifier can assert from global-metadata.dat bytes alone is that
    /// a TypeIndex is the documented "no value" sentinel or a non-negative candidate index — not
    /// that it is actually in bounds.
    /// </summary>
    private static void CheckTypeIndex(DiagnosticBag bag, string table, int recordIndex, string field, int value)
    {
        if (value < -1)
        {
            bag.Add(Severity.Error, "IL2017",
                $"{table}[{recordIndex}].{field} = {value} is neither -1 (no value) nor a non-negative index");
        }
    }

    /// <summary>IL2019: every token's rid must be >= 1.</summary>
    private static void CheckToken(DiagnosticBag bag, string table, int recordIndex, uint token)
    {
        var rid = token & 0x00FF_FFFF;
        if (rid < 1)
        {
            bag.Add(Severity.Error, "IL2019",
                $"{table}[{recordIndex}].token = 0x{token:X8} has rid {rid} < 1");
        }
    }
}
