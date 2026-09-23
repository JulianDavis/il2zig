using Tomlyn.Model;
using Tomlyn.Syntax;

namespace Il2Zig.Core.Schema;

/// <summary>
/// Builds a <see cref="TomlTable"/> document-object-model tree directly from a parsed
/// <see cref="DocumentSyntax"/>, by hand — used instead of <c>Tomlyn.TomlSerializer.Deserialize
/// &lt;TomlTable&gt;()</c> because that method (any generic <c>Deserialize&lt;T&gt;</c> overload,
/// regardless of <c>T</c>) is annotated <c>[RequiresUnreferencedCode]</c>/<c>[RequiresDynamicCode]</c>
/// in Tomlyn 2.10.1 and fails the build under this project's <c>IsAotCompatible</c> (see the
/// remarks on <see cref="SchemaLoader"/>). <see cref="TomlTable"/>/<see cref="TomlArray"/>
/// themselves are plain data structures with no reflection anywhere in their public surface —
/// populating them by walking the syntax tree ourselves is exactly as AOT-safe as any other
/// hand-written tree walk.
/// </summary>
/// <remarks>
/// Only the TOML shapes <c>schemas/*.toml</c> actually uses are handled: tables (<c>[x]</c> and
/// dotted <c>[x.y]</c>), string/boolean/integer values, arrays, and inline tables (for
/// <c>{ name = "...", type = "..." }</c> field entries). Anything else (float, date-time,
/// table-arrays <c>[[x]]</c>) is rejected as malformed — the schema format has no use for them.
/// </remarks>
internal static class TomlModelBuilder
{
    public static TomlTable Build(DocumentSyntax doc)
    {
        var root = new TomlTable();
        foreach (var kv in doc.KeyValues)
        {
            SetPath(root, KeyPath(kv.Key!), ConvertValue(kv.Value!));
        }

        foreach (var table in doc.Tables)
        {
            if (table is not TableSyntax t)
            {
                // TableArraySyntax ([[x]]) — not used anywhere in the schema format.
                throw new SchemaSyntaxException("table-array syntax ('[[...]]') is not supported in schema files.");
            }

            var path = KeyPath(t.Name!);
            var nested = GetOrCreateTable(root, path);
            foreach (var kv in t.Items)
            {
                SetPath(nested, KeyPath(kv.Key!), ConvertValue(kv.Value!));
            }
        }

        return root;
    }

    /// <summary>
    /// Finds where a key is written in the source, for a diagnostic's <c>path:line:column</c> —
    /// the <see cref="TomlTable"/> model this class builds carries no positions. <paramref name="path"/>
    /// is the key's full dotted path (e.g. <c>["struct", "Il2CppTypeDefinition", "table"]</c>);
    /// it is matched whether the source spells it as a <c>[struct.X]</c> table plus a <c>table</c>
    /// key, a dotted key, or any split between the two. A key written inside an inline table is not
    /// found (returns <see langword="null"/>), and callers fall back to the bare source path.
    /// Tomlyn positions are 0-based in both line and column; the returned pair is 1-based/1-based,
    /// matching <see cref="SchemaLoader"/>'s syntax-error context.
    /// </summary>
    public static (int Line, int Column)? FindKeyPosition(DocumentSyntax doc, IReadOnlyList<string> path)
    {
        foreach (var kv in doc.KeyValues)
        {
            if (kv.Key is not null && KeyPath(kv.Key).SequenceEqual(path, StringComparer.Ordinal))
            {
                return Position(kv);
            }
        }

        foreach (var table in doc.Tables)
        {
            if (table is not TableSyntax t || t.Name is null)
            {
                continue;
            }

            var prefix = KeyPath(t.Name);
            foreach (var kv in t.Items)
            {
                if (kv.Key is not null && prefix.Concat(KeyPath(kv.Key)).SequenceEqual(path, StringComparer.Ordinal))
                {
                    return Position(kv);
                }
            }
        }

        return null;

        static (int, int) Position(KeyValueSyntax kv) => (kv.Span.Start.Line + 1, kv.Span.Start.Column + 1);
    }

    private static List<string> KeyPath(KeySyntax key)
    {
        var parts = new List<string> { KeyText(key.Key!) };
        foreach (var dotted in key.DotKeys)
        {
            parts.Add(KeyText(dotted.Key!));
        }

        return parts;
    }

    private static string KeyText(BareKeyOrStringValueSyntax key) => key switch
    {
        BareKeySyntax bare => bare.Key!.Text!,
        StringValueSyntax str => str.Value!,
        _ => throw new SchemaSyntaxException($"unsupported key syntax '{key.GetType().Name}'."),
    };

    private static void SetPath(TomlTable root, List<string> path, object? value)
    {
        var table = GetOrCreateTable(root, path[..^1]);
        table[path[^1]] = value!;
    }

    private static TomlTable GetOrCreateTable(TomlTable root, IReadOnlyList<string> path)
    {
        var current = root;
        foreach (var segment in path)
        {
            if (!current.TryGetValue(segment, out var existing))
            {
                var next = new TomlTable();
                current[segment] = next;
                current = next;
            }
            else if (existing is TomlTable nextTable)
            {
                current = nextTable;
            }
            else
            {
                throw new SchemaSyntaxException($"key '{segment}' is used as both a table and a value.");
            }
        }

        return current;
    }

    private static object? ConvertValue(ValueSyntax value) => value switch
    {
        StringValueSyntax s => s.Value,
        BooleanValueSyntax b => b.Value,
        IntegerValueSyntax i => i.Value,
        ArraySyntax arr => ConvertArray(arr),
        InlineTableSyntax inline => ConvertInlineTable(inline),
        _ => throw new SchemaSyntaxException($"unsupported TOML value kind '{value.GetType().Name}'."),
    };

    private static TomlArray ConvertArray(ArraySyntax arr)
    {
        var result = new TomlArray(arr.Items.ChildrenCount);
        foreach (var item in arr.Items)
        {
            result.Add(ConvertValue(item.Value!)!);
        }

        return result;
    }

    private static TomlTable ConvertInlineTable(InlineTableSyntax inline)
    {
        var result = new TomlTable();
        foreach (var item in inline.Items)
        {
            SetPath(result, KeyPath(item.KeyValue!.Key!), ConvertValue(item.KeyValue.Value!));
        }

        return result;
    }
}

/// <summary>
/// A schema TOML shape <see cref="TomlModelBuilder"/> cannot represent (as opposed to a plain
/// syntax error, which <c>SyntaxParser.Parse</c> already catches with line/column info). Caught by
/// <see cref="SchemaLoader.Load"/> and turned into a <see cref="Diagnostics.Diagnostic"/>.
/// </summary>
internal sealed class SchemaSyntaxException(string message) : Exception(message);
