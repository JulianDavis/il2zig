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
    /// <param name="candidates">The proposed name for each entry, in stable-id order.</param>
    /// <param name="alreadyTaken">Seeds the taken set with fixed names that never move.</param>
    /// <param name="isReserved">Optional: names that can <em>never</em> be assigned even if nothing
    /// else has taken them yet — e.g. the whole <c>__il2zig</c>-prefixed namespace
    /// (<see cref="ZigIdentifiers.IsReservedMemberName"/>). Unlike <paramref name="alreadyTaken"/>,
    /// which is a fixed, enumerable set, this covers an open-ended family of names (a prefix), so a
    /// candidate matching it is escalated by the same <c>_</c>/<c>_N</c> suffix rule immediately,
    /// without ever being assigned as-is.</param>
    public static (string Name, bool Renamed)[] Resolve(
        IReadOnlyList<string> candidates,
        IEnumerable<string>? alreadyTaken = null,
        Func<string, bool>? isReserved = null)
    {
        var taken = new HashSet<string>(alreadyTaken ?? [], StringComparer.Ordinal);
        var result = new (string Name, bool Renamed)[candidates.Count];

        for (var i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            var resolved = ResolveOne(candidate, taken, isReserved);
            taken.Add(resolved);
            result[i] = (resolved, !string.Equals(resolved, candidate, StringComparison.Ordinal));
        }

        return result;
    }

    private static string ResolveOne(string candidate, HashSet<string> taken, Func<string, bool>? isReserved)
    {
        if (isReserved?.Invoke(candidate) ?? false)
        {
            // A candidate matching a *prefix* family (e.g. every "__il2zig..." name) can never be
            // escalated by appending "_"/"_N" — the result would still start with the same reserved
            // prefix and match `isReserved` again, looping forever. Break out of the family up front
            // by prepending "_": "__il2zig_k" -> "___il2zig_k", which no longer starts with
            // "__il2zig" (its 3rd character is "_", not "i"), so every check below is a normal,
            // terminating collision resolution against `taken` from here on.
            candidate = "_" + candidate;
        }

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
