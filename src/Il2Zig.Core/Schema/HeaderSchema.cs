using System.Collections.Immutable;

namespace Il2Zig.Core.Schema;

/// <summary>
/// The shape of one header entry — ADR-0007. Up to and including v31 the file header is an
/// ordered list of <c>(offset:i32, size:i32)</c> pairs (doc 04 §2.1's original description);
/// starting at v39 it is Unity's <c>Il2CppSectionMetadata { int32 offset; int32 size; int32 count; }</c>
/// triple. The reader picks a header walker from this one key alone — nothing else in the
/// pipeline branches on it (ADR-0007's decision).
/// </summary>
public enum HeaderEntryShape
{
    /// <summary>8 bytes per entry: <c>(offset, size)</c>. No <c>count</c> — the ADR-0007
    /// cross-check (IL2011) does not apply to schemas using this shape.</summary>
    OffsetSize,

    /// <summary>12 bytes per entry: <c>(offset, size, count)</c> — v39+ (ADR-0007).</summary>
    OffsetSizeCount,
}

/// <summary>
/// The <c>[header]</c> block: the entry shape (ADR-0007) plus the ordered list of section names.
/// <c>sanity</c> and <c>version</c> are not listed here — they are two bare <c>u32</c>/<c>i32</c>
/// at <c>0x00</c>/<c>0x04</c> in every version, not sections (ADR-0007).
/// </summary>
/// <param name="Entry">The on-disk shape of one header entry.</param>
/// <param name="Fields">Section names, in header order — order IS the layout (doc 04 §2.2).</param>
public sealed record HeaderSchema(HeaderEntryShape Entry, ImmutableArray<string> Fields)
{
    /// <summary>Byte width of one header entry, per <see cref="Entry"/>.</summary>
    public int EntrySize => Entry switch
    {
        HeaderEntryShape.OffsetSize => 8,
        HeaderEntryShape.OffsetSizeCount => 12,
        _ => throw new ArgumentOutOfRangeException(nameof(Entry)),
    };

    /// <summary><c>sanity(u32) + version(i32)</c> before the entries begin — fixed across every
    /// version (ADR-0007).</summary>
    public const int FixedHeaderSize = 8;

    /// <summary><c>8 + fields.Length * EntrySize</c> — must equal the first section's offset for a
    /// well-formed file (ADR-0007's free structural check, IL2006).</summary>
    public int TotalSize => FixedHeaderSize + (Fields.Length * EntrySize);
}
