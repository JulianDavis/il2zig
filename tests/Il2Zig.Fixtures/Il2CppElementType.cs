namespace Il2Zig.Fixtures;

/// <summary>
/// The ECMA-335 <c>ELEMENT_TYPE_*</c> values IL2CPP stores in <c>Il2CppType.type</c>.
/// </summary>
/// <remarks>
/// Source: ECMA-335 §II.23.1.16 (the "Element types used in signatures" table), which is a public,
/// versionless standard — these byte values do not change with the CLR or with IL2CPP. Doc
/// 04-metadata-reader.md §4.1 confirms this explicitly for the subset it names
/// (<c>IL2CPP_TYPE_VOID = 1</c>, <c>_BOOLEAN = 2</c>, … <c>_OBJECT = 0x1c</c>, <c>_SZARRAY = 0x1d</c>,
/// <c>_VAR = 0x13</c>, <c>_MVAR = 0x1e</c>, <c>_GENERICINST = 0x15</c>) and says to hard-code them in
/// one enum rather than putting them in the schema. Only the values the fixture forge actually
/// emits are listed; the rest of the ECMA table (arrays, function pointers, custom modifiers, …) is
/// omitted because M0's fluent API has no surface that would produce them.
/// </remarks>
public enum Il2CppElementType : byte
{
    Void = 0x01,
    Boolean = 0x02,
    Char = 0x03,
    I1 = 0x04,
    U1 = 0x05,
    I2 = 0x06,
    U2 = 0x07,
    I4 = 0x08,
    U4 = 0x09,
    I8 = 0x0a,
    U8 = 0x0b,
    R4 = 0x0c,
    R8 = 0x0d,
    String = 0x0e,
    ValueType = 0x11,
    Class = 0x12,
    I = 0x18,
    U = 0x19,
    Object = 0x1c,
}
