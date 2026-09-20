using System.Security.Cryptography;
using Il2Zig.Core.Binary;
using Il2Zig.Core.Diagnostics;

namespace Il2Zig.Core.Ingest;

/// <summary>
/// Stage 1 of the pipeline (doc 03 §1): finds <c>GameAssembly.dll</c> and
/// <c>global-metadata.dat</c>, either from explicit paths or by scanning a game install directory
/// (doc [05 §2](../../../docs/05-binary-analysis.md#2-ingest)). "Ingest is 'find two files in a
/// directory'" ([ADR-0005](../../../docs/adr/0005-windows-x64-only.md)) — no archive extraction,
/// no platform detection.
/// </summary>
/// <remarks>
/// This is a library class, not wired into the CLI: <c>Il2Zig.Cli/Program.cs</c> belongs to the
/// milestone building <c>generate</c>/<c>inspect</c> orchestration, not this task. Callers (tests,
/// and eventually the CLI) call <see cref="FromExplicitPaths"/>/<see cref="FromGameDirectory"/>
/// directly.
/// </remarks>
public static class InputDiscovery
{
    /// <summary>
    /// Uses <paramref name="binaryPath"/>/<paramref name="metadataPath"/> as given (doc 05 §2's
    /// <c>--binary</c>/<c>--metadata</c> flags) rather than scanning a directory.
    /// </summary>
    public static Result<Inputs> FromExplicitPaths(string binaryPath, string metadataPath)
    {
        ArgumentNullException.ThrowIfNull(binaryPath);
        ArgumentNullException.ThrowIfNull(metadataPath);

        var bag = new DiagnosticBag();
        if (!File.Exists(binaryPath))
        {
            AddNotFound(bag, "binary", binaryPath);
            return Result.Failure<Inputs>(bag);
        }

        if (!File.Exists(metadataPath))
        {
            AddNotFound(bag, "metadata", metadataPath);
            return Result.Failure<Inputs>(bag);
        }

        return BuildInputs(binaryPath, metadataPath, bag);
    }

    /// <summary>
    /// Scans <paramref name="gameDir"/> for <c>GameAssembly.dll</c> and a matching
    /// <c>&lt;AnyName&gt;_Data/il2cpp_data/Metadata/global-metadata.dat</c> (doc 05 §2). When
    /// several <c>*_Data</c> directories exist, picks the one whose sibling <c>.exe</c> name
    /// matches; if that doesn't narrow it to exactly one, fails with the candidate list rather than
    /// guessing (doc 05 §2: "error with the list").
    /// </summary>
    public static Result<Inputs> FromGameDirectory(string gameDir)
    {
        ArgumentNullException.ThrowIfNull(gameDir);

        var bag = new DiagnosticBag();
        if (!Directory.Exists(gameDir))
        {
            AddBinaryNotFoundInGameDir(bag, $"game directory '{gameDir}' does not exist");
            return Result.Failure<Inputs>(bag);
        }

        var binaryPath = Path.Combine(gameDir, "GameAssembly.dll");
        if (!File.Exists(binaryPath))
        {
            AddBinaryNotFoundInGameDir(bag, $"no GameAssembly.dll found in '{gameDir}'");
            return Result.Failure<Inputs>(bag);
        }

        var dataDirs = Directory.GetDirectories(gameDir, "*_Data");
        var candidates = dataDirs
            .Select(d => Path.Combine(d, "il2cpp_data", "Metadata", "global-metadata.dat"))
            .Where(File.Exists)
            .ToArray();

        string metadataPath;
        switch (candidates.Length)
        {
            case 0:
                bag.Add(Severity.Error, "IL2102",
                    $"no global-metadata.dat found under any '*_Data' directory in '{gameDir}'",
                    context: dataDirs.Length == 0 ? "no '*_Data' directories present" : string.Join(", ", dataDirs),
                    suggestion: "pass --metadata explicitly if the game uses a non-standard layout.");
                return Result.Failure<Inputs>(bag);

            case 1:
                metadataPath = candidates[0];
                break;

            default:
                // Several *_Data directories carry metadata (e.g. a game shipped alongside a demo
                // or an editor build). Pick the one whose sibling <Name>.exe exists next to it.
                var matches = candidates
                    .Where(p => File.Exists(Path.Combine(gameDir, SiblingExeName(p))))
                    .ToArray();
                if (matches.Length == 1)
                {
                    metadataPath = matches[0];
                    break;
                }

                bag.Add(Severity.Error, "IL2103",
                    $"{candidates.Length} '*_Data' directories under '{gameDir}' all contain a global-metadata.dat, and no single sibling .exe disambiguates them",
                    context: string.Join(", ", candidates),
                    suggestion: "pass --metadata explicitly to pick one.");
                return Result.Failure<Inputs>(bag);
        }

        return BuildInputs(binaryPath, metadataPath, bag);
    }

    /// <summary>
    /// For <c>&lt;gameDir&gt;/&lt;Name&gt;_Data/il2cpp_data/Metadata/global-metadata.dat</c>, the
    /// sibling executable doc 05 §2 wants matched is <c>&lt;gameDir&gt;/&lt;Name&gt;.exe</c>. Walks
    /// up from the metadata file by directory name (rather than assuming a game-directory-prefix
    /// substring match) so it's insensitive to trailing separators or how the caller's directory
    /// path was originally spelled.
    /// </summary>
    private static string SiblingExeName(string metadataPath)
    {
        // metadataPath = .../<Name>_Data/il2cpp_data/Metadata/global-metadata.dat
        var metadataDir = Path.GetDirectoryName(metadataPath); // .../<Name>_Data/il2cpp_data/Metadata
        var il2CppDataDir = Path.GetDirectoryName(metadataDir); // .../<Name>_Data/il2cpp_data
        var dataDir = Path.GetDirectoryName(il2CppDataDir);     // .../<Name>_Data
        var dataDirName = Path.GetFileName(dataDir) ?? string.Empty;

        const string suffix = "_Data";
        var name = dataDirName.EndsWith(suffix, StringComparison.Ordinal)
            ? dataDirName[..^suffix.Length]
            : dataDirName;
        return name + ".exe";
    }

    private static void AddNotFound(DiagnosticBag bag, string kind, string path) =>
        bag.Add(Severity.Error, "IL2104", $"{kind} file '{path}' does not exist",
            suggestion: $"check the --{kind} path is correct, or use --game to scan a directory instead.");

    private static void AddBinaryNotFoundInGameDir(DiagnosticBag bag, string message) =>
        bag.Add(Severity.Error, "IL2101", message,
            suggestion: "pass --binary explicitly if the game uses a non-standard layout.");

    /// <summary>
    /// Shared tail of both entry points: confirm the binary is PE32+ x64 (via
    /// <see cref="PeImage.Load"/>, which is the only place <c>IL2100</c> is raised — see its
    /// remarks), then hash and size both files.
    /// </summary>
    private static Result<Inputs> BuildInputs(string binaryPath, string metadataPath, DiagnosticBag bag)
    {
        var peResult = PeImage.Load(binaryPath);
        bag.AddRange(peResult.Diagnostics);
        if (!peResult.Ok)
        {
            return Result.Failure<Inputs>(bag);
        }

        peResult.Value!.Dispose(); // only needed it to confirm PE32+ x64; stage 2 opens its own.

        var binaryInfo = new FileInfo(binaryPath);
        var metadataInfo = new FileInfo(metadataPath);
        var inputs = new Inputs(
            binaryPath, binaryInfo.Length, Sha256Of(binaryPath),
            metadataPath, metadataInfo.Length, Sha256Of(metadataPath));
        return Result.Success(inputs, bag);
    }

    /// <summary>Streams the file through SHA-256 rather than reading it whole (doc 03 §6).</summary>
    private static string Sha256Of(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexStringLower(hash);
    }
}
