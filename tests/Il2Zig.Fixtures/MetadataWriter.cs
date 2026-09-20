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
/// </remarks>
internal static class MetadataWriter
{
    public static byte[] Write(
        IReadOnlyList<WriterImage> images,
        IReadOnlyList<WriterAssembly> assemblies,
        IReadOnlyList<WriterType> types,
        IReadOnlyList<WriterMethod> methods,
        IReadOnlyList<WriterField> fields,
        IReadOnlyList<WriterParam> parameters)
    {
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

        var sections = new Dictionary<string, (byte[] Bytes, int Count)>
        {
            ["stringLiterals"] = ([], 0),
            ["stringLiteralData"] = ([], 0),
            ["strings"] = (strings.Bytes, strings.Count),
            ["events"] = ([], 0),
            ["properties"] = ([], 0),
            ["methods"] = (WriteMethods(methods, strings), methods.Count),
            ["parameterDefaultValues"] = ([], 0),
            ["fieldDefaultValues"] = ([], 0),
            ["fieldAndParameterDefaultValueData"] = ([], 0),
            ["fieldMarshaledSizes"] = ([], 0),
            ["parameters"] = (WriteParameters(parameters, strings), parameters.Count),
            ["fields"] = (WriteFields(fields, strings), fields.Count),
            ["genericParameters"] = ([], 0),
            ["genericParameterConstraints"] = ([], 0),
            ["genericContainers"] = ([], 0),
            ["nestedTypes"] = ([], 0),
            ["interfaces"] = ([], 0),
            ["vtableMethods"] = ([], 0),
            ["interfaceOffsets"] = ([], 0),
            ["typeDefinitions"] = (WriteTypeDefinitions(types, strings), types.Count),
            ["images"] = (WriteImages(images, strings), images.Count),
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

    // Il2CppTypeDefinitionRecord, 82 bytes — see Layout/MetadataStructs.cs for the full provenance.
    private static byte[] WriteTypeDefinitions(IReadOnlyList<WriterType> types, StringTable strings)
    {
        var buffer = new byte[types.Count * Il2CppTypeDefinitionRecord.Size];
        for (var i = 0; i < types.Count; i++)
        {
            var t = types[i];
            var rec = buffer.AsSpan(i * Il2CppTypeDefinitionRecord.Size, Il2CppTypeDefinitionRecord.Size);
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x00..], strings.IndexOf(t.Name));
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x04..], strings.IndexOf(t.Namespace));
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x08..], t.ByvalTypeIndex);
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x0C..], MetadataConstants.InvalidIndex); // declaringTypeIndex: no nested types
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x10..], t.ParentTypeIndex);
            BinaryPrimitives.WriteInt16LittleEndian(rec[0x14..], (short)MetadataConstants.InvalidIndex); // genericContainerIndex: no generics
            BinaryPrimitives.WriteUInt32LittleEndian(rec[0x16..], 0x00100001); // flags: BeforeFieldInit|Public (ECMA-335 TypeAttributes)
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x1A..], t.FieldCount > 0 ? t.FieldStart : MetadataConstants.InvalidIndex);
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x1E..], t.MethodCount > 0 ? t.MethodStart : MetadataConstants.InvalidIndex);
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x22..], MetadataConstants.InvalidIndex); // eventStart: no events
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x26..], MetadataConstants.InvalidIndex); // propertyStart: no properties
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x2A..], MetadataConstants.InvalidIndex); // nestedTypesStart: no nested types
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x2E..], MetadataConstants.InvalidIndex); // interfacesStart: no interfaces
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x32..], MetadataConstants.InvalidIndex); // vtableStart: no vtable
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x36..], MetadataConstants.InvalidIndex); // interfaceOffsetsStart: no interfaces
            BinaryPrimitives.WriteUInt16LittleEndian(rec[0x3A..], (ushort)t.MethodCount);
            BinaryPrimitives.WriteUInt16LittleEndian(rec[0x3C..], 0); // property_count
            BinaryPrimitives.WriteUInt16LittleEndian(rec[0x3E..], (ushort)t.FieldCount);
            BinaryPrimitives.WriteUInt16LittleEndian(rec[0x40..], 0); // event_count
            BinaryPrimitives.WriteUInt16LittleEndian(rec[0x42..], 0); // nested_type_count
            BinaryPrimitives.WriteUInt16LittleEndian(rec[0x44..], 0); // vtable_count
            BinaryPrimitives.WriteUInt16LittleEndian(rec[0x46..], 0); // interfaces_count
            BinaryPrimitives.WriteUInt16LittleEndian(rec[0x48..], 0); // interface_offsets_count
            BinaryPrimitives.WriteUInt32LittleEndian(rec[0x4A..], 0x00000C00); // bitfield: most common observed value; unread by this forge
            BinaryPrimitives.WriteUInt32LittleEndian(rec[0x4E..], t.Token);
        }

        return buffer;
    }

    // Il2CppMethodDefinitionRecord, 32 bytes — see Layout/MetadataStructs.cs for the full provenance.
    private static byte[] WriteMethods(IReadOnlyList<WriterMethod> methods, StringTable strings)
    {
        var buffer = new byte[methods.Count * Il2CppMethodDefinitionRecord.Size];
        for (var i = 0; i < methods.Count; i++)
        {
            var m = methods[i];
            var rec = buffer.AsSpan(i * Il2CppMethodDefinitionRecord.Size, Il2CppMethodDefinitionRecord.Size);
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x00..], strings.IndexOf(m.Name));
            BinaryPrimitives.WriteUInt16LittleEndian(rec[0x04..], (ushort)m.DeclaringTypeDefIndex);
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x06..], m.ReturnTypeIndex);
            var returnParamToken = MetadataConstants.MakeToken(MetadataConstants.ParamTableId, 0); // rid 0 = "no explicit return-parameter row"
            BinaryPrimitives.WriteUInt32LittleEndian(rec[0x0A..], returnParamToken);
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x0E..], m.ParameterCount > 0 ? m.ParameterStart : MetadataConstants.InvalidIndex);
            BinaryPrimitives.WriteInt16LittleEndian(rec[0x12..], (short)MetadataConstants.InvalidIndex); // genericContainerIndex: no generics
            BinaryPrimitives.WriteUInt32LittleEndian(rec[0x14..], m.Token);
            var flags = 0x0006u; // Public
            flags |= 0x0080; // HideBySig
            if (m.IsStatic)
            {
                flags |= 0x0010; // Static
            }

            BinaryPrimitives.WriteUInt16LittleEndian(rec[0x18..], (ushort)flags);
            BinaryPrimitives.WriteUInt16LittleEndian(rec[0x1A..], 0); // iflags
            BinaryPrimitives.WriteUInt16LittleEndian(rec[0x1C..], unchecked((ushort)MetadataConstants.InvalidIndex)); // slot: not virtual
            BinaryPrimitives.WriteUInt16LittleEndian(rec[0x1E..], (ushort)m.ParameterCount);
        }

        return buffer;
    }

    // Il2CppFieldDefinitionRecord, 12 bytes — unchanged from the pre-v39 shape (see Layout file).
    private static byte[] WriteFields(IReadOnlyList<WriterField> fields, StringTable strings)
    {
        var buffer = new byte[fields.Count * Il2CppFieldDefinitionRecord.Size];
        for (var i = 0; i < fields.Count; i++)
        {
            var f = fields[i];
            var rec = buffer.AsSpan(i * Il2CppFieldDefinitionRecord.Size, Il2CppFieldDefinitionRecord.Size);
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x00..], strings.IndexOf(f.Name));
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x04..], f.TypeIndex);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[0x08..], f.Token);
        }

        return buffer;
    }

    // Il2CppParameterDefinitionRecord, 12 bytes — unchanged from the pre-v39 shape (see Layout file).
    private static byte[] WriteParameters(IReadOnlyList<WriterParam> parameters, StringTable strings)
    {
        var buffer = new byte[parameters.Count * Il2CppParameterDefinitionRecord.Size];
        for (var i = 0; i < parameters.Count; i++)
        {
            var p = parameters[i];
            var rec = buffer.AsSpan(i * Il2CppParameterDefinitionRecord.Size, Il2CppParameterDefinitionRecord.Size);
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x00..], strings.IndexOf(p.Name));
            BinaryPrimitives.WriteUInt32LittleEndian(rec[0x04..], p.Token);
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x08..], p.TypeIndex);
        }

        return buffer;
    }

    // Il2CppImageDefinitionRecord, 36 bytes — see Layout/MetadataStructs.cs, whose remarks carry
    // the full field-by-field provenance and the M1 correction to typeStart/typeCount.
    private static byte[] WriteImages(IReadOnlyList<WriterImage> images, StringTable strings)
    {
        var buffer = new byte[images.Count * Il2CppImageDefinitionRecord.Size];
        for (var i = 0; i < images.Count; i++)
        {
            var img = images[i];
            var rec = buffer.AsSpan(i * Il2CppImageDefinitionRecord.Size, Il2CppImageDefinitionRecord.Size);
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x00..], strings.IndexOf(img.Name));
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x04..], img.AssemblyIndex);

            // typeStart is genuinely 16-bit on disk (Layout/MetadataStructs.cs). A fixture that
            // declared more than short.MaxValue types could not be represented, and silently
            // truncating would plant exactly the kind of wrong-but-plausible data doc 11 §2 says a
            // fixture must never contain — so refuse instead.
            if (img.TypeStart > short.MaxValue)
            {
                throw new InvalidOperationException(
                    $"image '{img.Name}' has typeStart {img.TypeStart}, which does not fit v39's 16-bit "
                    + $"Il2CppImageDefinition.typeStart (max {short.MaxValue}).");
            }

            BinaryPrimitives.WriteInt16LittleEndian(rec[0x08..], (short)img.TypeStart);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[0x0A..], (uint)img.TypeCount);
            BinaryPrimitives.WriteInt16LittleEndian(rec[0x0E..], unchecked((short)MetadataConstants.InvalidIndex)); // exportedTypeStart: fixtures export nothing
            BinaryPrimitives.WriteUInt32LittleEndian(rec[0x10..], 0); // exportedTypeCount
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x14..], MetadataConstants.InvalidIndex); // entryPointIndex: no entry point in fixtures
            BinaryPrimitives.WriteUInt32LittleEndian(rec[0x18..], img.Token);
            BinaryPrimitives.WriteInt32LittleEndian(rec[0x1C..], 0); // customAttributeStart
            BinaryPrimitives.WriteUInt32LittleEndian(rec[0x20..], 0); // customAttributeCount: fixtures emit no attribute data
        }

        return buffer;
    }

    // Il2CppAssemblyDefinitionRecord, 68 bytes — see Layout/MetadataStructs.cs. This forge never
    // populates referencedAssemblies, so 0/0 is both simple and correct for that pair.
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
