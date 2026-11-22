using Il2Zig.Cli;

namespace Il2Zig.Tests.Integration;

/// <summary>
/// C-7 / T-9 (doc 10 §7.3) at real-game scale: <c>il2zig generate</c> over Ethyrial: Echoes of
/// Yore three times (first with flags, then twice from the toml alone) must leave <c>gen/**</c>
/// byte-identical. The unit test over a fixture pins the contract; this is where nondeterminism
/// in the parallel shard emit or in naming across ~10,000 types would actually show up.
/// </summary>
/// <remarks>Doesn't run <c>zig build</c> — the compile gates cover that — so it needs neither the
/// pinned Zig nor a real zhook checkout, only the game.</remarks>
public class IdempotenceTests
{
    private const string GameDirectory = @"C:\SteamLibrary\steamapps\common\Ethyrial Echoes of Yore";

    [SkippableFact]
    public void Generate_RealGame_ThreeRuns_GenIsByteIdentical()
    {
        Skip.IfNot(Directory.Exists(GameDirectory), $"Ethyrial: Echoes of Yore not found at '{GameDirectory}' — not installed on this machine.");

        var root = Path.Combine(Path.GetTempPath(), "il2zig-idempotence-" + Guid.NewGuid().ToString("N"));
        var zhook = Path.Combine(root, "zhook");
        var outDir = Path.Combine(root, "Ethyrial");
        Directory.CreateDirectory(zhook);
        File.WriteAllText(Path.Combine(zhook, "build.zig.zon"), ".{}\n"); // only its presence is checked
        try
        {
            Run("--game", GameDirectory, "--out", outDir, "--zhook", zhook);
            var first = Snapshot(Path.Combine(outDir, "gen"));

            Run("--out", outDir);
            var second = Snapshot(Path.Combine(outDir, "gen"));

            Run("--out", outDir);
            var third = Snapshot(Path.Combine(outDir, "gen"));

            // symbols.prev.json first appears on run 2; it is the backup of run 1's symbols.json.
            Assert.Equal(first["symbols.json"], second["symbols.prev.json"]);
            AssertSame(first, second, except: "symbols.prev.json");
            AssertSame(second, third, except: null);
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort cleanup.
            }
        }
    }

    private static void Run(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = GenerateCommand.Run(args, stdout, stderr);
        Assert.True(exit is 0 or 3, $"il2zig generate {string.Join(' ', args)} exited {exit}:\n{stderr}");
    }

    private static Dictionary<string, byte[]> Snapshot(string dir) =>
        Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(dir, f), File.ReadAllBytes);

    private static void AssertSame(Dictionary<string, byte[]> before, Dictionary<string, byte[]> after, string? except)
    {
        var keys = before.Keys.Where(k => k != except).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(keys, after.Keys.Where(k => k != except).Order(StringComparer.Ordinal).ToList());
        var changed = keys.Where(k => !before[k].AsSpan().SequenceEqual(after[k])).ToList();
        Assert.True(changed.Count == 0, $"{changed.Count} file(s) under gen/ changed between runs: {string.Join(", ", changed.Take(10))}");
    }
}
