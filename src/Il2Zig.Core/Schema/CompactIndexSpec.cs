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

    /// <summary>
    /// <c>{ infer_from = [ { struct = "&lt;name&gt;", table = "&lt;header section&gt;" }, ... ] }</c>
    /// — the width is solved from the first candidate whose named table is non-empty:
    /// <c>stride - (sum of the struct's other fields' widths)</c>, where
    /// <c>stride = table.size / table.count</c>. A solved width that isn't 1, 2 or 4 — or a list
    /// with no non-empty table at all — is <c>IL2010</c> (ADR-0008).
    /// </summary>
    /// <param name="Candidates">Struct/table pairs to try, in order; the first whose table is
    /// non-empty wins. Each pair is explicit schema data — ADR-0008's original syntax named only the
    /// struct and left the reader to guess which header section held it (an M1-era hardcoded
    /// struct-name-to-table-name pairing that the ADR itself calls out as debt); naming the table
    /// here too means a future Unity version's new <c>infer_from</c> candidate is a schema edit, not
    /// a code change (non-negotiable #3).</param>
    public sealed record InferFrom(ImmutableArray<InferFromCandidate> Candidates) : CompactIndexSpec;
}

/// <summary>One <c>infer_from</c> candidate: a struct name plus the <c>[header].fields</c> section
/// name that holds its records (ADR-0008).</summary>
public readonly record struct InferFromCandidate(string Struct, string Table);
