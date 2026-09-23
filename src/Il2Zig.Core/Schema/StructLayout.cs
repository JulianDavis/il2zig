namespace Il2Zig.Core.Schema;

/// <summary>
/// How a <see cref="StructDef"/>'s fields are packed into bytes — see doc 04 §2.1's "layout" key.
/// </summary>
public enum StructLayout
{
    /// <summary>
    /// The metadata-side default (doc 04 §2.2): fields are packed back to back with no padding,
    /// in declared order. Every <c>global-metadata.dat</c> struct uses this — Unity's own
    /// serializer writes these structures densely, several at byte offsets that would never occur
    /// under natural C struct alignment (see <c>schemas/v39.toml</c>'s remarks on
    /// <c>Il2CppTypeDefinition</c>/<c>Il2CppMethodDefinition</c>).
    /// </summary>
    Packed,

    /// <summary>
    /// MSVC x64 natural alignment (doc 04 §2.1, doc 05 §8 B-3): each field is aligned to its own
    /// width, and the struct's total size is rounded up to its largest member's alignment. Used
    /// only by the binary-side structs (doc 04 §4) — <c>Il2CppCodeRegistration</c>,
    /// <c>Il2CppMetadataRegistration</c>, <c>Il2CppCodeGenModule</c>,
    /// <c>Il2CppTypeDefinitionSizes</c>, <c>Il2CppTokenAdjustorThunkPair</c> — which are real C
    /// structs compiled by MSVC into <c>GameAssembly.dll</c>, not serialized by Unity's metadata
    /// writer. No explicit padding fields are ever written in the schema; the padding is computed,
    /// exactly as MSVC's own layout algorithm computes it.
    /// </summary>
    Native,
}
