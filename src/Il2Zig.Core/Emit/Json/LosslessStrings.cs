using System.Text;

namespace Il2Zig.Core.Emit.Json;

/// <summary>
/// Doc 06 §3.1: obfuscated game names can contain lone UTF-16 surrogates (a surrogate half with no
/// matching other half) and other content with no valid UTF-8 encoding. <c>symbols.json</c> is
/// UTF-8 text, so writing such a <see cref="string"/> through the ordinary JSON string writer would
/// silently replace the offending code unit with U+FFFD — a lossy round-trip, which I-1 explicitly
/// forbids. <see cref="SymbolsJson"/> calls <see cref="Encode"/>/<see cref="Decode"/> at every
/// string field on the <c>Model</c> ↔ <c>Dto</c> boundary (rather than registering a
/// <c>JsonConverter&lt;string&gt;</c> on <see cref="System.Text.Json.JsonSerializerOptions"/>, which
/// would pull in the reflection-based <c>Serialize(Stream, object, Type, options)</c> overload and
/// defeat the whole point of source generation under <c>IsAotCompatible</c>) — this reversibly
/// escapes only the code units that would otherwise be lossy, using a private-use-area marker
/// (<c>U+E100</c>, itself always valid UTF-8) followed by four uppercase hex digits, so an ordinary
/// name never pays for this at all, and even a name containing a literal U+E100 (vanishingly
/// unlikely, but handled) still round-trips.
/// </summary>
public static class LosslessStrings
{
    private const char Marker = '';

    public static string Encode(string s)
    {
        if (!NeedsEscaping(s))
        {
            return s;
        }

        var sb = new StringBuilder(s.Length + 8);
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c == Marker)
            {
                AppendEscape(sb, c);
                continue;
            }

            if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                sb.Append(c).Append(s[i + 1]);
                i++;
                continue;
            }

            if (char.IsSurrogate(c))
            {
                AppendEscape(sb, c);
                continue;
            }

            sb.Append(c);
        }

        return sb.ToString();
    }

    public static string Decode(string s)
    {
        if (s.IndexOf(Marker) < 0)
        {
            return s;
        }

        var sb = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] == Marker && i + 4 < s.Length)
            {
                var hex = s.Substring(i + 1, 4);
                if (ushort.TryParse(hex, System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out var code))
                {
                    sb.Append((char)code);
                    i += 4;
                    continue;
                }
            }

            sb.Append(s[i]);
        }

        return sb.ToString();
    }

    private static void AppendEscape(StringBuilder sb, char c)
        => sb.Append(Marker).Append(((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture));

    private static bool NeedsEscaping(string s)
    {
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c == Marker)
            {
                return true;
            }

            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= s.Length || !char.IsLowSurrogate(s[i + 1]))
                {
                    return true;
                }

                i++;
            }
            else if (char.IsLowSurrogate(c))
            {
                return true;
            }
        }

        return false;
    }
}
