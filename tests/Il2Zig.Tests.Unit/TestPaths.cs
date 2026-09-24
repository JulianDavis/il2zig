namespace Il2Zig.Tests.Unit;

/// <summary>
/// Locates repo-relative paths from the test assembly's output directory. A new helper file (not
/// a modification to the existing test project), since the test csproj can't be changed to copy
/// <c>schemas/**</c> as content without touching a file this task doesn't own.
/// </summary>
internal static class TestPaths
{
    private static readonly Lazy<string> RepoRootLazy = new(() =>
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "il2zig.sln")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException(
            $"could not find the repo root (a directory containing il2zig.sln) above '{AppContext.BaseDirectory}'.");
    });

    public static string RepoRoot => RepoRootLazy.Value;

    public static string SchemasDirectory => Path.Combine(RepoRoot, "schemas");

    /// <summary>The real Ethyrial: Echoes of Yore metadata file this machine has (docs/verified-games.md).
    /// Absent on another machine, so callers guard with <c>Skip.IfNot</c> — a real skipped result,
    /// never an early return that xunit would score as a pass.</summary>
    public static string RealEthyrialMetadataPath =>
        @"C:\SteamLibrary\steamapps\common\Ethyrial Echoes of Yore\Ethyrial_Data\il2cpp_data\Metadata\global-metadata.dat";

    /// <summary>
    /// A 100-row known-good dump of (methodIndex, typeIndex, type name, method name, code RVA)
    /// tuples for Ethyrial's real <c>GameAssembly.dll</c>, produced independently by
    /// Il2CppInspectorRedux 2026.2 (commit 335c379) — doc 12's M2 gate ("100 sampled RVAs match a
    /// known-good dump"). Committed to the repo (unlike the game itself), so this file is read
    /// directly, the same way <see cref="SchemasDirectory"/> is, rather than copied to the test
    /// output directory by the csproj.
    /// </summary>
    public static string RealEthyrialMethodRvasPath =>
        Path.Combine(RepoRoot, "tests", "Il2Zig.Tests.Unit", "RealGame", "ethyrial-method-rvas.tsv");

    /// <summary>
    /// 140 metadata rows (types, methods, fields, parameters, images, assemblies) from Ethyrial's
    /// real <c>global-metadata.dat</c>, produced independently by Il2CppInspectorRedux 2026.2
    /// (commit 335c379) — doc 12's M1 gate (a second tool's opinion on the metadata half). Read
    /// directly, like <see cref="RealEthyrialMethodRvasPath"/>.
    /// </summary>
    public static string RealEthyrialMetadataRowsPath =>
        Path.Combine(RepoRoot, "tests", "Il2Zig.Tests.Unit", "RealGame", "ethyrial-metadata-rows.tsv");
}
