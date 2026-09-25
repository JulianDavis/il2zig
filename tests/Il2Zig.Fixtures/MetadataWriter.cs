using System.Buffers.Binary;
using System.Text;
using Il2Zig.Fixtures.Layout;

namespace Il2Zig.Fixtures;

/// <summary>
/// Turns a resolved fixture model (<see cref="WriterType"/> etc., produced by
/// <see cref="FixtureResolver"/>) into the exact bytes of a v39 <c>global-metadata.dat</c>.
/// </summary>
/// <remarks>
/// Every field offset used here is cited in <c>Layout/MetadataStructs.cs</c>'s XML doc comments,
/// re-derived from a real v39 game file rather than ported from doc 04 (which documents v31). This
/// class writes field-by-field with <see cref="BinaryPrimitives"/> rather than through blittable
/// structs, because two of the structs it writes (<see cref="Il2CppTypeDefinitionRecord"/>,
/// <see cref="Il2CppMethodDefinitionRecord"/>) are not 4-byte aligned throughout — the CLR could
/// never lay either out as a normal struct.
/// <para>
/// <b>ADR-0008 (compact index widths):</b> <c>TypeDefinitionIndex</c>, <c>GenericContainerIndex</c>,
/// <c>ParameterIndex</c> and <c>TypeIndex</c> fields are no longer written at a fixed width. This
/// writer resolves each one from the same counts the real reader will see —
/// <c>typeDefinitions.count</c>, an explicit <paramref name="genericContainerCount"/> (this DSL
/// never creates real generic containers, so it is 0 unless a test overrides it),
/// <c>parameters.count</c>, and (for <c>TypeIndex</c>, which the metadata side cannot size on its
/// own) an explicit <paramref name="typeIndexWidthOverride"/> or, absent one, the type-reference
/// registry's own count (matching what T-2's PE writer plants as
/// <c>Il2CppMetadataRegistration.typesCount</c> — see <c>PeWriter.cs</c>) — via
/// <see cref="CompactIndexSizing.GetIndexSize"/>, re-typed independently of
/// <c>Il2Zig.Core.Metadata.CompactIndexResolver</c>. A test that wants a deliberate stage-3
/// mismatch (ADR-0008's <c>IL2151</c>) passes a <paramref name="typeIndexWidthOverride"/> that
/// disagrees with <c>GetIndexSize(typeRefCount)</c>.
/// </para>
/// </remarks>
internal static class MetadataWriter
{
    public static byte[] Write(
        IReadOnlyList<WriterImage> images,
        IReadOnlyList<WriterAssembly> assemblies,
        IReadOnlyList<WriterType> types,
        IReadOnlyList<WriterMethod> methods,
        IReadOnlyList<WriterField> fields,
        IReadOnlyList<WriterParam> parameters,
        int typeRefCount,
        int genericContainerCount = 0,
        int? typeIndexWidthOverride = null,
        IReadOnlyList<WriterProperty>? properties = null,
        IReadOnlyList<WriterEvent>? events = null,
        IReadOnlyList<int>? nestedTypeIndices = null,
        IReadOnlyList<int>? interfaceIndices = null,
        IReadOnlyList<string>? genericParameterNames = null,
        IReadOnlyList<WriterFieldDefaultValue>? fieldDefaultValues = null,
        IReadOnlyList<WriterParameterDefaultValue>? parameterDefaultValues = null,
        byte[]? defaultValueDataBlob = null)
    {
        properties ??= [];
        events ??= [];
        nestedTypeIndices ??= [];
        interfaceIndices ??= [];
        genericParameterNames ??= [];
        fieldDefaultValues ??= [];
        parameterDefaultValues ??= [];
        defaultValueDataBlob ??= [];

        // ADR-0008: resolve every compact index kind's width from the same counts a real reader
        // will see, using this forge's own independently-retyped GetIndexSize (never the reader's).
        var typeDefinitionIndexWidth = CompactIndexSizing.GetIndexSize(types.Count);
        var genericContainerIndexWidth = CompactIndexSizing.GetIndexSize(genericContainerCount);
        var parameterIndexWidth = CompactIndexSizing.GetIndexSize(parameters.Count);
        var typeIndexWidth = typeIndexWidthOverride ?? CompactIndexSizing.GetIndexSize(typeRefCount);

        var strings = new StringTable();

        // Intern every name in a fixed, deterministic order. Determinism here is what makes
        // Build() produce byte-identical output across runs (doc 11 §8 T-9).
        foreach (var image in images)
        {
            strings.Intern(image.Name);
        }

        var emptyCultureIndex = strings.Intern(string.Empty);
        foreach (var assembly in assemblies)
        {
            strings.Intern(SimpleAssemblyName(assembly.Name));
        }

        foreach (var type in types)
        {
            strings.Intern(type.Name);
            strings.Intern(type.Namespace);
        }

        foreach (var field in fields)
        {
            strings.Intern(field.Name);
        }

        foreach (var method in methods)
        {
            strings.Intern(method.Name);
        }

        foreach (var param in parameters)
        {
            strings.Intern(param.Name);
        }

        foreach (var prop in properties)
        {
            strings.Intern(prop.Name);
        }

        foreach (var evt in events)
        {
            strings.Intern(evt.Name);
        }

        foreach (var name in genericParameterNames)
        {
            strings.Intern(name);
        }

        var sections = new Dictionary<string, (byte[] Bytes, int Count)>
        {
            ["stringLiterals"] = ([], 0),
            ["stringLiteralData"] = ([], 0),
            ["strings"] = (strings.Bytes, strings.Count),
            ["events"] = (WriteEvents(events, strings, typeIndexWidth), events.Count),
            ["properties"] = (WriteProperties(properties, strings), properties.Count),
            ["methods"] = (WriteMethods(methods, strings, typeDefinitionIndexWidth, typeIndexWidth, parameterIndexWidth, genericContainerIndexWidth), methods.Count),
            ["parameterDefaultValues"] = (WriteParameterDefaultValues(parameterDefaultValues, parameterIndexWidth, typeIndexWidth), parameterDefaultValues.Count),
            ["fieldDefaultValues"] = (WriteFieldDefaultValues(fieldDefaultValues, typeIndexWidth), fieldDefaultValues.Count),
            ["fieldAndParameterDefaultValueData"] = (defaultValueDataBlob, defaultValueDataBlob.Length),
            ["fieldMarshaledSizes"] = ([], 0),
            ["parameters"] = (WriteParameters(parameters, strings, typeIndexWidth), parameters.Count),
            ["fields"] = (WriteFields(fields, strings, typeIndexWidth), fields.Count),
            ["genericParameters"] = (WriteGenericParameters(genericParameterNames, strings, genericContainerIndexWidth, genericContainerCount), genericParameterNames.Count),
            ["genericParameterConstraints"] = ([], 0),

            // ADR-0008: real, self-consistent Il2CppGenericContainer records — this DSL has no
            // fluent surface for declaring real generic type/method parameters, so every record is
            // the same trivial (zero-type-argument, unowned) shape, but the table's size/count/
            // stride genuinely agree with each other (doc 11 §2: a fixture is ground truth).
            ["genericContainers"] = (WriteGenericContainers(genericContainerCount, genericParameterNames.Count), genericContainerCount),

            ["nestedTypes"] = (WriteNestedTypeIndices(nestedTypeIndices), nestedTypeIndices.Count),
            ["interfaces"] = (WriteInterfaceIndices(interfaceIndices, typeIndexWidth), interfaceIndices.Count),
            ["vtableMethods"] = ([], 0),

            // ADR-0008: always non-empty (exactly one dummy record) so [compact_indices].TypeIndex's
            // infer_from always has a table to solve typeIndexWidth from — matching how a real game
            // always has some interfaces somewhere.
            ["interfaceOffsets"] = (WriteInterfaceOffsets(typeIndexWidth), 1),

            ["typeDefinitions"] = (WriteTypeDefinitions(types, strings, typeIndexWidth, genericContainerIndexWidth), types.Count),
            ["images"] = (WriteImages(images, strings, typeDefinitionIndexWidth), images.Count),
            ["assemblies"] = (WriteAssemblies(assemblies, strings, emptyCultureIndex), assemblies.Count),
            ["fieldRefs"] = ([], 0),
            ["referencedAssemblies"] = ([], 0),
            ["attributeData"] = ([], 0),
            ["attributeDataRanges"] = ([], 0),
            ["unresolvedIndirectCallParameterTypes"] = ([], 0),
            ["unresolvedIndirectCallParameterRanges"] = ([], 0),
            ["windowsRuntimeTypeNames"] = ([], 0),
            ["windowsRuntimeStrings"] = ([], 0),
            ["exportedTypeDefinitions"] = ([], 0),
        };

        // Lay tables out in header order, 4-byte aligned, immediately after the header — matching
        // the contiguity the real v39 file exhibits (ADR-0007; ordering IS the layout, doc 04 §2.2).
        var body = new List<byte>();
        var entries = new List<(int Offset, int Size, int Count)>(MetadataConstants.TableOrder.Length);
        var cursor = MetadataConstants.HeaderSize;
        foreach (var name in MetadataConstants.TableOrder)
        {
            var (bytes, count) = sections[name];
            while (cursor % 4 != 0)
            {
                body.Add(0);
                cursor++;
            }

            var offset = cursor;
            body.AddRange(bytes);
            cursor += bytes.Length;
            entries.Add((offset, bytes.Length, count));
        }

        var file = new byte[MetadataConstants.HeaderSize + body.Count];
        var span = file.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(span[..4], MetadataConstants.Sanity);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(4, 4), MetadataConstants.Version);
        for (var i = 0; i < entries.Count; i++)
        {
            var baseOffset = MetadataConstants.FixedHeaderSize + (i * MetadataConstants.HeaderEntrySize);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(baseOffset, 4), entries[i].Offset);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(baseOffset + 4, 4), entries[i].Size);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(baseOffset + 8, 4), entries[i].Count);
        }

        body.CopyTo(file, MetadataConstants.HeaderSize);
        return file;
    }

    /// <summary>Image names carry the <c>.dll</c> extension; assembly simple names don't (matches
    /// the real v39 file: image "mscorlib.dll" pairs with assembly "mscorlib").</summary>
    private static string SimpleAssemblyName(string imageName) =>
        imageName.EndsWith(".dll", StringComparison.Ordinal) ? imageName[..^4] : imageName;

    /// <summary>
    /// Writes one compact index field, ADR-0008 style: UNSIGNED at <paramref name="width"/> bytes,
    /// with a negative <paramref name="value"/> (this forge only ever uses -1, "no value") encoded
    /// as the all-ones sentinel for that width — the exact inverse of
    /// <c>Il2Zig.Core.Metadata.StructReader.ReadIndex</c>, re-typed independently here.
    /// </summary>
    private static void WriteCompactIndex(Span<byte> dest, int width, int value)
    {
        var raw = value < 0 ? CompactIndexSizing.AllOnes(width) : (uint)value;
        switch (width)
        {
            case 1:
                dest[0] = (byte)raw;
                break;
            case 2:
                BinaryPrimitives.WriteUInt16LittleEndian(dest, (ushort)raw);
                break;
            case 4:
                BinaryPrimitives.WriteUInt32LittleEndian(dest, raw);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(width), width, "compact index width must be 1, 2 or 4.");
        }
    }

    // Il2CppTypeDefinitionRecord — see Layout/MetadataStructs.cs for the full provenance.
    private static byte[] WriteTypeDefinitions(IReadOnlyList<WriterType> types, StringTable strings, int typeIndexWidth, int genericContainerIndexWidth)
    {
        var recordSize = Il2CppTypeDefinitionRecord.SizeFor(typeIndexWidth, genericContainerIndexWidth);
        var buffer = new byte[types.Count * recordSize];
        for (var i = 0; i < types.Count; i++)
        {
            var t = types[i];
            var rec = buffer.AsSpan(i * recordSize, recordSize);
            var pos = 0;
            BinaryPrimitives.WriteInt32LittleEndian(rec[pos..], strings.IndexOf(t.Name)); pos += 4;
            BinaryPrimitives.WriteInt32LittleEndian(rec[pos..], strings.IndexOf(t.Namespace)); pos += 4;
            WriteCompactIndex(rec[pos..], typeIndexWidth, t.ByvalTypeIndex); pos += typeIndexWidth;
            WriteCompactIndex(rec[pos..], typeIndexWidth, t.DeclaringTypeIndex); pos += typeIndexWidth;
            WriteCompactIndex(rec[pos..], typeIndexWidth, t.ParentTypeIndex); pos += typeIndexWidth;
            WriteCompactIndex(rec[pos..], genericContainerIndexWidth, MetadataConstants.InvalidIndex); pos += genericContainerIndexWidth; // genericContainerIndex: no generics
            BinaryPrimitives.WriteUInt32LittleEndian(rec[pos..], 0x00100001); pos += 4; // flags: BeforeFieldInit|Public
            BinaryPrimitives.WriteInt32LittleEndian(rec[pos..], t.FieldCount > 0 ? t.FieldStart : MetadataConstants.InvalidIndex); pos += 4;
            BinaryPrimitives.WriteInt32LittleEndian(rec[pos..], t.MethodCount > 0 ? t.MethodStart : MetadataConstants.InvalidIndex); pos += 4;
            BinaryPrimitives.WriteInt32LittleEndian(rec[pos..], t.EventCount > 0 ? t.EventStart : MetadataConstants.InvalidIndex); pos += 4; // eventStart
            BinaryPrimitives.WriteInt32LittleEndian(rec[pos..], t.PropertyCount > 0 ? t.PropertyStart : MetadataConstants.InvalidIndex); pos += 4; // propertyStart
            BinaryPrimitives.WriteInt32LittleEndian(rec[pos..], t.NestedTypeCount > 0 ? t.NestedTypesStart : MetadataConstants.InvalidIndex); pos += 4; // nestedTypesStart
            BinaryPrimitives.WriteInt32LittleEndian(rec[pos..], t.InterfacesCount > 0 ? t.InterfacesStart : MetadataConstants.InvalidIndex); pos += 4; // interfacesStart
            BinaryPrimitives.WriteInt32LittleEndian(rec[pos..], MetadataConstants.InvalidIndex); pos += 4; // vtableStart
            BinaryPrimitives.WriteInt32LittleEndian(rec[pos..], MetadataConstants.InvalidIndex); pos += 4; // interfaceOffsetsStart
            BinaryPrimitives.WriteUInt16LittleEndian(rec[pos..], (ushort)t.MethodCount); pos += 2;
            BinaryPrimitives.WriteUInt16LittleEndian(rec[pos..], (ushort)t.PropertyCount); pos += 2;
            BinaryPrimitives.WriteUInt16LittleEndian(rec[pos..], (ushort)t.FieldCount); pos += 2;
            BinaryPrimitives.WriteUInt16LittleEndian(rec[pos..], (ushort)t.EventCount); pos += 2;
            BinaryPrimitives.WriteUInt16LittleEndian(rec[pos..], (ushort)t.NestedTypeCount); pos += 2;
            BinaryPrimitives.WriteUInt16LittleEndian(rec[pos..], 0); pos += 2; // vtable_count
            BinaryPrimitives.WriteUInt16LittleEndian(rec[pos..], (ushort)t.InterfacesCount); pos += 2;
            BinaryPrimitives.WriteUInt16LittleEndian(rec[pos..], 0); pos += 2; // interface_offsets_count
            BinaryPrimitives.WriteUInt32LittleEndian(rec[pos..], t.Bitfield); pos += 4; // bitfield (0x00000C00 unless AsEnum/AsStruct)
            BinaryPrimitives.WriteUInt32LittleEndian(rec[pos..], t.Token); pos += 4;
        }

        return buffer;
    }

    // Il2CppMethodDefinitionRecord — see Layout/MetadataStructs.cs for the full provenance.
    private static byte[] WriteMethods(
        IReadOnlyList<WriterMethod> methods, StringTable strings,
        int typeDefinitionIndexWidth, int typeIndexWidth, int parameterIndexWidth, int genericContainerIndexWidth)
    {
        var recordSize = Il2CppMethodDefinitionRecord.SizeFor(typeDefinitionIndexWidth, typeIndexWidth, parameterIndexWidth, genericContainerIndexWidth);
        var buffer = new byte[methods.Count * recordSize];
        for (var i = 0; i < methods.Count; i++)
        {
            var m = methods[i];
            var rec = buffer.AsSpan(i * recordSize, recordSize);
            var pos = 0;
            BinaryPrimitives.WriteInt32LittleEndian(rec[pos..], strings.IndexOf(m.Name)); pos += 4;
            WriteCompactIndex(rec[pos..], typeDefinitionIndexWidth, m.DeclaringTypeDefIndex); pos += typeDefinitionIndexWidth;
            WriteCompactIndex(rec[pos..], typeIndexWidth, m.ReturnTypeIndex); pos += typeIndexWidth;
            var returnParamToken = MetadataConstants.MakeToken(MetadataConstants.ParamTableId, 0); // rid 0 = "no explicit return-parameter row"
            BinaryPrimitives.WriteUInt32LittleEndian(rec[pos..], returnParamToken); pos += 4;
            WriteCompactIndex(rec[pos..], parameterIndexWidth, m.ParameterCount > 0 ? m.ParameterStart : MetadataConstants.InvalidIndex); pos += parameterIndexWidth;
            WriteCompactIndex(rec[pos..], genericContainerIndexWidth, MetadataConstants.InvalidIndex); pos += genericContainerIndexWidth; // genericContainerIndex: no generics
            BinaryPrimitives.WriteUInt32LittleEndian(rec[pos..], m.Token); pos += 4;
            var flags = 0x0006u; // Public
            flags |= 0x0080; // HideBySig
            if (m.IsStatic)
            {
                flags |= 0x0010; // Static
            }

            BinaryPrimitives.WriteUInt16LittleEndian(rec[pos..], (ushort)flags); pos += 2;
            BinaryPrimitives.WriteUInt16LittleEndian(rec[pos..], 0); pos += 2; // iflags
            BinaryPrimitives.WriteUInt16LittleEndian(rec[pos..], unchecked((ushort)MetadataConstants.InvalidIndex)); pos += 2; // slot: not virtual
            BinaryPrimitives.WriteUInt16LittleEndian(rec[pos..], (ushort)m.ParameterCount); pos += 2;
        }

        return buffer;
    }

    // Il2CppFieldDefinitionRecord — unchanged field order from the pre-v39 shape (see Layout file).
    private static byte[] WriteFields(IReadOnlyList<WriterField> fields, StringTable strings, int typeIndexWidth)
    {
        var recordSize = Il2CppFieldDefinitionRecord.SizeFor(typeIndexWidth);
        var buffer = new byte[fields.Count * recordSize];
        for (var i = 0; i < fields.Count; i++)
        {
            var f = fields[i];
            var rec = buffer.AsSpan(i * recordSize, recordSize);
            var pos = 0;
            BinaryPrimitives.WriteInt32LittleEndian(rec[pos..], strings.IndexOf(f.Name)); pos += 4;
            WriteCompactIndex(rec[pos..], typeIndexWidth, f.TypeIndex); pos += typeIndexWidth;
            BinaryPrimitives.WriteUInt32LittleEndian(rec[pos..], f.Token); pos += 4;
        }

        return buffer;
    }

    // Il2CppParameterDefinitionRecord — unchanged field order from the pre-v39 shape (see Layout file).
    private static byte[] WriteParameters(IReadOnlyList<WriterParam> parameters, StringTable strings, int typeIndexWidth)
    {
        var recordSize = Il2CppParameterDefinitionRecord.SizeFor(typeIndexWidth);
        var buffer = new byte[parameters.Count * recordSize];
        for (var i = 0; i < parameters.Count; i++)
        {
            var p = parameters[i];
            var rec = buffer.AsSpan(i * recordSize, recordSize);
            var pos = 0;
            BinaryPrimitives.WriteInt32LittleEndian(rec[pos..], strings.IndexOf(p.Name)); pos += 4;
            BinaryPrimitives.WriteUInt32LittleEndian(rec[pos..], p.Token); pos += 4;
            WriteCompactIndex(rec[pos..], typeIndexWidth, p.TypeIndex); pos += typeIndexWidth;
        }

        return buffer;
    }

    // Il2CppImageDefinitionRecord — see Layout/MetadataStructs.cs, whose remarks carry the full
    // field-by-field provenance and the M1 correction to typeStart/typeCount.
    private static byte[] WriteImages(IReadOnlyList<WriterImage> images, StringTable strings, int typeDefinitionIndexWidth)
    {
        var recordSize = Il2CppImageDefinitionRecord.SizeFor(typeDefinitionIndexWidth);
        var buffer = new byte[images.Count * recordSize];
        for (var i = 0; i < images.Count; i++)
        {
            var img = images[i];
            var rec = buffer.AsSpan(i * recordSize, recordSize);
            var pos = 0;
            BinaryPrimitives.WriteInt32LittleEndian(rec[pos..], strings.IndexOf(img.Name)); pos += 4;
            BinaryPrimitives.WriteInt32LittleEndian(rec[pos..], img.AssemblyIndex); pos += 4;
            WriteCompactIndex(rec[pos..], typeDefinitionIndexWidth, img.TypeStart); pos += typeDefinitionIndexWidth;
            BinaryPrimitives.WriteUInt32LittleEndian(rec[pos..], (uint)img.TypeCount); pos += 4;
            WriteCompactIndex(rec[pos..], typeDefinitionIndexWidth, MetadataConstants.InvalidIndex); pos += typeDefinitionIndexWidth; // exportedTypeStart: fixtures export nothing
            BinaryPrimitives.WriteUInt32LittleEndian(rec[pos..], 0); pos += 4; // exportedTypeCount
            BinaryPrimitives.WriteInt32LittleEndian(rec[pos..], MetadataConstants.InvalidIndex); pos += 4; // entryPointIndex
            BinaryPrimitives.WriteUInt32LittleEndian(rec[pos..], img.Token); pos += 4;
            BinaryPrimitives.WriteInt32LittleEndian(rec[pos..], 0); pos += 4; // customAttributeStart
            BinaryPrimitives.WriteUInt32LittleEndian(rec[pos..], 0); pos += 4; // customAttributeCount
        }

        return buffer;
    }

    // Il2CppAssemblyDefinitionRecord, fixed 68 bytes — no compact fields (see Layout/MetadataStructs.cs).
    // This forge never populates referencedAssemblies, so 0/0 is both simple and correct for that pair.
    private static byte[] WriteAssemblies(IReadOnlyList<WriterAssembly> assemblies, StringTable strings, int emptyCultureIndex)
    {
        var buffer = new byte[assemblies.Count * Il2CppAssemblyDefinitionRecord.Size];
        for (var i = 0; i < assemblies.Count; i++)
        {
            var a = assemblies[i];
            var rec = buffer.AsSpan(i * Il2CppAssemblyDefinitionRecord.Size, Il2CppAssemblyDefinitionRecord.Size);
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x00..], a.ImageIndex);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[0x04..], a.Token);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[0x08..], MetadataConstants.ImageToken); // moduleToken: ECMA Module table, rid 1 — constant across all 162 real assemblies
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x0C..], 0); // referencedAssemblyStart: none emitted
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x10..], 0); // referencedAssemblyCount: none emitted

            var aname = rec[0x14..];
            BinaryPrimitives.WriteInt32LittleEndian(aname[0x00..], strings.IndexOf(SimpleAssemblyName(a.Name)));
            BinaryPrimitives.WriteInt32LittleEndian(aname[0x04..], emptyCultureIndex); // cultureIndex: neutral
            BinaryPrimitives.WriteInt32LittleEndian(aname[0x08..], MetadataConstants.InvalidIndex); // publicKeyIndex: unsigned
            BinaryPrimitives.WriteUInt32LittleEndian(aname[0x0C..], 0); // hash_alg
            BinaryPrimitives.WriteInt32LittleEndian(aname[0x10..], 0); // hash_len
            BinaryPrimitives.WriteUInt32LittleEndian(aname[0x14..], 0); // flags
            BinaryPrimitives.WriteInt32LittleEndian(aname[0x18..], 0); // major
            BinaryPrimitives.WriteInt32LittleEndian(aname[0x1C..], 0); // minor
            BinaryPrimitives.WriteInt32LittleEndian(aname[0x20..], 0); // build
            BinaryPrimitives.WriteInt32LittleEndian(aname[0x24..], 0); // revision
            BinaryPrimitives.WriteUInt64LittleEndian(aname[0x28..], 0); // publicKeyToken: no signing key
        }

        return buffer;
    }

    /// <summary>
    /// ADR-0008: exactly one dummy <c>Il2CppInterfaceOffsetPair</c> — <c>interfaceTypeIndex = -1</c>
    /// (the "no value" sentinel, valid at any width), <c>offset = 0</c> — purely so
    /// <c>[compact_indices].TypeIndex.infer_from</c> has a real, non-empty table to solve
    /// <paramref name="typeIndexWidth"/> back out of (<c>stride - 4 == typeIndexWidth</c>). This
    /// project's pipeline does not otherwise read interface-offset data.
    /// </summary>
    private static byte[] WriteInterfaceOffsets(int typeIndexWidth)
    {
        var recordSize = Il2CppInterfaceOffsetPairRecord.SizeFor(typeIndexWidth);
        var buffer = new byte[recordSize];
        WriteCompactIndex(buffer.AsSpan(0, typeIndexWidth), typeIndexWidth, MetadataConstants.InvalidIndex);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(typeIndexWidth, 4), 0);
        return buffer;
    }

    /// <summary>
    /// ADR-0008: <paramref name="count"/> real <c>Il2CppGenericContainer</c> records (fixed 16
    /// bytes each — see <see cref="Il2CppGenericContainerRecord"/>'s remarks for why this one struct
    /// is never compact). Every record is the same self-consistent, trivial shape (no owner, zero
    /// type arguments, not a method container, no generic parameters) EXCEPT the last one when
    /// <paramref name="lastContainerParamCount"/> &gt; 0 (M3 slice A1(b)'s <c>WithGenericParameters</c>
    /// test lever) — that one gets <c>type_argc = lastContainerParamCount</c> and
    /// <c>genericParameterStart = 0</c>, so <c>genericParameters</c>' own cross-sum has something
    /// real to check against.
    /// </summary>
    private static byte[] WriteGenericContainers(int count, int lastContainerParamCount)
    {
        var buffer = new byte[count * Il2CppGenericContainerRecord.Size];
        for (var i = 0; i < count; i++)
        {
            var rec = buffer.AsSpan(i * Il2CppGenericContainerRecord.Size, Il2CppGenericContainerRecord.Size);
            var isLastNonTrivial = lastContainerParamCount > 0 && i == count - 1;
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x00..], MetadataConstants.InvalidIndex); // ownerIndex: unowned
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x04..], isLastNonTrivial ? lastContainerParamCount : 0); // type_argc
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x08..], 0); // is_method: a type container
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x0C..], isLastNonTrivial ? 0 : MetadataConstants.InvalidIndex); // genericParameterStart
        }

        return buffer;
    }

    /// <summary>M3 slice A1(b): one row per <paramref name="names"/> entry, all owned by the last
    /// (index <paramref name="genericContainerCount"/> - 1) container — see
    /// <see cref="WriteGenericContainers"/>. <c>constraintsStart</c>/<c>constraintsCount</c> are
    /// always empty (no constraint-decoding in this slice); <c>num</c> is the parameter's own
    /// position (0, 1, 2, ...), matching real IL2CPP's convention for <c>List&lt;T&gt;</c>'s single
    /// parameter always being <c>num = 0</c>.</summary>
    private static byte[] WriteGenericParameters(
        IReadOnlyList<string> names, StringTable strings, int genericContainerIndexWidth, int genericContainerCount)
    {
        var recordSize = Il2CppGenericParameterRecord.SizeFor(genericContainerIndexWidth);
        var buffer = new byte[names.Count * recordSize];
        var ownerIndex = genericContainerCount - 1;
        for (var i = 0; i < names.Count; i++)
        {
            var rec = buffer.AsSpan(i * recordSize, recordSize);
            var pos = 0;
            WriteCompactIndex(rec[pos..], genericContainerIndexWidth, ownerIndex); pos += genericContainerIndexWidth;
            BinaryPrimitives.WriteInt32LittleEndian(rec[pos..], strings.IndexOf(names[i])); pos += 4;
            BinaryPrimitives.WriteInt16LittleEndian(rec[pos..], -1); pos += 2; // constraintsStart: none
            BinaryPrimitives.WriteInt16LittleEndian(rec[pos..], 0); pos += 2; // constraintsCount
            BinaryPrimitives.WriteUInt16LittleEndian(rec[pos..], (ushort)i); pos += 2; // num
            BinaryPrimitives.WriteUInt16LittleEndian(rec[pos..], 0); pos += 2; // flags
        }

        return buffer;
    }

    // Il2CppPropertyDefinitionRecord — always fixed 20 bytes, no compact fields (see Layout file).
    private static byte[] WriteProperties(IReadOnlyList<WriterProperty> properties, StringTable strings)
    {
        var buffer = new byte[properties.Count * Il2CppPropertyDefinitionRecord.Size];
        for (var i = 0; i < properties.Count; i++)
        {
            var p = properties[i];
            var rec = buffer.AsSpan(i * Il2CppPropertyDefinitionRecord.Size, Il2CppPropertyDefinitionRecord.Size);
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x00..], strings.IndexOf(p.Name));
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x04..], p.GetMethodIndex);
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x08..], p.SetMethodIndex);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[0x0C..], 0); // attrs
            BinaryPrimitives.WriteUInt32LittleEndian(rec[0x10..], p.Token);
        }

        return buffer;
    }

    // Il2CppEventDefinitionRecord — fixed except typeIndex, which is compact TypeIndex-width.
    private static byte[] WriteEvents(IReadOnlyList<WriterEvent> events, StringTable strings, int typeIndexWidth)
    {
        var recordSize = Il2CppEventDefinitionRecord.SizeFor(typeIndexWidth);
        var buffer = new byte[events.Count * recordSize];
        for (var i = 0; i < events.Count; i++)
        {
            var e = events[i];
            var rec = buffer.AsSpan(i * recordSize, recordSize);
            var pos = 0;
            BinaryPrimitives.WriteInt32LittleEndian(rec[pos..], strings.IndexOf(e.Name)); pos += 4;
            WriteCompactIndex(rec[pos..], typeIndexWidth, e.TypeIndex); pos += typeIndexWidth;
            BinaryPrimitives.WriteInt32LittleEndian(rec[pos..], e.AddMethodIndex); pos += 4;
            BinaryPrimitives.WriteInt32LittleEndian(rec[pos..], e.RemoveMethodIndex); pos += 4;
            BinaryPrimitives.WriteInt32LittleEndian(rec[pos..], e.RaiseMethodIndex); pos += 4;
            BinaryPrimitives.WriteUInt32LittleEndian(rec[pos..], e.Token); pos += 4;
        }

        return buffer;
    }

    /// <summary>The raw <c>nestedTypes</c> array — always fixed i32 (schema remarks explain why:
    /// GlobalMetadata.cpp casts this section directly to <c>const TypeDefinitionIndex*</c>, bypassing
    /// <c>ReadIndex</c> entirely).</summary>
    private static byte[] WriteNestedTypeIndices(IReadOnlyList<int> nestedTypeIndices)
    {
        var buffer = new byte[nestedTypeIndices.Count * Il2CppNestedTypeIndexRecord.Size];
        for (var i = 0; i < nestedTypeIndices.Count; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(i * Il2CppNestedTypeIndexRecord.Size, 4), nestedTypeIndices[i]);
        }

        return buffer;
    }

    /// <summary>The raw <c>interfaces</c> array — ADR-0008 compact <c>TypeIndex</c> width, unlike
    /// <see cref="WriteNestedTypeIndices"/>.</summary>
    private static byte[] WriteInterfaceIndices(IReadOnlyList<int> interfaceIndices, int typeIndexWidth)
    {
        var buffer = new byte[interfaceIndices.Count * typeIndexWidth];
        for (var i = 0; i < interfaceIndices.Count; i++)
        {
            WriteCompactIndex(buffer.AsSpan(i * typeIndexWidth, typeIndexWidth), typeIndexWidth, interfaceIndices[i]);
        }

        return buffer;
    }

    // Il2CppFieldDefaultValueRecord — fieldIndex/dataIndex fixed, typeIndex compact.
    private static byte[] WriteFieldDefaultValues(IReadOnlyList<WriterFieldDefaultValue> values, int typeIndexWidth)
    {
        var recordSize = 4 + typeIndexWidth + 4;
        var buffer = new byte[values.Count * recordSize];
        for (var i = 0; i < values.Count; i++)
        {
            var v = values[i];
            var rec = buffer.AsSpan(i * recordSize, recordSize);
            var pos = 0;
            BinaryPrimitives.WriteInt32LittleEndian(rec[pos..], v.FieldIndex); pos += 4;
            WriteCompactIndex(rec[pos..], typeIndexWidth, v.TypeIndex); pos += typeIndexWidth;
            BinaryPrimitives.WriteInt32LittleEndian(rec[pos..], v.DataIndex); pos += 4;
        }

        return buffer;
    }

    // Il2CppParameterDefaultValueRecord — parameterIndex AND typeIndex both compact, dataIndex fixed.
    private static byte[] WriteParameterDefaultValues(IReadOnlyList<WriterParameterDefaultValue> values, int parameterIndexWidth, int typeIndexWidth)
    {
        var recordSize = parameterIndexWidth + typeIndexWidth + 4;
        var buffer = new byte[values.Count * recordSize];
        for (var i = 0; i < values.Count; i++)
        {
            var v = values[i];
            var rec = buffer.AsSpan(i * recordSize, recordSize);
            var pos = 0;
            WriteCompactIndex(rec[pos..], parameterIndexWidth, v.ParameterIndex); pos += parameterIndexWidth;
            WriteCompactIndex(rec[pos..], typeIndexWidth, v.TypeIndex); pos += typeIndexWidth;
            BinaryPrimitives.WriteInt32LittleEndian(rec[pos..], v.DataIndex); pos += 4;
        }

        return buffer;
    }

    /// <summary>The <c>strings</c> blob: NUL-terminated UTF-8, deduplicated by content, indexed by
    /// byte offset (doc 04 §3.1). Dedup is a writer choice — doc 04 says the reader must not
    /// <i>assume</i> dedup, not that a writer can't do it.</summary>
    private sealed class StringTable
    {
        private readonly List<byte> _bytes = [];
        private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);

        public int Count => _index.Count;

        public byte[] Bytes => [.. _bytes];

        public int Intern(string value)
        {
            if (_index.TryGetValue(value, out var existing))
            {
                return existing;
            }

            var offset = _bytes.Count;
            _bytes.AddRange(Encoding.UTF8.GetBytes(value));
            _bytes.Add(0);
            _index[value] = offset;
            return offset;
        }

        public int IndexOf(string value) => _index[value];
    }
}
