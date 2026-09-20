namespace Il2Zig.Fixtures;

/// <summary>
/// The built-in ECMA-335 primitive types the fixture DSL can reference directly as a field,
/// parameter or return type, without an image/type definition of their own.
/// </summary>
/// <remarks>
/// Real IL2CPP represents these the same way: an <c>Il2CppType</c> whose <c>type</c> byte is one
/// of the built-in <see cref="Il2CppElementType"/> values, with no backing <c>Il2CppTypeDefinition</c>
/// (see <see cref="Il2CppElementType"/> for provenance). The fixture forge therefore never has to
/// synthesise a corelib assembly just to reference <c>System.Int32</c> — a primitive only ever
/// occupies a slot in the type-reference registry (<see cref="TypeRefEntry"/>), never a row in
/// <c>typeDefinitions</c>.
/// </remarks>
public enum Prim
{
    Void,
    Boolean,
    Char,
    SByte,
    Byte,
    Int16,
    UInt16,
    Int32,
    UInt32,
    Int64,
    UInt64,
    Single,
    Double,
    String,
    IntPtr,
    UIntPtr,

    /// <summary>System.Object — the one reference primitive, since so much signature code needs it.</summary>
    Object,
}

/// <summary>
/// Maps <see cref="Prim"/> to the ECMA-335 element-type byte IL2CPP stores in
/// <c>Il2CppType.type</c>.
/// </summary>
internal static class PrimExtensions
{
    public static Il2CppElementType ToTypeEnum(this Prim prim) => prim switch
    {
        Prim.Void => Il2CppElementType.Void,
        Prim.Boolean => Il2CppElementType.Boolean,
        Prim.Char => Il2CppElementType.Char,
        Prim.SByte => Il2CppElementType.I1,
        Prim.Byte => Il2CppElementType.U1,
        Prim.Int16 => Il2CppElementType.I2,
        Prim.UInt16 => Il2CppElementType.U2,
        Prim.Int32 => Il2CppElementType.I4,
        Prim.UInt32 => Il2CppElementType.U4,
        Prim.Int64 => Il2CppElementType.I8,
        Prim.UInt64 => Il2CppElementType.U8,
        Prim.Single => Il2CppElementType.R4,
        Prim.Double => Il2CppElementType.R8,
        Prim.String => Il2CppElementType.String,
        Prim.IntPtr => Il2CppElementType.I,
        Prim.UIntPtr => Il2CppElementType.U,
        Prim.Object => Il2CppElementType.Object,
        _ => throw new ArgumentOutOfRangeException(nameof(prim), prim, null),
    };
}
