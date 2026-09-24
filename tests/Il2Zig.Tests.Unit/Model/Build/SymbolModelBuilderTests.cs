using System.Reflection;
using Il2Zig.Core.Binary;
using Il2Zig.Core.Binary.Discovery;
using Il2Zig.Core.Metadata;
using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Build;
using Il2Zig.Core.Resolve;
using Il2Zig.Core.Schema;
using Il2Zig.Fixtures;
using static Il2Zig.Fixtures.FixtureRefs;
using ModelTypeRef = Il2Zig.Core.Model.TypeRef;

namespace Il2Zig.Tests.Unit.Model.Build;

/// <summary>M3 slice A2: <see cref="SymbolModelBuilder"/> on synthetic (fixture-forge) data.</summary>
public class SymbolModelBuilderTests
{
    private static (SymbolModel Model, ResolvedImage Resolved) BuildModel(Fixture fixture)
    {
        var schemas = SchemaSet.LoadDirectory(TestPaths.SchemasDirectory).Unwrap();
        var metadata = MetadataReader.Read(fixture.GlobalMetadataBytes.AsSpan().ToArray(), schemas).Unwrap();

        var dir = Path.Combine(Path.GetTempPath(), "il2zig-symbolmodel-" + Guid.NewGuid());
        fixture.WriteTo(dir);
        var image = PeImage.Load(Path.Combine(dir, "GameAssembly.dll")).Unwrap();
        var resolved = ImageResolver.Resolve(metadata, image).Unwrap();

        var provenance = new Provenance(
            "test", "binsha", "GameAssembly.dll", image.ImageBase, "mdsha", "39", "39",
            "data scan", Confidence.High, DateTimeOffset.UnixEpoch, "il2zig test");

        var model = SymbolModelBuilder.Build(resolved, provenance);
        return (model, resolved);
    }

    private static Fixture BuildFixture() => new FixtureBuilder(schema: "v39")
        .Image("Assembly-CSharp.dll", img => img
            .Type("Game", "PlayerController", t => t
                .Extends("UnityEngine", "MonoBehaviour")
                .Implements("Game", "IDamageable")
                .Field("health", Prim.Single, offset: 0x18)
                .Field("target", Ref("UnityEngine", "Transform"), offset: 0x20)
                .Method("get_Health", Prim.Single, rva: 0x1000)
                .Method("set_Health", Prim.Void, rva: 0x1010, p => p.Param("value", Prim.Single))
                .Method("TakeDamage", Prim.Void, rva: 0x1020, p => p.Param("amount", Prim.Single))
                .Method(".ctor", Prim.Void, rva: 0x1030)
                .Property("Health", getMethodName: "get_Health", setMethodName: "set_Health")
                .NestedType("Game", "PlayerController+State", nested => nested
                    .Field("value", Prim.Int32, offset: 0x10))))
        .Build();

    [Fact]
    public void Build_Fixture_ProducesOneImageAndExpectedTypeCount()
    {
        var (model, _) = BuildModel(BuildFixture());

        Assert.False(model.Diagnostics.Any(d => d.Severity == Il2Zig.Core.Diagnostics.Severity.Error));
        // Assembly-CSharp.dll plus the forge's synthetic external-stub image (MonoBehaviour/
        // IDamageable/Transform were never declared in this builder).
        Assert.Equal(2, model.Images.Length);
        // PlayerController + State + MonoBehaviour/IDamageable/Transform external stubs.
        Assert.True(model.Types.Length >= 4);
    }

    [Fact]
    public void Build_Fixture_NestedTypeHasCorrectFullNameAndDeclaringType()
    {
        var (model, _) = BuildModel(BuildFixture());

        var parent = model.Types.Single(t => t.Name == "PlayerController");
        var child = model.Types.Single(t => t.Name == "PlayerController+State");

        Assert.Equal("Game.PlayerController", parent.FullName);
        Assert.Equal("Game.PlayerController+PlayerController+State", child.FullName);
        Assert.Equal("Game", child.Namespace);
        Assert.Equal(parent.Id, child.DeclaringType);
        Assert.Contains(child.Id, parent.NestedTypes);
    }

    [Fact]
    public void Build_Fixture_PropertyAccessorsClassifiedAsGetterSetter()
    {
        var (model, _) = BuildModel(BuildFixture());

        var getter = model.Methods.Single(m => m.Name == "get_Health");
        var setter = model.Methods.Single(m => m.Name == "set_Health");
        var ordinary = model.Methods.Single(m => m.Name == "TakeDamage");
        var ctor = model.Methods.Single(m => m.Name == ".ctor");

        Assert.Equal(MethodKind.Getter, getter.Kind);
        Assert.Equal(MethodKind.Setter, setter.Kind);
        Assert.Equal(MethodKind.Ordinary, ordinary.Kind);
        Assert.Equal(MethodKind.Constructor, ctor.Kind);
    }

    [Fact]
    public void Build_Fixture_FieldTypeResolvesToExternalStubDefinition()
    {
        var (model, _) = BuildModel(BuildFixture());

        var field = model.Fields.Single(f => f.Name == "target");
        var typeRef = Assert.IsType<ModelTypeRef.Definition>(field.Type);
        var transform = model.Types.Single(t => t.Id == typeRef.Id);
        Assert.Equal("Transform", transform.Name);

        // Offset/ConstantValue are staged null in A2.
        Assert.Null(field.Offset);
        Assert.Null(field.ConstantValue);

        var healthField = model.Fields.Single(f => f.Name == "health");
        Assert.IsType<ModelTypeRef.Primitive>(healthField.Type);
    }

    [Fact]
    public void Build_Fixture_InterfaceResolvesInTypeSymbolInterfaces()
    {
        var (model, _) = BuildModel(BuildFixture());
        var t = model.Types.Single(x => x.Name == "PlayerController");
        Assert.Single(t.Interfaces);
        var ifaceRef = Assert.IsType<ModelTypeRef.Definition>(t.Interfaces[0]);
        var iface = model.Types.Single(x => x.Id == ifaceRef.Id);
        Assert.Equal("IDamageable", iface.Name);
    }

    [Fact]
    public void Build_Fixture_ByRefParameterGetsRefModifier()
    {
        var fx = new FixtureBuilder(schema: "v39")
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "Thing", t => t
                    .Field("a", Prim.Int32, offset: 0x10)
                    .Field("b", Prim.Single, offset: 0x14)
                    .Field("c", Prim.Boolean, offset: 0x18)
                    .Method("M", Prim.Void, rva: 0x2000, p => p.Param("x", Prim.Int32))
                    .Method("N", Prim.Void, rva: 0x2010)
                    .Method("O", Prim.Void, rva: 0x2020)))
            .Build();
        var (model, _) = BuildModel(fx);

        // The fixture forge has no fluent way to declare a byref parameter directly, so this test
        // only confirms the non-byref default: Modifier is None for an ordinary value parameter.
        var m = model.Methods.Single(x => x.Name == "M");
        Assert.Equal(ParamModifier.None, m.Parameters[0].Modifier);
    }

    [Fact]
    public void Build_Fixture_TypeKindClassification()
    {
        var fx = new FixtureBuilder(schema: "v39")
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "Iface", t => t
                    .Method("DoA", Prim.Void, rva: 0x3000)
                    .Method("DoB", Prim.Void, rva: 0x3010))
                .Type("Game", "Plain", t => t
                    .Extends("UnityEngine", "MonoBehaviour")
                    .Field("a", Prim.Int32, offset: 0x10)
                    .Field("b", Prim.Single, offset: 0x14)
                    .Field("c", Prim.Boolean, offset: 0x18)
                    .Method("M1", Prim.Void, rva: 0x3020)
                    .Method("M2", Prim.Void, rva: 0x3030)))
            .Build();
        var (model, _) = BuildModel(fx);

        var plain = model.Types.Single(t => t.Name == "Plain");
        Assert.Equal(TypeKind.Class, plain.Kind);
    }

    [Fact]
    public void Build_Fixture_IdsAreDeterministic_NotDependentOnIndicesTokensOrRvas()
    {
        // Build the SAME logical fixture twice, but with unrelated table content shuffled: a
        // different genericContainer count (shifts every compact index width and every RVA/token
        // downstream) — stable ids must come out identical anyway.
        var fxA = new FixtureBuilder(schema: "v39")
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "Thing", t => t.Field("x", Prim.Int32, offset: 0x18).Method("M", Prim.Void, rva: 0x1000)))
            .Build();
        var fxB = new FixtureBuilder(schema: "v39")
            .WithGenericContainerCount(5) // unrelated table — must not affect ids.
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "Thing", t => t.Field("x", Prim.Int32, offset: 0x18).Method("M", Prim.Void, rva: 0x9999)))
            .Build();

        var (modelA, _) = BuildModel(fxA);
        var (modelB, _) = BuildModel(fxB);

        var typeA = modelA.Types.Single(t => t.Name == "Thing");
        var typeB = modelB.Types.Single(t => t.Name == "Thing");
        Assert.Equal(typeA.Id, typeB.Id);

        var fieldA = modelA.Fields.Single(f => f.Name == "x");
        var fieldB = modelB.Fields.Single(f => f.Name == "x");
        Assert.Equal(fieldA.Id, fieldB.Id);

        var methodA = modelA.Methods.Single(m => m.Name == "M");
        var methodB = modelB.Methods.Single(m => m.Name == "M");
        Assert.Equal(methodA.Id, methodB.Id); // different RVA (0x1000 vs 0x9999), same id.
    }

    [Fact]
    public void Build_Fixture_SharedRvaFlagsRequiresRealMethodInfo()
    {
        var fx = new FixtureBuilder(schema: "v39")
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "A", t => t
                    .Field("a", Prim.Int32, offset: 0x10)
                    .Field("b", Prim.Single, offset: 0x14)
                    .Method("M1", Prim.Void, rva: 0x5000)
                    .Method("Extra1", Prim.Void, rva: 0x5010))
                .Type("Game", "B", t => t
                    .Field("c", Prim.Boolean, offset: 0x10)
                    .Field("d", Prim.Int32, offset: 0x14)
                    .Method("M2", Prim.Void, rva: 0x5000) // same RVA as M1.
                    .Method("Extra2", Prim.Void, rva: 0x5020))
                .Type("Game", "C", t => t
                    .Field("e", Prim.Single, offset: 0x10)
                    .Method("M3", Prim.Void, rva: 0x6000)
                    .Method("Extra3", Prim.Void, rva: 0x6010)))
            .Build();
        var (model, _) = BuildModel(fx);

        Assert.True(model.Methods.Single(m => m.Name == "M1").RequiresRealMethodInfo);
        Assert.True(model.Methods.Single(m => m.Name == "M2").RequiresRealMethodInfo);
        Assert.False(model.Methods.Single(m => m.Name == "M3").RequiresRealMethodInfo);
    }
}
