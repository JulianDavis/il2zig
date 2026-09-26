namespace Il2Zig.Core.Emit.Zig;

/// <summary>Zig escaping for model text that lands inside a <c>"…"</c> string literal or a comment, not an identifier
/// (identifiers go through <see cref="Il2Zig.Core.Model.Naming.ZigIdentifiers.Format"/> instead).</summary>
public static class ZigStrings
{
    /// <summary>Escapes for placement inside a Zig <c>"…"</c> string literal. Besides <c>\</c> and
    /// <c>"</c>, every character the Zig tokenizer rejects inside a literal (see
    /// <see cref="IsRejected"/>) becomes an escape sequence: obfuscated and hostile names carry
    /// tabs and control characters (doc 11 §5).</summary>
    public static string Escape(string s)
    {
        if (!s.Any(c => c is '\\' or '"' || IsRejected(c)))
        {
            return s;
        }

        var sb = new System.Text.StringBuilder(s.Length + 8);
        foreach (var c in s)
        {
            switch (c)
            {
                case '\\' or '"':
                    sb.Append('\\').Append(c);
                    break;
                case '\n':
                    sb.Append("\\n");
                    break;
                case '\r':
                    sb.Append("\\r");
                    break;
                case '\t':
                    sb.Append("\\t");
                    break;
                case var _ when IsRejected(c):
                    sb.Append("\\u{").Append(((int)c).ToString("x", System.Globalization.CultureInfo.InvariantCulture)).Append('}');
                    break;
                default:
                    sb.Append(c);
                    break;
            }
        }

        return sb.ToString();
    }

    /// <summary>Makes <paramref name="s"/> safe as the text of one <c>//</c>, <c>///</c> or <c>//!</c>
    /// comment line: each character the tokenizer rejects in a comment (including tab, and a line
    /// break that would end the comment early) is written as its visible escape, <c>\t</c> or
    /// <c>\u{85}</c>, so the comment still shows where it was.</summary>
    public static string Comment(string s)
    {
        if (!s.Any(IsRejected))
        {
            return s;
        }

        var sb = new System.Text.StringBuilder(s.Length + 8);
        foreach (var c in s)
        {
            sb.Append(c switch
            {
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ when IsRejected(c) => "\\u{" + ((int)c).ToString("x", System.Globalization.CultureInfo.InvariantCulture) + "}",
                _ => c.ToString(),
            });
        }

        return sb.ToString();
    }

    /// <summary>Characters the Zig 0.16 tokenizer rejects raw in a comment or string literal: every
    /// C0 control (tab included), DEL, NEL and the Unicode line/paragraph separators.</summary>
    private static bool IsRejected(char c) => c < ' ' || c is (char)0x7F or (char)0x85 or (char)0x2028 or (char)0x2029;
}
