using System.Diagnostics.CodeAnalysis;

namespace Il2Zig.Core.Schema;

/// <summary>
/// The physical, on-disk representation of one field — doc 04 §2.3's type vocabulary, minus the
/// semantic layer (see <see cref="SemanticKind"/>). Every field in a bound
/// <see cref="Metadata.StructReader"/> resolves to exactly one of these; it is the enum the
/// reader's hot loop switches on (doc 04 §3 step 5: "a prebuilt array + a switch on a field-kind
/// enum is fine").
/// </summary>
public enum FieldKind
{
    U8,
    I8,
    U16,
    I16,
    U32,
    I32,
    U64,
    I64,

    /// <summary>8 bytes, always — binary-side structs only (doc 04 §2.3): x64-only means this is
    /// never 4 (ADR-0005).</summary>
    [SuppressMessage("Naming", "CA1720:Identifier contains type name",
        Justification = "\"ptr\" is doc 04 §2.3's own vocabulary term for this type; renaming it would "
            + "desynchronise the enum from the schema TOML keyword it represents.")]
    Ptr,
}

/// <summary>Byte width lookup for <see cref="FieldKind"/> — used by <see cref="Metadata.StructReader"/>
/// to compute field offsets by walking the schema's field list in order (doc 04 §2.2: field order
/// <i>is</i> layout order; there is no padding between v39 fields, several of which are not
/// 4-byte aligned — see <c>Il2Zig.Fixtures.Layout.MetadataStructs</c> for the evidence).</summary>
public static class FieldKindExtensions
{
    public static int Width(this FieldKind kind) => kind switch
    {
        FieldKind.U8 or FieldKind.I8 => 1,
        FieldKind.U16 or FieldKind.I16 => 2,
        FieldKind.U32 or FieldKind.I32 => 4,
        FieldKind.U64 or FieldKind.I64 or FieldKind.Ptr => 8,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };
}
