using Il2Zig.Fixtures;

// Writes every GateFixtures fixture as a game directory for scripts/compile-gate.ps1 -Fixtures:
//
//   <out>/<name>/GameAssembly.dll
//   <out>/<name>/<name>_Data/il2cpp_data/Metadata/global-metadata.dat
//
// which is the layout `il2zig generate --game` discovers (doc 05 §2). Prints one game directory per
// line on stdout, so the script never has to know the catalogue.
//
// usage: Il2Zig.FixtureForge <out-dir> <nasty-names.txt>

if (args.Length != 2)
{
    Console.Error.WriteLine("usage: Il2Zig.FixtureForge <out-dir> <nasty-names.txt>");
    return 2;
}

var outDir = Path.GetFullPath(args[0]);
var hostileNames = File.ReadAllLines(args[1])
    .Where(line => line.Length > 0 && !line.TrimStart().StartsWith('#'))
    .ToList();

foreach (var (name, build) in GateFixtures.All(hostileNames))
{
    var fixture = build();
    var game = Path.Combine(outDir, name);
    var metadataDir = Path.Combine(game, name + "_Data", "il2cpp_data", "Metadata");
    Directory.CreateDirectory(metadataDir);
    File.WriteAllBytes(Path.Combine(game, "GameAssembly.dll"), [.. fixture.GameAssemblyBytes]);
    File.WriteAllBytes(Path.Combine(metadataDir, "global-metadata.dat"), [.. fixture.GlobalMetadataBytes]);
    Console.WriteLine(game);
}

return 0;
