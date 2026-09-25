using Il2Zig.Core.Binary;
using Il2Zig.Core.Binary.Discovery;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Metadata;
using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Build;
using Il2Zig.Core.Resolve;
using Il2Zig.Core.Schema;
using Il2Zig.Fixtures;
using static Il2Zig.Fixtures.FixtureRefs;
using DiagnosticCodes = Il2Zig.Core.Model.DiagnosticCodes;

namespace Il2Zig.Tests.Unit.Model.Layout;

/// <summary>
/// Layout and default values end to end on forge data, as <see cref="SymbolModelBuilder"/> produces
/// them: header-adjusted <see cref="FieldSymbol.Offset"/>s, <see cref="TypeSymbol.Layout"/>, and
/// <see cref="ParamSymbol.DefaultValue"/>. Statics and literal constants are covered by
/// <see cref="FieldLayoutCalculatorTests"/>, <see cref="DefaultValueDecoderTests"/> and the real-game
/// tests only: the forge writes no <c>static_fields_size</c>, deliberately unrealistic static
/// offsets, and cannot mark a field Literal.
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
                .Field("target", Ref("Game", "Player"), offset: 0x20)
                .Method("Hit", Prim.Void, rva: 0x1000, m => m
                    .Param("damage", Prim.Int32)
                    .ParamWithDefault("times", Prim.Int32, [0x06])      // compressed 3
                    .ParamWithDefault("reason", Prim.String, [0x04, (byte)'o', (byte)'w'])))
            .Type("Game", "Hero", t => t.Extends("Game", "Player")
                .Field("level", Prim.Int32, offset: 0x28)))
        .Build();

    private static SymbolModel Build()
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
        return SymbolModelBuilder.Build(resolved, provenance);
    }

    private static (TypeSymbol Type, FieldSymbol[] Fields) Type(SymbolModel model, string fullName)
    {
        var type = model.Types.Single(t => t.FullName == fullName);
        return (type, [.. type.Fields.Select(id => model.Fields.Single(f => f.Id == id))]);
    }

    [Fact]
    public void Build_ClassStructEnumAndInheritance_AreLaidOutExactly()
    {
        var model = Build();

        var vec2 = Type(model, "Game.Vec2");
        Assert.Equal(LayoutStatus.Exact, vec2.Type.Layout);
        Assert.Equal([0, 4], vec2.Fields.Select(f => f.Offset));

        var kind = Type(model, "Game.Kind");
        Assert.Equal(LayoutStatus.Exact, kind.Type.Layout);
        Assert.Equal(0, kind.Fields.Single().Offset);

        var player = Type(model, "Game.Player");
        Assert.Equal(LayoutStatus.Exact, player.Type.Layout);
        Assert.Equal([0, 12, 16], player.Fields.Select(f => f.Offset)); // Vec2 by value (forge instance_size 28 -> 12), enum as int, reference
        Assert.All(player.Fields, f => Assert.Equal(FieldStorage.Instance, f.Storage));

        var hero = Type(model, "Game.Hero");
        Assert.Equal(LayoutStatus.Exact, hero.Type.Layout);
        Assert.Equal(24, hero.Fields.Single().Offset); // after Player's 40-byte instance

        Assert.Contains(model.Diagnostics, d => d.Code == DiagnosticCodes.LayoutSummary);
        Assert.DoesNotContain(model.Diagnostics, d => d.Code is DiagnosticCodes.LayoutOffsetBelowHeader
            or DiagnosticCodes.LayoutFieldExceedsInstanceSize or DiagnosticCodes.LayoutFieldBeforeBaseEnd
            or DiagnosticCodes.LayoutFieldsOverlap or DiagnosticCodes.LayoutMissingData);
    }

    [Fact]
    public void Build_ParameterDefaults_AreDecoded()
    {
        var model = Build();

        var hit = model.Methods.Single(m => m.Name == "Hit");
        Assert.Equal([null, new ConstantValue.Int(3), new ConstantValue.String("ow")], hit.Parameters.Select(p => p.DefaultValue));
        Assert.Contains(model.Diagnostics, d => d.Code == DiagnosticCodes.DefaultValueSummary);
        Assert.DoesNotContain(model.Diagnostics, d => d.Code == DiagnosticCodes.DefaultValueDecodeFailed);
    }
}
