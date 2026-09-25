using System.Collections.Immutable;
using System.Diagnostics;
using Il2Zig.Core.Binary;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Emit.Project;
using Il2Zig.Core.Emit.Zig;
using Il2Zig.Core.Metadata;
using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Build;
using Il2Zig.Core.Model.Naming;
using Il2Zig.Core.Model.Select;
using Il2Zig.Core.Resolve;
using Il2Zig.Core.Schema;

namespace Il2Zig.Tests.Integration;

/// <summary>
/// M4 track B's real-game gate (task brief's acceptance section): build Ethyrial: Echoes of Yore's
/// real model the way <c>SymbolsCommand</c> does (ingest → metadata → resolve → build → naming →
/// filter, <c>--preset game</c>), emit members (<see cref="MethodEmitter"/>, <see cref="KlassOfEmitter"/>)
/// for a sample of real <see cref="Emission.Full"/> types into a hand-written stand-in for the type
/// track's containers (doc 07 §4: <c>ReferenceStruct</c>/<c>ValueStruct</c>/<c>Enum</c>/<c>Opaque</c>),
/// <c>zig fmt --check</c>, <c>zig build</c> with zero warnings, and a force-analysis pass over every
/// emitted <c>M</c> entry and wrapper signature.
/// </summary>
/// <remarks>
/// <para><b>Why a sample, not all ~8,334 <c>game</c>-preset types.</b> Emitting and force-analysing
/// every type would multiply this test's already multi-second <c>zig build</c> cost by roughly 30x
/// for marginal additional coverage of <i>this track's</i> code (the member emitter's logic does not
/// change per type; what varies is the input data, which the unit tests already sample broadly by
/// construction). <see cref="SampleSize"/> real types, chosen deterministically by stable id across
/// the whole filtered set (not the first N declared, which would cluster in one image), gives real
/// coverage of every method kind, every <c>NoCode</c> reason and cross-type references while keeping
/// the gate fast enough to run routinely. The numbers this test prints (methods emitted, NoCode by
/// reason, RequiresRealMethodInfo count, skipped-unrepresentable and its top reasons, emit/analysis
/// time) are the task brief's requested report, computed over this same sample.</para>
/// <para><b>Referential closure.</b> Every type in the model that is <i>not</i> in the sample is
/// force-set to <see cref="Emission.None"/> before building <see cref="EmitContext"/>, so a method
/// signature referencing an unsampled type degrades to <c>?*anyopaque</c> (doc 07 §4.5) exactly as it
/// would with a smaller real <c>--select</c>, rather than emitting a reference to a file this test
/// never writes.</para>
/// <para><b>Force analysis.</b> Zig analyses container-level declarations lazily (doc 07 §2's whole
/// premise), so a broken <c>M</c> entry or wrapper signature that nothing references would compile
/// "clean" without ever being checked. <c>ForceAnalysis.zig</c> (written by this test) walks every
/// <c>pub const</c>/<c>pub fn</c> declaration of every sampled type reachable from <c>app.zig</c>,
/// recursively into <c>M</c> and each <c>M</c> entry's own sub-declarations, referencing each one so
/// its <i>signature</i> is resolved (<c>@TypeOf(@field(T, name))</c> — this repo's Zig-laziness
/// finding is that you cannot take the address of a <c>pub inline fn</c> to force it, but
/// <c>@TypeOf</c> resolving its parameter/return types is exactly what doc 07 §5's "wrong is worse
/// than missing" needs checked). This is a comptime block inside a <c>test</c> declaration (doc 07
/// §7's own convention for <c>verify.zig</c>: tests are analysed only on request, keeping a plain
/// <c>zig build</c> fast), run via <c>zig test</c> directly. <b>Track A note:</b> this exact
/// recursive-@TypeOf mechanism is what <c>verify.zig</c>'s own force-analysis step should replicate
/// (and extend to <c>Fields</c>/<c>Statics</c>) for the type track's declarations.</para>
/// </remarks>
public class EmitterMembersGateTests
{
    private const int SampleSize = 300;

    private static void SkipIfEnvironmentMissing()
    {
        Skip.IfNot(IntegrationTestEnvironment.PinnedZigPath is not null,
            "pinned Zig 0.16.0 not found (checked $env:IL2ZIG_ZIG and C:\\zig-x86_64-windows-0.16.0\\zig.exe)");
        Skip.IfNot(IntegrationTestEnvironment.ZhookDirectory is not null,
            "zhook checkout not found (checked $env:IL2ZIG_ZHOOK and C:\\Users\\Julian\\git\\zhook)");
        Skip.IfNot(File.Exists(MetadataPath) && File.Exists(BinaryPath),
            $"Ethyrial: Echoes of Yore not found ('{MetadataPath}' / '{BinaryPath}') — not installed on this machine.");
    }

    private static string MetadataPath =>
        @"C:\SteamLibrary\steamapps\common\Ethyrial Echoes of Yore\Ethyrial_Data\il2cpp_data\Metadata\global-metadata.dat";

    private static string BinaryPath => @"C:\SteamLibrary\steamapps\common\Ethyrial Echoes of Yore\GameAssembly.dll";

    private static string SchemasDirectory
    {
        get
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "schemas");
                if (Directory.Exists(candidate))
                {
                    return candidate;
                }
            }

            throw new InvalidOperationException("could not find a 'schemas' directory above " + AppContext.BaseDirectory);
        }
    }

    /// <summary>Ingest → metadata → resolve → build → naming → filter (<c>--preset game</c>),
    /// mirroring <c>Il2Zig.Cli.SymbolsCommand.Run</c>'s stages 1-4 directly (not a shared library
    /// function — that pipeline is a CLI-command concern, not something the model layer exposes as a
    /// single call).</summary>
    private static SymbolModel BuildRealFilteredModel()
    {
        var schemas = SchemaSet.LoadDirectory(SchemasDirectory).Unwrap();
        var metadata = MetadataReader.Read(File.ReadAllBytes(MetadataPath), schemas).Unwrap();
        using var image = PeImage.Load(BinaryPath).Unwrap();
        var resolved = ImageResolver.Resolve(metadata, image).Unwrap();

        var provenance = new Provenance(
            "test", "binsha", "GameAssembly.dll", image.ImageBase, "mdsha", "39", "39",
            resolved.DiscoveryStrategy, resolved.DiscoveryConfidence, DateTimeOffset.UnixEpoch, "il2zig test");

        var built = SymbolModelBuilder.Build(resolved, provenance);
        var named = NamingPass.Run(built, NamingOptions.Default, new DiagnosticBag());
        return FilterPass.Run(named.Model, SelectOptions.Game);
    }

    /// <summary>Picks <see cref="SampleSize"/> <see cref="Emission.Full"/> class/struct/enum types,
    /// spread across the whole filtered set by stable id (not the first N declared, which would all
    /// come from one image) — every 1-in-N'th type in id order.</summary>
    private static ImmutableArray<TypeSymbol> Sample(SymbolModel model)
    {
        var candidates = model.Types
            .Where(t => t.Emit == Emission.Full && t.Kind is TypeKind.Class or TypeKind.Struct or TypeKind.Enum or TypeKind.Interface)
            .OrderBy(t => t.Id.Value, StringComparer.Ordinal)
            .ToImmutableArray();

        if (candidates.Length <= SampleSize)
        {
            return candidates;
        }

        var stride = candidates.Length / SampleSize;
        return [.. Enumerable.Range(0, SampleSize).Select(i => candidates[i * stride])];
    }

    /// <summary>Downgrades every type not in <paramref name="sample"/> to <see cref="Emission.None"/>
    /// so a method signature referencing an unsampled-but-real type degrades to <c>?*anyopaque</c>
    /// (doc 07 §4.5) instead of naming a barrel entry this test never writes.</summary>
    private static SymbolModel Restrict(SymbolModel model, ImmutableArray<TypeSymbol> sample)
    {
        var keep = sample.Select(t => t.Id).ToHashSet();
        return model with
        {
            Types = [.. model.Types.Select(t => keep.Contains(t.Id) ? t : t with { Emit = Emission.None })],
        };
    }

    private static string WriteContainer(TypeSymbol type, EmitContext ctx, EmitLog log)
    {
        var w = new ZigSourceWriter();
        var form = ctx.FormOf(type.Id);
        var flat = EmitContext.Ident(type);

        w.Line("const std = @import(\"std\");");
        w.Line("const il2cpp = @import(\"il2cpp\");");
        w.Line("const _r = @import(\"../app.zig\");");
        w.Line();

        var opener = form switch
        {
            ZigTypeForm.ReferenceStruct => $"pub const {flat} = extern struct {{",
            ZigTypeForm.ValueStruct => $"pub const {flat} = extern struct {{",
            ZigTypeForm.Enum => $"pub const {flat} = enum({ZigTypeExprs.Primitive(type.Enum!.UnderlyingType)}) {{",
            _ => $"pub const {flat} = opaque {{",
        };

        using (w.Block(opener, "};"))
        {
            switch (form)
            {
                case ZigTypeForm.ReferenceStruct:
                    w.Line("klass: *il2cpp.Il2CppClass,");
                    w.Line("monitor: ?*anyopaque,");
                    break;
                case ZigTypeForm.ValueStruct:
                    var size = Math.Max((type.InstanceSize ?? 16) - 16, 0);
                    w.Line($"_data: [{size}]u8 = [_]u8{{0}} ** {size},");
                    break;
                case ZigTypeForm.Enum:
                    w.Line("_,");
                    break;
            }

            w.Line("const Self = @This();");

            var scope = new MemberScope(type, form, ScopeNames);
            MemberEmitter.Emit(scope, w, ctx, log);
        }

        return w.ToString();
    }

    private static IReadOnlySet<string> ScopeNames = EmitContext.ShardFileScopeNames;

    [SkippableFact]
    public void RealEthyrial_SampleOfFullTypes_EmitsFormattedCode_CompilesClean_AndForceAnalyses()
    {
        SkipIfEnvironmentMissing();

        var buildClock = Stopwatch.StartNew();
        var model = BuildRealFilteredModel();
        var sample = Sample(model);
        var restricted = Restrict(model, sample);
        var ctx = new EmitContext(restricted, [], ZigEmitOptions.Default);
        buildClock.Stop();

        ScopeNames = EmitContext.ShardFileScopeNames.Union(sample.Select(EmitContext.Ident)).ToHashSet();

        var log = new EmitLog();
        var emitClock = Stopwatch.StartNew();
        // File name is the type's stable id, not its (possibly @"…"-quoted, possibly containing
        // filesystem-illegal characters like '<'/'>') Zig identifier — matching doc 07's own
        // t0000.zig-style shard naming rather than deriving file names from source identifiers.
        var containers = sample.Select(t => (Type: t, Flat: EmitContext.Ident(t), File: t.Id.Value, Text: WriteContainer(t, ctx, log))).ToImmutableArray();
        emitClock.Stop();

        var projectDir = NewTempDir("il2zig-members-gate");
        try
        {
            var options = new ScaffoldOptions(
                ProjectName: "MembersGate",
                OutputDirectory: projectDir,
                ZhookDirectory: IntegrationTestEnvironment.ZhookDirectory!);
            var scaffold = ProjectScaffoldWriter.Write(options);
            Assert.True(scaffold.Ok, string.Join("; ", scaffold.Diagnostics));

            var genDir = Path.Combine(projectDir, "gen");
            var typesDir = Path.Combine(genDir, "types");
            Directory.CreateDirectory(typesDir);

            foreach (var c in containers)
            {
                WriteZig(Path.Combine(typesDir, c.File + ".zig"), c.Text);
            }

            WriteZig(Path.Combine(genDir, "app.zig"),
                "//! Stand-in barrel for the members-track compile gate.\n" +
                string.Join("\n", containers.Select(c => $"pub const {c.Flat} = @import(\"types/{c.File}.zig\").{c.Flat};")));

            WriteZig(Path.Combine(genDir, "verify.zig"), BuildForceAnalysisTest(containers.Select(c => c.Flat)));

            var zig = IntegrationTestEnvironment.PinnedZigPath!;

            var fmtResult = IntegrationTestEnvironment.Run(zig, ["fmt", "--check", "gen"], projectDir);
            Assert.True(fmtResult.ExitCode == 0, $"zig fmt --check gen found unformatted files:\n{fmtResult.Combined}");

            var buildResult = IntegrationTestEnvironment.Run(zig, ["build"], projectDir);
            Assert.True(buildResult.ExitCode == 0, $"zig build failed:\n{buildResult.Combined}");
            Assert.DoesNotContain("warning", buildResult.Combined, StringComparison.OrdinalIgnoreCase);

            var analysisClock = Stopwatch.StartNew();
            var verifyResult = IntegrationTestEnvironment.Run(zig, ["build", "verify"], projectDir);
            analysisClock.Stop();
            Assert.True(verifyResult.ExitCode == 0, $"zig build verify (force-analysis) failed:\n{verifyResult.Combined}");

            // --- report (task brief's acceptance section) ---------------------------------------
            var methodsPerType = containers.Select(c => c.Type.Methods.Length);
            Console.WriteLine($"Sampled types: {sample.Length:N0} (of {model.Types.Count(t => t.Emit == Emission.Full):N0} Full types in --preset game)");
            Console.WriteLine($"Model build (ingest..filter): {buildClock.ElapsedMilliseconds:N0} ms");
            Console.WriteLine($"Member emit: {emitClock.ElapsedMilliseconds:N0} ms");
            Console.WriteLine($"zig build verify (force analysis): {analysisClock.ElapsedMilliseconds:N0} ms");
            Console.WriteLine($"NoCode methods: {log.CountOf(Il2Zig.Core.Emit.DiagnosticCodes.MethodNoCodeSummary):N0}");
            Console.WriteLine($"RequiresRealMethodInfo wrappers: {log.CountOf(Il2Zig.Core.Emit.DiagnosticCodes.MethodRequiresRealMethodInfoSummary):N0}");
            Console.WriteLine($"Skipped (unrepresentable signature): {log.CountOf(Il2Zig.Core.Emit.DiagnosticCodes.MethodSignatureUnrepresentable):N0}");

            // Top reasons, derived from the emitted text itself (EmitLog keeps one ordinal-smallest
            // example per code, not a full breakdown) — the task brief asks for "top reasons" for
            // both the skip and the NoCode counts.
            ReportTopReasons("Top 'not emitted' reasons", containers.Select(c => c.Text),
                @"// \S+: not emitted — (.+)");
            ReportTopReasons("Top NoCode reasons", containers.Select(c => c.Text),
                "il2cpp\\.NoCode\\(\"([^\"]+)\"\\)");
        }
        finally
        {
            TryDelete(projectDir);
        }
    }

    private static void ReportTopReasons(string label, IEnumerable<string> texts, string pattern)
    {
        var regex = new System.Text.RegularExpressions.Regex(pattern);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var text in texts)
        {
            foreach (System.Text.RegularExpressions.Match m in regex.Matches(text))
            {
                var key = m.Groups[1].Value;
                counts[key] = counts.GetValueOrDefault(key) + 1;
            }
        }

        Console.WriteLine($"{label}:");
        foreach (var (reason, count) in counts.OrderByDescending(kv => kv.Value).Take(5))
        {
            Console.WriteLine($"  {count,4:N0}  {reason}");
        }
    }

    private static string BuildForceAnalysisTest(IEnumerable<string> typeNames)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("const std = @import(\"std\");\n");
        sb.Append("const app = @import(\"app.zig\");\n\n");
        sb.Append("fn forceAnalyzeContainer(comptime T: type) void {\n");
        sb.Append("    const info = @typeInfo(T);\n");
        sb.Append("    const decls = switch (info) {\n");
        sb.Append("        .@\"struct\" => |s| s.decls,\n");
        sb.Append("        .@\"enum\" => |e| e.decls,\n");
        sb.Append("        .@\"opaque\" => |o| o.decls,\n");
        sb.Append("        else => return,\n");
        sb.Append("    };\n");
        sb.Append("    inline for (decls) |decl| {\n");
        sb.Append("        const val = @field(T, decl.name);\n");
        sb.Append("        const VT = @TypeOf(val);\n");
        sb.Append("        if (VT == type) {\n");
        sb.Append("            if (val != T) forceAnalyzeContainer(val);\n");
        sb.Append("        }\n");
        sb.Append("    }\n");
        sb.Append("}\n\n");
        sb.Append("test \"force-analyze every sampled type's M entries and wrapper signatures\" {\n");
        foreach (var name in typeNames)
        {
            sb.Append($"    forceAnalyzeContainer(app.{name});\n");
        }

        sb.Append("}\n");
        return sb.ToString();
    }

    private static void WriteZig(string path, string content) => File.WriteAllText(path, content.ReplaceLineEndings("\n").TrimEnd('\n') + "\n");

    private static string NewTempDir(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), prefix + "-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch (IOException)
        {
            // best-effort cleanup, same rationale as CompileGateTests.
        }
    }
}
