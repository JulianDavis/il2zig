// il2zig — see docs/10-cli-and-config.md for the command surface.
//
// M0 scaffold: the command table exists so the milestones below have somewhere to land, and so
// `test.ps1` has something to invoke. Each command is wired up in the milestone named beside it.
//
// M3 lands `symbols` (SymbolsCommand.cs).
//
// M1 lands `inspect --metadata <path>`: the INPUTS/SCHEMA/TABLES sections of doc 10 §4 that need
// only the metadata reader. REGISTRATION/METHODS need the binary side (doc 05, a later milestone)
// and are deliberately not printed — doc 10 §4 lists numbers "someone will ask for in a bug
// report"; printing zeros or guesses for the binary half would be exactly the "plausible garbage"
// doc 03 §4.3 forbids.

using System.Globalization;
using Il2Zig.Core.Binary;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Ingest;
using Il2Zig.Core.Metadata;
using Il2Zig.Core.Resolve;
using Il2Zig.Core.Schema;
using static Il2Zig.Cli.CliSupport;
using BinaryDiagnosticCodes = Il2Zig.Core.Binary.DiagnosticCodes;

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

const string GenerateUsage = """
    il2zig generate — generate or regenerate a Zig DLL-injection project (doc 10 §2).

      il2zig generate --game "C:\SteamLibrary\steamapps\common\SomeGame" --out .\MyMod
      il2zig generate                        (in a project directory: re-reads il2zig.toml)

    Inputs
      --game <dir>                  game install directory; finds GameAssembly.dll + global-metadata.dat
      --binary <file>               GameAssembly.dll            (with --metadata, instead of --game;
      --metadata <file>             global-metadata.dat          then --name and --process are required)

    Discovery overrides
      --field-offset-mode pointers|values
      --allow-low-confidence        write output even when validation is unhappy

    Filters
      --preset game|all|minimal     default game
      --images <glob,...>           assemblies to include
      --include <glob,...>          type-level filters
      --exclude <glob,...>
      --depth none|signatures|transitive

    Output
      --out <dir>                   project directory; default the current directory. Must be empty,
                                    new, or already hold an il2zig.toml (else pass --force)
      --name <ident>                DLL name; default from the game .exe
      --process <exe>               target process for `zig build inject`; default from the game .exe
      --zhook <path>                zhook package; default ..\zhook relative to --out
      --max-decls-per-file <n>      default 400
      --overload-naming auto|always default auto
      --keep-lib                    don't overwrite lib/
      --dry-run                     report what would be written; write nothing
      --force                       generate into a non-empty directory with no il2zig.toml

    Not implemented yet (refused): --decrypt, --force-version, --code-registration,
    --metadata-registration, --no-hooks.
    """;

if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
{
    Console.WriteLine(Usage);
    return 0;
}

if (args[0] == "generate" && args.Skip(1).Any(a => a is "-h" or "--help"))
{
    Console.WriteLine(GenerateUsage);
    return 0;
}

switch (args[0])
{
    case "inspect":
        return RunInspect(args[1..]);

    case "symbols":
        return Il2Zig.Cli.SymbolsCommand.Run(args[1..], Console.Out, Console.Error);

    case "generate":
        return Il2Zig.Cli.GenerateCommand.Run(args[1..], Console.Out, Console.Error);

    // C-5/schema import-export land later. Until then these report honestly rather than half-working.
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
    string? binaryPath = null;
    string? gameDir = null;
    string? schemasDir = null;

    for (var i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--metadata" when i + 1 < args.Length:
                metadataPath = args[++i];
                break;
            case "--binary" when i + 1 < args.Length:
                binaryPath = args[++i];
                break;
            case "--game" when i + 1 < args.Length:
                gameDir = args[++i];
                break;
            case "--schemas" when i + 1 < args.Length:
                schemasDir = args[++i];
                break;
            default:
                Console.Error.WriteLine($"error: unrecognised argument '{args[i]}' to 'inspect'.");
                return 1;
        }
    }

    // doc 10 §4: `inspect` accepts --game, or --binary + --metadata, or --metadata alone (which
    // keeps working exactly as M1 left it: INPUTS/SCHEMA/TABLES only — no REGISTRATION/METHODS
    // without a binary to resolve them from).
    if (gameDir is not null)
    {
        var inputsResult = InputDiscovery.FromGameDirectory(gameDir);
        if (!inputsResult.Ok)
        {
            PrintDiagnostics(inputsResult.Diagnostics);
            return inputsResult.Diagnostics.ExitCode == 0 ? 2 : inputsResult.Diagnostics.ExitCode;
        }

        var inputs = inputsResult.Unwrap();
        binaryPath = inputs.BinaryPath;
        metadataPath = inputs.MetadataPath;
    }

    if (metadataPath is null)
    {
        Console.Error.WriteLine("error: 'inspect' needs --game <dir>, or --metadata <file> (optionally with --binary <file>).");
        return 1;
    }

    return InspectMetadata(metadataPath, binaryPath, schemasDir);
}

static int InspectMetadata(string metadataPath, string? binaryPath, string? schemasDir)
{
    if (!File.Exists(metadataPath))
    {
        Console.Error.WriteLine($"error: metadata file not found: {metadataPath}");
        return 2; // doc 10 §5: input not found / unreadable.
    }

    if (binaryPath is not null && !File.Exists(binaryPath))
    {
        Console.Error.WriteLine($"error: binary file not found: {binaryPath}");
        return 2;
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
    var sanityLabel = result.Diagnostics.Any(d => d.Code == Il2Zig.Core.Metadata.DiagnosticCodes.SanityCheckFailed) ? "FAILED" : "OK";
    var versionLabel = result.Value is { } okFile ? okFile.Version.ToString() : "?";
    if (binaryPath is not null)
    {
        var binaryInfo = new FileInfo(binaryPath);
        Console.WriteLine($"  binary    {Path.GetFileName(binaryPath),-28} {FormatBytes(binaryInfo.Length),10}");
    }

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
    if (file.Schema.CompactIndices.Count > 0)
    {
        // ADR-0008: only printed when the schema actually declares [compact_indices] — a schema
        // without the table (everything before v38) has nothing resolved to show.
        Console.WriteLine($"  index widths  {FormatIndexWidths(file)}");
    }

    Console.WriteLine();

    Console.WriteLine("TABLES");
    Console.WriteLine(
        $"  typeDefinitions  {file.TypeDefinitions.Length,8:N0}      methods  {file.Methods.Length,8:N0}      fields  {file.Fields.Length,8:N0}");
    Console.WriteLine(
        $"  parameters       {file.Parameters.Length,8:N0}      images   {file.Images.Length,8:N0}      assemblies  {file.Assemblies.Length,4:N0}");
    var crossSumOk = !result.Diagnostics.Any(d => d.Code is
        Il2Zig.Core.Metadata.DiagnosticCodes.MethodCountCrossSumMismatch or Il2Zig.Core.Metadata.DiagnosticCodes.FieldCountCrossSumMismatch
        or Il2Zig.Core.Metadata.DiagnosticCodes.ParameterCountCrossSumMismatch or Il2Zig.Core.Metadata.DiagnosticCodes.TypeCountCrossSumMismatch);
    Console.WriteLine($"  cross-sum checks {(crossSumOk ? "PASS" : "FAIL")} (IL2012-IL2015)");
    Console.WriteLine();

    var extraWarnings = new List<Diagnostic>();
    var exitCode = result.Diagnostics.ExitCode; // 0 clean, 3 degraded, 4 error (doc 03 §4.1 / doc 10 §5).

    if (binaryPath is not null)
    {
        exitCode = Math.Max(exitCode, PrintRegistrationAndMethods(binaryPath, file, extraWarnings));
    }

    var warnings = result.Diagnostics.Where(d => d.Severity is Severity.Warning or Severity.Info).Concat(extraWarnings).ToArray();
    if (warnings.Length > 0)
    {
        Console.WriteLine("WARNINGS");
        foreach (var w in warnings)
        {
            Console.WriteLine($"  {w}");
        }

        Console.WriteLine();
    }

    return exitCode;
}

/// <summary>Doc 10 §4's REGISTRATION and METHODS sections, now that a binary is available (C-3).
/// Returns the exit code this half of the report implies (5 on discovery failure, per doc 10 §5),
/// which the caller folds into the overall exit code alongside the metadata half's.</summary>
static int PrintRegistrationAndMethods(string binaryPath, MetadataFile metadata, List<Diagnostic> extraWarnings)
{
    var peResult = PeImage.Load(binaryPath);
    if (!peResult.Ok)
    {
        PrintDiagnostics(peResult.Diagnostics);
        return 2; // IL2100: not a PE32+ x64 image.
    }

    using var image = peResult.Unwrap();

    var resolveResult = ImageResolver.Resolve(metadata, image);
    if (!resolveResult.Ok)
    {
        Console.WriteLine("REGISTRATION");
        foreach (var d in resolveResult.Diagnostics)
        {
            Console.WriteLine($"  {d}");
        }

        Console.WriteLine();
        return 5; // doc 10 §5: registration discovery failure.
    }

    var resolved = resolveResult.Unwrap();
    var execRate = resolved.ExecutableSectionSampleSize == 0 ? 1.0 : (double)resolved.ExecutableSectionHits / resolved.ExecutableSectionSampleSize;

    Console.WriteLine("REGISTRATION");
    Console.WriteLine($"  strategy            {resolved.DiscoveryStrategy}");
    Console.WriteLine($"  codeRegistration        0x{resolved.CodeRegistrationVa:X}");
    Console.WriteLine($"  metadataRegistration    0x{resolved.MetadataRegistrationVa:X}");
    Console.WriteLine($"  fieldOffsets            {(resolved.FieldOffsetMode == FieldOffsetMode.Pointers ? "pointers" : "values")}");
    Console.WriteLine($"  method spot-check       {resolved.ExecutableSectionHits}/{resolved.ExecutableSectionSampleSize} in executable sections ({execRate:P0})");
    Console.WriteLine($"  confidence              {resolved.DiscoveryConfidence.ToString().ToUpperInvariant()}");
    Console.WriteLine();

    var (withCode, withoutCode) = resolved.CountMethodsWithCode();
    Console.WriteLine("METHODS");
    Console.WriteLine($"  with code           {withCode,8:N0}");
    Console.WriteLine($"  no code             {withoutCode,8:N0}");
    Console.WriteLine();

    extraWarnings.Add(new Diagnostic(Severity.Info, BinaryDiagnosticCodes.MethodsWithNoCodeSummary,
        $"{withoutCode:N0} of {metadata.Methods.Length:N0} methods have no code (abstract/interface/icall/stripped)"));

    return 0;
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

/// <summary>
/// ADR-0008: <c>index widths  TypeIndex 4  TypeDefinitionIndex 2  GenericContainerIndex 2
/// ParameterIndex 4</c> — every semantic kind the schema's <c>[compact_indices]</c> table declares,
/// in the order it declares them, each with its resolved per-file byte width.
/// </summary>
static string FormatIndexWidths(MetadataFile file)
{
    var parts = file.Schema.CompactIndices.Keys
        .Select(kind => $"{kind} {file.GetIndexWidthBytes(kind)}");
    return string.Join("  ", parts);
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
        Il2Zig.Cli.CliDiagnosticCodes.NotImplemented,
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
        Il2Zig.Cli.CliDiagnosticCodes.NotImplemented,
        $"unknown command '{command}'.",
        suggestion: "Run 'il2zig --help' for the command list.");
    PrintDiagnostics(bag);
    return bag.ExitCode;
}
