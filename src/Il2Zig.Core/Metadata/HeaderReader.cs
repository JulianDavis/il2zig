using System.Buffers.Binary;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Schema;

namespace Il2Zig.Core.Metadata;

/// <summary>One header section entry, after the ADR-0007 header walker has decoded it.</summary>
/// <param name="Name">Section name, from <see cref="HeaderSchema.Fields"/>.</param>
/// <param name="Offset">Byte offset into the file.</param>
/// <param name="Size">Byte length of the section.</param>
/// <param name="Count">
/// Element count, straight from the file — only meaningful for
/// <see cref="HeaderEntryShape.OffsetSizeCount"/> schemas; <c>-1</c> for
/// <see cref="HeaderEntryShape.OffsetSize"/> ones, which don't carry a count at all (ADR-0007).
/// </param>
public readonly record struct HeaderEntry(string Name, int Offset, int Size, int Count);

/// <summary>
/// Reads the file header per doc 04 §3 steps 1–2 and ADR-0007: the header walker is picked from
/// <see cref="HeaderSchema.Entry"/> alone — nothing else in the reader branches on header shape.
/// </summary>
public static class HeaderReader
{
    /// <summary>
    /// Reads <paramref name="header"/>'s entries from <paramref name="bytes"/>. Returns
    /// <c>null</c> (with diagnostics in <paramref name="bag"/>) if the file is too short to even
    /// contain the header, or if any entry's <c>offset + size</c> exceeds the file (<c>IL2002</c>).
    /// </summary>
    public static HeaderEntry[]? Read(ReadOnlySpan<byte> bytes, HeaderSchema header, DiagnosticBag bag)
    {
        var totalSize = header.TotalSize;
        if (bytes.Length < totalSize)
        {
            bag.Add(Severity.Error, DiagnosticCodes.OffsetOutOfRange,
                $"file too short to contain the {header.Fields.Length}-entry header",
                context: $"length={bytes.Length}, need >= {totalSize}",
                suggestion: "the file is truncated, or the wrong schema was selected — re-check --force-version.");
            return null;
        }

        var entrySize = header.EntrySize;
        var entries = new HeaderEntry[header.Fields.Length];
        for (var i = 0; i < header.Fields.Length; i++)
        {
            var b = HeaderSchema.FixedHeaderSize + (i * entrySize);
            var offset = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(b, 4));
            var size = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(b + 4, 4));
            var count = header.Entry == HeaderEntryShape.OffsetSizeCount
                ? BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(b + 8, 4))
                : -1;
            entries[i] = new HeaderEntry(header.Fields[i], offset, size, count);

            if (offset < 0 || size < 0 || (long)offset + size > bytes.Length)
            {
                bag.Add(Severity.Error, DiagnosticCodes.OffsetOutOfRange,
                    $"section '{header.Fields[i]}' offset+size exceeds file length",
                    context: $"offset={offset} size={size} fileLength={bytes.Length}",
                    suggestion: "the schema's header entry shape or field order is probably wrong for this file — re-check ADR-0007.");
            }
        }

        // ADR-0007's free structural check: 8 + n*entrySize must equal the first section's offset.
        if (entries.Length > 0 && entries[0].Offset != totalSize)
        {
            bag.Add(Severity.Error, DiagnosticCodes.HeaderLengthMismatch,
                $"computed header size {totalSize} does not equal the first section's offset {entries[0].Offset}",
                suggestion: "the schema's [header] entry shape is probably wrong for this file (ADR-0007) — "
                    + "try the other header entry shape or a different schema version.");
        }

        return entries;
    }
}
