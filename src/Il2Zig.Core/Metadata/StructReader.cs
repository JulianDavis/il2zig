using System.Buffers.Binary;
using Il2Zig.Core.Schema;

namespace Il2Zig.Core.Metadata;

/// <summary>One field of a bound <see cref="StructReader"/>: its schema definition plus the byte
/// offset <see cref="StructReader.Bind"/> computed for it.</summary>
public readonly record struct FieldPlan(string Name, FieldKind Kind, SemanticKind Semantic, int Offset);

/// <summary>
/// A schema's <c>[struct.*]</c> block, compiled once into a flat array of <see cref="FieldPlan"/>
/// plus a total record size (doc 04 §3 step 5: "Bind — build a <c>StructReader</c> per struct from
/// the schema: a compiled array of <c>(fieldName, kind, offset)</c> plus a total size. Do this
/// once; do not interpret TOML per record.").
/// </summary>
/// <remarks>
/// The hot-path reads (<see cref="ReadSigned"/>/<see cref="ReadUnsigned"/>) take a pre-resolved
/// <c>fieldIndex</c> (from <see cref="IndexOf"/>, called once per caller at bind time, not per
/// record) and switch on <see cref="FieldKind"/> to do a direct <see cref="BinaryPrimitives"/>
/// read at a precomputed offset — "a prebuilt array + a switch on a field-kind enum" (doc 04 §3
/// step 5), never a per-record dictionary lookup by field name.
/// </remarks>
public sealed class StructReader
{
    private readonly FieldPlan[] _fields;

    private StructReader(string structName, FieldPlan[] fields, int size)
    {
        StructName = structName;
        _fields = fields;
        Size = size;
    }

    /// <summary>The struct's name, e.g. <c>"Il2CppTypeDefinition"</c>.</summary>
    public string StructName { get; }

    /// <summary>Total bytes of one record. For <see cref="Schema.StructLayout.Packed"/> (every
    /// metadata-side struct) this is the sum of every field's width with no padding — v39 packs
    /// fields back to back, some at offsets that are not multiples of 4 (docs/appendix/
    /// metadata-version-matrix.md §v39). For <see cref="Schema.StructLayout.Native"/> (the
    /// binary-side structs, doc 04 §4) this is the MSVC x64 natural-alignment size, rounded up to
    /// the widest member's alignment.</summary>
    public int Size { get; }

    public IReadOnlyList<FieldPlan> Fields => _fields;

    /// <summary>Computes byte offsets for every field of <paramref name="def"/>, in declared
    /// (= on-disk) order, and returns the compiled reader. Pure function of the schema; safe to
    /// cache per <c>(schema, struct name)</c> pair. Dispatches on <see cref="StructDef.Layout"/>
    /// (doc 04 §2.1): <see cref="StructLayout.Packed"/> sums widths with no padding (every
    /// metadata-side struct); <see cref="StructLayout.Native"/> computes MSVC x64 natural
    /// alignment (the binary-side structs, doc 04 §4).</summary>
    public static StructReader Bind(StructDef def) => def.Layout switch
    {
        StructLayout.Packed => BindPacked(def),
        StructLayout.Native => BindNative(def),
        _ => throw new ArgumentOutOfRangeException(nameof(def), def.Layout, $"struct '{def.Name}' has an unrecognised layout."),
    };

    private static StructReader BindPacked(StructDef def)
    {
        var fields = new FieldPlan[def.Fields.Length];
        var offset = 0;
        for (var i = 0; i < def.Fields.Length; i++)
        {
            var f = def.Fields[i];
            fields[i] = new FieldPlan(f.Name, f.Kind, f.Semantic, offset);
            offset += f.Kind.Width();
        }

        return new StructReader(def.Name, fields, offset);
    }

    /// <summary>
    /// MSVC x64 natural alignment: each field is aligned to its own width (1/2/4/8 bytes — every
    /// <see cref="FieldKind"/> width is a power of two, so "aligned to its own width" and "aligned
    /// to its own size" coincide, matching the ABI exactly), and the struct's total size is rounded
    /// up to the widest member's alignment. No explicit padding fields — the gaps are computed, not
    /// declared (doc 04 §2.1: "do NOT add explicit padding fields").
    /// </summary>
    private static StructReader BindNative(StructDef def)
    {
        var fields = new FieldPlan[def.Fields.Length];
        var offset = 0;
        var maxAlign = 1;
        for (var i = 0; i < def.Fields.Length; i++)
        {
            var f = def.Fields[i];
            var width = f.Kind.Width();
            offset = AlignUp(offset, width);
            fields[i] = new FieldPlan(f.Name, f.Kind, f.Semantic, offset);
            offset += width;
            maxAlign = Math.Max(maxAlign, width);
        }

        var size = AlignUp(offset, maxAlign);
        return new StructReader(def.Name, fields, size);
    }

    private static int AlignUp(int value, int alignment) => (value + alignment - 1) / alignment * alignment;

    /// <summary>
    /// Resolves a field name to its index in <see cref="Fields"/> — an O(n) scan over a handful of
    /// fields, meant to be called once per field a caller cares about, at bind time, and cached as
    /// a small int by that caller (see <see cref="MetadataReader"/>'s table readers). Never call
    /// this per record; that is exactly the "dictionary lookup per field" doc 04 §3 step 5 forbids.
    /// </summary>
    public int IndexOf(string fieldName)
    {
        for (var i = 0; i < _fields.Length; i++)
        {
            if (string.Equals(_fields[i].Name, fieldName, StringComparison.Ordinal))
            {
                return i;
            }
        }

        throw new KeyNotFoundException($"struct '{StructName}' has no field named '{fieldName}'.");
    }

    /// <summary>Reads a signed field (<c>i8/i16/i32/i64</c>), sign-extended to <see cref="long"/>.</summary>
    public long ReadSigned(ReadOnlySpan<byte> record, int fieldIndex)
    {
        var plan = _fields[fieldIndex];
        var at = record.Slice(plan.Offset, plan.Kind.Width());
        return plan.Kind switch
        {
            FieldKind.I8 => (sbyte)at[0],
            FieldKind.I16 => BinaryPrimitives.ReadInt16LittleEndian(at),
            FieldKind.I32 => BinaryPrimitives.ReadInt32LittleEndian(at),
            FieldKind.I64 => BinaryPrimitives.ReadInt64LittleEndian(at),
            _ => throw new InvalidOperationException($"field '{plan.Name}' is {plan.Kind}, not a signed integer kind."),
        };
    }

    /// <summary>Reads an unsigned field (<c>u8/u16/u32/u64/ptr</c>), zero-extended to <see cref="ulong"/>.</summary>
    public ulong ReadUnsigned(ReadOnlySpan<byte> record, int fieldIndex)
    {
        var plan = _fields[fieldIndex];
        var at = record.Slice(plan.Offset, plan.Kind.Width());
        return plan.Kind switch
        {
            FieldKind.U8 => at[0],
            FieldKind.U16 => BinaryPrimitives.ReadUInt16LittleEndian(at),
            FieldKind.U32 => BinaryPrimitives.ReadUInt32LittleEndian(at),
            FieldKind.U64 or FieldKind.Ptr => BinaryPrimitives.ReadUInt64LittleEndian(at),
            _ => throw new InvalidOperationException($"field '{plan.Name}' is {plan.Kind}, not an unsigned integer kind."),
        };
    }
}
