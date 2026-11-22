using System.Globalization;
using System.Text.RegularExpressions;
using Il2Zig.Core.Config;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Emit;
using Il2Zig.Core.Emit.Json;
using Il2Zig.Core.Emit.Project;
using Il2Zig.Core.Emit.Zig;
using Il2Zig.Core.Model;
using EmitDiagnosticCodes = Il2Zig.Core.Emit.DiagnosticCodes;
using ModelDiagnosticCodes = Il2Zig.Core.Model.DiagnosticCodes;

namespace Il2Zig.Cli;

/// <summary>
/// C-4: <c>il2zig generate</c> (doc 10 §2, §3, §7.1 steps 1-3, §7.4; doc 08 §1.1/§5/§10). Runs the
/// same <see cref="Pipeline"/> as <c>symbols</c>, emits the Zig tree with
/// <see cref="ZigEmitter"/>, scaffolds everything outside <c>gen/</c> with
/// <see cref="ProjectScaffoldWriter"/>, and writes <c>il2zig.toml</c>/<c>README.md</c> — all while
/// enforcing doc 08 §1.1's ownership table (non-negotiable #2: <c>src/**</c> is never touched after
/// its first write).
/// </summary>
public static class GenerateCommand
{
    private const string RegenerateCommand = "il2zig generate";

    private static readonly Regex ValidZigIdentifier = new(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);

    public static int Run(IReadOnlyList<string> args, TextWriter stdout, TextWriter stderr)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var parsed = ArgParser.Parse(args, ArgCommand.Generate);
        if (!parsed.Ok)
        {
            Pipeline.Print(stderr, parsed.Diagnostics);
            return 1;
        }

        // CLI paths are relative to the working directory; make them absolute now, because they are
        // persisted to il2zig.toml and the next run may start from somewhere else (doc 10 §2: "just
        // `il2zig generate` in the project directory").
        var o = AbsolutizePaths(parsed.Unwrap(), Directory.GetCurrentDirectory());
        var explicitFlags = new HashSet<string>(args.Where(a => a.StartsWith("--", StringComparison.Ordinal)), StringComparer.Ordinal);

        var outDir = Path.GetFullPath(o.Out ?? Directory.GetCurrentDirectory());
        var tomlPath = Path.Combine(outDir, "il2zig.toml");
        var hasToml = File.Exists(tomlPath);

        // --- Doc 10 §7.4 safety gate ------------------------------------------------------------
        if (Directory.Exists(outDir) && Directory.EnumerateFileSystemEntries(outDir).Any() && !hasToml && !o.Force)
        {
            var bag = new DiagnosticBag();
            bag.Add(
                Severity.Error,
                ModelDiagnosticCodes.OutputDirectoryNotEmpty,
                $"'{outDir}' is not empty and has no il2zig.toml.",
                context: outDir,
                suggestion: "pass --force if you really want to generate here, or point --out at an empty/new directory.");
            Pipeline.Print(stderr, bag);
            return 1;
        }

        // --- il2zig.toml: load and merge (doc 10 §3: "CLI flags override toml values") ----------
        if (hasToml)
        {
            var tomlText = File.ReadAllText(tomlPath);
            var tomlResult = TomlConfig.Parse(tomlText, tomlPath);
            if (!tomlResult.Ok)
            {
                Pipeline.Print(stderr, tomlResult.Diagnostics);
                return 1;
            }

            // A relative path someone typed into il2zig.toml means relative to the project.
            o = Merge(AbsolutizePaths(tomlResult.Unwrap(), outDir), o, explicitFlags);
        }

        if (o.Game is null && o.Binary is null && o.Metadata is null)
        {
            stderr.WriteLine("error: 'il2zig generate' needs --game <dir>, or --binary <GameAssembly.dll> and --metadata <global-metadata.dat> (or an existing il2zig.toml in --out).");
            return 1;
        }

        if (o.Game is null && (o.Name is null || o.Process is null))
        {
            stderr.WriteLine("error: with only --binary/--metadata (no --game), there is no game .exe to default --name/--process from: pass both explicitly.");
            return 1;
        }

        var unsupported = Pipeline.RejectUnimplementedFlags(o, isGenerate: true);
        if (unsupported.HasErrors)
        {
            Pipeline.Print(stderr, unsupported);
            return 1;
        }

        // Provenance gets the constant regenerate command and no timestamp, so gen/symbols.json is
        // byte-identical across runs with unchanged inputs (doc 10 §7.3, C-7). The README carries
        // the time instead; it is outside gen/.
        var (built, all, exitCode) = Pipeline.Run(o, RegenerateCommand, generatedAtUtc: null, stderr);
        if (built is null)
        {
            return exitCode;
        }

        var (model, inputs, registration, symbolsMap) = built;

        // --- Defaults from the game .exe (doc 10 §2) --------------------------------------------
        string? exeStem = o.Game is not null ? DeriveExeStem(inputs) : null;
        var projectName = o.Name ?? (exeStem is not null ? SanitizeToZigIdentifier(exeStem) : null);
        var processName = o.Process ?? (exeStem is not null ? exeStem + ".exe" : null);
        if (projectName is null || processName is null)
        {
            // Only reachable if exe-stem sniffing failed for a --game directory doc 05 §2 otherwise
            // accepted (e.g. an unusual *_Data layout) — still a clear, actionable error, not a crash.
            stderr.WriteLine("error: could not derive a project name/process from the game's .exe; pass --name and --process explicitly.");
            return 1;
        }

        o = o with { Name = projectName, Process = processName };

        // --- Emit the Zig tree (doc 07) ----------------------------------------------------------
        // il2zig.toml persists every flag, so the command that reproduces this output is always a
        // bare `il2zig generate` in the project directory, however this run was invoked. Constant,
        // so gen/** is byte-identical across runs (doc 10 §7.3); symbols.json's provenance still
        // records the real command line.
        var zigOptions = new ZigEmitOptions(o.MaxDeclsPerFile, RegenerateCommand);
        var emitResult = ZigEmitter.Emit(model, symbolsMap, zigOptions);
        all.AddRange(emitResult.Diagnostics);
        if (!emitResult.Ok)
        {
            Pipeline.Print(stderr, all);
            return 6;
        }

        var emitted = emitResult.Unwrap();

        var zhookDir = ResolveZhookDirectory(o, outDir);
        if (zhookDir is null)
        {
            stderr.WriteLine("error: could not find the zhook package; pass --zhook <path> (default '../zhook' relative to --out).");
            return 6;
        }

        if (o.DryRun)
        {
            PrintDryRun(stdout, outDir, hasToml, emitted, o);
            Pipeline.Print(stderr, all);
            return all.HasDegraded ? 3 : 0;
        }

        // --- Write everything ---------------------------------------------------------------------
        // Order matters for doc 10 §7.4 ("a crash mid-emit leaves the old tree intact"): the scaffold
        // is rendered into a temp staging area and gen/ into gen.tmp/ first, and nothing in --out is
        // touched until both are complete. Only then are the scaffold copied, gen/ swapped, and
        // il2zig.toml/README.md rewritten.
        uint? previousPackageId = TryParsePackageId(o.Fingerprint);
        var staging = ScaffoldStagingArea.Create();
        try
        {
            var scaffoldOptions = new ScaffoldOptions(
                projectName, staging.Directory, zhookDir, processName, previousPackageId, ProjectDirectory: outDir);
            var scaffold = ProjectScaffoldWriter.Write(scaffoldOptions);
            all.AddRange(scaffold.Diagnostics);
            if (!scaffold.Ok)
            {
                Pipeline.Print(stderr, all);
                return 6;
            }

            var scaffoldResult = scaffold.Unwrap();
            var isFirstGeneration = !Directory.Exists(Path.Combine(outDir, "src"));

            Directory.CreateDirectory(outDir);
            RecoverInterruptedSwap(outDir);
            StageGenTree(outDir, emitted, model);

            CopyOwnershipAware(staging.Directory, outDir, o.KeepLib, all);

            if (isFirstGeneration)
            {
                var ctx = new EmitContext(model, symbolsMap, zigOptions);
                var modZigPath = Path.Combine(outDir, "src", "mod.zig");
                File.WriteAllText(modZigPath, ModZigExampleWriter.Build(model, ctx, projectName).ReplaceLineEndings("\n"));
            }

            SwapGenTree(outDir, all);

            o = o with { Fingerprint = "0x" + scaffoldResult.Fingerprint.ToString("x16", CultureInfo.InvariantCulture), Out = null };
            File.WriteAllText(tomlPath, TomlConfig.Write(o).ReplaceLineEndings("\n"));

            var readme = ReadmeWriter.Build(model, inputs, registration, emitted, RegenerateCommand, o, DateTimeOffset.UtcNow);
            File.WriteAllText(Path.Combine(outDir, "README.md"), readme.ReplaceLineEndings("\n"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            all.Add(
                Severity.Error,
                EmitDiagnosticCodes.OutputWriteFailed,
                $"could not write the project: {ex.Message}",
                context: outDir,
                suggestion: "close anything holding files under gen/ open (an editor, ZLS, a running build), check disk space and permissions, then retry.");
            Pipeline.Print(stderr, all);
            return 6;
        }
        finally
        {
            staging.Dispose();
        }

        Pipeline.Print(stderr, all);
        PrintSummary(stdout, outDir, inputs, registration, model, emitted, all, clock.Elapsed);
        return all.HasDegraded ? 3 : 0;
    }

    // ------------------------------------------------------------------------------------------ //
    // Config merge
    // ------------------------------------------------------------------------------------------ //

    /// <summary>Doc 10 §3: "CLI flags override toml values". <see cref="GenerateOptions"/> has no
    /// per-field "was this explicit" tracking (<see cref="ArgParser"/> always returns a fully
    /// defaulted record), so explicitness is recovered from the raw argv instead: a field's toml
    /// value is kept unless its flag literally appears in <paramref name="explicitCliFlags"/>.</summary>
    private static GenerateOptions Merge(GenerateOptions fromToml, GenerateOptions fromCli, HashSet<string> explicitCliFlags)
    {
        bool Has(string flag) => explicitCliFlags.Contains(flag);
        return fromToml with
        {
            Name = Has("--name") ? fromCli.Name : fromToml.Name,
            Process = Has("--process") ? fromCli.Process : fromToml.Process,
            Game = Has("--game") ? fromCli.Game : fromToml.Game,
            Binary = Has("--binary") ? fromCli.Binary : fromToml.Binary,
            Metadata = Has("--metadata") ? fromCli.Metadata : fromToml.Metadata,
            Decrypt = Has("--decrypt") ? fromCli.Decrypt : fromToml.Decrypt,
            ForceVersion = Has("--force-version") ? fromCli.ForceVersion : fromToml.ForceVersion,
            CodeRegistration = Has("--code-registration") ? fromCli.CodeRegistration : fromToml.CodeRegistration,
            MetadataRegistration = Has("--metadata-registration") ? fromCli.MetadataRegistration : fromToml.MetadataRegistration,
            FieldOffsetMode = Has("--field-offset-mode") ? fromCli.FieldOffsetMode : fromToml.FieldOffsetMode,
            AllowLowConfidence = Has("--allow-low-confidence") ? fromCli.AllowLowConfidence : fromToml.AllowLowConfidence,
            Preset = Has("--preset") ? fromCli.Preset : fromToml.Preset,
            Images = Has("--images") ? fromCli.Images : fromToml.Images,
            Include = Has("--include") ? fromCli.Include : fromToml.Include,
            Exclude = Has("--exclude") ? fromCli.Exclude : fromToml.Exclude,
            Depth = Has("--depth") ? fromCli.Depth : fromToml.Depth,
            MaxDeclsPerFile = Has("--max-decls-per-file") ? fromCli.MaxDeclsPerFile : fromToml.MaxDeclsPerFile,
            OverloadNaming = Has("--overload-naming") ? fromCli.OverloadNaming : fromToml.OverloadNaming,
            Hooks = Has("--no-hooks") ? fromCli.Hooks : fromToml.Hooks,
            Zhook = Has("--zhook") ? fromCli.Zhook : fromToml.Zhook,
            KeepLib = Has("--keep-lib") ? fromCli.KeepLib : fromToml.KeepLib,
            DryRun = Has("--dry-run") ? fromCli.DryRun : fromToml.DryRun,
            Force = fromCli.Force, // CLI-only; never persisted (see GenerateOptions.Force's own remarks)
        };
    }

    private static GenerateOptions AbsolutizePaths(GenerateOptions o, string baseDir)
    {
        string? Abs(string? p) => p is null ? null : Path.GetFullPath(p, baseDir);
        return o with { Game = Abs(o.Game), Binary = Abs(o.Binary), Metadata = Abs(o.Metadata), Zhook = Abs(o.Zhook) };
    }

    // ------------------------------------------------------------------------------------------ //
    // Defaults from the game .exe
    // ------------------------------------------------------------------------------------------ //

    /// <summary>Doc 05 §2's <c>&lt;Name&gt;_Data/il2cpp_data/Metadata/global-metadata.dat</c> layout:
    /// the exe stem is the <c>*_Data</c> folder's name with the suffix stripped. Only meaningful
    /// when <c>--game</c> resolved the inputs; an explicit <c>--metadata</c> path might not follow
    /// this convention at all.</summary>
    private static string? DeriveExeStem(Core.Ingest.Inputs inputs)
    {
        var dataDir = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(inputs.MetadataPath)));
        var name = dataDir is null ? null : Path.GetFileName(dataDir);
        return name is not null && name.EndsWith("_Data", StringComparison.OrdinalIgnoreCase)
            ? name[..^"_Data".Length]
            : null;
    }

    /// <summary>A Zig package name must be a legal identifier (doc 08 §3 — <see cref="ProjectScaffoldWriter"/>
    /// rejects anything else). A game's exe stem often isn't (leading digit, spaces, hyphens): replace
    /// every non-identifier character with <c>_</c> and prefix an underscore if it would otherwise
    /// start with a digit.</summary>
    private static string SanitizeToZigIdentifier(string name)
    {
        var sb = new System.Text.StringBuilder(name.Length + 1);
        foreach (var c in name)
        {
            sb.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
        }

        if (sb.Length == 0 || char.IsDigit(sb[0]))
        {
            sb.Insert(0, '_');
        }

        return ValidZigIdentifier.IsMatch(sb.ToString()) ? sb.ToString() : "MyMod";
    }

    private static string? ResolveZhookDirectory(GenerateOptions o, string outDir)
    {
        var candidate = o.Zhook ?? Path.Combine(outDir, "..", "zhook");
        var full = Path.GetFullPath(candidate);
        return File.Exists(Path.Combine(full, "build.zig.zon")) ? full : null;
    }

    /// <summary>Doc 08 §3: the low 32 bits of a previously-written fingerprint, so
    /// <see cref="ZigFingerprint.Compute"/> reproduces the exact same value on regeneration.</summary>
    private static uint? TryParsePackageId(string? fingerprint)
    {
        if (fingerprint is null)
        {
            return null;
        }

        var hex = fingerprint.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? fingerprint[2..] : fingerprint;
        if (hex.Length < 8)
        {
            return null;
        }

        return uint.TryParse(hex[^8..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id) && ZigFingerprint.IsValidId(id)
            ? id
            : null;
    }

    // ------------------------------------------------------------------------------------------ //
    // Ownership-aware copy (doc 08 §1.1)
    // ------------------------------------------------------------------------------------------ //

    /// <summary>Copies the staged scaffold into the real output directory, honouring doc 08 §1.1:
    /// <c>src/**</c> and <c>.vscode/**</c> only if absent; <c>build.zig</c>/<c>build.zig.zon</c> only
    /// if absent, otherwise a <c>.new</c> sibling; everything under <c>lib/**</c> always overwritten
    /// unless <paramref name="keepLib"/>. <c>.gitignore</c>/<c>.gitattributes</c> follow the same
    /// "written once" rule as <c>build.zig</c> — doc 08 §1.1's table doesn't list them, but they are
    /// exactly as one-shot-and-then-yours as <c>build.zig</c> is.</summary>
    private static void CopyOwnershipAware(string stagingDir, string outDir, bool keepLib, DiagnosticBag bag)
    {
        foreach (var relativePath in TemplateManifest.Templates)
        {
            var src = Path.Combine(stagingDir, relativePath.Replace('/', Path.DirectorySeparatorChar));
            var dst = Path.Combine(outDir, relativePath.Replace('/', Path.DirectorySeparatorChar));
            // src/** and .vscode/** are write-once: the File.Exists check below skips them. (On first
            // generation src/mod.zig lands here as the template and Run then overwrites it.)
            var newSiblingIfDifferent = relativePath is "build.zig" or "build.zig.zon" or ".gitignore" or ".gitattributes";

            if (relativePath.StartsWith("lib/", StringComparison.Ordinal))
            {
                continue; // lib/** handled separately below (different overwrite rule entirely).
            }

            if (File.Exists(dst))
            {
                if (newSiblingIfDifferent && !FilesEqual(src, dst))
                {
                    var newPath = dst + ".new";
                    File.Copy(src, newPath, overwrite: true);
                    bag.Add(
                        Severity.Info,
                        EmitDiagnosticCodes.TemplateChangedWroteNewSibling,
                        $"'{relativePath}' differs from the current template; wrote '{relativePath}.new' instead of overwriting it.",
                        context: dst,
                        suggestion: $"review '{relativePath}.new' and merge by hand, then delete it.");
                }

                // Otherwise: identical, or a write-once file that already exists — never touched.
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(src, dst, overwrite: false);
        }

        CopyLibDirectory(stagingDir, outDir, keepLib);
    }

    private static void CopyLibDirectory(string stagingDir, string outDir, bool keepLib)
    {
        var srcLib = Path.Combine(stagingDir, "lib");
        var dstLib = Path.Combine(outDir, "lib");
        if (!Directory.Exists(srcLib))
        {
            return;
        }

        if (keepLib && Directory.Exists(dstLib))
        {
            return; // doc 10 §2: --keep-lib — don't overwrite lib/ at all.
        }

        CopyDirectoryRecursive(srcLib, dstLib);
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);
        }

        foreach (var dir in Directory.EnumerateDirectories(sourceDir))
        {
            CopyDirectoryRecursive(dir, Path.Combine(destDir, Path.GetFileName(dir)));
        }
    }

    private static bool FilesEqual(string a, string b)
    {
        var aBytes = File.ReadAllBytes(a);
        var bBytes = File.ReadAllBytes(b);
        return aBytes.AsSpan().SequenceEqual(bBytes);
    }

    // ------------------------------------------------------------------------------------------ //
    // gen/** tmp-swap (doc 10 §7.4)
    // ------------------------------------------------------------------------------------------ //

    /// <summary>A previous run that died between its two <c>Directory.Move</c>s left <c>gen.old/</c>
    /// and no <c>gen/</c>: that <c>gen.old/</c> is the last complete tree, so put it back.</summary>
    private static void RecoverInterruptedSwap(string outDir)
    {
        var genDir = Path.Combine(outDir, "gen");
        var genOld = Path.Combine(outDir, "gen.old");
        if (!Directory.Exists(genDir) && Directory.Exists(genOld))
        {
            Directory.Move(genOld, genDir);
        }
    }

    /// <summary>Writes the whole new tree to <c>gen.tmp/</c>. Throws on IO failure, leaving
    /// <c>gen/</c> untouched.</summary>
    private static void StageGenTree(string outDir, ZigEmitResult emitted, SymbolModel model)
    {
        var genTmp = Path.Combine(outDir, "gen.tmp");
        if (Directory.Exists(genTmp))
        {
            Directory.Delete(genTmp, recursive: true); // a previous crashed run's leftover
        }

        Directory.CreateDirectory(genTmp);
        foreach (var file in emitted.Files)
        {
            var path = Path.Combine(genTmp, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, file.Content); // already LF/no-BOM/single-trailing-newline (doc 07 §9)
        }

        using var fs = new FileStream(Path.Combine(genTmp, "symbols.json"), FileMode.Create, FileAccess.Write);
        SymbolsJson.Write(model, fs);
    }

    /// <summary>gen -> gen.old, gen.tmp -> gen, then fold gen.old/symbols.json into
    /// gen/symbols.prev.json (doc 10 §7.4) and remove gen.old.</summary>
    private static void SwapGenTree(string outDir, DiagnosticBag bag)
    {
        var genDir = Path.Combine(outDir, "gen");
        var genTmp = Path.Combine(outDir, "gen.tmp");
        var genOld = Path.Combine(outDir, "gen.old");

        if (Directory.Exists(genOld))
        {
            Directory.Delete(genOld, recursive: true);
        }

        var hadPrevious = Directory.Exists(genDir);
        if (hadPrevious)
        {
            Directory.Move(genDir, genOld);
        }

        Directory.Move(genTmp, genDir);

        if (hadPrevious)
        {
            var prevSymbols = Path.Combine(genOld, "symbols.json");
            if (File.Exists(prevSymbols))
            {
                File.Copy(prevSymbols, Path.Combine(genDir, "symbols.prev.json"), overwrite: true);
                bag.Add(Severity.Info, EmitDiagnosticCodes.PreviousSymbolsJsonKept, "kept the previous gen/symbols.json as gen/symbols.prev.json.");
            }

            Directory.Delete(genOld, recursive: true);
        }
    }

    // ------------------------------------------------------------------------------------------ //
    // Reporting
    // ------------------------------------------------------------------------------------------ //

    private static void PrintDryRun(TextWriter w, string outDir, bool hasToml, ZigEmitResult emitted, GenerateOptions o)
    {
        w.WriteLine("DRY RUN — nothing was written.");
        w.WriteLine($"  would write {emitted.Files.Length + 1} file(s) under {Path.Combine(outDir, "gen")} (gen.tmp/ then swap)");
        w.WriteLine($"  would {(o.KeepLib ? "skip (--keep-lib)" : "replace")} {Path.Combine(outDir, "lib")}");
        w.WriteLine($"  would write {(hasToml ? "over the existing" : "a new")} il2zig.toml and README.md");
        w.WriteLine("  src/**, build.zig, build.zig.zon, .vscode/** written only where absent (or as .new siblings for build.zig/.zon)");
    }

    private static void PrintSummary(
        TextWriter w, string outDir, Core.Ingest.Inputs inputs, Pipeline.ResolvedSummary reg, SymbolModel model,
        ZigEmitResult emitted, DiagnosticBag all, TimeSpan elapsed)
    {
        w.WriteLine("INPUTS");
        w.WriteLine($"  binary    {Path.GetFileName(inputs.BinaryPath),-24} {CliSupport.FormatBytes(inputs.BinarySizeBytes),10}  sha256 {inputs.BinarySha256}");
        w.WriteLine($"  metadata  {Path.GetFileName(inputs.MetadataPath),-24} {CliSupport.FormatBytes(inputs.MetadataSizeBytes),10}  version {model.Provenance.MetadataVersion}  sha256 {inputs.MetadataSha256}");
        w.WriteLine();
        w.WriteLine("MODEL");
        w.WriteLine($"  types {N(model.Types.Length)}  methods {N(model.Methods.Length)}  fields {N(model.Fields.Length)}");
        w.WriteLine();
        w.WriteLine("OUTPUT");
        w.WriteLine($"  {outDir}");
        w.WriteLine($"  gen/  {emitted.ShardCount} shard(s), {N(emitted.TypeCount)} type(s), {emitted.Files.Length} file(s)");
        w.WriteLine();
        int Count(Severity s) => all.Count(d => d.Severity == s);
        w.WriteLine($"DIAGNOSTICS  {Count(Severity.Error)} error, {Count(Severity.Degraded)} degraded, {Count(Severity.Warning)} warning, {Count(Severity.Info)} info");
        w.WriteLine($"done in {elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture)} s");
    }

    private static string N(long n) => n.ToString("N0", CultureInfo.InvariantCulture);
}

/// <summary>A temp staging directory for <see cref="ProjectScaffoldWriter"/>'s output, deleted on
/// dispose regardless of what <see cref="GenerateCommand"/> does with it — the ownership-aware copy
/// reads from here and never writes back, so nothing here needs to survive the run.</summary>
internal sealed class ScaffoldStagingArea : IDisposable
{
    public string Directory { get; }

    private ScaffoldStagingArea(string directory) => Directory = directory;

    public static ScaffoldStagingArea Create()
    {
        var dir = Path.Combine(Path.GetTempPath(), "il2zig-staging-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(dir);
        return new ScaffoldStagingArea(dir);
    }

    public void Dispose()
    {
        try
        {
            if (System.IO.Directory.Exists(Directory))
            {
                System.IO.Directory.Delete(Directory, recursive: true);
            }
        }
        catch (IOException)
        {
            // best-effort cleanup
        }
    }
}
