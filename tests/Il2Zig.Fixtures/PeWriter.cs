using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;
using Il2Zig.Fixtures.Layout;

namespace Il2Zig.Fixtures;

/// <summary>
/// T-2 (doc 11 §2): writes a synthetic, valid PE32+ x64 <c>GameAssembly.dll</c> that plants
/// matching binary-side data for a resolved <see cref="Fixture"/> — the two registration structs,
/// the <c>types</c> array closing the seam <see cref="TypeRefEntry"/>'s remarks describe, method
/// code stubs at every <see cref="FixtureMethod.Rva"/>, and an export table containing
/// <c>il2cpp_init</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Three sections</b> (doc 11 §2): <c>.text</c> (executable — method stubs + export-function
/// stubs), <c>.rdata</c> (read-only — export tables, name strings, the <c>Il2CppType</c> array,
/// <c>Il2CppTypeDefinitionSizes</c> array), <c>.data</c> (read-write — the two registration
/// structs, <c>Il2CppCodeGenModule</c> per image, method-pointer arrays, field-offset arrays).
/// <c>.data</c> deliberately reserves extra address space beyond its raw content
/// (<see cref="ZeroTailExtraBytes"/>) so <c>PeImageTests</c> has a real zero-filled tail to read
/// through, per doc 05 §3 / doc 03 §4.3.
/// </para>
/// <para>
/// <b>Address-space layout is two-pass.</b> <c>.text</c> is built first and is entirely
/// self-contained (method/export stubs, no pointers out), so its size — and therefore
/// <c>.rdata</c>'s base VA — is known before a single <c>.rdata</c> byte is written. Content within
/// a section is always written leaf-first (strings and inline records before the pointer arrays
/// that reference them), so every pointer field can be written with its final, real VA at the
/// moment it's appended — <b>except</b> the two registration structs, which every
/// <c>Il2CppCodeGenModule</c> must back-point to (doc 05 §5.2's "codeGenModules[i]-&gt;codeRegistration
/// points back at the candidate itself" self-consistency check) but which themselves reference data
/// written after them (the codeGenModules pointer array, the field-offsets arrays). Those two are
/// <c>Reserve</c>d at the very start of <c>.data</c> — fixing their VAs immediately — and their
/// actual bytes are patched in with <see cref="SectionBuilder.Overwrite"/> once everything they
/// reference has a VA. No other forward reference exists anywhere in this writer.
/// </para>
/// <para>
/// <b><see cref="FieldOffsetMode.Values"/>'s indexing is a documented guess, not a doc-cited fact.</b>
/// Doc 05 §6 describes the two representations (<c>int32_t**</c> per-type vs. a flat
/// <c>int32_t*</c>) but is explicit that mode <i>detection</i> (B-6) is a separate, later task, and
/// doesn't pin down exactly how the flat array is indexed. This writer indexes it by global
/// <see cref="FixtureField.FieldIndex"/> (one slot per field in the whole fixture, in table order) —
/// the simplest reading that's internally self-consistent and gives B-6's future fixture something
/// concrete to detect against. If the real semantics turn out to differ (e.g. per-type with only a
/// single-field optimisation), only this method's Values-mode branch needs to change; nothing else
/// depends on the choice. Flagged for the reviewer per the task brief.
/// </para>
/// </remarks>
internal static class PeWriter
{
    /// <summary>How far <c>.data</c>'s <c>VirtualSize</c> is allowed to exceed its raw content —
    /// deliberately large relative to <see cref="PeConstants.FileAlignment"/> so the gap survives
    /// file-alignment rounding and is unambiguously a real zero-filled tail.</summary>
    private const int ZeroTailExtraBytes = 0x800;

    // A representative slice of the il2cpp-api-functions.h surface (doc 04 §7) — enough to give
    // PeImageTests something realistic to look up by name, with il2cpp_init first since doc 05 §3's
    // B-1 acceptance criterion names it specifically.
    private static readonly string[] ExportNames =
    [
        "il2cpp_init",
        "il2cpp_class_from_name",
        "il2cpp_domain_get",
        "il2cpp_object_new",
        "il2cpp_string_new",
        "il2cpp_thread_attach",
    ];

    public static (byte[] Bytes, FixtureBinary Binary) Write(
        IReadOnlyList<FixtureImage> images,
        IReadOnlyList<FixtureType> types,
        IReadOnlyList<FixtureMethod> methods,
        IReadOnlyList<FixtureField> fields,
        IReadOnlyList<TypeRefEntry> typeRefs,
        FieldOffsetMode fieldOffsetMode,
        bool exportRegistrationSymbols = false)
    {
        var imageBase = PeConstants.DefaultImageBase;
        uint Rva(ulong va) => checked((uint)(va - imageBase));

        // ---- .text: method stubs + export-function stubs. Self-contained; built first so its
        // size (hence .rdata's base VA) is known before anything else is written. ----
        const uint textRva = PeConstants.SectionAlignment;
        var textBaseVa = imageBase + textRva;

        var minRva = methods.Count > 0 ? methods.Min(m => m.Rva) : (int)textRva;
        if (methods.Count > 0 && minRva < (int)textRva)
        {
            throw new ArgumentOutOfRangeException(nameof(methods),
                $"method RVA 0x{minRva:X} is below .text's start (0x{textRva:X}); every FixtureMethod.Rva must be >= 0x{textRva:X}.");
        }

        var methodRegionEnd = methods.Count > 0 ? methods.Max(m => m.Rva) - (int)textRva + 0x10 : 0x100;
        var exportStubsBase = AlignUp(methodRegionEnd, 0x10);
        var exportStubOffset = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < ExportNames.Length; i++)
        {
            exportStubOffset[ExportNames[i]] = exportStubsBase + (i * 0x10);
        }

        var textContentLength = AlignUp(exportStubsBase + (ExportNames.Length * 0x10) + 0x10, 0x10);
        var textBytes = new byte[textContentLength];
        Array.Fill(textBytes, (byte)0xCC); // trap padding, never legitimately executed or read as data
        foreach (var m in methods)
        {
            textBytes[m.Rva - (int)textRva] = 0xC3; // `ret`
        }

        foreach (var offset in exportStubOffset.Values)
        {
            textBytes[offset] = 0xC3;
        }

        var textVirtualSize = (uint)textBytes.Length;
        var textRawSize = AlignUp((uint)textBytes.Length, PeConstants.FileAlignment);

        // ---- .rdata: strings, the Il2CppType array (closing the TypeRefEntry seam),
        // Il2CppTypeDefinitionSizes, and the export tables. Leaf-first throughout. ----
        var rdataRva = AlignUp(textRva + textVirtualSize, PeConstants.SectionAlignment);
        var rdata = new SectionBuilder(imageBase + rdataRva);

        var dllNameVa = rdata.WriteCString("GameAssembly.dll");

        // Optional data-exports (doc 05 §5.1's Strategy A fixture coverage): g_CodeRegistration/
        // g_MetadataRegistration point at .data, not a .text stub — their target VA isn't known
        // until the .data section below reserves the two registration structs, so their
        // AddressOfFunctions slots are written as placeholders here and patched once codeRegVa/
        // metaRegVa exist (see the patch immediately after those two Reserve calls, below).
        var registrationExportNames = exportRegistrationSymbols
            ? new[] { "g_CodeRegistration", "g_MetadataRegistration" }
            : [];

        var exportNameVa = new Dictionary<string, ulong>(StringComparer.Ordinal);
        foreach (var name in ExportNames)
        {
            exportNameVa[name] = rdata.WriteCString(name);
        }

        foreach (var name in registrationExportNames)
        {
            exportNameVa[name] = rdata.WriteCString(name);
        }

        var moduleNameVa = new ulong[images.Count];
        for (var i = 0; i < images.Count; i++)
        {
            moduleNameVa[i] = rdata.WriteCString(images[i].Name);
        }

        rdata.Align(8);
        var typeRecordBaseVa = rdata.Cursor;
        var typeVas = new ulong[typeRefs.Count];
        foreach (var typeRef in typeRefs)
        {
            typeVas[typeRef.TypeIndex] = WriteIl2CppType(rdata, typeRef);
        }

        var typesPointerArrayVa = rdata.Cursor;
        foreach (var va in typeVas)
        {
            rdata.WriteU64(va);
        }

        var sizesRecordBaseVa = rdata.Cursor;
        var sizesRecordVa = new ulong[types.Count];
        for (var i = 0; i < types.Count; i++)
        {
            var instanceSize = InstanceSizeOf(types[i], fields);
            var rec = new byte[Il2CppTypeDefinitionSizesRecord.Size];
            BinaryPrimitives.WriteUInt32LittleEndian(rec.AsSpan(Il2CppTypeDefinitionSizesRecord.InstanceSizeOffset), instanceSize);
            sizesRecordVa[i] = rdata.WriteBytes(rec);
        }

        _ = sizesRecordBaseVa; // recorded for readability; sizesRecordVa[i] is what's actually used.

        // Export tables (doc 05 §3's exports surface, doc 05 §3's B-1 acceptance: `il2cpp_init`
        // must resolve). Windows requires AddressOfNames sorted for GetProcAddress's binary search;
        // this forge isn't loaded by Windows, but sorting is free and correct either way.
        var sortedNames = ExportNames.Concat(registrationExportNames).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        rdata.Align(4);
        var addressOfNamesVa = rdata.Cursor;
        foreach (var name in sortedNames)
        {
            rdata.WriteU32(Rva(exportNameVa[name]));
        }

        var addressOfNameOrdinalsVa = rdata.Cursor;
        for (ushort i = 0; i < sortedNames.Length; i++)
        {
            rdata.WriteU16(i);
        }

        rdata.Align(4);
        var addressOfFunctionsVa = rdata.Cursor;
        var registrationExportSlotVa = new Dictionary<string, ulong>(StringComparer.Ordinal);
        foreach (var name in sortedNames)
        {
            if (registrationExportNames.Contains(name))
            {
                registrationExportSlotVa[name] = rdata.Cursor;
                rdata.WriteU32(0); // patched below, once .data's codeRegVa/metaRegVa are known.
            }
            else
            {
                rdata.WriteU32(Rva(textBaseVa + (ulong)exportStubOffset[name]));
            }
        }

        rdata.Align(4);
        var exportDirVa = rdata.Cursor;
        rdata.WriteU32(0); // Characteristics
        rdata.WriteU32(0); // TimeDateStamp
        rdata.WriteU16(0); // MajorVersion
        rdata.WriteU16(0); // MinorVersion
        rdata.WriteU32(Rva(dllNameVa)); // Name
        rdata.WriteU32(1); // Base (ordinal base)
        rdata.WriteU32((uint)sortedNames.Length); // NumberOfFunctions
        rdata.WriteU32((uint)sortedNames.Length); // NumberOfNames
        rdata.WriteU32(Rva(addressOfFunctionsVa)); // AddressOfFunctions
        rdata.WriteU32(Rva(addressOfNamesVa)); // AddressOfNames
        rdata.WriteU32(Rva(addressOfNameOrdinalsVa)); // AddressOfNameOrdinals

        var rdataVirtualSize = (uint)rdata.Bytes.Count;
        var rdataRawSize = AlignUp(rdataVirtualSize, PeConstants.FileAlignment);

        // ---- .data: the two registration structs (reserved up front — see this class's remarks),
        // per-image code-gen modules and method-pointer arrays, field offsets, typeDefinitionsSizes
        // pointer array. ----
        var dataRva = AlignUp(rdataRva + rdataVirtualSize, PeConstants.SectionAlignment);
        var data = new SectionBuilder(imageBase + dataRva);

        var codeRegVa = data.Reserve(Il2CppCodeRegistrationRecord.Size);
        var metaRegVa = data.Reserve(Il2CppMetadataRegistrationRecord.Size);

        if (registrationExportSlotVa.TryGetValue("g_CodeRegistration", out var codeRegSlotVa))
        {
            rdata.Overwrite(codeRegSlotVa, Bytes32(Rva(codeRegVa)));
        }

        if (registrationExportSlotVa.TryGetValue("g_MetadataRegistration", out var metaRegSlotVa))
        {
            rdata.Overwrite(metaRegSlotVa, Bytes32(Rva(metaRegVa)));
        }

        var codeGenModuleVa = new ulong[images.Count];
        for (var i = 0; i < images.Count; i++)
        {
            var imageMethods = methods.Where(m => m.OwningImageIndex == i).ToArray();
            var methodPointersVa = 0ul;
            var methodPointerCount = 0u;
            if (imageMethods.Length > 0)
            {
                methodPointerCount = (uint)imageMethods.Max(m => (int)(m.Token & 0x00FF_FFFF));
                var arrayVa = data.Reserve(checked((int)methodPointerCount) * 8);
                foreach (var m in imageMethods)
                {
                    var rid = (int)(m.Token & 0x00FF_FFFF);
                    data.Overwrite(arrayVa + (ulong)((rid - 1) * 8), Bytes64(textBaseVa + (ulong)(m.Rva - (int)textRva)));
                }

                methodPointersVa = arrayVa;
            }

            var cgm = new byte[Il2CppCodeGenModuleRecord.Size];
            BinaryPrimitives.WriteUInt64LittleEndian(cgm.AsSpan(Il2CppCodeGenModuleRecord.ModuleNameOffset), moduleNameVa[i]);
            BinaryPrimitives.WriteUInt32LittleEndian(cgm.AsSpan(Il2CppCodeGenModuleRecord.MethodPointerCountOffset), methodPointerCount);
            BinaryPrimitives.WriteUInt64LittleEndian(cgm.AsSpan(Il2CppCodeGenModuleRecord.MethodPointersOffset), methodPointersVa);
            BinaryPrimitives.WriteUInt64LittleEndian(cgm.AsSpan(Il2CppCodeGenModuleRecord.MetadataRegistrationOffset), metaRegVa);
            BinaryPrimitives.WriteUInt64LittleEndian(cgm.AsSpan(Il2CppCodeGenModuleRecord.CodeRegistrationOffset), codeRegVa);
            codeGenModuleVa[i] = data.WriteBytes(cgm);
        }

        // Doc 05 §7.1: "the arrays are not guaranteed to be in the same order" as images —
        // deliberately written reversed here (rather than in image-index order) so any code path
        // that assumes codeGenModules[i] belongs to images[i] fails immediately instead of
        // "mostly working" by coincidence. Real name-based matching (Il2Zig.Core.Resolve.
        // CodeGenModuleIndex) must resolve correctly regardless of this order.
        var codeGenModulesArrayVa = data.Cursor;
        for (var i = codeGenModuleVa.Length - 1; i >= 0; i--)
        {
            data.WriteU64(codeGenModuleVa[i]);
        }

        // Field offsets — see this class's remarks for why Values mode is indexed the way it is.
        ulong fieldOffsetsVa;
        int fieldOffsetsCount;
        if (fieldOffsetMode == FieldOffsetMode.Pointers)
        {
            var perTypeArrayVa = new ulong[types.Count];
            for (var i = 0; i < types.Count; i++)
            {
                var t = types[i];
                if (t.FieldCount == 0)
                {
                    perTypeArrayVa[i] = 0;
                    continue;
                }

                var arrayVa = data.Cursor;
                foreach (var f in fields.Skip(t.FieldStart).Take(t.FieldCount))
                {
                    data.WriteI32(f.Offset);
                }

                perTypeArrayVa[i] = arrayVa;
            }

            fieldOffsetsVa = data.Cursor;
            foreach (var va in perTypeArrayVa)
            {
                data.WriteU64(va);
            }

            fieldOffsetsCount = types.Count;
        }
        else
        {
            fieldOffsetsVa = data.Cursor;
            foreach (var f in fields)
            {
                data.WriteI32(f.Offset);
            }

            fieldOffsetsCount = fields.Count;
        }

        var sizesPointerArrayVa = data.Cursor;
        foreach (var va in sizesRecordVa)
        {
            data.WriteU64(va);
        }

        // Patch the two reserved structs now that everything they reference has a real VA.
        var cr = new byte[Il2CppCodeRegistrationRecord.Size];
        BinaryPrimitives.WriteUInt32LittleEndian(cr.AsSpan(Il2CppCodeRegistrationRecord.CodeGenModulesCountOffset), (uint)images.Count);
        BinaryPrimitives.WriteUInt64LittleEndian(cr.AsSpan(Il2CppCodeRegistrationRecord.CodeGenModulesOffset), codeGenModulesArrayVa);
        data.Overwrite(codeRegVa, cr);

        var mr = new byte[Il2CppMetadataRegistrationRecord.Size];
        BinaryPrimitives.WriteInt32LittleEndian(mr.AsSpan(Il2CppMetadataRegistrationRecord.TypesCountOffset), typeRefs.Count);
        BinaryPrimitives.WriteUInt64LittleEndian(mr.AsSpan(Il2CppMetadataRegistrationRecord.TypesOffset), typesPointerArrayVa);
        BinaryPrimitives.WriteInt32LittleEndian(mr.AsSpan(Il2CppMetadataRegistrationRecord.FieldOffsetsCountOffset), fieldOffsetsCount);
        BinaryPrimitives.WriteUInt64LittleEndian(mr.AsSpan(Il2CppMetadataRegistrationRecord.FieldOffsetsOffset), fieldOffsetsVa);
        BinaryPrimitives.WriteInt32LittleEndian(mr.AsSpan(Il2CppMetadataRegistrationRecord.TypeDefinitionsSizesCountOffset), types.Count);
        BinaryPrimitives.WriteUInt64LittleEndian(mr.AsSpan(Il2CppMetadataRegistrationRecord.TypeDefinitionsSizesOffset), sizesPointerArrayVa);
        data.Overwrite(metaRegVa, mr);

        var dataContentLength = (uint)data.Bytes.Count;
        var dataVirtualSize = dataContentLength + ZeroTailExtraBytes; // deliberate zero-filled tail
        var dataRawSize = AlignUp(dataContentLength, PeConstants.FileAlignment);

        // ---- Assemble the file: headers, then the three sections' raw bytes, each padded to
        // PeConstants.FileAlignment. .data's raw bytes stop at its real content, short of
        // dataVirtualSize — that gap is the zero-filled tail. ----
        var sizeOfImage = AlignUp(dataRva + dataVirtualSize, PeConstants.SectionAlignment);
        const int numberOfSections = 3;
        var peHeaderStart = PeConstants.DosHeaderSize;
        var optionalHeaderStart = peHeaderStart + 4 + PeConstants.CoffHeaderSize;
        var sectionTableStart = optionalHeaderStart + PeConstants.OptionalHeaderSize;
        var headerRawSize = AlignUp((uint)(sectionTableStart + (numberOfSections * PeConstants.SectionHeaderSize)), PeConstants.FileAlignment);

        var textRawOffset = headerRawSize;
        var rdataRawOffset = textRawOffset + textRawSize;
        var dataRawOffset = rdataRawOffset + rdataRawSize;
        var fileLength = dataRawOffset + dataRawSize;

        var file = new byte[fileLength];
        WriteHeader(
            file, peHeaderStart, optionalHeaderStart, sectionTableStart,
            imageBase, sizeOfImage, headerRawSize, textRawSize + rdataRawSize + dataRawSize,
            Rva(exportDirVa), (uint)(sortedNames.Length == 0 ? 0 : PeConstants.ExportDirectorySize),
            [
                (".text", textRva, textVirtualSize, textRawOffset, textRawSize, PeConstants.TextCharacteristics),
                (".rdata", rdataRva, rdataVirtualSize, rdataRawOffset, rdataRawSize, PeConstants.RdataCharacteristics),
                (".data", dataRva, dataVirtualSize, dataRawOffset, dataRawSize, PeConstants.DataCharacteristics),
            ]);

        textBytes.CopyTo(file.AsSpan((int)textRawOffset));
        CollectionsMarshal_CopyTo(rdata.Bytes, file, (int)rdataRawOffset);
        CollectionsMarshal_CopyTo(data.Bytes, file, (int)dataRawOffset);

        var exports = sortedNames.ToImmutableDictionary(
            n => n,
            n => registrationExportSlotVa.ContainsKey(n)
                ? (n == "g_CodeRegistration" ? codeRegVa : metaRegVa)
                : textBaseVa + (ulong)exportStubOffset[n]);
        var sections = ImmutableArray.Create(
            new FixtureSection(".text", textBaseVa, textVirtualSize, textRawOffset, textRawSize),
            new FixtureSection(".rdata", imageBase + rdataRva, rdataVirtualSize, rdataRawOffset, rdataRawSize),
            new FixtureSection(".data", imageBase + dataRva, dataVirtualSize, dataRawOffset, dataRawSize));

        var methodVas = ImmutableArray.CreateRange(methods.Select(m => imageBase + (ulong)m.Rva));

        var binary = new FixtureBinary(
            imageBase, sections, exports, codeRegVa, metaRegVa, fieldOffsetMode,
            ImmutableArray.Create(typeVas), methodVas);

        return (file, binary);
    }

    private static ulong WriteIl2CppType(SectionBuilder rdata, TypeRefEntry typeRef)
    {
        var rec = new byte[Il2CppTypeRecord.Size];
        byte typeByte;
        var valueType = false;
        if (typeRef.Kind == TypeRefKind.Primitive)
        {
            typeByte = (byte)typeRef.Primitive!.Value.ToTypeEnum();
            valueType = typeRef.Primitive is not (Prim.String or Prim.Object);
        }
        else
        {
            BinaryPrimitives.WriteInt32LittleEndian(rec.AsSpan(Il2CppTypeRecord.DataOffset), typeRef.TypeDefinitionIndex!.Value);
            typeByte = (byte)Il2CppElementType.Class;
        }

        // attrs (bits 0-15, doc 04 §4.1's v27_2 packing) carries TypeRefEntry.FieldAttrs — 0 for
        // every ordinary type reference; a static field's dedicated, non-deduplicated entry (see
        // TypeRefEntry's remarks) plants FieldAttributes.Static here.
        var bitfield = typeRef.FieldAttrs
            | ((uint)typeByte << Il2CppTypeRecord.BitfieldTypeShift)
            | ((valueType ? 1u : 0u) << Il2CppTypeRecord.BitfieldValueTypeShift);
        BinaryPrimitives.WriteUInt32LittleEndian(rec.AsSpan(Il2CppTypeRecord.BitfieldOffset), bitfield);
        return rdata.WriteBytes(rec);
    }

    /// <summary>A self-consistent (not authoritative — see Layout/BinaryStructs.cs's remarks)
    /// instance size: large enough that every one of this type's fields lands strictly inside it,
    /// so doc 05 §5.4 check 5 ("field offset &lt; instance_size") has something true to check.</summary>
    private static uint InstanceSizeOf(FixtureType type, IReadOnlyList<FixtureField> fields)
    {
        if (type.FieldCount == 0)
        {
            return 16; // bare object header (ADR-0005 / doc 06 §4)
        }

        var maxEnd = fields.Skip(type.FieldStart).Take(type.FieldCount).Max(f => f.Offset) + 8;
        return (uint)Math.Max(16, maxEnd);
    }

    private static byte[] Bytes64(ulong value)
    {
        var b = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(b, value);
        return b;
    }

    private static byte[] Bytes32(uint value)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, value);
        return b;
    }

    private static int AlignUp(int value, int alignment) => (value + alignment - 1) / alignment * alignment;

    private static uint AlignUp(uint value, uint alignment) => (value + alignment - 1) / alignment * alignment;

    private static void CollectionsMarshal_CopyTo(List<byte> source, byte[] destination, int destinationOffset)
    {
        for (var i = 0; i < source.Count; i++)
        {
            destination[destinationOffset + i] = source[i];
        }
    }

    private static void WriteHeader(
        byte[] file,
        int peHeaderStart,
        int optionalHeaderStart,
        int sectionTableStart,
        ulong imageBase,
        uint sizeOfImage,
        uint sizeOfHeaders,
        uint sizeOfInitializedData,
        uint exportDirRva,
        uint exportDirSize,
        (string Name, uint Rva, uint VirtualSize, uint RawOffset, uint RawSize, uint Characteristics)[] sections)
    {
        var span = file.AsSpan();

        // DOS header: just enough to be legal — "MZ" and e_lfanew pointing straight at the PE header.
        BinaryPrimitives.WriteUInt16LittleEndian(span[..2], PeConstants.DosSignature);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(PeConstants.DosHeaderELfanewOffset, 4), peHeaderStart);

        // PE signature + COFF header.
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(peHeaderStart, 4), PeConstants.PeSignature);
        var coff = span.Slice(peHeaderStart + 4, PeConstants.CoffHeaderSize);
        BinaryPrimitives.WriteUInt16LittleEndian(coff[0x00..], PeConstants.MachineAmd64);
        BinaryPrimitives.WriteUInt16LittleEndian(coff[0x02..], (ushort)sections.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(coff[0x10..], (ushort)PeConstants.OptionalHeaderSize);
        BinaryPrimitives.WriteUInt16LittleEndian(coff[0x12..], PeConstants.CoffCharacteristics);

        // IMAGE_OPTIONAL_HEADER64.
        var opt = span.Slice(optionalHeaderStart, PeConstants.OptionalHeaderSize);
        BinaryPrimitives.WriteUInt16LittleEndian(opt[0x00..], PeConstants.OptionalHeaderMagicPe32Plus);
        BinaryPrimitives.WriteUInt32LittleEndian(opt[0x04..], sections.Length > 0 ? sections[0].RawSize : 0); // SizeOfCode
        BinaryPrimitives.WriteUInt32LittleEndian(opt[0x08..], sizeOfInitializedData);
        BinaryPrimitives.WriteUInt32LittleEndian(opt[0x14..], sections.Length > 0 ? sections[0].Rva : 0); // BaseOfCode
        BinaryPrimitives.WriteUInt64LittleEndian(opt[0x18..], imageBase);
        BinaryPrimitives.WriteUInt32LittleEndian(opt[0x20..], PeConstants.SectionAlignment);
        BinaryPrimitives.WriteUInt32LittleEndian(opt[0x24..], PeConstants.FileAlignment);
        BinaryPrimitives.WriteUInt16LittleEndian(opt[0x28..], 6); // MajorOperatingSystemVersion
        BinaryPrimitives.WriteUInt16LittleEndian(opt[0x30..], 6); // MajorSubsystemVersion
        BinaryPrimitives.WriteUInt32LittleEndian(opt[0x38..], sizeOfImage);
        BinaryPrimitives.WriteUInt32LittleEndian(opt[0x3C..], sizeOfHeaders);
        BinaryPrimitives.WriteUInt16LittleEndian(opt[0x44..], PeConstants.Subsystem);
        BinaryPrimitives.WriteUInt64LittleEndian(opt[0x48..], 0x100000); // SizeOfStackReserve
        BinaryPrimitives.WriteUInt64LittleEndian(opt[0x50..], 0x1000);   // SizeOfStackCommit
        BinaryPrimitives.WriteUInt64LittleEndian(opt[0x58..], 0x100000); // SizeOfHeapReserve
        BinaryPrimitives.WriteUInt64LittleEndian(opt[0x60..], 0x1000);   // SizeOfHeapCommit
        BinaryPrimitives.WriteUInt32LittleEndian(opt[0x6C..], 16); // NumberOfRvaAndSizes
        BinaryPrimitives.WriteUInt32LittleEndian(opt[0x70..], exportDirRva); // DataDirectory[0].VirtualAddress
        BinaryPrimitives.WriteUInt32LittleEndian(opt[0x74..], exportDirSize); // DataDirectory[0].Size

        // Section table.
        for (var i = 0; i < sections.Length; i++)
        {
            var s = sections[i];
            var b = span.Slice(sectionTableStart + (i * PeConstants.SectionHeaderSize), PeConstants.SectionHeaderSize);
            var nameBytes = Encoding.ASCII.GetBytes(s.Name);
            nameBytes.AsSpan().CopyTo(b[..8]);
            BinaryPrimitives.WriteUInt32LittleEndian(b[0x08..], s.VirtualSize);
            BinaryPrimitives.WriteUInt32LittleEndian(b[0x0C..], s.Rva);
            BinaryPrimitives.WriteUInt32LittleEndian(b[0x10..], s.RawSize);
            BinaryPrimitives.WriteUInt32LittleEndian(b[0x14..], s.RawOffset);
            BinaryPrimitives.WriteUInt32LittleEndian(b[0x24..], s.Characteristics);
        }
    }

    /// <summary>
    /// Accumulates one section's raw bytes while handing back the absolute VA of everything
    /// written, so callers never do their own base-VA-plus-offset arithmetic. See this class's
    /// remarks for the two-pass layout scheme this supports.
    /// </summary>
    private sealed class SectionBuilder(ulong baseVa)
    {
        public List<byte> Bytes { get; } = [];

        public ulong Cursor => baseVa + (ulong)Bytes.Count;

        public ulong Align(int alignment)
        {
            while (Bytes.Count % alignment != 0)
            {
                Bytes.Add(0);
            }

            return Cursor;
        }

        public ulong WriteBytes(ReadOnlySpan<byte> bytes)
        {
            var va = Cursor;
            Bytes.AddRange(bytes.ToArray());
            return va;
        }

        public ulong WriteCString(string s)
        {
            var va = Cursor;
            Bytes.AddRange(Encoding.UTF8.GetBytes(s));
            Bytes.Add(0);
            return va;
        }

        public ulong WriteU16(ushort v)
        {
            Span<byte> b = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16LittleEndian(b, v);
            return WriteBytes(b);
        }

        public ulong WriteU32(uint v)
        {
            Span<byte> b = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(b, v);
            return WriteBytes(b);
        }

        public ulong WriteI32(int v)
        {
            Span<byte> b = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(b, v);
            return WriteBytes(b);
        }

        public ulong WriteU64(ulong v)
        {
            Span<byte> b = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(b, v);
            return WriteBytes(b);
        }

        public ulong Reserve(int size)
        {
            var va = Cursor;
            Bytes.AddRange(new byte[size]);
            return va;
        }

        public void Overwrite(ulong va, ReadOnlySpan<byte> bytes)
        {
            var offset = (int)(va - baseVa);
            for (var i = 0; i < bytes.Length; i++)
            {
                Bytes[offset + i] = bytes[i];
            }
        }
    }
}
