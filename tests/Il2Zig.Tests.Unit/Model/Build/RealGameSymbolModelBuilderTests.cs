using System.Diagnostics;
using Il2Zig.Core.Binary;
using Il2Zig.Core.Binary.Discovery;
using Il2Zig.Core.Metadata;
using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Build;
using Il2Zig.Core.Resolve;
using Il2Zig.Core.Schema;

namespace Il2Zig.Tests.Unit.Model.Build;

/// <summary>M3 slice A2 acceptance: build Ethyrial's full symbol model.</summary>
public class RealGameSymbolModelBuilderTests
{
    private static readonly string RealBinaryPath = TestPaths.RealEthyrialMetadataPath.Replace(
        @"Ethyrial_Data\il2cpp_data\Metadata\global-metadata.dat", "GameAssembly.dll");

    private static bool RealGameAvailable => File.Exists(RealBinaryPath) && File.Exists(TestPaths.RealEthyrialMetadataPath);

    private static void SkipIfRealGameMissing() =>
        Skip.IfNot(RealGameAvailable, $"'{RealBinaryPath}' / '{TestPaths.RealEthyrialMetadataPath}' not found — Ethyrial: Echoes of Yore is not installed on this machine.");

    [SkippableFact]
    public void Build_RealEthyrial_ProducesACompleteModel_NoErrors_ZeroIdCollisions()
    {
        SkipIfRealGameMissing();

        var schemas = SchemaSet.LoadDirectory(TestPaths.SchemasDirectory).Unwrap();
        var metadata = MetadataReader.Read(File.ReadAllBytes(TestPaths.RealEthyrialMetadataPath), schemas).Unwrap();
        using var image = PeImage.Load(RealBinaryPath).Unwrap();
        var resolved = ImageResolver.Resolve(metadata, image).Unwrap();

        var provenance = new Provenance(
            "test", "binsha", "GameAssembly.dll", image.ImageBase, "mdsha", "39", "39",
            resolved.DiscoveryStrategy, resolved.DiscoveryConfidence, DateTimeOffset.UtcNow, "il2zig test");

        var sw = Stopwatch.StartNew();
        var model = SymbolModelBuilder.Build(resolved, provenance);
        sw.Stop();

        Console.WriteLine($"SymbolModelBuilder.Build: {sw.ElapsedMilliseconds} ms");
        Console.WriteLine($"Images: {model.Images.Length}");
        Console.WriteLine($"Types: {model.Types.Length}");
        Console.WriteLine($"Methods: {model.Methods.Length}");
        Console.WriteLine($"Fields: {model.Fields.Length}");
        Console.WriteLine($"Total parameters: {model.Methods.Sum(m => m.Parameters.Length)}");

        var opaqueCount = model.Types.SelectMany(t => t.Interfaces).Count(r => r is TypeRef.Opaque)
            + model.Types.Count(t => t.BaseType is TypeRef.Opaque)
            + model.Fields.Count(f => f.Type is TypeRef.Opaque)
            + model.Methods.Count(m => m.ReturnType is TypeRef.Opaque)
            + model.Methods.SelectMany(m => m.Parameters).Count(p => p.Type is TypeRef.Opaque);
        Console.WriteLine($"Opaque TypeRef occurrences (interfaces+baseType+fields+returns+params): {opaqueCount}");

        var opaqueReasons = model.Diagnostics
            .Where(d => d.Code == Il2Zig.Core.Model.DiagnosticCodes.OpaqueTypeRef)
            .GroupBy(d => d.Message)
            .OrderByDescending(g => g.Count())
            .Take(10);
        foreach (var g in opaqueReasons)
        {
            Console.WriteLine($"  {g.Count()}x {g.Key}");
        }

        Console.WriteLine("MethodKind counts:");
        foreach (var g in model.Methods.GroupBy(m => m.Kind).OrderByDescending(g => g.Count()))
        {
            Console.WriteLine($"  {g.Key,-16} {g.Count(),7:N0}");
        }

        Console.WriteLine("TypeKind counts:");
        foreach (var g in model.Types.GroupBy(t => t.Kind).OrderByDescending(g => g.Count()))
        {
            Console.WriteLine($"  {g.Key,-10} {g.Count(),7:N0}");
        }

        var requiresRealMethodInfoCount = model.Methods.Count(m => m.RequiresRealMethodInfo);
        Console.WriteLine($"RequiresRealMethodInfo: {requiresRealMethodInfoCount} / {model.Methods.Length}");

        // Zero id collisions expected (doc 06 §7: ~10⁻⁹ at 200k symbols).
        var collisionDiagnostics = model.Diagnostics.Where(d => d.Code == Il2Zig.Core.Model.DiagnosticCodes.StableIdCollision).ToList();
        Console.WriteLine($"Stable-id collisions: {collisionDiagnostics.Count}");
        foreach (var d in collisionDiagnostics)
        {
            Console.WriteLine($"  {d}");
        }

        Assert.False(model.Diagnostics.Any(d => d.Severity == Il2Zig.Core.Diagnostics.Severity.Error), "no Error-severity diagnostics expected");
        Assert.Equal(metadata.TypeDefinitions.Length, model.Types.Length);
        Assert.Equal(metadata.Methods.Length, model.Methods.Length);
        Assert.Equal(metadata.Fields.Length, model.Fields.Length);
        Assert.Empty(collisionDiagnostics);

        // Every id must be unique WITHIN its own kind (the strong, directly-checkable form of "no
        // collisions" — StableIdCollision already covers the two id-assignment rounds, but this
        // re-confirms it against the finished model rather than trusting the builder's own report).
        Assert.Equal(model.Types.Length, model.Types.Select(t => t.Id).Distinct().Count());
        Assert.Equal(model.Methods.Length, model.Methods.Select(m => m.Id).Distinct().Count());
        Assert.Equal(model.Fields.Length, model.Fields.Select(f => f.Id).Distinct().Count());
        Assert.Equal(model.Images.Length, model.Images.Select(i => i.Id).Distinct().Count());
    }
}
