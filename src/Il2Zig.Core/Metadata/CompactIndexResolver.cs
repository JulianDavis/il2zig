using System.Collections.Immutable;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Schema;

namespace Il2Zig.Core.Metadata;

/// <summary>
/// ADR-0008's per-file width resolution: turns a schema's <c>[compact_indices]</c> declarations
/// into the actual 1/2/4-byte width each compact semantic index kind has in <i>this</i> file, using
/// only the header entries already read (doc 04 §3 steps 1-2) — before any struct is bound. Runs
/// once per read, never per record.
/// </summary>
public static class CompactIndexResolver
{
    /// <summary>
    /// Unity's own rule, <c>GetIndexSize</c> (<c>MetadataDeserialization.cpp</c>, ADR-0008): 1 byte
    /// if <paramref name="elementCount"/> &lt;= 255, 2 if &lt;= 65535, else 4. <c>&lt;=</c>, not
    /// <c>&lt;</c> — at exactly 255 or 65,535 elements the narrower width still applies, because the
    /// largest real index is one less than the count and all-ones stays free for the sentinel.
    /// </summary>
    public static int GetIndexSize(int elementCount) => elementCount switch
    {
        <= byte.MaxValue => 1,
        <= ushort.MaxValue => 2,
        _ => 4,
    };

    private static FieldKind WidthToKind(int width) => width switch
    {
        1 => FieldKind.U8,
        2 => FieldKind.U16,
        4 => FieldKind.U32,
        _ => throw new ArgumentOutOfRangeException(nameof(width), width, "resolved compact index width must be 1, 2 or 4."),
    };

    /// <summary>
    /// Resolves every entry of <paramref name="schema"/>'s <c>[compact_indices]</c> table. Returns
    /// <c>null</c> (with an <c>IL2010</c> diagnostic already added to <paramref name="bag"/>) if an
    /// <c>infer_from</c> entry could not be solved to a width of 1, 2 or 4 from any struct in its
    /// list. An empty <c>[compact_indices]</c> table (every schema before v38) resolves to an empty
    /// dictionary and never fails — ADR-0008's "schemas without the table behave exactly as today."
    /// </summary>
    public static ImmutableDictionary<SemanticKind, FieldKind>? Resolve(
        DiagnosticBag bag, VersionSchema schema, IReadOnlyDictionary<string, HeaderEntry> headerByName)
    {
        var builder = ImmutableDictionary.CreateBuilder<SemanticKind, FieldKind>();

        foreach (var (semantic, spec) in schema.CompactIndices)
        {
            switch (spec)
            {
                case CompactIndexSpec.Count(var section):
                {
                    // Section membership was already validated at schema-load time (SchemaLoader):
                    // "count" must name a declared [header].fields entry.
                    var entry = headerByName[section];
                    builder[semantic] = WidthToKind(GetIndexSize(entry.Count));
                    break;
                }

                case CompactIndexSpec.InferFrom(var candidates):
                {
                    var width = InferWidth(schema, headerByName, candidates, semantic);
                    if (width is null)
                    {
                        var candidateList = string.Join(", ", candidates.Select(c => $"{c.Struct}/{c.Table}"));
                        bag.Add(Severity.Error, DiagnosticCodes.TableSizeNotMultipleOfStructSize,
                            $"[compact_indices].{semantic} (infer_from = [{candidateList}]) could not be "
                                + "resolved to a width of 1, 2 or 4 byte(s) from any listed candidate.",
                            suggestion: "every listed table is empty, or none of them yields stride - (fixed field "
                                + "widths) in {1, 2, 4} — re-check the struct's field list against MetadataDeserialization.cpp.");
                        return null;
                    }

                    builder[semantic] = WidthToKind(width.Value);
                    break;
                }

                default:
                    throw new NotSupportedException($"unrecognised {nameof(CompactIndexSpec)} subtype '{spec.GetType().Name}'.");
            }
        }

        return builder.ToImmutable();
    }

    /// <summary>
    /// Tries every candidate in <paramref name="candidates"/>, in order, and returns the first
    /// resolved width; <c>null</c> if none produced a valid one. "Empty" means the named table has
    /// zero records — ADR-0008 says try the next candidate in the list in that case, not fail
    /// immediately. Each candidate's struct/table pairing is schema data (validated at schema-load
    /// time by <c>SchemaLoader</c>), not a hardcoded lookup — see the remarks on
    /// <see cref="Schema.CompactIndexSpec.InferFrom"/>.
    /// </summary>
    private static int? InferWidth(
        VersionSchema schema, IReadOnlyDictionary<string, HeaderEntry> headerByName,
        ImmutableArray<InferFromCandidate> candidates, SemanticKind semantic)
    {
        foreach (var candidate in candidates)
        {
            if (!schema.Structs.TryGetValue(candidate.Struct, out var def))
            {
                continue; // validated at schema-load time; defensive only.
            }

            if (!headerByName.TryGetValue(candidate.Table, out var entry))
            {
                continue; // validated at schema-load time; defensive only.
            }

            if (entry.Count <= 0)
            {
                continue; // empty table — ADR-0008: try the next struct in the list.
            }

            if (entry.Size % entry.Count != 0)
            {
                continue; // not a clean stride — cannot solve; try the next struct.
            }

            var stride = entry.Size / entry.Count;
            var fixedWidth = 0;
            foreach (var field in def.Fields)
            {
                if (field.Semantic != semantic)
                {
                    fixedWidth += field.Kind.Width();
                }
            }

            var width = stride - fixedWidth;
            if (width is 1 or 2 or 4)
            {
                return width;
            }
        }

        return null;
    }
}
