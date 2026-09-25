using System.Text;
using System.Text.RegularExpressions;

namespace Il2Zig.Core.Model.Select;

/// <summary>
/// The glob dialect doc 06 §6 / doc 10 §2's <c>images</c>/<c>include</c>/<c>exclude</c> lists use.
/// Deliberately not filesystem-glob semantics (no path separators, no character classes, no
/// negation): these patterns match a whole .NET type or image name in one shot, and
/// <c>Game.*</c> is expected to match <c>Game.Systems.Inventory.ItemStack</c> — several dots deep
/// — so <c>*</c> spans <c>.</c> exactly like every other character.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><c>*</c> matches zero or more of any character, including <c>.</c>, <c>+</c> (the nested
/// type separator), and any other character.</item>
/// <item><c>?</c> matches exactly one of any character.</item>
/// <item>Every other character matches itself literally; there is no escape syntax, so a pattern
/// cannot contain a literal <c>*</c> or <c>?</c> — none of doc 06/10's examples need one, and .NET
/// type names cannot contain either character, so this is not a real limitation.</item>
/// <item>Matching is case-sensitive (ordinal) — C#/.NET type and namespace names are
/// case-sensitive, and folding case would make <c>Game.Item</c> and <c>Game.item</c>
/// indistinguishable to a filter.</item>
/// <item>The whole pattern must match the whole target string (implicit <c>^</c>/<c>$</c>
/// anchors) — there is no "contains" mode. <c>*.&lt;&gt;c*</c> needs the leading/trailing
/// <c>*</c> for that reason.</item>
/// <item>An empty pattern list is treated by callers as "select everything" only when they
/// explicitly default it to <c>["*"]</c> — <see cref="GlobMatcher"/> itself does not special-case
/// an empty list, since "no patterns" is ambiguous between "match nothing" and "match everything"
/// and the two callers (<c>include</c> vs <c>exclude</c>) want different defaults.</item>
/// </list>
/// Image filters (doc 06's <see cref="ImageSymbol.Name"/> doc comment) match against the image
/// name with its extension stripped (<see cref="ImageNames.WithoutExtension"/>) — that stripping
/// happens before the pattern reaches this class, not inside it. Type filters (doc 06 §6's
/// <c>include</c>/<c>exclude</c>) match against <see cref="TypeSymbol.FullName"/>.
/// </remarks>
public static class GlobMatcher
{
    private static readonly Dictionary<string, Regex> Cache = [];
    private static readonly Lock CacheLock = new();

    public static bool IsMatch(string value, string pattern)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(pattern);
        return Compile(pattern).IsMatch(value);
    }

    public static bool MatchesAny(string value, IEnumerable<string> patterns)
    {
        foreach (var p in patterns)
        {
            if (IsMatch(value, p))
            {
                return true;
            }
        }

        return false;
    }

    private static Regex Compile(string pattern)
    {
        lock (CacheLock)
        {
            if (Cache.TryGetValue(pattern, out var cached))
            {
                return cached;
            }
        }

        var sb = new StringBuilder("^");
        foreach (var c in pattern)
        {
            switch (c)
            {
                case '*':
                    sb.Append(".*");
                    break;
                case '?':
                    sb.Append('.');
                    break;
                default:
                    sb.Append(Regex.Escape(c.ToString()));
                    break;
            }
        }

        sb.Append('$');
        var regex = new Regex(sb.ToString(), RegexOptions.CultureInvariant | RegexOptions.Singleline);

        lock (CacheLock)
        {
            Cache[pattern] = regex;
        }

        return regex;
    }
}
