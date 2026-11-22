using System.Reflection;
using System.Text;
using Il2Zig.Core.Binary;
using Il2Zig.Core.Config;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Ingest;
using Il2Zig.Core.Metadata;
using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Build;
using Il2Zig.Core.Model.Naming;
using Il2Zig.Core.Model.Select;
using SymbolsMapEntry = Il2Zig.Core.Model.Naming.SymbolsMapEntry;
using Il2Zig.Core.Resolve;
using Il2Zig.Core.Schema;
using ResolveFieldOffsetMode = Il2Zig.Core.Resolve.FieldOffsetMode;

namespace Il2Zig.Cli;

/// <summary>
/// C-4: the ingest → metadata → resolve → <see cref="SymbolModelBuilder"/> → <see cref="NamingPass"/>
/// → <see cref="FilterPass"/> pipeline shared by <c>symbols</c> and <c>generate</c> (doc 10 §2/§2a).
/// Factored out of <c>SymbolsCommand</c> (M3) rather than duplicated, since the two commands run the
/// exact same stages 1-4 and only diverge at stage 5 (one file vs. a whole project).
/// </summary>
internal static class Pipeline
{
    public sealed record ResolvedSummary(
        string Strategy, Core.Binary.Discovery.Confidence Confidence, ResolveFieldOffsetMode FieldOffsets,
        ulong CodeRegistrationVa, ulong MetadataRegistrationVa);

    public sealed record BuiltModel(
        SymbolModel Model, Inputs Inputs, ResolvedSummary Registration,
        System.Collections.Immutable.ImmutableArray<SymbolsMapEntry> SymbolsMap);

    /// <summary>Runs stages 1-4. On failure, prints diagnostics to <paramref name="stderr"/> itself
    /// (doc 10 §6's format) and returns the exit code doc 10 §5 assigns that stage; the caller
    /// checks <c>Built is null</c> rather than re-deriving the failure. On success, <c>All</c>
    /// (the caller's own accumulator) already holds every diagnostic of the run — the caller adds
    /// its own stage-5 diagnostics to the same bag before deciding the final exit code.</summary>
    public static (BuiltModel? Built, DiagnosticBag All, int ExitCode) Run(
        GenerateOptions o, string commandLine, DateTimeOffset? generatedAtUtc, TextWriter stderr)
    {
        var all = new DiagnosticBag();

        var ingest = Ingest(o);
        all.AddRange(ingest.Diagnostics);
        if (!ingest.Ok)
        {
            Print(stderr, all);
            return (null, all, 2);
        }

        var inputs = ingest.Unwrap();

        var schemasDir = CliSupport.FindSchemasDirectory();
        if (schemasDir is null)
        {
            stderr.WriteLine("error: could not locate a 'schemas' directory above the il2zig executable; run il2zig from within the repo.");
            return (null, all, 2);
        }

        var schemaSet = SchemaSet.LoadDirectory(schemasDir);
        all.AddRange(schemaSet.Diagnostics);
        if (!schemaSet.Ok)
        {
            Print(stderr, all);
            return (null, all, 4);
        }

        byte[] metadataBytes;
        try
        {
            metadataBytes = File.ReadAllBytes(inputs.MetadataPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            stderr.WriteLine($"error: could not read '{inputs.MetadataPath}': {ex.Message}");
            return (null, all, 2);
        }

        var metadataResult = MetadataReader.Read(metadataBytes, schemaSet.Unwrap());
        all.AddRange(metadataResult.Diagnostics);
        if (!metadataResult.Ok)
        {
            Print(stderr, all);
            return (null, all, 4);
        }

        var metadata = metadataResult.Unwrap();

        var peResult = PeImage.Load(inputs.BinaryPath);
        all.AddRange(peResult.Diagnostics);
        if (!peResult.Ok)
        {
            Print(stderr, all);
            return (null, all, 2);
        }

        SymbolModel built;
        ResolvedSummary registration;
        using (var image = peResult.Unwrap())
        {
            var resolveResult = ImageResolver.Resolve(metadata, image, new ResolveOptions(MapFieldOffsetMode(o.FieldOffsetMode)));
            all.AddRange(resolveResult.Diagnostics);
            if (!resolveResult.Ok)
            {
                Print(stderr, all);
                return (null, all, 5);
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
                GeneratedAtUtc: generatedAtUtc,
                CommandLine: commandLine);

            built = SymbolModelBuilder.Build(resolved, provenance);
        }

        all.AddRange(built.Diagnostics);
        var named = NamingPass.Run(built, o.ToNamingOptions(), all);
        var select = o.ToSelectOptions();
        var model = FilterPass.Run(named.Model, select) with { Diagnostics = [.. all] };

        if (all.HasErrors)
        {
            // Nothing in the builder/naming/filter stages raises an Error today; if one ever does,
            // the output would be wrong, so nothing is written (doc 03 §4.1).
            Print(stderr, all);
            return (null, all, all.ExitCode);
        }

        return (new BuiltModel(model, inputs, registration, named.SymbolsMap), all, 0);
    }

    /// <summary>Doc 10 §2/§2a: five flags nothing downstream implements yet, refused rather than
    /// silently ignored (an ignored flag would write output the user did not ask for). <c>--no-hooks</c>
    /// is <c>generate</c>-only (doc 08 §3's note: the runtime library side isn't coordinated with it
    /// yet) and so only checked when <paramref name="isGenerate"/>.</summary>
    public static DiagnosticBag RejectUnimplementedFlags(GenerateOptions o, bool isGenerate)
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

        if (isGenerate && !o.Hooks)
        {
            Refuse("--no-hooks", "the runtime library's hook machinery is not conditional on it yet (doc 08 §3)");
        }

        return bag;
    }

    /// <summary>Doc 10 §2's ingest rule (shared by <c>symbols</c> and <c>generate</c>): <c>--binary</c>
    /// and <c>--metadata</c> together are used as given; <c>--game</c> alone scans the directory; a
    /// mix overrides just the one given explicitly.</summary>
    public static Result<Inputs> Ingest(GenerateOptions o)
    {
        if (o.Binary is not null && o.Metadata is not null)
        {
            return InputDiscovery.FromExplicitPaths(o.Binary, o.Metadata);
        }

        var game = o.Game!; // ArgParser/GenerateCommand guarantees --game when either explicit input is missing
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
        typeof(Pipeline).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(Pipeline).Assembly.GetName().Version?.ToString()
        ?? "unknown";

    /// <summary><c>il2zig &lt;command&gt;</c> plus the arguments, each quoted when it contains a
    /// space, a quote, or is empty, so the recorded command line can be pasted back into a shell.</summary>
    public static string FormatCommandLine(string command, IReadOnlyList<string> args)
    {
        var sb = new StringBuilder("il2zig ").Append(command);
        foreach (var a in args)
        {
            sb.Append(' ');
            sb.Append(a.Length == 0 || a.Any(c => char.IsWhiteSpace(c) || c == '"')
                ? "\"" + a.Replace("\"", "\\\"", StringComparison.Ordinal) + "\""
                : a);
        }

        return sb.ToString();
    }

    public static void Print(TextWriter writer, IEnumerable<Diagnostic> diagnostics, Severity minimum = Severity.Warning)
    {
        foreach (var d in diagnostics)
        {
            if (d.Severity >= minimum)
            {
                CliSupport.WriteDiagnostic(writer, d);
            }
        }
    }
}
