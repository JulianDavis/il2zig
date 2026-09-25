using Il2Zig.Core.Diagnostics;

namespace Il2Zig.Core.Model.Build;

/// <summary>
/// I-9 (doc 06 §7): the exact input strings <see cref="StableIdAssigner"/> hashes, one formula per
/// symbol kind, in one place so doc 06 §7 can quote them verbatim. Every formula is built from
/// names and signatures only, never from indices, tokens or RVAs.
/// </summary>
/// <remarks>
/// <para>
/// These strings are part of the stable-id contract: changing any of them changes ids, which the
/// drift report (doc 10 §7) would read as "everything removed and re-added".
/// </para>
/// <para>
/// <b>Duplicate inputs among distinct symbols</b> (<see cref="Disambiguate"/>). The formulas above
/// are unique for anything a C# compiler emits, but IL is looser: obfuscators emit two fields with
/// the same name (legal in IL, where fields are keyed by name <i>and</i> signature), and two methods
/// can differ only in a <c>modreq</c>/<c>modopt</c>, which IL2CPP's metadata does not carry. The
/// builder must still give every distinct symbol a distinct id (doc 06: the model contains every
/// symbol, and every consumer keys by id), so a group of distinct symbols with identical input is
/// disambiguated deterministically: the first one in metadata (declaration) order keeps the plain
/// input; the k-th (k ≥ 2) gets <c>"|#" + k</c> appended (k is bumped further in the unobserved
/// case that the suffixed string itself already exists). Declaration order is the only thing that
/// tells such symbols apart, so their ids are only as stable as that order — reported as
/// <see cref="DiagnosticCodes.DuplicateStableIdInput"/> (Warning) so it is never silent.
/// </para>
/// </remarks>
public static class StableIdInputs
{
    /// <summary><c>"I|" + image.Name</c>.</summary>
    public static string Image(string imageName) => "I|" + imageName;

    /// <summary><c>"T|" + image.Name + "|" + type.FullName</c>.</summary>
    public static string Type(string imageName, string fullName) => "T|" + imageName + "|" + fullName;

    /// <summary><c>"F|" + TypeId + "|" + field.Name</c>.</summary>
    public static string Field(TypeId declaringType, string fieldName) => "F|" + declaringType + "|" + fieldName;

    /// <summary>
    /// <c>"M|" + TypeId + "|" + method.Name + "|" + genericArity + "|" + returnType + "|" +
    /// string.Join(",", parameterTypes)</c>, where each type is <see cref="CanonicalTypeRefName"/>'s
    /// text. <paramref name="genericArity"/> is the method's own generic parameter count (decimal,
    /// <c>0</c> for a non-generic method): without it <c>void Foo()</c> and <c>void Foo&lt;T&gt;()</c>
    /// hash the same string (Ethyrial has six such pairs).
    /// </summary>
    public static string Method(
        TypeId declaringType, string methodName, int genericArity, string returnType, IEnumerable<string> parameterTypes) =>
        "M|" + declaringType + "|" + methodName + "|" + genericArity.ToString(System.Globalization.CultureInfo.InvariantCulture)
        + "|" + returnType + "|" + string.Join(",", parameterTypes);

    /// <summary>
    /// Makes <paramref name="inputs"/> pairwise distinct, per this class's remarks: returns a new
    /// array, index-aligned with <paramref name="inputs"/>, whose entries are unchanged unless they
    /// repeat an earlier entry. Reports one <see cref="DiagnosticCodes.DuplicateStableIdInput"/>
    /// Warning per call that found any duplicate.
    /// </summary>
    /// <param name="inputs">One input per distinct symbol, in metadata order.</param>
    /// <param name="symbolKind">For the diagnostic: <c>"type"</c>, <c>"method"</c>, ...</param>
    /// <param name="describe">For the diagnostic: a human-readable name for the symbol at an index.</param>
    /// <param name="bag">Where the diagnostic goes.</param>
    public static string[] Disambiguate(
        IReadOnlyList<string> inputs, string symbolKind, Func<int, string> describe, DiagnosticBag bag)
    {
        var result = new string[inputs.Count];
        var taken = new HashSet<string>(inputs, StringComparer.Ordinal);
        var seen = new Dictionary<string, int>(inputs.Count, StringComparer.Ordinal);
        var examples = new List<string>();
        var duplicateCount = 0;

        for (var i = 0; i < inputs.Count; i++)
        {
            var input = inputs[i];
            if (!seen.TryGetValue(input, out var occurrences))
            {
                seen[input] = 1;
                result[i] = input;
                continue;
            }

            var k = occurrences + 1;
            var candidate = input + "|#" + k.ToString(System.Globalization.CultureInfo.InvariantCulture);
            while (!taken.Add(candidate))
            {
                k++;
                candidate = input + "|#" + k.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            seen[input] = k;
            result[i] = candidate;
            duplicateCount++;
            if (examples.Count < 5)
            {
                examples.Add(describe(i));
            }
        }

        if (duplicateCount > 0)
        {
            bag.Add(Severity.Warning, DiagnosticCodes.DuplicateStableIdInput,
                $"{duplicateCount} {symbolKind}(s) have the same name and signature as an earlier distinct {symbolKind} "
                + "on the same owner; disambiguated by declaration order (\"|#2\", \"|#3\", ...)",
                context: string.Join("; ", examples),
                suggestion: "usually obfuscated IL (duplicate names, or signatures differing only by modreq/modopt). "
                    + "These ids depend on declaration order, so the drift report may show them as moved or changed across game updates.");
        }

        return result;
    }
}
