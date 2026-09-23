namespace Il2Zig.Core.Resolve;

/// <summary>
/// Which of the two real-world shapes <c>Il2CppMetadataRegistration.fieldOffsets</c> turned out to
/// be, once <see cref="FieldOffsetModeDetector"/> has looked at the actual bytes (doc 05 §6).
/// </summary>
public enum FieldOffsetMode
{
    /// <summary><c>const int32_t**</c> — one pointer per <c>TypeDefinitionIndex</c>, each either
    /// null (no instance fields) or pointing at that type's own <c>int32_t[fieldCount]</c> array.</summary>
    Pointers,

    /// <summary>A single flat <c>int32_t[]</c>, indexed by global field index across the whole
    /// file (doc 05 §6; see the fixture-forge remarks in
    /// <c>Il2Zig.Fixtures.PeWriter</c> for why that indexing, specifically, was chosen).</summary>
    Values,
}
