using System.Text;

namespace Il2Zig.Core.Emit.Zig;

/// <summary>
/// Builds one generated Zig file. Deliberately dumb: it knows indentation, line endings and the
/// doc-comment prefixes, and nothing about Zig syntax. Output must already be exactly what
/// <c>zig fmt</c> would print (doc 07 §1.4), so callers write canonical spacing themselves; this
/// class only guarantees 4-space indentation, LF endings, no trailing whitespace, and a single final
/// newline.
/// </summary>
public sealed class ZigSourceWriter
{
    private const string IndentUnit = "    ";

    private readonly StringBuilder _sb;
    private int _depth;

    public ZigSourceWriter(int capacity = 16 * 1024)
    {
        _sb = new StringBuilder(capacity);
    }

    /// <summary>Current indentation depth, in units of four spaces.</summary>
    public int Depth => _depth;

    /// <summary>Writes one line at the current indentation. An empty <paramref name="text"/> writes
    /// an empty line with no indentation.</summary>
    public ZigSourceWriter Line(string text = "")
    {
        if (text.Length > 0)
        {
            if (text.Contains('\n', StringComparison.Ordinal))
            {
                throw new ArgumentException("one line at a time; use Lines() for multi-line text", nameof(text));
            }

            for (var i = 0; i < _depth; i++)
            {
                _sb.Append(IndentUnit);
            }

            _sb.Append(text.TrimEnd());
        }

        _sb.Append('\n');
        return this;
    }

    /// <summary>Writes each line of <paramref name="text"/> at the current indentation.</summary>
    public ZigSourceWriter Lines(string text)
    {
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            Line(line);
        }

        return this;
    }

    /// <summary>Writes <c>/// text</c> lines (an item doc comment). An empty entry writes a bare
    /// <c>///</c>, which is how doc 07 §8 separates the signature line from the provenance lines.</summary>
    public ZigSourceWriter Doc(params string[] lines) => Prefixed("///", lines);

    /// <summary>Writes <c>//! text</c> lines (a module doc comment, doc 07 §3).</summary>
    public ZigSourceWriter ModuleDoc(params string[] lines) => Prefixed("//!", lines);

    /// <summary>Writes <c>// text</c> lines (a plain comment).</summary>
    public ZigSourceWriter Comment(params string[] lines) => Prefixed("//", lines);

    /// <summary>Increases the current indent depth by one with no accompanying line, for a
    /// multi-branch construct (<c>if { … } else switch (…) { … }</c>) whose arms need independent
    /// control over exactly which line closes which brace — unlike <see cref="Block"/>, which always
    /// ties one opener line and one closer line to the same depth change. Pair with
    /// <see cref="Outdent"/>.</summary>
    public ZigSourceWriter Indent()
    {
        _depth++;
        return this;
    }

    /// <summary>Decreases the current indent depth by one. See <see cref="Indent"/>.</summary>
    public ZigSourceWriter Outdent()
    {
        _depth--;
        return this;
    }

    /// <summary>Writes <paramref name="opener"/>, indents until the returned scope is disposed, then
    /// writes <paramref name="closer"/>: <c>using (w.Block("pub const M = struct {", "};")) { … }</c>.</summary>
    public IDisposable Block(string opener, string closer)
    {
        Line(opener);
        _depth++;
        return new Scope(this, closer);
    }

    /// <summary>The finished file. Guarantees exactly one trailing newline.</summary>
    public override string ToString()
    {
        if (_depth != 0)
        {
            throw new InvalidOperationException($"unbalanced Block(): depth {_depth} at end of file");
        }

        var text = _sb.ToString().TrimEnd('\n');
        return text + "\n";
    }

    private ZigSourceWriter Prefixed(string prefix, string[] lines)
    {
        foreach (var line in lines)
        {
            Line(line.Length == 0 ? prefix : prefix + " " + ZigStrings.Comment(line));
        }

        return this;
    }

    private sealed class Scope(ZigSourceWriter writer, string closer) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            writer._depth--;
            writer.Line(closer);
        }
    }
}
