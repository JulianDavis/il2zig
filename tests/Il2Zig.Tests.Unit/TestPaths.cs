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
    /// May not exist on another machine — callers must skip gracefully, not fail, when it's absent
    /// (task 8's requirement).</summary>
    public static string RealEthyrialMetadataPath =>
        @"C:\SteamLibrary\steamapps\common\Ethyrial Echoes of Yore\Ethyrial_Data\il2cpp_data\Metadata\global-metadata.dat";
}
