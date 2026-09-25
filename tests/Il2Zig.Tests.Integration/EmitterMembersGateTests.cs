using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection;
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
/// <para><b>Coverage: every <c>Emission.Full</c> type in <c>--preset game</c>, not a sample.</b> An
/// earlier version of this gate sampled 300 types for speed; senior review (coordinator, M4 track B
/// review of 94d27f6) required the full set instead — a 300-type sample can silently miss the one
/// obfuscated type whose member happens to break a signature or naming rule, and "wrong is worse than
/// missing" (doc 07 §1) means this gate has to actually look at every type it claims to cover. This
/// runs over every <c>Emission.Full</c> class/struct/enum/interface in the filtered model. It is
/// slower than the old sampled version — see the reported "Model build"/"Member emit"/"zig build
/// verify" timings printed by the test for current numbers on this machine — but it is the gate, not
/// a nightly-only variant, precisely so nobody has to remember to also run the slow version.</para>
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

    /// <summary>Every <see cref="Emission.Full"/> class/struct/enum/interface type in the filtered
    /// model, in stable-id order (deterministic; not "first N declared", which would cluster in one
    /// image). Coordinator review (M4 track B, 94d27f6): the gate covers the whole set, not a
    /// sample — see the class doc comment.</summary>
    private static ImmutableArray<TypeSymbol> Sample(SymbolModel model)
        => [.. model.Types
            .Where(t => t.Emit == Emission.Full && t.Kind is TypeKind.Class or TypeKind.Struct or TypeKind.Enum or TypeKind.Interface)
            .OrderBy(t => t.Id.Value, StringComparer.Ordinal)];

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
    public void RealEthyrial_AllFullTypes_EmitFormattedCode_CompileClean_AndForceAnalyze()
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
            var analysisClock = ScaffoldAndCompile("MembersGate", projectDir, containers);

            // --- report (task brief's acceptance section) ---------------------------------------
            Console.WriteLine($"Emitted types: {sample.Length:N0} (all Full types in --preset game)");
            Console.WriteLine($"Model build (ingest..filter): {buildClock.ElapsedMilliseconds:N0} ms");
            Console.WriteLine($"Member emit: {emitClock.ElapsedMilliseconds:N0} ms");
            Console.WriteLine($"zig build verify (force analysis): {analysisClock.TotalMilliseconds:N0} ms");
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

    /// <summary>
    /// Coordinator review item 1 (M4 track B review of 94d27f6): the exact shadowing hazard —
    /// <c>klassOf()</c>'s emitted locals must never be assigned to a C# member's emitted name, or a
    /// same-named member breaks the build for that one type. This builds a small, real (naming-pass
    /// driven, not hand-set) model for a nested type whose members are named <c>k</c>, <c>outer</c>,
    /// <c>n1</c> and (adversarially) <c>__il2zig_k</c> — exactly the vocabulary <see cref="KlassOfEmitter"/>
    /// itself uses for a two-level-nested type's walk locals — and proves the emitted project
    /// actually <c>zig build</c>s.
    /// </summary>
    [SkippableFact]
    public void ShadowingHazard_MembersNamedLikeGeneratedLocals_CompileClean()
    {
        Skip.IfNot(IntegrationTestEnvironment.PinnedZigPath is not null,
            "pinned Zig 0.16.0 not found (checked $env:IL2ZIG_ZIG and C:\\zig-x86_64-windows-0.16.0\\zig.exe)");
        Skip.IfNot(IntegrationTestEnvironment.ZhookDirectory is not null,
            "zhook checkout not found (checked $env:IL2ZIG_ZHOOK and C:\\Users\\Julian\\git\\zhook)");

        var model = ShadowingHazardModel.Build();
        var named = NamingPass.Run(model, NamingOptions.Default, new DiagnosticBag());
        var filtered = named.Model with { Types = [.. named.Model.Types.Select(t => t with { Emit = Emission.Full })] };
        var ctx = new EmitContext(filtered, [], ZigEmitOptions.Default);

        var typesByName = filtered.Types.ToDictionary(t => t.FullName, t => t);
        var outer = typesByName["Game.Outer"];
        var mid = typesByName["Game.Outer+Mid"];
        var inner = typesByName["Game.Outer+Mid+Widget"]; // 2-level nested: exercises n1/k-style walk locals

        ScopeNames = EmitContext.ShardFileScopeNames.Union(new[] { outer, mid, inner }.Select(EmitContext.Ident)).ToHashSet();

        var log = new EmitLog();
        var containers = new[] { outer, mid, inner }
            .Select(t => (Type: t, Flat: EmitContext.Ident(t), File: t.Id.Value, Text: WriteContainer(t, ctx, log)))
            .ToImmutableArray();

        // None of the C# members' emitted names may have landed on the __il2zig-prefixed namespace
        // klassOf()'s own locals use — this is the assertion that actually pins the fix, before we
        // even ask Zig to compile it.
        foreach (var t in new[] { outer, mid, inner })
        {
            foreach (var mid2 in t.Methods)
            {
                var emitName = filtered.Methods.Single(m => m.Id == mid2).EmitName!;
                Assert.False(emitName.StartsWith("__il2zig", StringComparison.Ordinal),
                    $"{t.FullName}: method emitted as '{emitName}' collides with klassOf()'s reserved locals");
            }
        }

        var projectDir = NewTempDir("il2zig-shadowing-hazard");
        try
        {
            ScaffoldAndCompile("ShadowingHazard", projectDir, containers);
        }
        finally
        {
            TryDelete(projectDir);
        }
    }

    /// <summary>Writes a scaffold project, the sample's containers, the barrel and the
    /// force-analysis <c>verify.zig</c>, then runs <c>zig fmt --check</c>, <c>zig build</c> (zero
    /// warnings) and <c>zig build verify</c>. Returns the force-analysis wall-clock time.</summary>
    private static TimeSpan ScaffoldAndCompile(
        string projectName,
        string projectDir,
        IReadOnlyList<(TypeSymbol Type, string Flat, string File, string Text)> containers)
    {
        var options = new ScaffoldOptions(
            ProjectName: projectName,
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

        return analysisClock.Elapsed;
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

/// <summary>
/// A small, hand-built, real (naming-pass-driven) model for
/// <see cref="EmitterMembersGateTests.ShadowingHazard_MembersNamedLikeGeneratedLocals_CompileClean"/>:
/// a two-level-nested type <c>Game.Outer+Mid+Widget</c> whose own methods are named <c>k</c>,
/// <c>outer</c>, <c>n1</c> and <c>__il2zig_k</c> — the exact vocabulary <see cref="KlassOfEmitter"/>
/// uses for a two-level nested-type walk (<c>__il2zig_outer</c>, <c>__il2zig_n1</c>,
/// <c>__il2zig_k</c>). Deliberately separate from <c>Il2Zig.Tests.Unit</c>'s own
/// <c>MembersTestModel</c>/<c>ModelTestBuilders</c> — this repo's convention is that the two test
/// projects don't reference each other (see <c>IntegrationTestEnvironment</c>'s own doc comment).
/// </summary>
internal static class ShadowingHazardModel
{
    public static SymbolModel Build()
    {
        var image = Image("Game.dll");

        var outerId = TypeId("Game.dll", "Game.Outer");
        var midId = TypeId("Game.dll", "Game.Outer+Mid");
        var widgetId = TypeId("Game.dll", "Game.Outer+Mid+Widget");

        var mK = Method(widgetId, "k", VoidT, []);
        var mOuter = Method(widgetId, "outer", VoidT, []);
        var mN1 = Method(widgetId, "n1", VoidT, []);
        var mReserved = Method(widgetId, "__il2zig_k", VoidT, [Param("v", Int32T)]);

        var outer = Type(image.Id, outerId, "Game", "Outer", "Game.Outer", declaringType: null, nestedTypes: [midId]);
        var mid = Type(image.Id, midId, "Game", "Mid", "Game.Outer+Mid", declaringType: outerId, nestedTypes: [widgetId]);
        var widget = Type(image.Id, widgetId, "Game", "Widget", "Game.Outer+Mid+Widget", declaringType: midId)
            with
            { Methods = [mK.Id, mOuter.Id, mN1.Id, mReserved.Id] };

        image = image with { Types = [outerId, midId, widgetId] };

        var provenance = new Provenance(
            "test", "0000000000000000000000000000000000000000000000000000000000000", "GameAssembly.dll",
            0x180000000, "1111111111111111111111111111111111111111111111111111111111111", "39", "39",
            "test", Il2Zig.Core.Binary.Discovery.Confidence.High, DateTimeOffset.UnixEpoch, "il2zig test");

        return new SymbolModel(
            provenance, [image], [outer, mid, widget], [mK, mOuter, mN1, mReserved], [], [], []);
    }

    private static readonly TypeRef VoidT = new TypeRef.Primitive(PrimitiveKind.Void);
    private static readonly TypeRef Int32T = new TypeRef.Primitive(PrimitiveKind.I32);

    private static TypeId TypeId(string image, string fullName) => new(Hash("T|" + image + "|" + fullName));

    private static ImageId ImageId(string name) => new(Hash("I|" + name));

    private static MethodId MethodId(TypeId declaringType, string name) => new(Hash("M|" + declaringType.Value + "|" + name));

    private static ImageSymbol Image(string name) => new(ImageId(name), name, Path.GetFileNameWithoutExtension(name), [], 1);

    private static TypeSymbol Type(
        ImageId image, TypeId id, string ns, string name, string fullName,
        TypeId? declaringType, ImmutableArray<TypeId> nestedTypes = default)
        => new(
            id, image, ns, name, fullName, null, declaringType, null, [],
            TypeKind.Class, TypeFlags.None, declaringType is null ? TypeAttributes.Public : TypeAttributes.NestedPublic, 24, 0, [],
            [], nestedTypes.IsDefault ? [] : nestedTypes, [], null, 1, LayoutStatus.Exact, Emission.Full);

    private static MethodSymbol Method(TypeId declaringType, string name, TypeRef returnType, ImmutableArray<ParamSymbol> parameters)
        => new(
            MethodId(declaringType, name), declaringType, name, null, returnType, parameters,
            MethodKind.Ordinary, 0x1000, null, false, [], MethodAttributes.Public,
            MethodImplAttributes.Managed, 1, -1);

    private static ParamSymbol Param(string name, TypeRef type) => new(name, type, ParamModifier.None, null);

    private static string Hash(string input)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes)[..16].ToLowerInvariant();
    }
}
