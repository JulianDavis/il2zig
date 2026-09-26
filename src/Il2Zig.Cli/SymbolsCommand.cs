using System.Globalization;
using Il2Zig.Core.Config;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Emit;
using Il2Zig.Core.Emit.Json;
using Il2Zig.Core.Ingest;
using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Select;
using ResolveFieldOffsetMode = Il2Zig.Core.Resolve.FieldOffsetMode;

namespace Il2Zig.Cli;

/// <summary>
/// <c>il2zig symbols [inputs] [filters] -o &lt;file.json&gt;</c> (doc 10 §1): runs <see cref="Pipeline"/>
/// (ingest → metadata → resolve → <c>SymbolModelBuilder</c> → <c>NamingPass</c> → <c>FilterPass</c>),
/// then writes <c>symbols.json</c> atomically.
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
    /// <summary>The CLI assembly's informational version (kept as a thin public wrapper over
    /// <see cref="Pipeline.ToolVersion"/> for existing callers/tests).</summary>
    public static string ToolVersion() => Pipeline.ToolVersion();

    /// <summary><c>il2zig symbols</c> plus the arguments, quoted (doc 10 §6). Thin public wrapper
    /// over <see cref="Pipeline.FormatCommandLine"/> for existing callers/tests.</summary>
    public static string FormatCommandLine(IReadOnlyList<string> args) => Pipeline.FormatCommandLine("symbols", args);

    public static int Run(IReadOnlyList<string> args, TextWriter stdout, TextWriter stderr)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var commandLine = FormatCommandLine(args);

        var parsed = ArgParser.Parse(args, ArgCommand.Symbols);
        if (!parsed.Ok)
        {
            Pipeline.Print(stderr, parsed.Diagnostics);
            return 1;
        }

        var o = parsed.Unwrap();
        var unsupported = Pipeline.RejectUnimplementedFlags(o, isGenerate: false);
        if (unsupported.HasErrors)
        {
            Pipeline.Print(stderr, unsupported);
            return 1;
        }

        var (built, all, exitCode) = Pipeline.Run(o, commandLine, DateTimeOffset.UtcNow, stderr);
        if (built is null)
        {
            return exitCode;
        }

        var (model, inputs, registration, _) = built;

        // --- Stage 5: symbols.json, atomically -------------------------------------------------
        var writeBag = new DiagnosticBag();
        var length = AtomicFile.Write(o.Out!, stream => SymbolsJson.Write(model, stream), writeBag);
        if (length is null)
        {
            Pipeline.Print(stderr, all);
            Pipeline.Print(stderr, writeBag);
            return 6;
        }

        Pipeline.Print(stderr, all);
        PrintSummary(stdout, inputs, registration, model, o.ToSelectOptions(), Path.GetFullPath(o.Out!), length.Value, all, clock.Elapsed);
        return all.HasDegraded ? 3 : 0;
    }

    private static void PrintSummary(
        TextWriter w, Inputs inputs, Pipeline.ResolvedSummary reg, SymbolModel model, SelectOptions select,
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
