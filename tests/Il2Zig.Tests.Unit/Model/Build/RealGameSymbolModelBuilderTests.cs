using System.Diagnostics;
using Il2Zig.Core.Binary;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Emit.Json;
using Il2Zig.Core.Metadata;
using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Build;
using Il2Zig.Core.Model.Naming;
using Il2Zig.Core.Model.Select;
using Il2Zig.Core.Resolve;
using Il2Zig.Core.Schema;
using Il2Zig.Tests.Unit.Emit.Json;
using Xunit.Abstractions;
using DiagnosticCodes = Il2Zig.Core.Model.DiagnosticCodes;

namespace Il2Zig.Tests.Unit.Model.Build;

/// <summary>Loads Ethyrial and builds its model once for every test in
/// <see cref="RealGameSymbolModelBuilderTests"/> (a build reads ~100 MB and takes seconds). Lazy, so
/// a machine without the game pays nothing and each test still skips on its own.</summary>
public sealed class EthyrialModelFixture : IDisposable
{
    public static readonly string RealBinaryPath = TestPaths.RealEthyrialMetadataPath.Replace(
        @"Ethyrial_Data\il2cpp_data\Metadata\global-metadata.dat", "GameAssembly.dll");

    private readonly Lazy<Loaded> _loaded = new(Load);

    public static bool Available => File.Exists(RealBinaryPath) && File.Exists(TestPaths.RealEthyrialMetadataPath);

    public Loaded Get() => _loaded.Value;

    public void Dispose()
    {
        if (_loaded.IsValueCreated)
        {
            _loaded.Value.Image.Dispose();
        }
    }

    private static Loaded Load()
    {
        var schemas = SchemaSet.LoadDirectory(TestPaths.SchemasDirectory).Unwrap();
        var metadata = MetadataReader.Read(File.ReadAllBytes(TestPaths.RealEthyrialMetadataPath), schemas).Unwrap();
        var image = PeImage.Load(RealBinaryPath).Unwrap();
        var resolved = ImageResolver.Resolve(metadata, image).Unwrap();

        var provenance = new Provenance(
            "test", "binsha", "GameAssembly.dll", image.ImageBase, "mdsha", "39", "39",
            resolved.DiscoveryStrategy, resolved.DiscoveryConfidence, DateTimeOffset.UnixEpoch, "il2zig test");

        var sw = Stopwatch.StartNew();
        var model = SymbolModelBuilder.Build(resolved, provenance);
        sw.Stop();
        return new Loaded(metadata, image, resolved, model, sw.Elapsed);
    }

    public sealed record Loaded(MetadataFile Metadata, PeImage Image, ResolvedImage Resolved, SymbolModel Model, TimeSpan BuildTime);
}

/// <summary>M3 slice A2 acceptance: build Ethyrial's full symbol model, check it is complete and
/// correct, and run the rest of the M3 model pipeline (naming, filtering, symbols.json) over it.</summary>
public class RealGameSymbolModelBuilderTests(EthyrialModelFixture fixture, ITestOutputHelper output)
    : IClassFixture<EthyrialModelFixture>
{
    private static void SkipIfRealGameMissing() =>
        Skip.IfNot(EthyrialModelFixture.Available,
            $"'{EthyrialModelFixture.RealBinaryPath}' / '{TestPaths.RealEthyrialMetadataPath}' not found — Ethyrial: Echoes of Yore is not installed on this machine.");

    [SkippableFact]
    public void Build_RealEthyrial_ModelIsComplete_NoErrors_IdsDistinct()
    {
        SkipIfRealGameMissing();
        var (metadata, _, _, model, buildTime) = fixture.Get();

        output.WriteLine($"SymbolModelBuilder.Build: {buildTime.TotalMilliseconds:F0} ms");
        output.WriteLine($"Images {model.Images.Length:N0}, Types {model.Types.Length:N0}, Methods {model.Methods.Length:N0}, "
            + $"Fields {model.Fields.Length:N0}, Parameters {model.Methods.Sum(m => m.Parameters.Length):N0}");
        foreach (var g in model.Methods.GroupBy(m => m.Kind).OrderByDescending(g => g.Count()))
        {
            output.WriteLine($"  MethodKind {g.Key,-18} {g.Count(),8:N0}");
        }

        foreach (var g in model.Types.GroupBy(t => t.Kind).OrderByDescending(g => g.Count()))
        {
            output.WriteLine($"  TypeKind {g.Key,-10} {g.Count(),8:N0}");
        }

        var withRva = model.Methods.Count(m => m.Rva is not null);
        var requiresReal = model.Methods.Count(m => m.RequiresRealMethodInfo);
        output.WriteLine($"Methods with Rva: {withRva:N0}; RequiresRealMethodInfo: {requiresReal:N0} / {model.Methods.Length:N0}");
        foreach (var d in model.Diagnostics)
        {
            output.WriteLine($"  diagnostic: {d}");
        }

        Assert.DoesNotContain(model.Diagnostics, d => d.Severity == Severity.Error);

        // No opaque references and no ids that needed 12 bytes or declaration-order suffixes.
        var opaqueCount = model.Types.SelectMany(t => t.Interfaces).Count(r => r is TypeRef.Opaque)
            + model.Types.Count(t => t.BaseType is TypeRef.Opaque)
            + model.Fields.Count(f => f.Type is TypeRef.Opaque)
            + model.Methods.Count(m => m.ReturnType is TypeRef.Opaque)
            + model.Methods.SelectMany(m => m.Parameters).Count(p => p.Type is TypeRef.Opaque);
        Assert.Equal(0, opaqueCount);
        Assert.DoesNotContain(model.Diagnostics, d => d.Code == DiagnosticCodes.StableIdCollision);
        Assert.DoesNotContain(model.Diagnostics, d => d.Code == DiagnosticCodes.DuplicateStableIdInput);
        Assert.DoesNotContain(model.Diagnostics, d => d.Code == DiagnosticCodes.MethodVaOutsideImage);

        // Complete (doc 06: the model contains every symbol): every type definition, and, per type,
        // exactly the metadata's own method/field range in order — checked by token and name, not
        // just by count, so a symbol replaced by a duplicate of its neighbour cannot pass.
        Assert.Equal(metadata.TypeDefinitions.Length, model.Types.Length);
        Assert.Equal(metadata.Methods.Length, model.Methods.Length);
        Assert.Equal(metadata.Fields.Length, model.Fields.Length);
        var methodsById = model.Methods.ToDictionary(m => m.Id);
        var fieldsById = model.Fields.ToDictionary(f => f.Id);
        var covered = new bool[metadata.Methods.Length];
        for (var i = 0; i < metadata.TypeDefinitions.Length; i++)
        {
            var t = metadata.TypeDefinitions[i];
            var ts = model.Types[i];
            Assert.Equal(t.Token, ts.Token);
            Assert.Equal(t.MethodCount, ts.Methods.Length);
            Assert.Equal(t.FieldCount, ts.Fields.Length);
            for (var j = 0; j < t.MethodCount; j++)
            {
                var row = metadata.Methods[t.MethodStart + j];
                var m = methodsById[ts.Methods[j]];
                Assert.True(row.Token == m.Token && metadata.GetString(row.NameIndex) == m.Name && m.DeclaringType == ts.Id,
                    $"type {i} ({ts.FullName}) method {j}: model has {m.Name} 0x{m.Token:X}, metadata has {metadata.GetString(row.NameIndex)} 0x{row.Token:X}");
                covered[t.MethodStart + j] = true;
            }

            for (var j = 0; j < t.FieldCount; j++)
            {
                var row = metadata.Fields[t.FieldStart + j];
                var f = fieldsById[ts.Fields[j]];
                Assert.True(row.Token == f.Token && metadata.GetString(row.NameIndex) == f.Name && f.DeclaringType == ts.Id,
                    $"type {i} ({ts.FullName}) field {j}: model has {f.Name}, metadata has {metadata.GetString(row.NameIndex)}");
            }
        }

        Assert.All(covered, Assert.True);

        // Every id distinct within its kind, checked on the finished model rather than trusting the
        // builder's own reports.
        Assert.Equal(model.Types.Length, model.Types.Select(t => t.Id).Distinct().Count());
        Assert.Equal(model.Methods.Length, model.Methods.Select(m => m.Id).Distinct().Count());
        Assert.Equal(model.Fields.Length, model.Fields.Select(f => f.Id).Distinct().Count());
        Assert.Equal(model.Images.Length, model.Images.Select(i => i.Id).Distinct().Count());

        // Enums come from the bitfield, carry their underlying type, and have System.Enum as base
        // (their parentIndex is the underlying type — see SymbolModelBuilder.ClassifyTypeKind).
        var systemEnum = model.Types.Single(t => t.FullName == "System.Enum"
            && model.Images.Single(i => i.Id == t.Image).Name == "mscorlib.dll");
        var enums = model.Types.Where(t => t.Kind == TypeKind.Enum).ToArray();
        Assert.NotEmpty(enums);
        Assert.All(enums, e => Assert.NotNull(e.Enum));
        Assert.All(enums, e => Assert.Equal(new TypeRef.Definition(systemEnum.Id), e.BaseType));
        Assert.All(model.Types.Where(t => t.Kind != TypeKind.Enum), t => Assert.Null(t.Enum));
        var dayOfWeek = model.Types.Single(t => t.FullName == "System.DayOfWeek");
        Assert.Equal(TypeKind.Enum, dayOfWeek.Kind);
        Assert.Equal(PrimitiveKind.I32, dayOfWeek.Enum!.UnderlyingType);

        // The generic-arity pairs that used to share an id (see StableIdInputs.Method).
        var createVc = model.Methods.Where(m => m.Name == "CreateVirtualizationController"
            && model.Types.First(t => t.Id == m.DeclaringType).FullName == "UnityEngine.UIElements.BaseVerticalCollectionView").ToArray();
        Assert.Equal(2, createVc.Length);
        int[] arities = [0, 1];
        Assert.Equal(arities, createVc.Select(m => m.GenericParameters.Length).Order());
    }

    [SkippableFact]
    public void Build_RealEthyrial_RvasMatchKnownGoodDump()
    {
        SkipIfRealGameMissing();
        var (metadata, image, _, model, _) = fixture.Get();

        // Doc 12's M2 gate data (Il2CppInspectorRedux 2026.2, 335c379), now checked on the model's
        // own MethodSymbol.Rva rather than on ResolvedImage's VAs. Rows are joined by method index
        // to the metadata row, then to the model symbol by (declaring type, token).
        var rows = KnownGoodDump.Read(TestPaths.RealEthyrialMethodRvasPath);
        Assert.Equal(100, rows.Count);
        Assert.True(image.ImageBase > uint.MaxValue, "Ethyrial's image base should be 0x180000000 — above 4 GiB");

        var methodByTypeAndToken = model.Methods.ToDictionary(m => (m.DeclaringType, m.Token));
        foreach (var row in rows)
        {
            var md = metadata.Methods[row.MethodIndex];
            var typeId = model.Types[md.DeclaringType].Id;
            var m = methodByTypeAndToken[(typeId, md.Token)];
            Assert.Equal(row.MethodName, m.Name);
            Assert.Equal(row.TypeName, model.Types[md.DeclaringType].Name);
            Assert.True(m.Rva == row.Rva,
                $"methods[{row.MethodIndex}] {row.TypeName}.{row.MethodName}: MethodSymbol.Rva = 0x{m.Rva:X}, known-good RVA = 0x{row.Rva:X}");
        }

        output.WriteLine($"MethodSymbol.Rva: {rows.Count}/{rows.Count} rows match Il2CppInspectorRedux");
    }

    [SkippableFact]
    public void Pipeline_RealEthyrial_NamingFilteringAndSymbolsJson_RunEndToEnd()
    {
        SkipIfRealGameMissing();
        var model = fixture.Get().Model;

        var sw = Stopwatch.StartNew();
        var bag = new DiagnosticBag();
        var named = NamingPass.Run(model, NamingOptions.Default, bag);
        output.WriteLine($"NamingPass: {sw.ElapsedMilliseconds} ms, {named.SymbolsMap.Length:N0} symbols.map entries");
        foreach (var d in bag)
        {
            output.WriteLine($"  {d}");
        }

        Assert.DoesNotContain(bag, d => d.Severity is Severity.Error or Severity.Degraded);
        Assert.All(named.Model.Types, t => Assert.False(string.IsNullOrEmpty(t.FlatName)));
        Assert.All(named.Model.Methods, m => Assert.False(string.IsNullOrEmpty(m.EmitName)));
        Assert.All(named.Model.Fields, f => Assert.False(string.IsNullOrEmpty(f.EmitName)));
        Assert.Equal(named.Model.Types.Length, named.Model.Types.Select(t => t.FlatName).Distinct(StringComparer.Ordinal).Count());

        var counts = new Dictionary<SelectPreset, (int Full, int LayoutOnly)>();
        foreach (var preset in new[] { SelectPreset.Game, SelectPreset.Minimal, SelectPreset.All })
        {
            sw.Restart();
            var filtered = FilterPass.Run(named.Model, SelectOptions.ForPreset(preset));
            var full = filtered.Types.Count(t => t.Emit == Emission.Full);
            var layoutOnly = filtered.Types.Count(t => t.Emit == Emission.LayoutOnly);
            counts[preset] = (full, layoutOnly);
            output.WriteLine($"FilterPass --preset {preset}: {sw.ElapsedMilliseconds} ms, Full {full:N0}, LayoutOnly {layoutOnly:N0}, "
                + $"None {filtered.Types.Length - full - layoutOnly:N0}");
            Assert.Equal(model.Types.Length, filtered.Types.Length); // filtering never deletes
        }

        Assert.Equal(model.Types.Length, counts[SelectPreset.All].Full);
        Assert.True(counts[SelectPreset.Minimal].Full < counts[SelectPreset.Game].Full);

        // symbols.json round-trips the real model losslessly.
        sw.Restart();
        var json = SymbolsJson.WriteToString(named.Model);
        var back = SymbolsJson.ReadFromString(json);
        output.WriteLine($"symbols.json: {json.Length / 1024.0 / 1024.0:F1} MiB (UTF-16 chars), write+read {sw.ElapsedMilliseconds} ms");
        SymbolModelDeepEqual.AssertEqual(named.Model, back);
    }

    /// <summary>
    /// I-5 (doc 06 §5's correction): the facts behind dropping the RVA-sharing criterion. No
    /// generic method or method on a generic type has an RVA, so every shared-RVA group is
    /// linker-folded non-generic code, and <see cref="MethodSymbol.RequiresRealMethodInfo"/> is
    /// exactly "generic method or generic declaring type". Also prints what the old rule
    /// (anything with a shared RVA was flagged too) would have counted.
    /// </summary>
    [SkippableFact]
    public void Build_RealEthyrial_SharedRvasAreAllNonGeneric_FlagIsGenericOnly()
    {
        SkipIfRealGameMissing();
        var model = fixture.Get().Model;

        var genericTypeIds = model.Types.Where(t => t.GenericParameters.Length > 0).Select(t => t.Id).ToHashSet();
        bool IsGenericOrGenericType(MethodSymbol m) => m.GenericParameters.Length > 0 || genericTypeIds.Contains(m.DeclaringType);

        var sharedRvas = model.Methods.Where(m => m.Rva is not null)
            .GroupBy(m => m.Rva!.Value).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var genericCount = model.Methods.Count(IsGenericOrGenericType);
        var flaggedCount = model.Methods.Count(m => m.RequiresRealMethodInfo);
        var oldRuleCount = model.Methods.Count(m => IsGenericOrGenericType(m) || (m.Rva is { } rva && sharedRvas.Contains(rva)));

        output.WriteLine($"shared-RVA groups: {sharedRvas.Count:N0}; RequiresRealMethodInfo {flaggedCount:N0} "
            + $"(old any-shared-RVA rule: {oldRuleCount:N0})");

        Assert.DoesNotContain(model.Methods, m => m.Rva is not null && IsGenericOrGenericType(m));
        Assert.All(model.Methods, m => Assert.Equal(IsGenericOrGenericType(m), m.RequiresRealMethodInfo));
        Assert.Equal(genericCount, flaggedCount);
    }
}
