using Il2Zig.Core.Binary;
using Il2Zig.Core.Binary.Discovery;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Metadata;
using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Build;
using Il2Zig.Core.Model.Layout;
using Il2Zig.Core.Resolve;
using Il2Zig.Core.Schema;
using Il2Zig.Fixtures;
using static Il2Zig.Fixtures.FixtureRefs;

namespace Il2Zig.Tests.Unit.Model.Layout;

/// <summary>
/// The calculator end to end on forge data: metadata + binary → <see cref="SymbolModelBuilder"/> →
/// <see cref="ModelLayoutInputs"/> → <see cref="FieldLayoutCalculator"/>, i.e. the path A3 will wire
/// in, with the builder's real <see cref="Core.Model.TypeRef"/>s and kinds. Statics are covered by
/// <see cref="FieldLayoutCalculatorTests"/> only: the forge writes no <c>static_fields_size</c> and
/// deliberately unrealistic static offsets.
/// </summary>
public class FixtureLayoutTests
{
    private static Fixture BuildFixture() => new FixtureBuilder(schema: "v39")
        .Image("mscorlib.dll", img => img
            .Type("System", "Object", _ => { })
            .Type("System", "ValueType", t => t.Extends("System", "Object"))
            .Type("System", "Enum", t => t.Extends("System", "ValueType")))
        .Image("Game.dll", img => img
            .Type("Game", "Vec2", t => t.AsStruct()
                .Field("x", Prim.Single, offset: 0x10)
                .Field("y", Prim.Single, offset: 0x14))
            .Type("Game", "Kind", t => t.AsEnum(Prim.Int32)
                .Field("value__", Prim.Int32, offset: 0x10))
            .Type("Game", "Player", t => t.Extends("System", "Object")
                .Field("pos", Ref("Game", "Vec2"), offset: 0x10)
                .Field("kind", Ref("Game", "Kind"), offset: 0x1C)
                .Field("target", Ref("Game", "Player"), offset: 0x20))
            .Type("Game", "Hero", t => t.Extends("Game", "Player")
                .Field("level", Prim.Int32, offset: 0x28)))
        .Build();

    private static (SymbolModel Model, ImmutableLayouts Layouts, DiagnosticBag Bag) Run()
    {
        var fixture = BuildFixture();
        var schemas = SchemaSet.LoadDirectory(TestPaths.SchemasDirectory).Unwrap();
        var metadata = MetadataReader.Read(fixture.GlobalMetadataBytes.AsSpan().ToArray(), schemas).Unwrap();

        var dir = Path.Combine(Path.GetTempPath(), "il2zig-layout-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "GameAssembly.dll"), fixture.GameAssemblyBytes.AsSpan().ToArray());
        using var image = PeImage.Load(Path.Combine(dir, "GameAssembly.dll")).Unwrap();
        var resolved = ImageResolver.Resolve(metadata, image).Unwrap();
        var provenance = new Provenance("test", "b", "GameAssembly.dll", image.ImageBase, "m", "39", "39",
            "data scan", Confidence.High, DateTimeOffset.UnixEpoch, "il2zig test");
        var model = SymbolModelBuilder.Build(resolved, provenance);

        var bag = new DiagnosticBag();
        var layouts = FieldLayoutCalculator.Compute(ModelLayoutInputs.Build(model, resolved), bag);
        return (model, new ImmutableLayouts(model, layouts), bag);
    }

    [Fact]
    public void ForgeModel_ClassStructEnumAndInheritance_LayOutExactly()
    {
        var (_, layouts, bag) = Run();

        Assert.DoesNotContain(bag, d => d.Severity >= Severity.Degraded);

        var vec2 = layouts["Game.Vec2"];
        Assert.Equal(LayoutStatus.Exact, vec2.Status);
        Assert.Equal([0, 4], vec2.Fields.Select(f => f.Offset));

        var kind = layouts["Game.Kind"];
        Assert.Equal(LayoutStatus.Exact, kind.Status);
        Assert.Equal(0, kind.Fields.Single().Offset);

        var player = layouts["Game.Player"];
        Assert.Equal(LayoutStatus.Exact, player.Status);
        Assert.Equal([0, 12, 16], player.Fields.Select(f => f.Offset));
        Assert.Equal([12, 4, 8], player.Fields.Select(f => f.Size)); // Vec2 by value (forge instance_size 28), enum as int, reference

        var hero = layouts["Game.Hero"];
        Assert.Equal(LayoutStatus.Exact, hero.Status);
        Assert.Equal(24, hero.Fields.Single().Offset);
    }

    /// <summary>Looks a layout up by type full name.</summary>
    private sealed class ImmutableLayouts(SymbolModel model, IReadOnlyDictionary<TypeId, TypeLayout> layouts)
    {
        public TypeLayout this[string fullName] => layouts[model.Types.Single(t => t.FullName == fullName).Id];
    }
}
