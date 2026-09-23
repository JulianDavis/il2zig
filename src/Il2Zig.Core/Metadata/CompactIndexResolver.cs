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

    /// <summary>
    /// Maps a struct name that appears in an <c>infer_from</c> list to the header section that
    /// holds its records. This mirrors — deliberately — the same struct-name/header-section pairing
    /// <see cref="MetadataReader"/> already hardcodes for the six structs it reads directly (e.g.
    /// <c>"Il2CppTypeDefinition"</c> &lt;-&gt; <c>"typeDefinitions"</c>): the pairing is not a
    /// deducible naming rule (compare <c>"Il2CppMethodDefinition"</c> &lt;-&gt; <c>"methods"</c>), so
    /// it is data the reader has always had to know by name, not something ADR-0008 introduces. Add
    /// an entry here only when a schema's <c>infer_from</c> actually names the struct (ADR-0008's
    /// "out of scope" list — <c>Il2CppEventDefinition</c> etc. — never needs one).
    /// </summary>
    private static readonly ImmutableDictionary<string, string> StructTableNames = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Il2CppInterfaceOffsetPair"] = "interfaceOffsets",
        ["Il2CppFieldRef"] = "fieldRefs",
    }.ToImmutableDictionary();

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

                case CompactIndexSpec.InferFrom(var structNames):
                {
                    var width = InferWidth(schema, headerByName, structNames, semantic);
                    if (width is null)
                    {
                        bag.Add(Severity.Error, DiagnosticCodes.TableSizeNotMultipleOfStructSize,
                            $"[compact_indices].{semantic} (infer_from = [{string.Join(", ", structNames)}]) could not be "
                                + "resolved to a width of 1, 2 or 4 byte(s) from any listed struct.",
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
    /// Tries every struct in <paramref name="structNames"/>, in order, and returns the first
    /// resolved width; <c>null</c> if none produced a valid one. "Empty" means the struct's backing
    /// table has zero records (count == 0, or the struct name has no known table at all) — ADR-0008
    /// says try the next struct in the list in that case, not fail immediately.
    /// </summary>
    private static int? InferWidth(
        VersionSchema schema, IReadOnlyDictionary<string, HeaderEntry> headerByName, ImmutableArray<string> structNames, SemanticKind semantic)
    {
        foreach (var structName in structNames)
        {
            if (!schema.Structs.TryGetValue(structName, out var def))
            {
                continue; // validated at schema-load time; defensive only.
            }

            if (!StructTableNames.TryGetValue(structName, out var tableName) || !headerByName.TryGetValue(tableName, out var entry))
            {
                continue;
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
