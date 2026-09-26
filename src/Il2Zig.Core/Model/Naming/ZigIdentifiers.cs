using System.Collections.Frozen;
using System.Globalization;
using System.Text;

namespace Il2Zig.Core.Model.Naming;

/// <summary>
/// Zig 0.16 identifier syntax, keywords and primitive-type names, and the one escaping rule doc 06
/// §3.1 specifies: <c>if (isValidZigIdentifier(name) &amp;&amp; !isZigKeyword(name)) emit name; else
/// emit @"name"</c>. Names stored in the IR (<see cref="TypeSymbol.FlatName"/>,
/// <see cref="MethodSymbol.EmitName"/>, <see cref="FieldSymbol.EmitName"/>) are always the
/// <b>unescaped</b> original text; <see cref="Format"/> is where <c>@"…"</c> quoting happens, at
/// emit time.
/// </summary>
/// <remarks>
/// The keyword list is <see cref="Keywords"/>, transcribed from the pinned Zig 0.16.0 compiler's
/// own tokenizer table: <c>lib/std/zig/tokenizer.zig</c>, <c>Token.keywords</c> (46 entries, lines
/// 12–59 of that file in the <c>C:\zig-x86_64-windows-0.16.0</c> install this repo pins — see
/// <c>scripts/zig.ps1</c>). The primitive-type/value names are transcribed from the same install's
/// <c>lib/std/zig/primitives.zig</c>, <c>names</c> (the fixed set) plus <c>isPrimitive</c>'s rule
/// for <c>i&lt;digits&gt;</c>/<c>u&lt;digits&gt;</c> integer type names (<c>u8</c>, <c>i32</c>,
/// arbitrary bit widths like <c>u17</c>). Both tables are reproduced verbatim below rather than
/// read from the install at build time, so the sanitiser has no dependency on where Zig is
/// installed; if the pinned version changes, re-transcribe from the new install and update this
/// comment's line numbers.
/// </remarks>
public static class ZigIdentifiers
{
    /// <summary>Zig 0.16's reserved words (tokenizer.zig <c>Token.keywords</c>). A name equal to one
    /// of these can never be a bare identifier, only <c>@"…"</c>.</summary>
    public static readonly FrozenSet<string> Keywords = new[]
    {
        "addrspace", "align", "allowzero", "and", "anyframe", "anytype", "asm", "break",
        "callconv", "catch", "comptime", "const", "continue", "defer", "else", "enum",
        "errdefer", "error", "export", "extern", "fn", "for", "if", "inline", "noalias",
        "noinline", "nosuspend", "opaque", "or", "orelse", "packed", "pub", "resume",
        "return", "linksection", "struct", "suspend", "switch", "test", "threadlocal",
        "try", "union", "unreachable", "var", "volatile", "while",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>The fixed primitive type/value names (<c>primitives.zig</c> <c>names</c>). Does not
    /// include <c>u8</c>/<c>i32</c>-style sized integers — see <see cref="IsPrimitiveIntegerName"/>
    /// — or <c>_</c>.</summary>
    public static readonly FrozenSet<string> PrimitiveNames = new[]
    {
        "anyerror", "anyframe", "anyopaque", "bool", "c_int", "c_long", "c_longdouble",
        "c_longlong", "c_char", "c_short", "c_uint", "c_ulong", "c_ulonglong", "c_ushort",
        "comptime_float", "comptime_int", "f128", "f16", "f32", "f64", "f80", "false",
        "isize", "noreturn", "null", "true", "type", "undefined", "usize", "void",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Doc 06 §3.5's reserved names on every emitted type (doc 07 §4.2's generated
    /// members): a field or method named one of these collides in member scope even though it is
    /// not a Zig keyword.</summary>
    public static readonly FrozenSet<string> ReservedMemberNames = new[]
    {
        "Fields", "Statics", "Boxed", "M", "Self", "klass", "monitor", "fields", "klassOf",
        "statics", "image_name", "cs_namespace", "cs_name", "cs_full_name", "token",
        "instance_size", "__il2zig",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>The prefix reserved for every local/capture the emitter itself introduces inside a
    /// generated function body (doc 07 §6: <c>klassOf</c>'s walk locals). Obfuscated games routinely
    /// have C# members named things as short and plain as <c>k</c> or <c>outer</c>; if a C# member
    /// were ever assigned an emitted name that collides with one of those emitter-introduced locals,
    /// Zig would reject the shadowing local at that one type's declaration and break the whole build
    /// (non-negotiable #1: never break the build for one type). So the entire <c>__il2zig</c>-prefixed
    /// namespace is reserved end to end: no C# member is ever assigned an emitted name starting with
    /// this prefix (see <see cref="IsReservedMemberName"/>, consulted by <c>NamingPass</c>), and the
    /// emitter's own generated locals (see <c>KlassOfEmitter</c>) always use it. <see cref="ParameterNames"/>
    /// never yields one either, even for a parameter literally named this in C# source.</summary>
    public const string GeneratedLocalPrefix = "__il2zig";

    /// <summary>True when <paramref name="name"/> can never be assigned to a C# member as its emitted
    /// name: either it is one of the fixed <see cref="ReservedMemberNames"/>, or it starts with the
    /// reserved <see cref="GeneratedLocalPrefix"/> (which covers <em>every</em> <c>__il2zig...</c>
    /// name, not just the container <c>__il2zig</c> itself, since the emitter also introduces
    /// <c>__il2zig_k</c>-style locals inside function bodies that a same-named member's declaration
    /// would shadow).</summary>
    public static bool IsReservedMemberName(string name)
        => ReservedMemberNames.Contains(name) || HasGeneratedLocalPrefix(name);

    /// <summary>True when <paramref name="name"/> starts with the reserved
    /// <see cref="GeneratedLocalPrefix"/>. Split out from <see cref="IsReservedMemberName"/> so
    /// <c>NameCollisionResolver</c> can treat it as the open-ended "prefix family" case (which needs
    /// its own front-loaded escape rule — see the resolver's doc comment) separately from the fixed,
    /// finitely-enumerable <see cref="ReservedMemberNames"/> set, which is instead seeded into the
    /// resolver's ordinary <c>alreadyTaken</c> set.</summary>
    public static bool HasGeneratedLocalPrefix(string name)
        => name.StartsWith(GeneratedLocalPrefix, StringComparison.Ordinal);

    /// <summary><c>primitives.zig</c>'s <c>isPrimitive</c> rule for sized integers: <c>i</c> or
    /// <c>u</c> followed by one or more ASCII digits (any width — the tokenizer matches this for
    /// syntax regardless of whether the width is one Zig actually supports).</summary>
    public static bool IsPrimitiveIntegerName(string name)
    {
        if (name.Length < 2)
        {
            return false;
        }

        var first = name[0];
        if (first != 'i' && first != 'u')
        {
            return false;
        }

        for (var i = 1; i < name.Length; i++)
        {
            if (name[i] is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>True when <paramref name="name"/> is a Zig keyword or a primitive type/value name
    /// (fixed or sized-integer). Both categories can never be bare identifiers.</summary>
    public static bool IsReservedWord(string name)
        => Keywords.Contains(name) || PrimitiveNames.Contains(name) || IsPrimitiveIntegerName(name);

    /// <summary>
    /// Zig identifier grammar only (tokenizer.zig's <c>start</c>/<c>identifier</c> states):
    /// starts with <c>[A-Za-z_]</c>, continues with <c>[A-Za-z0-9_]</c>, non-empty, and not the bare
    /// discard identifier <c>_</c> (which is not a usable declared name). Does not check keywords or
    /// primitives — see <see cref="CanEmitBare"/> for the combined rule.
    /// </summary>
    public static bool IsValidBareIdentifierSyntax(string name)
    {
        if (name.Length == 0 || name == "_")
        {
            return false;
        }

        var first = name[0];
        if (first != '_' && !IsAsciiLetter(first))
        {
            return false;
        }

        for (var i = 1; i < name.Length; i++)
        {
            var c = name[i];
            if (c != '_' && !IsAsciiLetter(c) && !IsAsciiDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The doc 06 §3.1 rule: valid identifier syntax and not a keyword or primitive name.</summary>
    public static bool CanEmitBare(string name) => IsValidBareIdentifierSyntax(name) && !IsReservedWord(name);

    /// <summary>
    /// True when <paramref name="name"/> contains a C0 control character (&lt; U+0020) or a lone
    /// UTF-16 surrogate (half of a surrogate pair with no matching other half) — content that
    /// cannot be written losslessly as printable text inside a Zig <c>@"…"</c> string literal, per
    /// doc 06 §3.1's "control characters and invalid UTF-8" case (the IR is C#/UTF-16, so the
    /// UTF-16 analogue is a lone surrogate).
    /// </summary>
    public static bool NeedsFallbackEscaping(string name)
    {
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (c < 0x20)
            {
                return true;
            }

            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= name.Length || !char.IsLowSurrogate(name[i + 1]))
                {
                    return true;
                }

                i++; // valid pair — skip the low half
            }
            else if (char.IsLowSurrogate(c))
            {
                return true; // lone low surrogate
            }
        }

        return false;
    }

    /// <summary>
    /// Formats <paramref name="name"/> exactly as it should appear in generated Zig source: the
    /// bare name when legal, <c>@"…"</c> with backslash/quote escaping when not, or the
    /// <c>u_XXXX_…</c> fallback (one 4-digit uppercase hex group per UTF-16 code unit) for control
    /// characters and lone surrogates (doc 06 §3.1). Reports <paramref name="onFallback"/> when the
    /// fallback form is used, so callers can raise the doc 06 §3.1 <c>Warning</c>.
    /// </summary>
    /// <remarks>
    /// The fallback form is emitted <b>bare, unquoted</b> — <see cref="FallbackForm"/> always
    /// produces a string matching <c>u_[0-9A-F_]+</c>, which is always a legal bare identifier and
    /// never a keyword or primitive name (no primitive name has an underscore immediately after
    /// its leading letter). Wrapping it in <c>@"…"</c> anyway would still be legal Zig, but
    /// <c>zig fmt</c> canonicalises a quoted identifier whose contents are already a valid bare
    /// identifier down to the bare form — so quoting it here would fail T-6's <c>zig fmt --check</c>
    /// round trip (it would print a would-be reformat) even though the file compiles either way.
    /// </remarks>
    public static string Format(string name, Action<string>? onFallback = null)
    {
        if (NeedsFallbackEscaping(name))
        {
            var fallback = FallbackForm(name);
            onFallback?.Invoke(fallback);
            return fallback;
        }

        if (CanEmitBare(name))
        {
            return name;
        }

        return "@\"" + EscapeForQuotedIdentifier(name) + "\"";
    }

    /// <summary>
    /// <paramref name="formatted"/> (a <see cref="Format"/> result) as it must appear after a
    /// <c>.</c> — <c>M.@"bool"</c>, <c>app.@"_"</c>. Primitive names and <c>_</c> are only reserved
    /// as bare identifiers, not as member names, so <c>zig fmt</c> unquotes them there; writing the
    /// quoted form fails <c>zig fmt --check</c>. Keywords stay quoted.
    /// </summary>
    public static string ForMemberAccess(string formatted)
    {
        if (formatted.Length > 3 && formatted.StartsWith("@\"", StringComparison.Ordinal) && formatted.EndsWith('"'))
        {
            var inner = formatted[2..^1];
            if ((inner == "_" || IsValidBareIdentifierSyntax(inner)) && !Keywords.Contains(inner))
            {
                return inner;
            }
        }

        return formatted;
    }

    /// <summary>The raw, unquoted <c>u_XXXX_…</c> fallback body for a hostile name: one 4-digit
    /// uppercase hex group per UTF-16 code unit, underscore-joined.</summary>
    public static string FallbackForm(string name)
    {
        var sb = new StringBuilder("u_", name.Length * 5 + 2);
        for (var i = 0; i < name.Length; i++)
        {
            if (i > 0)
            {
                sb.Append('_');
            }

            sb.Append(((int)name[i]).ToString("X4", CultureInfo.InvariantCulture));
        }

        return sb.ToString();
    }

    /// <summary>Escapes <paramref name="name"/> for placement between the quotes of <c>@"…"</c>:
    /// backslash and double-quote need escaping; everything else (including printable non-ASCII —
    /// Zig source is UTF-8) passes through verbatim. Only called on names that already passed
    /// <see cref="NeedsFallbackEscaping"/> == <see langword="false"/>.</summary>
    public static string EscapeForQuotedIdentifier(string name)
    {
        if (name.IndexOfAny(['\\', '"']) < 0)
        {
            return name;
        }

        var sb = new StringBuilder(name.Length + 4);
        foreach (var c in name)
        {
            if (c is '\\' or '"')
            {
                sb.Append('\\');
            }

            sb.Append(c);
        }

        return sb.ToString();
    }

    private static bool IsAsciiLetter(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z';

    private static bool IsAsciiDigit(char c) => c is >= '0' and <= '9';
}
