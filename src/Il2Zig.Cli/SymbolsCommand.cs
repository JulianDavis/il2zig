using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using Il2Zig.Core.Binary;
using Il2Zig.Core.Config;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Emit;
using Il2Zig.Core.Emit.Json;
using Il2Zig.Core.Ingest;
using Il2Zig.Core.Metadata;
using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Build;
using Il2Zig.Core.Model.Naming;
using Il2Zig.Core.Model.Select;
using Il2Zig.Core.Resolve;
using Il2Zig.Core.Schema;
using ResolveFieldOffsetMode = Il2Zig.Core.Resolve.FieldOffsetMode;

namespace Il2Zig.Cli;

/// <summary>
/// <c>il2zig symbols [inputs] [filters] -o &lt;file.json&gt;</c> (doc 10 §1): ingest → metadata →
/// resolve → <see cref="SymbolModelBuilder"/> → <see cref="NamingPass"/> (over the unfiltered
/// model, doc 06 §2) → <see cref="FilterPass"/> → <see cref="SymbolsJson"/>, written atomically.
/// </summary>
/// <remarks>
/// <para>Exit codes (doc 10 §5): 0 success; 1 usage error; 2 input not found, unreadable, or not
/// PE32+ x64; 3 success with <c>Degraded</c> diagnostics (the file is written); 4 metadata parse
/// failure; 5 registration discovery failure (any stage-3 failure, as <c>inspect</c> does); 6 the
/// file could not be written.</para>
/// <para>Diagnostics go to <paramref name="stderr"/> of <see cref="Run"/> in doc 10 §6's format,
/// <c>Warning</c> and above. <c>Info</c> is not printed (doc 03 §4.1: "printed with <c>-v</c>",
/// and there is no <c>-v</c> yet), but every diagnostic of the run, <c>Info</c> included, is
/// written into <c>symbols.json</c>. The summary goes to <paramref name="stdout"/>.</para>
/// </remarks>
public static class SymbolsCommand
{
    public static int Run(IReadOnlyList<string> args, TextWriter stdout, TextWriter stderr)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);
        var clock = Stopwatch.StartNew();
        var commandLine = FormatCommandLine(args);

        // --- Arguments -------------------------------------------------------------------------
        var parsed = ArgParser.Parse(args, ArgCommand.Symbols);
        if (!parsed.Ok)
        {
            Print(stderr, parsed.Diagnostics, Severity.Warning);
            return 1;
        }

        var o = parsed.Unwrap();
        var unsupported = RejectUnimplementedFlags(o);
        if (unsupported.HasErrors)
        {
            Print(stderr, unsupported, Severity.Warning);
            return 1;
        }

        var all = new DiagnosticBag(); // every diagnostic of the run, written into symbols.json

        // --- Stage 1: ingest -------------------------------------------------------------------
        var ingest = Ingest(o);
        all.AddRange(ingest.Diagnostics);
        if (!ingest.Ok)
        {
            Print(stderr, all, Severity.Warning);
            return 2;
        }

        var inputs = ingest.Unwrap();

        // --- Stage 2: metadata -----------------------------------------------------------------
        var schemasDir = CliSupport.FindSchemasDirectory();
        if (schemasDir is null)
        {
            stderr.WriteLine("error: could not locate a 'schemas' directory above the il2zig executable; run il2zig from within the repo.");
            return 2;
        }

        var schemaSet = SchemaSet.LoadDirectory(schemasDir);
        all.AddRange(schemaSet.Diagnostics);
        if (!schemaSet.Ok)
        {
            Print(stderr, all, Severity.Warning);
            return 4;
        }

        byte[] metadataBytes;
        try
        {
            metadataBytes = File.ReadAllBytes(inputs.MetadataPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            stderr.WriteLine($"error: could not read '{inputs.MetadataPath}': {ex.Message}");
            return 2;
        }

        var metadataResult = MetadataReader.Read(metadataBytes, schemaSet.Unwrap());
        all.AddRange(metadataResult.Diagnostics);
        if (!metadataResult.Ok)
        {
            Print(stderr, all, Severity.Warning);
            return 4;
        }

        var metadata = metadataResult.Unwrap();

        // --- Stage 2/3: binary + resolve, then stage 4: model ----------------------------------
        var peResult = PeImage.Load(inputs.BinaryPath);
        all.AddRange(peResult.Diagnostics);
        if (!peResult.Ok)
        {
            Print(stderr, all, Severity.Warning);
            return 2;
        }

        SymbolModel built;
        ResolvedSummary registration;
        using (var image = peResult.Unwrap())
        {
            var resolveResult = ImageResolver.Resolve(metadata, image, new ResolveOptions(MapFieldOffsetMode(o.FieldOffsetMode)));
            all.AddRange(resolveResult.Diagnostics);
            if (!resolveResult.Ok)
            {
                Print(stderr, all, Severity.Warning);
                return 5;
            }

            var resolved = resolveResult.Unwrap();
            registration = new ResolvedSummary(
                resolved.DiscoveryStrategy, resolved.DiscoveryConfidence, resolved.FieldOffsetMode,
                resolved.CodeRegistrationVa, resolved.MetadataRegistrationVa);

            var provenance = new Provenance(
                ToolVersion: ToolVersion(),
                BinarySha256: inputs.BinarySha256,
                BinaryFileName: Path.GetFileName(inputs.BinaryPath),
                ImageBase: image.ImageBase,
                MetadataSha256: inputs.MetadataSha256,
                MetadataVersion: metadata.Version.ToString(),
                SchemaId: "v" + metadata.Schema.Meta.Version,
                DiscoveryStrategy: resolved.DiscoveryStrategy,
                Confidence: resolved.DiscoveryConfidence,
                GeneratedAtUtc: DateTimeOffset.UtcNow,
                CommandLine: commandLine);

            built = SymbolModelBuilder.Build(resolved, provenance);
        }

        all.AddRange(built.Diagnostics);
        var named = NamingPass.Run(built, o.ToNamingOptions(), all);
        var select = o.ToSelectOptions();
        var model = FilterPass.Run(named.Model, select) with { Diagnostics = [.. all] };

        if (all.HasErrors)
        {
            // Nothing in stages 4's builder/naming/filter raises an Error today; if one ever does,
            // the output would be wrong, so nothing is written (doc 03 §4.1).
            Print(stderr, all, Severity.Warning);
            return all.ExitCode;
        }

        // --- Stage 5: symbols.json, atomically -------------------------------------------------
        var writeBag = new DiagnosticBag();
        var length = AtomicFile.Write(o.Out!, stream => SymbolsJson.Write(model, stream), writeBag);
        if (length is null)
        {
            Print(stderr, all, Severity.Warning);
            Print(stderr, writeBag, Severity.Warning);
            return 6;
        }

        Print(stderr, all, Severity.Warning);
        PrintSummary(stdout, inputs, registration, model, select, Path.GetFullPath(o.Out!), length.Value, all, clock.Elapsed);
        return all.HasDegraded ? 3 : 0;
    }

    /// <summary>Doc 10 §2 lists these for <c>symbols</c>, but nothing downstream implements them
    /// yet: <c>--decrypt</c> (doc 03 §5.2 has no profiles), <c>--force-version</c> (M-6;
    /// <c>MetadataReader</c> ignores <c>ReadOptions</c>), <c>--code-registration</c>/
    /// <c>--metadata-registration</c> (doc 05 §5.3's strategy C). Ignoring one would write output the
    /// user did not ask for, so each is refused. <c>--allow-low-confidence</c> is accepted: discovery
    /// either validates a candidate (Certain/High) or fails, so there is no low-confidence result
    /// for it to let through yet, and accepting it changes nothing.</summary>
    private static DiagnosticBag RejectUnimplementedFlags(GenerateOptions o)
    {
        var bag = new DiagnosticBag();
        void Refuse(string flag, string why) => bag.Add(
            Severity.Error,
            CliDiagnosticCodes.NotImplemented,
            $"'{flag}' is not implemented yet: {why}.",
            suggestion: $"drop {flag}; see docs/12-roadmap.md for the milestone that lands it.");

        if (o.Decrypt is not null)
        {
            Refuse("--decrypt", "no metadata pre-processing profiles exist (doc 03 §5.2)");
        }

        if (o.ForceVersion is not null)
        {
            Refuse("--force-version", "schema selection is by exact metadata version only (doc 04 §5, M-6)");
        }

        if (o.CodeRegistration is not null)
        {
            Refuse("--code-registration", "user-asserted registration addresses are not wired into discovery (doc 05 §5.3)");
        }

        if (o.MetadataRegistration is not null)
        {
            Refuse("--metadata-registration", "user-asserted registration addresses are not wired into discovery (doc 05 §5.3)");
        }

        return bag;
    }

    /// <summary>
    /// Stage 1. <c>--binary</c> and <c>--metadata</c> together are used as given (with or without
    /// <c>--game</c>). <c>--game</c> alone scans the directory (doc 05 §2). <c>--game</c> with one
    /// of them overrides just that one: <c>--metadata</c> pairs with the directory's
    /// <c>GameAssembly.dll</c>; <c>--binary</c> pairs with the metadata the scan finds.
    /// </summary>
    private static Result<Inputs> Ingest(GenerateOptions o)
    {
        if (o.Binary is not null && o.Metadata is not null)
        {
            return InputDiscovery.FromExplicitPaths(o.Binary, o.Metadata);
        }

        var game = o.Game!; // ArgParser guarantees --game when either explicit input is missing
        if (o.Metadata is not null)
        {
            return InputDiscovery.FromExplicitPaths(Path.Combine(game, "GameAssembly.dll"), o.Metadata);
        }

        var scanned = InputDiscovery.FromGameDirectory(game);
        return o.Binary is not null && scanned.Ok
            ? InputDiscovery.FromExplicitPaths(o.Binary, scanned.Unwrap().MetadataPath)
            : scanned;
    }

    private static ResolveFieldOffsetMode? MapFieldOffsetMode(Core.Config.FieldOffsetMode? mode) => mode switch
    {
        null => null,
        Core.Config.FieldOffsetMode.Pointers => ResolveFieldOffsetMode.Pointers,
        Core.Config.FieldOffsetMode.Values => ResolveFieldOffsetMode.Values,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null),
    };

    /// <summary>The CLI assembly's informational version: the project version plus, when the SDK
    /// can see the git repo, <c>+&lt;commit sha&gt;</c>.</summary>
    public static string ToolVersion() =>
        typeof(SymbolsCommand).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(SymbolsCommand).Assembly.GetName().Version?.ToString()
        ?? "unknown";

    /// <summary><c>il2zig symbols</c> plus the arguments, each quoted when it contains a space, a
    /// quote, or is empty, so the recorded command line can be pasted back into a shell.</summary>
    public static string FormatCommandLine(IReadOnlyList<string> args)
    {
        var sb = new StringBuilder("il2zig symbols");
        foreach (var a in args)
        {
            sb.Append(' ');
            sb.Append(a.Length == 0 || a.Any(c => char.IsWhiteSpace(c) || c == '"')
                ? "\"" + a.Replace("\"", "\\\"", StringComparison.Ordinal) + "\""
                : a);
        }

        return sb.ToString();
    }

    private static void Print(TextWriter writer, IEnumerable<Diagnostic> diagnostics, Severity minimum)
    {
        foreach (var d in diagnostics)
        {
            if (d.Severity >= minimum)
            {
                CliSupport.WriteDiagnostic(writer, d);
            }
        }
    }

    private sealed record ResolvedSummary(
        string Strategy, Core.Binary.Discovery.Confidence Confidence, ResolveFieldOffsetMode FieldOffsets,
        ulong CodeRegistrationVa, ulong MetadataRegistrationVa);

    private static void PrintSummary(
        TextWriter w, Inputs inputs, ResolvedSummary reg, SymbolModel model, SelectOptions select,
        string outPath, long outBytes, DiagnosticBag all, TimeSpan elapsed)
    {
        var p = model.Provenance;
        w.WriteLine("INPUTS");
        w.WriteLine($"  binary    {Path.GetFileName(inputs.BinaryPath),-24} {CliSupport.FormatBytes(inputs.BinarySizeBytes),10}  imageBase 0x{p.ImageBase:X}  sha256 {inputs.BinarySha256}");
        w.WriteLine($"  metadata  {Path.GetFileName(inputs.MetadataPath),-24} {CliSupport.FormatBytes(inputs.MetadataSizeBytes),10}  version {p.MetadataVersion}  schema {p.SchemaId}  sha256 {inputs.MetadataSha256}");
        w.WriteLine();

        w.WriteLine("REGISTRATION");
        w.WriteLine($"  strategy {reg.Strategy}  confidence {reg.Confidence.ToString().ToUpperInvariant()}  fieldOffsets {(reg.FieldOffsets == ResolveFieldOffsetMode.Pointers ? "pointers" : "values")}");
        w.WriteLine($"  codeRegistration 0x{reg.CodeRegistrationVa:X}  metadataRegistration 0x{reg.MetadataRegistrationVa:X}");
        w.WriteLine();

        var withRva = model.Methods.Count(m => m.Rva is not null);
        w.WriteLine("MODEL");
        w.WriteLine($"  images {N(model.Images.Length)}  types {N(model.Types.Length)}  methods {N(model.Methods.Length)} ({N(withRva)} with code)  fields {N(model.Fields.Length)}");
        w.WriteLine($"  layout    exact {N(model.Types.Count(t => t.Layout == LayoutStatus.Exact))}"
            + $"  approximate {N(model.Types.Count(t => t.Layout == LayoutStatus.Approximate))}"
            + $"  unknown {N(model.Types.Count(t => t.Layout == LayoutStatus.Unknown))}"
            + $"   fields with an offset {N(model.Fields.Count(f => f.Offset is not null))}");
        var full = model.Types.Count(t => t.Emit == Emission.Full);
        var layoutOnly = model.Types.Count(t => t.Emit == Emission.LayoutOnly);
        var none = model.Types.Length - full - layoutOnly;
        var images = select.ImageGlobs is { } globs ? $"images {string.Join(",", globs)}" : "images from preset";
        w.WriteLine($"  emit      full {N(full)}  layout-only {N(layoutOnly)}  none {N(none)}"
            + $"   (preset {Kebab(select.Preset)}, {images}, depth {Kebab(select.Depth)}, {select.Exclude.Length} exclude pattern(s))");
        w.WriteLine();

        w.WriteLine("OUTPUT");
        w.WriteLine($"  {outPath}  {CliSupport.FormatBytes(outBytes)} ({N(outBytes)} bytes)");
        w.WriteLine();

        int Count(Severity s) => all.Count(d => d.Severity == s);
        w.WriteLine($"DIAGNOSTICS  {Count(Severity.Error)} error, {Count(Severity.Degraded)} degraded, {Count(Severity.Warning)} warning, "
            + $"{Count(Severity.Info)} info (info is not printed; all are in the JSON's diagnostics)");
        w.WriteLine($"done in {elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture)} s");
    }

    private static string N(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

    private static string Kebab<T>(T value) where T : struct, Enum
        => string.Concat(value.ToString().Select((c, i) => i > 0 && char.IsUpper(c) ? "-" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));
}
