namespace Il2Zig.Tests.Unit.Model.Naming;

/// <summary>Loads <c>tests/data/nasty-names.txt</c> (doc 11 §5, T-6) for every naming test that
/// needs to exercise the hostile-name corpus.</summary>
internal static class NastyNamesCorpus
{
    public static string Path => System.IO.Path.Combine(TestPaths.RepoRoot, "tests", "data", "nasty-names.txt");

    /// <summary>The corpus deliberately repeats a few names across sections (e.g. "Fields" is
    /// both doc 11 §5's own example and a reserved member name) because each section documents a
    /// different reason the name is hostile; <see cref="Load"/> keeps the file's full line list
    /// (so T-6's "at least 100 entries" and the corpus file itself stay honest), while <see cref="AsTheoryData"/>
    /// de-duplicates, since xUnit assigns theory cases an id from their data and two identical
    /// strings would otherwise collide.</summary>
    public static IReadOnlyList<string> Load() => File.ReadAllLines(Path)
        .Where(line => line.Length > 0 && !line.TrimStart().StartsWith('#'))
        .ToList();

    public static TheoryData<string> AsTheoryData()
    {
        var data = new TheoryData<string>();
        foreach (var name in Load().Distinct(StringComparer.Ordinal))
        {
            data.Add(name);
        }

        return data;
    }
}
