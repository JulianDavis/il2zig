// il2zig — see docs/10-cli-and-config.md for the command surface.
//
// M0 scaffold: the command table exists so the milestones below have somewhere to land, and so
// `test.ps1` has something to invoke. Each command is wired up in the milestone named beside it.
//
// M1 lands `inspect --metadata <path>`: the INPUTS/SCHEMA/TABLES sections of doc 10 §4 that need
// only the metadata reader. REGISTRATION/METHODS need the binary side (doc 05, a later milestone)
// and are deliberately not printed — doc 10 §4 lists numbers "someone will ask for in a bug
// report"; printing zeros or guesses for the binary half would be exactly the "plausible garbage"
// doc 03 §4.3 forbids.

using System.Globalization;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Metadata;
using Il2Zig.Core.Schema;

const string Usage = """
    il2zig — generate a Zig DLL-injection project from a Unity IL2CPP build.

      il2zig generate   [inputs] [filters] [output]    generate or regenerate a project
      il2zig inspect    [inputs]                       identify, validate, report — write nothing
      il2zig symbols    [inputs] [filters] -o x.json   emit symbols.json only
      il2zig diff       a.json b.json                  drift report between two symbol models
      il2zig schema import --unity <dir>               derive a version schema from a Unity install
      il2zig schema list                               known schemas + what verified them

    See docs/10-cli-and-config.md.
    """;

if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
{
    Console.WriteLine(Usage);
    return 0;
}

switch (args[0])
{
    case "inspect":
        return RunInspect(args[1..]);

    // C-1/C-4 (M2+). Until then these report honestly rather than half-working.
    case "generate":
    case "symbols":
    case "diff":
    case "schema":
        return NotImplemented(args[0]);

    default:
        return UnknownCommand(args[0]);
}

// --- inspect -------------------------------------------------------------------------------

static int RunInspect(string[] args)
{
    string? metadataPath = null;
    string? schemasDir = null;

    for (var i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--metadata" when i + 1 < args.Length:
                metadataPath = args[++i];
                break;
            case "--schemas" when i + 1 < args.Length:
                schemasDir = args[++i];
                break;
            default:
                Console.Error.WriteLine($"error: unrecognised argument '{args[i]}' to 'inspect'.");
                return 1;
        }
    }

    if (metadataPath is null)
    {
        // The full `inspect` (binary + metadata, doc 10 §4) needs doc 05's PE reader, a later
        // milestone. `--metadata` alone is what M1 lands.
        return NotImplemented("inspect (without --metadata)");
    }

    return InspectMetadata(metadataPath, schemasDir);
}

static int InspectMetadata(string metadataPath, string? schemasDir)
{
    if (!File.Exists(metadataPath))
    {
        Console.Error.WriteLine($"error: metadata file not found: {metadataPath}");
        return 2; // doc 10 §5: input not found / unreadable.
    }

    schemasDir ??= FindSchemasDirectory();
    if (schemasDir is null)
    {
        Console.Error.WriteLine(
            "error: could not locate a 'schemas' directory. Pass --schemas <dir>, or run from within the repo.");
        return 2;
    }

    var schemaSetResult = SchemaSet.LoadDirectory(schemasDir);
    PrintDiagnostics(schemaSetResult.Diagnostics);
    if (!schemaSetResult.Ok)
    {
        return 4;
    }

    var schemaSet = schemaSetResult.Unwrap();

    byte[] bytes;
    try
    {
        bytes = File.ReadAllBytes(metadataPath);
    }
    catch (IOException ex)
    {
        Console.Error.WriteLine($"error: could not read '{metadataPath}': {ex.Message}");
        return 2;
    }
    catch (UnauthorizedAccessException ex)
    {
        Console.Error.WriteLine($"error: could not read '{metadataPath}': {ex.Message}");
        return 2;
    }

    var result = MetadataReader.Read(bytes, schemaSet);

    Console.WriteLine("INPUTS");
    var fileInfo = new FileInfo(metadataPath);
    var sanityLabel = result.Diagnostics.Any(d => d.Code == DiagnosticCodes.SanityCheckFailed) ? "FAILED" : "OK";
    var versionLabel = result.Value is { } okFile ? okFile.Version.ToString() : "?";
    Console.WriteLine(
        $"  metadata  {Path.GetFileName(metadataPath),-28} {FormatBytes(fileInfo.Length),10}  sanity {sanityLabel}  version {versionLabel}");
    Console.WriteLine();

    if (result.Value is not { } file)
    {
        PrintDiagnostics(result.Diagnostics);
        return result.Diagnostics.ExitCode; // 4: metadata parse failure (doc 10 §5).
    }

    Console.WriteLine("SCHEMA");
    Console.WriteLine($"  selected  v{file.Schema.Meta.Version}  (exact match — no minor-version inference in M1)");
    Console.WriteLine($"  source    {file.Schema.Meta.DerivedFrom} — {string.Join(", ", file.Schema.Meta.Unity)}");
    Console.WriteLine($"  features  {FormatFeatures(file.Schema.Features)}");
    Console.WriteLine();

    Console.WriteLine("TABLES");
    Console.WriteLine(
        $"  typeDefinitions  {file.TypeDefinitions.Length,8:N0}      methods  {file.Methods.Length,8:N0}      fields  {file.Fields.Length,8:N0}");
    Console.WriteLine(
        $"  parameters       {file.Parameters.Length,8:N0}      images   {file.Images.Length,8:N0}      assemblies  {file.Assemblies.Length,4:N0}");
    var crossSumOk = !result.Diagnostics.Any(d => d.Code is
        DiagnosticCodes.MethodCountCrossSumMismatch or DiagnosticCodes.FieldCountCrossSumMismatch
        or DiagnosticCodes.ParameterCountCrossSumMismatch or DiagnosticCodes.TypeCountCrossSumMismatch);
    Console.WriteLine($"  cross-sum checks {(crossSumOk ? "PASS" : "FAIL")} (IL2012-IL2015)");
    Console.WriteLine();

    var warnings = result.Diagnostics.Where(d => d.Severity is Severity.Warning or Severity.Info).ToArray();
    if (warnings.Length > 0)
    {
        Console.WriteLine("WARNINGS");
        foreach (var w in warnings)
        {
            Console.WriteLine($"  {w}");
        }

        Console.WriteLine();
    }

    return result.Diagnostics.ExitCode; // 0 clean, 3 degraded, 4 error (doc 03 §4.1 / doc 10 §5).
}

static string FormatFeatures(FeatureSet features)
{
    var parts = new List<string>();
    foreach (var name in features.Names.OrderBy(n => n, StringComparer.Ordinal))
    {
        try
        {
            if (features.Has(name))
            {
                parts.Add(name);
            }
        }
        catch (InvalidOperationException)
        {
            parts.Add($"{name}={features.GetEnum(name)}");
        }
    }

    return parts.Count == 0 ? "(none)" : string.Join(" ", parts);
}

static string FormatBytes(long bytes)
{
    double mb = bytes / (1024.0 * 1024.0);
    return $"{mb.ToString("F1", CultureInfo.InvariantCulture)} MB";
}

static string? FindSchemasDirectory()
{
    for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
    {
        var candidate = Path.Combine(dir.FullName, "schemas");
        if (File.Exists(Path.Combine(candidate, "v39.toml")))
        {
            return candidate;
        }
    }

    return null;
}

static void PrintDiagnostics(DiagnosticBag diagnostics)
{
    foreach (var d in diagnostics)
    {
        Console.Error.WriteLine(d);
    }
}

static int NotImplemented(string command)
{
    var bag = new DiagnosticBag();
    bag.Add(
        Severity.Error,
        "IL2000",
        $"'{command}' is not implemented yet.",
        context: "M1 scaffold",
        suggestion: "See docs/12-roadmap.md for the milestone that lands this command.");
    PrintDiagnostics(bag);
    return bag.ExitCode;
}

static int UnknownCommand(string command)
{
    var bag = new DiagnosticBag();
    bag.Add(
        Severity.Error,
        "IL2000",
        $"unknown command '{command}'.",
        suggestion: "Run 'il2zig --help' for the command list.");
    PrintDiagnostics(bag);
    return bag.ExitCode;
}
