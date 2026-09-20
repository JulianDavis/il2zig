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
/// real second opinion, not the same arithmetic read twice.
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

    private const int TypeDefinitionsIndex = 19;
    private const int ImagesIndex = 20;
    private const int AssembliesIndex = 21;
    private const int MethodsIndex = 5;
    private const int FieldsIndex = 11;
    private const int ParametersIndex = 10;
    private const int StringsIndex = 2;

    // Struct strides re-typed from Layout/MetadataStructs.cs's provenance comments, independently.
    private const int TypeDefinitionSize = 82;
    private const int MethodDefinitionSize = 32;
    private const int FieldDefinitionSize = 12;
    private const int ParameterDefinitionSize = 12;
    private const int ImageDefinitionSize = 36;
    private const int AssemblyDefinitionSize = 68;

    // Byte offsets within one Il2CppTypeDefinition record (82 bytes).
    private const int TypeDef_NameIndex = 0x00;
    private const int TypeDef_NamespaceIndex = 0x04;
    private const int TypeDef_ByvalTypeIndex = 0x08;
    private const int TypeDef_ParentIndex = 0x10;
    private const int TypeDef_MethodCount = 0x3A;
    private const int TypeDef_FieldCount = 0x3E;
    private const int TypeDef_Token = 0x4E;

    // Byte offsets within one Il2CppMethodDefinition record (32 bytes).
    private const int Method_NameIndex = 0x00;
    private const int Method_ReturnType = 0x06;
    private const int Method_Token = 0x14;
    private const int Method_ParameterCount = 0x1E;

    // Byte offsets within one Il2CppFieldDefinition record (12 bytes).
    private const int Field_NameIndex = 0x00;
    private const int Field_TypeIndex = 0x04;
    private const int Field_Token = 0x08;

    // Byte offsets within one Il2CppParameterDefinition record (12 bytes).
    private const int Param_NameIndex = 0x00;
    private const int Param_Token = 0x04;
    private const int Param_TypeIndex = 0x08;

    // Byte offsets within one Il2CppImageDefinition record (36 bytes).
    //
    // Image_TypeCount was 0x20 until M1. That was wrong, and it is worth saying why this file did
    // not catch it: re-typing a constant independently of the writer only defends against a typo,
    // not against the writer and the verifier inheriting the same mistaken derivation. Both read
    // 0x1C/0x20 — a pair that really does form a gap-free chain in the real file, but which counts
    // custom attributes, not types. Against a fixture, IL2015 then compared the forge's own
    // typeCount against the forge's own typeDefinitions count and agreed with itself. The real
    // file is the only thing that could have settled it, and it did.
    private const int Image_NameIndex = 0x00;
    private const int Image_TypeCount = 0x0A;

    // Byte offsets within one Il2CppAssemblyDefinition record (68 bytes).
    private const int Assembly_Token = 0x04;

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

        // IL2010: size % structSize == 0 for every fixed-stride table this fixture forge writes.
        CheckStride(bag, sections, TypeDefinitionsIndex, TypeDefinitionSize);
        CheckStride(bag, sections, MethodsIndex, MethodDefinitionSize);
        CheckStride(bag, sections, FieldsIndex, FieldDefinitionSize);
        CheckStride(bag, sections, ParametersIndex, ParameterDefinitionSize);
        CheckStride(bag, sections, ImagesIndex, ImageDefinitionSize);
        CheckStride(bag, sections, AssembliesIndex, AssemblyDefinitionSize);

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

        var typeDefCount = typeDefSize / TypeDefinitionSize;
        var methodCount = methodsSize / MethodDefinitionSize;
        var fieldCount = fieldsSize / FieldDefinitionSize;
        var paramCount = paramsSize / ParameterDefinitionSize;
        var imageCount = imagesSize / ImageDefinitionSize;
        var assemblyCount = assembliesSize / AssemblyDefinitionSize;

        // IL2018: images.Count == assemblies.Count (v24+).
        if (imageCount != assemblyCount)
        {
            bag.Add(Severity.Error, "IL2018",
                $"images.Count ({imageCount}) != assemblies.Count ({assemblyCount})");
        }

        // IL2012/IL2013: Σ typeDef.method_count == methods.Count, Σ typeDef.field_count == fields.Count.
        long methodCountSum = 0;
        long fieldCountSum = 0;
        for (var i = 0; i < typeDefCount; i++)
        {
            var rec = data.Slice(typeDefOffset + (i * TypeDefinitionSize), TypeDefinitionSize);
            methodCountSum += BinaryPrimitives.ReadUInt16LittleEndian(rec.Slice(TypeDef_MethodCount, 2));
            fieldCountSum += BinaryPrimitives.ReadUInt16LittleEndian(rec.Slice(TypeDef_FieldCount, 2));

            CheckStringIndex(bag, "IL2016", "typeDefinitions", i, "nameIndex",
                BinaryPrimitives.ReadInt32LittleEndian(rec.Slice(TypeDef_NameIndex, 4)), stringsSize);
            CheckStringIndex(bag, "IL2016", "typeDefinitions", i, "namespaceIndex",
                BinaryPrimitives.ReadInt32LittleEndian(rec.Slice(TypeDef_NamespaceIndex, 4)), stringsSize);
            CheckTypeIndex(bag, "typeDefinitions", i, "byvalTypeIndex",
                BinaryPrimitives.ReadInt32LittleEndian(rec.Slice(TypeDef_ByvalTypeIndex, 4)));
            CheckTypeIndex(bag, "typeDefinitions", i, "parentIndex",
                BinaryPrimitives.ReadInt32LittleEndian(rec.Slice(TypeDef_ParentIndex, 4)));
            CheckToken(bag, "typeDefinitions", i,
                BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(TypeDef_Token, 4)));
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

        // IL2014: Σ method.parameterCount == parameters.Count.
        long parameterCountSum = 0;
        for (var i = 0; i < methodCount; i++)
        {
            var rec = data.Slice(methodsOffset + (i * MethodDefinitionSize), MethodDefinitionSize);
            parameterCountSum += BinaryPrimitives.ReadUInt16LittleEndian(rec.Slice(Method_ParameterCount, 2));

            CheckStringIndex(bag, "IL2016", "methods", i, "nameIndex",
                BinaryPrimitives.ReadInt32LittleEndian(rec.Slice(Method_NameIndex, 4)), stringsSize);
            CheckTypeIndex(bag, "methods", i, "returnType",
                BinaryPrimitives.ReadInt32LittleEndian(rec.Slice(Method_ReturnType, 4)));
            CheckToken(bag, "methods", i,
                BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(Method_Token, 4)));
        }

        if (parameterCountSum != paramCount)
        {
            bag.Add(Severity.Error, "IL2014",
                $"Σ method.parameterCount ({parameterCountSum}) != parameters.Count ({paramCount})");
        }

        // IL2015: Σ image.typeCount == typeDefinitions.Count.
        long typeCountSum = 0;
        for (var i = 0; i < imageCount; i++)
        {
            var rec = data.Slice(imagesOffset + (i * ImageDefinitionSize), ImageDefinitionSize);
            typeCountSum += BinaryPrimitives.ReadInt32LittleEndian(rec.Slice(Image_TypeCount, 4));
            CheckStringIndex(bag, "IL2016", "images", i, "nameIndex",
                BinaryPrimitives.ReadInt32LittleEndian(rec.Slice(Image_NameIndex, 4)), stringsSize);
        }

        if (typeCountSum != typeDefCount)
        {
            bag.Add(Severity.Error, "IL2015",
                $"Σ image.typeCount ({typeCountSum}) != typeDefinitions.Count ({typeDefCount})");
        }

        for (var i = 0; i < fieldCount; i++)
        {
            var rec = data.Slice(fieldsOffset + (i * FieldDefinitionSize), FieldDefinitionSize);
            CheckStringIndex(bag, "IL2016", "fields", i, "nameIndex",
                BinaryPrimitives.ReadInt32LittleEndian(rec.Slice(Field_NameIndex, 4)), stringsSize);
            CheckTypeIndex(bag, "fields", i, "typeIndex",
                BinaryPrimitives.ReadInt32LittleEndian(rec.Slice(Field_TypeIndex, 4)));
            CheckToken(bag, "fields", i,
                BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(Field_Token, 4)));
        }

        for (var i = 0; i < paramCount; i++)
        {
            var rec = data.Slice(paramsOffset + (i * ParameterDefinitionSize), ParameterDefinitionSize);
            CheckStringIndex(bag, "IL2016", "parameters", i, "nameIndex",
                BinaryPrimitives.ReadInt32LittleEndian(rec.Slice(Param_NameIndex, 4)), stringsSize);
            CheckTypeIndex(bag, "parameters", i, "typeIndex",
                BinaryPrimitives.ReadInt32LittleEndian(rec.Slice(Param_TypeIndex, 4)));
            CheckToken(bag, "parameters", i,
                BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(Param_Token, 4)));
        }

        for (var i = 0; i < assemblyCount; i++)
        {
            var rec = data.Slice(assembliesOffset + (i * AssemblyDefinitionSize), AssemblyDefinitionSize);
            CheckToken(bag, "assemblies", i,
                BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(Assembly_Token, 4)));
        }

        return bag;
    }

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
