namespace Il2Zig.Core.Model.Naming;

/// <summary>
/// Doc 06 §3.5's escalating collision resolution, steps 2–3 (step 1, the flat-scope image-name
/// prefix, is applied separately before this runs — see <c>FlatNameResolver</c>): append
/// <c>_</c>; if that's still taken, <c>_2</c>, <c>_3</c>, … One resolver serves both member scope
/// (a method/field colliding with a reserved name or a sibling member) and flat scope (a type
/// colliding after the image-prefix pass), since both follow the identical suffix rule.
/// </summary>
public static class NameCollisionResolver
{
    /// <summary>
    /// Assigns each candidate a final, unique name. <paramref name="alreadyTaken"/> seeds the taken
    /// set (e.g. doc 06 §3.5's reserved member names, which never move). Candidates are processed
    /// in the given order — callers pass stable-id order so the result is deterministic
    /// (doc 06 §3.5: "ordered by stable id"). Returns, for each input index, the resolved name and
    /// whether it differs from the candidate (a "rename" for <c>symbols.map</c>/diagnostics
    /// purposes).
    /// </summary>
    public static (string Name, bool Renamed)[] Resolve(
        IReadOnlyList<string> candidates, IEnumerable<string>? alreadyTaken = null)
    {
        var taken = new HashSet<string>(alreadyTaken ?? [], StringComparer.Ordinal);
        var result = new (string Name, bool Renamed)[candidates.Count];

        for (var i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            var resolved = ResolveOne(candidate, taken);
            taken.Add(resolved);
            result[i] = (resolved, !string.Equals(resolved, candidate, StringComparison.Ordinal));
        }

        return result;
    }

    private static string ResolveOne(string candidate, HashSet<string> taken)
    {
        if (taken.Add(candidate))
        {
            // Add already reserved it; undo so the shared codepath below re-adds the final choice.
            taken.Remove(candidate);
            return candidate;
        }

        var withUnderscore = candidate + "_";
        if (!taken.Contains(withUnderscore))
        {
            return withUnderscore;
        }

        for (var n = 2; ; n++)
        {
            var numbered = candidate + "_" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!taken.Contains(numbered))
            {
                return numbered;
            }
        }
    }
}
