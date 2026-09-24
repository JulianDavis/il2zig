namespace Il2Zig.Core.Model;

/// <summary>
/// <c>IL2200</c>–<c>IL2239</c>: building the model (<see cref="Build.SymbolModelBuilder"/>) — type
/// reference resolution, method classification, stable ids. See <see cref="DiagnosticCodes"/>'s
/// remarks for the full range split.
/// </summary>
public static partial class DiagnosticCodes
{
    /// <summary>Degraded. A <c>TypeIndex</c>/<c>Il2CppType</c> reference could not be resolved to a
    /// <see cref="TypeRef"/> — out of range, an unsupported <c>Il2CppTypeEnum</c> tag, or a klass
    /// payload pointing outside <c>typeDefinitions</c>. The symbol gets <see cref="TypeRef.Opaque"/>
    /// instead; everything else in the model is still built.</summary>
    public const string OpaqueTypeRef = "IL2200";

    /// <summary>Info. Two or more stable ids collided at 8 bytes and were extended to 12 — expected
    /// to happen approximately never (doc 06 §7: ~10⁻⁹ at 200k symbols); reported so it's visible
    /// when it does.</summary>
    public const string StableIdCollision = "IL2201";

    /// <summary>Degraded. <see cref="Resolve.Il2CppTypeDecoder.DecodeAll"/> could not decode one or
    /// more entries of <c>metadataRegistration.types[]</c> — any <c>TypeRef</c> that would have
    /// reached that entry degrades to <c>TypeRef.Opaque</c> via <see cref="OpaqueTypeRef"/> (that
    /// per-reference diagnostic is what actually fires; this one summarises the root cause once
    /// instead of per reference).</summary>
    public const string TypeDecodeFailures = "IL2202";
}
