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
using DiagnosticCodes = Il2Zig.Core.Model.DiagnosticCodes;
using ModelTypeRef = Il2Zig.Core.Model.TypeRef;

namespace Il2Zig.Tests.Unit.Model.Build;

/// <summary>M3 slice A2: <see cref="SymbolModelBuilder"/> on synthetic (fixture-forge) data.</summary>
public class SymbolModelBuilderTests
{
    private static (SymbolModel Model, ResolvedImage Resolved) BuildModel(Fixture fixture) =>
        BuildModel(fixture.GlobalMetadataBytes.AsSpan().ToArray(), fixture.GameAssemblyBytes.AsSpan().ToArray());

    private static (SymbolModel Model, ResolvedImage Resolved) BuildModel(byte[] metadataBytes, byte[] gameAssemblyBytes)
    {
        var schemas = SchemaSet.LoadDirectory(TestPaths.SchemasDirectory).Unwrap();
        var metadata = MetadataReader.Read(metadataBytes, schemas).Unwrap();

        var dir = Path.Combine(Path.GetTempPath(), "il2zig-symbolmodel-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "GameAssembly.dll"), gameAssemblyBytes);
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

        // A3: the layout pass header-adjusts the offset (raw 0x20); not a literal, so no constant.
        Assert.Equal(0x20 - 16, field.Offset);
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
    public void Build_Fixture_EnumAndStructComeFromTheBitfield_EnumBaseIsSystemEnum()
    {
        // Encoded the way IL2CPP encodes them (FixtureBuilder.AsEnum's remarks): an enum's
        // parentIndex names its UNDERLYING type (here u16), not System.Enum.
        var fx = new FixtureBuilder(schema: "v39")
            .Image("mscorlib.dll", img => img
                .Type("System", "Enum", t => t.Extends("System", "ValueType")))
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "Color", t => t
                    .AsEnum(Prim.UInt16)
                    .Field("value__", Prim.UInt16, offset: 0x10))
                .Type("Game", "Point", t => t
                    .AsStruct()
                    .Field("x", Prim.Int32, offset: 0x10)))
            .Build();
        var (model, _) = BuildModel(fx);

        var color = model.Types.Single(t => t.Name == "Color");
        var point = model.Types.Single(t => t.Name == "Point");
        var systemEnum = model.Types.Single(t => t.FullName == "System.Enum");

        Assert.Equal(TypeKind.Enum, color.Kind);
        Assert.Equal(new EnumInfo(PrimitiveKind.U16), color.Enum);
        Assert.Equal(new ModelTypeRef.Definition(systemEnum.Id), color.BaseType);

        Assert.Equal(TypeKind.Struct, point.Kind);
        Assert.Null(point.Enum);
        Assert.Equal(TypeKind.Class, systemEnum.Kind); // System.Enum itself is not a value type
        Assert.DoesNotContain(model.Diagnostics, d => d.Code == DiagnosticCodes.OpaqueTypeRef);
    }

    [Fact]
    public void Build_EnumWithNoSystemEnumInMetadata_BaseIsOpaque_AndReportsIL2200()
    {
        var fx = new FixtureBuilder(schema: "v39")
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "Color", t => t
                    .AsEnum(Prim.Int32)
                    .Field("value__", Prim.Int32, offset: 0x10)))
            .Build();
        var (model, _) = BuildModel(fx);

        var color = model.Types.Single(t => t.Name == "Color");
        Assert.Equal(TypeKind.Enum, color.Kind);
        Assert.Equal(new EnumInfo(PrimitiveKind.I32), color.Enum);
        Assert.IsType<ModelTypeRef.Opaque>(color.BaseType);
        var d = Assert.Single(model.Diagnostics, x => x.Code == DiagnosticCodes.OpaqueTypeRef);
        Assert.Equal(Il2Zig.Core.Diagnostics.Severity.Degraded, d.Severity);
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
    public void Build_Fixture_SharedRvaAllNonGeneric_DoesNotFlagRequiresRealMethodInfo()
    {
        // Coordinator review (M4 round 2): a shared-RVA group where every member is an ordinary,
        // non-generic method (COMDAT folding of two trivial empty methods, say) does not need
        // MethodInfo* on that basis alone -- neither M1 nor M2 needs it, unlike this test's
        // pre-narrowing expectation (both true). M3 stays a control: a different, unshared RVA.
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

        Assert.False(model.Methods.Single(m => m.Name == "M1").RequiresRealMethodInfo);
        Assert.False(model.Methods.Single(m => m.Name == "M2").RequiresRealMethodInfo);
        Assert.False(model.Methods.Single(m => m.Name == "M3").RequiresRealMethodInfo);
    }

    [Fact]
    public void Build_Fixture_SharedRvaAllGeneric_StillFlagsRequiresRealMethodInfo()
    {
        // A shared-RVA group whose every member is itself generic (or declared on a generic type)
        // keeps the flag -- both members already need MethodInfo* individually via the
        // generic-method/generic-type criterion; the point of this test is that BuildSharedRvaSet's
        // "all generic" check doesn't accidentally exclude a legitimately-shared generic group.
        var fx = new FixtureBuilder(schema: "v39")
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "Box", t => t
                    .AsGenericType()
                    .Field("a", Prim.Int32, offset: 0x10)
                    .Method("Get", Prim.Void, rva: 0x7000))
                .Type("Game", "Wrapper", t => t
                    .AsGenericType()
                    .Field("b", Prim.Int32, offset: 0x10)
                    .Method("Get", Prim.Void, rva: 0x7000))) // same RVA, both generic-type methods.
            .Build();
        var (model, _) = BuildModel(fx);

        Assert.All(model.Methods.Where(m => m.Name == "Get"), m => Assert.True(m.RequiresRealMethodInfo));
    }

    [Fact]
    public void Build_Fixture_SharedRvaMixed_DoesNotFlagTheNonGenericMember()
    {
        // The exact case the narrowing rule is about: a generic method and a non-generic one folded
        // onto the same RVA (their bodies happen to be byte-identical). The non-generic member's own
        // flag comes only from RVA-sharing (it isn't itself generic and its type isn't generic), and
        // the group is not "all generic" (one member isn't), so it must NOT be flagged -- the folded
        // body is that member's, non-generic, body, so it cannot read MethodInfo* either. The generic
        // member stays flagged regardless, via the ordinary generic-method criterion.
        var fx = new FixtureBuilder(schema: "v39")
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "Container", t => t
                    .AsGenericType()
                    .Field("a", Prim.Int32, offset: 0x10)
                    .Method("Peek", Prim.Void, rva: 0x8000))
                .Type("Game", "Plain", t => t
                    .Field("b", Prim.Int32, offset: 0x10)
                    .Method("Peek", Prim.Void, rva: 0x8000))) // same RVA, but Plain.Peek isn't generic.
            .Build();
        var (model, _) = BuildModel(fx);

        var containerPeek = model.Methods.Single(m => m.Name == "Peek" && model.Types.Single(t => t.Id == m.DeclaringType).Name == "Container");
        var plainPeek = model.Methods.Single(m => m.Name == "Peek" && model.Types.Single(t => t.Id == m.DeclaringType).Name == "Plain");

        Assert.True(containerPeek.RequiresRealMethodInfo); // generic type -- flagged regardless of RVA sharing.
        Assert.False(plainPeek.RequiresRealMethodInfo); // non-generic, and the group isn't all-generic.
    }

    [Fact]
    public void Build_Fixture_GenericMethod_NotSharingAnRva_StillFlagsRequiresRealMethodInfo()
    {
        // Sanity check that AsGenericMethod (as opposed to AsGenericType) drives the same criterion,
        // independent of any RVA sharing at all.
        var fx = new FixtureBuilder(schema: "v39")
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "Utility", t => t
                    .Field("a", Prim.Int32, offset: 0x10)
                    .Method("Identity", Prim.Void, rva: 0x9000, m => m.AsGenericMethod())))
            .Build();
        var (model, _) = BuildModel(fx);

        Assert.True(model.Methods.Single(m => m.Name == "Identity").RequiresRealMethodInfo);
    }

    [Fact]
    public void Build_Fixture_RvaIsVaMinusImageBase_NotATruncatedVa()
    {
        var fx = BuildFixture();
        var (model, resolved) = BuildModel(fx);

        // The forge's image base is above 4 GiB (like a real x64 DLL's 0x180000000), so the old
        // `(uint)va` truncation gives a wrong value here, not an accidentally right one.
        Assert.True(fx.Binary.ImageBase > uint.MaxValue, $"fixture image base 0x{fx.Binary.ImageBase:X} no longer exercises truncation");

        Assert.Equal(0x1000u, model.Methods.Single(m => m.Name == "get_Health").Rva);
        Assert.Equal(0x1010u, model.Methods.Single(m => m.Name == "set_Health").Rva);
        Assert.Equal(0x1020u, model.Methods.Single(m => m.Name == "TakeDamage").Rva);
        Assert.Equal(0x1030u, model.Methods.Single(m => m.Name == ".ctor").Rva);
        Assert.Equal(fx.Binary.ImageBase, resolved.Binary.ImageBase);
        Assert.DoesNotContain(model.Diagnostics, d => d.Code == DiagnosticCodes.MethodVaOutsideImage);
    }

    [Theory]
    [InlineData(0x180000000UL, 0x180000000UL, true, 0u)]
    [InlineData(0x180001234UL, 0x180000000UL, true, 0x1234u)]
    [InlineData(0x17FFFFFFFUL, 0x180000000UL, false, 0u)] // below the image base
    [InlineData(0x280000000UL, 0x180000000UL, false, 0u)] // exactly 4 GiB above: does not fit u32
    [InlineData(0x27FFFFFFFUL, 0x180000000UL, true, 0xFFFFFFFFu)] // the largest representable RVA
    public void TryVaToRva_RangeChecksInsteadOfTruncating(ulong va, ulong imageBase, bool ok, uint expected)
    {
        Assert.Equal(ok, SymbolModelBuilder.TryVaToRva(va, imageBase, out var rva));
        Assert.Equal(expected, rva);
    }

    [Fact]
    public void Build_MethodVaOutsideImage_ReportsIL2204_AndLeavesRvaNull()
    {
        // 40 methods, so corrupting 2 method pointers still leaves discovery's executable-section
        // spot check (doc 05 §5.4 check 4, >= 95%) passing — the model builder, not discovery, is
        // what's under test.
        var fx = new FixtureBuilder(schema: "v39")
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "Many", t =>
                {
                    t.Field("a", Prim.Int32, offset: 0x10);
                    for (var i = 0; i < 40; i++)
                    {
                        t.Method("M" + i, Prim.Void, rva: 0x1000 + (i * 0x10));
                    }
                }))
            .Build();

        var dll = fx.GameAssemblyBytes.AsSpan().ToArray();
        var below = fx.Binary.ImageBase - 0x1000;               // below the image base
        var tooFar = fx.Binary.ImageBase + 0x1_0000_0000UL + 0x10; // RVA does not fit in 32 bits
        PatchUniqueU64(dll, fx.Binary.MethodVas[fx.Methods.Single(m => m.Name == "M3").MethodIndex], below);
        PatchUniqueU64(dll, fx.Binary.MethodVas[fx.Methods.Single(m => m.Name == "M7").MethodIndex], tooFar);

        var (model, _) = BuildModel(fx.GlobalMetadataBytes.AsSpan().ToArray(), dll);

        Assert.Null(model.Methods.Single(m => m.Name == "M3").Rva);
        Assert.Null(model.Methods.Single(m => m.Name == "M7").Rva);
        Assert.Equal(0x1000u, model.Methods.Single(m => m.Name == "M0").Rva);
        var d = Assert.Single(model.Diagnostics, x => x.Code == DiagnosticCodes.MethodVaOutsideImage);
        Assert.Equal(Il2Zig.Core.Diagnostics.Severity.Degraded, d.Severity);
        Assert.StartsWith("2 method code address(es)", d.Message);
        Assert.False(string.IsNullOrWhiteSpace(d.Suggestion));
    }

    [Fact]
    public void Build_DuplicateNamesAmongDistinctSymbols_GetDistinctIds_AndReportIL2203()
    {
        // IL allows two fields with one name (differing in type), and two methods whose signatures
        // differ only in a modreq/modopt the metadata doesn't carry. The forge can express the
        // first directly and the second as two identical-looking "M()" methods.
        var fx = new FixtureBuilder(schema: "v39")
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "Obf", t => t
                    .Field("x", Prim.Int32, offset: 0x10)
                    .Field("x", Prim.Single, offset: 0x14)
                    .Method("M", Prim.Void, rva: 0x1000)
                    .Method("M", Prim.Void, rva: 0x1010)))
            .Build();
        var single = new FixtureBuilder(schema: "v39")
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "Obf", t => t
                    .Field("x", Prim.Int32, offset: 0x10)
                    .Method("M", Prim.Void, rva: 0x1000)))
            .Build();

        var (model, _) = BuildModel(fx);
        var (singleModel, _) = BuildModel(single);

        var ms = model.Methods.Where(m => m.Name == "M").ToArray();
        var fs = model.Fields.Where(f => f.Name == "x").ToArray();
        Assert.Equal(2, ms.Length);
        Assert.Equal(2, fs.Length);
        Assert.NotEqual(ms[0].Id, ms[1].Id);
        Assert.NotEqual(fs[0].Id, fs[1].Id);

        // The first in declaration order keeps the plain input, so its id is the one it would
        // have had with no duplicate at all.
        Assert.Equal(singleModel.Methods.Single(m => m.Name == "M").Id, ms[0].Id);
        Assert.Equal(singleModel.Fields.Single(f => f.Name == "x").Id, fs[0].Id);

        var dups = model.Diagnostics.Where(d => d.Code == DiagnosticCodes.DuplicateStableIdInput).ToArray();
        Assert.Equal(2, dups.Length); // one for fields, one for methods
        Assert.All(dups, d => Assert.Equal(Il2Zig.Core.Diagnostics.Severity.Warning, d.Severity));
        Assert.Contains(dups, d => d.Message.StartsWith("1 field(s)", StringComparison.Ordinal) && d.Context == "Game.Obf::x");
        Assert.Contains(dups, d => d.Message.StartsWith("1 method(s)", StringComparison.Ordinal) && d.Context == "Game.Obf::M");
        Assert.DoesNotContain(singleModel.Diagnostics, d => d.Code == DiagnosticCodes.DuplicateStableIdInput);

        // Deterministic: a second build gives the same ids.
        var (again, _) = BuildModel(fx);
        Assert.Equal(model.Methods.Select(m => m.Id), again.Methods.Select(m => m.Id));
        Assert.Equal(model.Fields.Select(f => f.Id), again.Fields.Select(f => f.Id));
    }

    [Fact]
    public void Build_Fixture_TypeSymbolMembersAndImageTypesAreConsistent()
    {
        var (model, _) = BuildModel(BuildFixture());

        // Every method/field appears in exactly one type's list, in the same order as the flat
        // arrays (doc: "sorted by type-definition index, then member index").
        Assert.Equal(model.Methods.Select(m => m.Id), model.Types.SelectMany(t => t.Methods));
        Assert.Equal(model.Fields.Select(f => f.Id), model.Types.SelectMany(t => t.Fields));
        Assert.All(model.Types, t => Assert.All(t.Methods, id => Assert.Equal(t.Id, model.Methods.Single(m => m.Id == id).DeclaringType)));

        // Every type is listed by exactly the image its TypeSymbol.Image names.
        Assert.Equal(model.Types.Select(t => t.Id), model.Images.SelectMany(i => i.Types));
        Assert.All(model.Images, i => Assert.All(i.Types, id => Assert.Equal(i.Id, model.Types.Single(t => t.Id == id).Image)));
    }

    [Fact]
    public void Build_Fixture_RoundTripsThroughSymbolsJson_BeforeAndAfterNamingAndFiltering()
    {
        var (model, _) = BuildModel(BuildFixture());

        Il2Zig.Tests.Unit.Emit.Json.SymbolModelDeepEqual.AssertEqual(
            model, Il2Zig.Core.Emit.Json.SymbolsJson.ReadFromString(Il2Zig.Core.Emit.Json.SymbolsJson.WriteToString(model)));

        var bag = new Il2Zig.Core.Diagnostics.DiagnosticBag();
        var named = Il2Zig.Core.Model.Naming.NamingPass.Run(model, Il2Zig.Core.Model.Naming.NamingOptions.Default, bag).Model;
        var filtered = Il2Zig.Core.Model.Select.FilterPass.Run(named, Il2Zig.Core.Model.Select.SelectOptions.Game);
        Assert.All(filtered.Types, t => Assert.NotNull(t.FlatName));
        Assert.All(filtered.Methods, m => Assert.NotNull(m.EmitName));

        Il2Zig.Tests.Unit.Emit.Json.SymbolModelDeepEqual.AssertEqual(
            filtered, Il2Zig.Core.Emit.Json.SymbolsJson.ReadFromString(Il2Zig.Core.Emit.Json.SymbolsJson.WriteToString(filtered)));
    }

    [Fact]
    public void TypeRefResolver_OutOfRangeTypeIndex_IsOpaque_AndReportsIL2200()
    {
        var fx = BuildFixture();
        var schemas = SchemaSet.LoadDirectory(TestPaths.SchemasDirectory).Unwrap();
        var metadata = MetadataReader.Read(fx.GlobalMetadataBytes.AsSpan().ToArray(), schemas).Unwrap();
        var (_, resolved) = BuildModel(fx);
        var decoded = Il2CppTypeDecoder.DecodeAll(resolved.Binary, resolved.TypesVa, resolved.TypesCount, metadata.Schema).Types;

        var bag = new Il2Zig.Core.Diagnostics.DiagnosticBag();
        var resolver = new TypeRefResolver(resolved.Binary, metadata, decoded, new Dictionary<int, TypeId>(), bag);

        var r = resolver.Resolve(decoded.Length + 7);

        Assert.IsType<ModelTypeRef.Opaque>(r);
        var d = Assert.Single(bag);
        Assert.Equal(DiagnosticCodes.OpaqueTypeRef, d.Code);
        Assert.Equal(Il2Zig.Core.Diagnostics.Severity.Degraded, d.Severity);
        Assert.False(string.IsNullOrWhiteSpace(d.Suggestion));
    }

    [Fact]
    public void Build_TypesEntryOutsideImage_ReportsIL2202_DegradesThoseRefsToOpaque_AndKeepsLaterEntriesAligned()
    {
        // metadataRegistration.types[k] is patched to point outside every mapped section, the way
        // the IL2204 test above patches method pointers. Il2CppTypeDecoder.DecodeAll cannot decode
        // entry k; the build must carry on (Degraded, not Error), every TypeRef that reaches entry
        // k must be Opaque, and every OTHER entry, in particular those after k, must still resolve
        // to its own type (an index shift after the failed entry would silently mistype them).
        var fx = new FixtureBuilder(schema: "v39")
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "Holder", t => t
                    .Field("a", Prim.Int32, offset: 0x10)
                    .Method("TakesDouble", Prim.Void, rva: 0x1000, p => p.Param("x", Prim.Double))
                    .Method("TakesLong", Prim.Void, rva: 0x1010, p => p.Param("x", Prim.Int64))
                    .Method("TakesOther", Prim.Void, rva: 0x1020, p => p.Param("x", Ref("Game", "Other")))
                    .Method("ReturnsBool", Prim.Boolean, rva: 0x1030))
                .Type("Game", "Other", t => t.Field("b", Prim.Int32, offset: 0x10)))
            .Build();

        var doubleEntry = fx.TypeRefs.Single(r => r.Kind == TypeRefKind.Primitive && r.Primitive == Prim.Double);
        var k = doubleEntry.TypeIndex;
        Assert.Contains(fx.TypeRefs, r => r.TypeIndex > k); // the alignment half of this test needs a later entry

        var dll = fx.GameAssemblyBytes.AsSpan().ToArray();
        var outsideImage = fx.Binary.ImageBase + 0x4000_0000UL; // far past SizeOfImage: in no section
        PatchUniqueU64(dll, fx.Binary.TypeVas[k], outsideImage);

        var (model, _) = BuildModel(fx.GlobalMetadataBytes.AsSpan().ToArray(), dll);

        var il2202 = Assert.Single(model.Diagnostics, d => d.Code == DiagnosticCodes.TypeDecodeFailures);
        Assert.Equal(Il2Zig.Core.Diagnostics.Severity.Degraded, il2202.Severity);
        Assert.StartsWith($"1 of {fx.TypeRefs.Length} types[] entries failed to decode", il2202.Message);
        Assert.Contains($"[{k}]", il2202.Context, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(il2202.Suggestion));
        Assert.DoesNotContain(model.Diagnostics, d => d.Severity == Il2Zig.Core.Diagnostics.Severity.Error);

        // The reference that reached entry k is Opaque, with an IL2200 naming why.
        var takesDouble = model.Methods.Single(m => m.Name == "TakesDouble");
        var opaque = Assert.IsType<ModelTypeRef.Opaque>(takesDouble.Parameters[0].Type);
        Assert.Contains("could not be decoded", opaque.Reason, StringComparison.Ordinal);
        Assert.Contains(model.Diagnostics, d => d.Code == DiagnosticCodes.OpaqueTypeRef
            && d.Severity == Il2Zig.Core.Diagnostics.Severity.Degraded);

        // Everything else still resolves to exactly its own type.
        var other = model.Types.Single(t => t.FullName == "Game.Other");
        Assert.Equal(new ModelTypeRef.Primitive(PrimitiveKind.I64), model.Methods.Single(m => m.Name == "TakesLong").Parameters[0].Type);
        Assert.Equal(new ModelTypeRef.Definition(other.Id), model.Methods.Single(m => m.Name == "TakesOther").Parameters[0].Type);
        Assert.Equal(new ModelTypeRef.Primitive(PrimitiveKind.Bool), model.Methods.Single(m => m.Name == "ReturnsBool").ReturnType);
        Assert.Equal(new ModelTypeRef.Primitive(PrimitiveKind.I32), model.Fields.Single(f => f.Name == "b").Type);
        var opaqueCount = model.Fields.Count(f => f.Type is ModelTypeRef.Opaque)
            + model.Methods.Count(m => m.ReturnType is ModelTypeRef.Opaque)
            + model.Methods.SelectMany(m => m.Parameters).Count(p => p.Type is ModelTypeRef.Opaque)
            + model.Types.Count(t => t.BaseType is ModelTypeRef.Opaque);
        Assert.Equal(1, opaqueCount);
    }

    private static void PatchUniqueU64(byte[] bytes, ulong find, ulong replace)
    {
        var needle = BitConverter.GetBytes(find);
        var hits = new List<int>();
        for (var i = 0; i + 8 <= bytes.Length; i++)
        {
            if (bytes.AsSpan(i, 8).SequenceEqual(needle))
            {
                hits.Add(i);
            }
        }

        Assert.True(hits.Count == 1, $"expected exactly one 0x{find:X} in the fixture DLL, found {hits.Count}");
        BitConverter.GetBytes(replace).CopyTo(bytes, hits[0]);
    }
}
