namespace Il2Zig.Core.Schema;

/// <summary>
/// The semantic meaning of a field, independent of its on-disk width (<see cref="FieldKind"/>).
/// This is what drives the automatic bounds validation in doc 04 §6 — "semantic aliases are not
/// cosmetic; they drive the automatic bounds validation... which is where most 'wrong schema'
/// bugs get caught." <see cref="None"/> means a plain primitive with no index semantics (e.g.
/// <c>flags</c>, <c>bitfield</c>) and is never bounds-checked.
/// </summary>
public enum SemanticKind
{
    /// <summary>A raw primitive — no semantic validation (doc 04 §2.3).</summary>
    None,

    StringIndex,
    TypeIndex,
    TypeDefinitionIndex,
    FieldIndex,
    MethodIndex,
    ParameterIndex,
    EventIndex,
    PropertyIndex,
    NestedTypeIndex,
    InterfacesIndex,
    VTableIndex,
    GenericContainerIndex,
    ImageIndex,
    AssemblyIndex,

    /// <summary>Validated as <c>(table&lt;&lt;24)|rid</c>, <c>rid &gt;= 1</c> (doc 04 §2.3, IL2019).</summary>
    Token,
}
