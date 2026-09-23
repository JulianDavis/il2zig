using System.Collections.Immutable;

namespace Il2Zig.Core.Schema;

/// <summary>
/// One entry of a schema's <c>[compact_indices]</c> table (ADR-0008): how the on-disk width of one
/// semantic index kind is sized for a given file. Exactly one of the two shapes applies —
/// <see cref="Count"/> for a width taken directly from a header section's element count, or
/// <see cref="InferFrom"/> for a width solved from a struct whose stride the header also gives, but
/// whose count depends on data the metadata reader alone doesn't have (<c>TypeIndex</c>, sized from
/// <c>Il2CppMetadataRegistration.typesCount</c> — a binary-side count, ADR-0008's "Decision"
/// section).
/// </summary>
public abstract record CompactIndexSpec
{
    /// <summary><c>{ count = "&lt;header section&gt;" }</c> — the width is
    /// <c>GetIndexSize(header section's element count)</c>, exactly as Unity's
    /// <c>GlobalMetadata.cpp</c> (<c>s_SerializedIndexSizes</c>) computes it.</summary>
    /// <param name="Section">A name from the schema's <c>[header].fields</c> list.</param>
    public sealed record Count(string Section) : CompactIndexSpec;

    /// <summary><c>{ infer_from = "&lt;struct&gt;" }</c> or <c>{ infer_from = ["&lt;struct&gt;", ...] }</c>
    /// — the width is solved from the first non-empty struct's table: <c>stride - (sum of the
    /// struct's other fields' widths)</c>, where <c>stride = section.size / section.count</c>. A
    /// solved width that isn't 1, 2 or 4 — or a list with no non-empty table at all — is
    /// <c>IL2010</c> (ADR-0008).</param>
    /// <param name="Structs">Struct names to try, in order; the first with a non-empty backing table
    /// wins.</param>
    public sealed record InferFrom(ImmutableArray<string> Structs) : CompactIndexSpec;
}
