using Il2Zig.Core.Binary;

namespace Il2Zig.Core.Resolve;

/// <summary>
/// Decodes just enough of <c>Il2CppType</c>'s bitfield (doc 04 §4.1 — "one special case... a
/// dedicated decoder is clearer and faster than a general bit-slicing mini-language") to support
/// doc 05 §5.4 check 5: the field's own <c>attrs</c> (a <c>System.Reflection.FieldAttributes</c>
/// value when the <c>Il2CppType</c> is reached via a field's <c>typeIndex</c>) and a type's
/// <c>valuetype</c> bit. This is deliberately not a general <c>Il2CppType</c> decoder — doc 04 §4.1
/// (M-7) is a metadata-reader milestone that hasn't landed yet; this exists only because check 5
/// needs these two bits specifically, and doesn't try to do more than that.
/// </summary>
/// <remarks>
/// <c>Il2CppType</c> is a real C struct (native x64 layout, not a schema-driven one — doc 04 §4.1
/// says so explicitly), so its offsets are fixed ABI facts, not schema data:
/// <c>data</c> (the 8-byte union) at <c>+0x00</c>, the packed bitfield at <c>+0x08</c>, 16 bytes
/// total. The v27.2+ packing (the only one v39 uses — <c>schemas/v39.toml</c>'s
/// <c>type_bits_layout = "v27_2"</c>) is <c>attrs:16, type:8, num_mods:5, byref:1, pinned:1,
/// valuetype:1</c>, low bit first — see the cross-checked evidence in
/// <c>tests/Il2Zig.Fixtures/Layout/BinaryStructs.cs</c>'s <c>Il2CppTypeRecord</c> remarks.
/// </remarks>
public static class Il2CppTypeBits
{
    private const int BitfieldOffset = 0x08;
    private const int AttrsShift = 0;
    private const uint AttrsMask = 0xFFFF;
    private const int ValueTypeShift = 31;

    /// <summary><c>System.Reflection.FieldAttributes.Static</c> (ECMA-335).</summary>
    public const ushort FieldAttributeStatic = 0x0010;

    /// <summary><c>System.Reflection.FieldAttributes.Literal</c> (ECMA-335) — a compile-time
    /// constant, which (like a static field) has no per-instance storage and therefore no instance
    /// offset to validate.</summary>
    public const ushort FieldAttributeLiteral = 0x0040;

    /// <summary>
    /// Reads the packed <c>attrs</c> field and the <c>valuetype</c> bit from the <c>Il2CppType</c>
    /// at <paramref name="typeVa"/>. Only <c>type_bits_layout = "v27_2"</c> is implemented (the only
    /// layout v39 — this project's only supported schema — uses); any other value throws, since
    /// doc 04 §4.1 requires "exactly two decoders" and this milestone only needs the one M2's target
    /// actually has.
    /// </summary>
    public static (ushort Attrs, bool ValueType) Decode(PeImage image, ulong typeVa, string typeBitsLayout)
    {
        if (typeBitsLayout != "v27_2")
        {
            throw new NotSupportedException(
                $"Il2CppType bitfield layout '{typeBitsLayout}' is not implemented — only \"v27_2\" is "
                + "(doc 04 §4.1's full decoder set is M-7, not this milestone; doc 05 §5.4 check 5 only "
                + "needs v27_2, the layout v39 uses).");
        }

        var bitfield = image.Read<uint>(typeVa + BitfieldOffset);
        var attrs = (ushort)((bitfield >> AttrsShift) & AttrsMask);
        var valueType = ((bitfield >> ValueTypeShift) & 1) != 0;
        return (attrs, valueType);
    }

    /// <summary>True if <paramref name="attrs"/> marks a static or literal (const) field — neither
    /// has a per-instance storage offset (doc 05 §5.4 check 5 only validates instance fields).</summary>
    public static bool IsStaticOrLiteral(ushort attrs) =>
        (attrs & (FieldAttributeStatic | FieldAttributeLiteral)) != 0;
}
