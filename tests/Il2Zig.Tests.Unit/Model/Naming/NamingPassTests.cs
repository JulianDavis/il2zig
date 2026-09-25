using System.Collections.Immutable;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Naming;
using Il2Zig.Tests.Unit.Model;
using MB = Il2Zig.Tests.Unit.Model.ModelTestBuilders;

namespace Il2Zig.Tests.Unit.Model.Naming;

/// <summary>I-7: doc 06 §3.3–§3.5's overload suffixing, constructor renaming and collision
/// resolution, run through the whole <see cref="NamingPass"/> over hand-built models. Every row of
/// doc 06 §3.3's table is a test case here.</summary>
public class NamingPassTests
{
    private static SymbolModel SingleTypeModel(string typeName, out TypeId typeId)
    {
        var image = MB.Image("Game.dll");
        var t = MB.Type("Game.dll", "Game", typeName);
        typeId = t.Id;
        return new SymbolModel(MB.Provenance(), [image with { Types = [t.Id] }], [t], [], [], [], []);
    }

    private static NamingResult RunNaming(SymbolModel model, OverloadNaming overload = OverloadNaming.Auto)
        => NamingPass.Run(model, new NamingOptions(overload), new DiagnosticBag());

    // ---- doc 06 §3.3's table, one test per row ------------------------------------------------

    [Fact]
    public void Overload_UniqueName_EmitsBare()
    {
        var model = SingleTypeModel("T", out var typeId);
        var m = MB.Method(typeId, "System.Void", "DoThing", Void(), []);
        model = model with { Methods = [m] };

        var result = RunNaming(model);
        Assert.Equal("DoThing", result.Model.Methods[0].EmitName);
    }

    [Fact]
    public void Overload_Add_Int32_And_String_BothSuffixed()
    {
        var model = SingleTypeModel("T", out var typeId);
        var stringType = MB.Type("mscorlib.dll", "System", "String");
        var addInt = MB.Method(typeId, "System.Void", "Add", Void(), [MB.Param("v", Int32())]);
        var addStr = MB.Method(typeId, "System.Void", "Add", Void(), [MB.Param("v", new TypeRef.Definition(stringType.Id))]);
        model = model with { Types = [.. model.Types, stringType], Methods = [addInt, addStr] };

        var result = RunNaming(model);
        var names = result.Model.Methods.ToDictionary(m => m.Id, m => m.EmitName);
        Assert.Equal("Add__Int32", names[addInt.Id]);
        Assert.Equal("Add__String", names[addStr.Id]);
    }

    [Fact]
    public void Overload_Add_Int32Int32()
    {
        var model = SingleTypeModel("T", out var typeId);
        var m = MB.Method(typeId, "System.Void", "Add", Void(), [MB.Param("a", Int32()), MB.Param("b", Int32())]);
        var m2 = MB.Method(typeId, "System.Void", "Add", Void(), []);
        model = model with { Methods = [m, m2] };

        var result = RunNaming(model);
        var names = result.Model.Methods.ToDictionary(x => x.Id, x => x.EmitName);
        Assert.Equal("Add__Int32_Int32", names[m.Id]);
        Assert.Equal("Add__", names[m2.Id]);
    }

    [Fact]
    public void Overload_Add_ArrayOfItem()
    {
        var model = SingleTypeModel("T", out var typeId);
        var itemType = MB.Type("Game.dll", "Game", "Item");
        var arr = MB.Method(typeId, "System.Void", "Add", Void(),
            [MB.Param("v", new TypeRef.SzArray(new TypeRef.Definition(itemType.Id)))]);
        var noArg = MB.Method(typeId, "System.Void", "Add", Void(), []);
        model = model with { Types = [.. model.Types, itemType], Methods = [arr, noArg] };

        var result = RunNaming(model);
        var names = result.Model.Methods.ToDictionary(x => x.Id, x => x.EmitName);
        Assert.Equal("Add__Item_arr", names[arr.Id]);
    }

    [Fact]
    public void Overload_Add_RefInt32()
    {
        var model = SingleTypeModel("T", out var typeId);
        var refInt = MB.Method(typeId, "System.Void", "Add", Void(),
            [MB.Param("v", new TypeRef.ByRef(Int32()), ParamModifier.Ref)]);
        var noArg = MB.Method(typeId, "System.Void", "Add", Void(), []);
        model = model with { Methods = [refInt, noArg] };

        var result = RunNaming(model);
        var names = result.Model.Methods.ToDictionary(x => x.Id, x => x.EmitName);
        Assert.Equal("Add__ref_Int32", names[refInt.Id]);
    }

    [Fact]
    public void Overload_Add_ListOfItem_GenericInstance()
    {
        var model = SingleTypeModel("T", out var typeId);
        var listType = MB.Type("mscorlib.dll", "System.Collections.Generic", "List`1");
        var itemType = MB.Type("Game.dll", "Game", "Item");
        var generic = MB.Method(typeId, "System.Void", "Add", Void(),
            [MB.Param("v", new TypeRef.GenericInstance(listType.Id, [new TypeRef.Definition(itemType.Id)]))]);
        var noArg = MB.Method(typeId, "System.Void", "Add", Void(), []);
        model = model with { Types = [.. model.Types, listType, itemType], Methods = [generic, noArg] };

        var result = RunNaming(model);
        var names = result.Model.Methods.ToDictionary(x => x.Id, x => x.EmitName);
        Assert.Equal("Add__List_1_Item_", names[generic.Id]);
    }

    [Fact]
    public void OverloadNamingAlways_SuffixesEvenUniqueName()
    {
        var model = SingleTypeModel("T", out var typeId);
        var m = MB.Method(typeId, "System.Void", "DoThing", Void(), []);
        model = model with { Methods = [m] };

        var result = RunNaming(model, OverloadNaming.Always);
        Assert.Equal("DoThing__", result.Model.Methods[0].EmitName);
    }

    // ---- doc 06 §3.4: constructors -------------------------------------------------------------

    [Fact]
    public void Constructor_MapsToUnderscoreCtor()
    {
        var model = SingleTypeModel("T", out var typeId);
        var ctor = MB.Method(typeId, "System.Void", ".ctor", Void(), []);
        model = model with { Methods = [ctor] };

        var result = RunNaming(model);
        Assert.Equal("_ctor", result.Model.Methods[0].EmitName);
    }

    [Fact]
    public void StaticConstructor_MapsToUnderscoreCctor()
    {
        var model = SingleTypeModel("T", out var typeId);
        var cctor = MB.Method(typeId, "System.Void", ".cctor", Void(), []);
        model = model with { Methods = [cctor] };

        var result = RunNaming(model);
        Assert.Equal("_cctor", result.Model.Methods[0].EmitName);
    }

    [Fact]
    public void MultipleConstructors_AllOrNone_GetSuffixed()
    {
        var model = SingleTypeModel("T", out var typeId);
        var c1 = MB.Method(typeId, "System.Void", ".ctor", Void(), []);
        var c2 = MB.Method(typeId, "System.Void", ".ctor", Void(), [MB.Param("v", Int32())]);
        model = model with { Methods = [c1, c2] };

        var result = RunNaming(model);
        var names = result.Model.Methods.ToDictionary(x => x.Id, x => x.EmitName);
        Assert.Equal("_ctor__", names[c1.Id]);
        Assert.Equal("_ctor__Int32", names[c2.Id]);
    }

    // ---- doc 06 §3.5: member-scope collisions ---------------------------------------------------

    [Fact]
    public void Field_NamedFields_CollidesWithReservedMember_GetsUnderscoreSuffix()
    {
        var model = SingleTypeModel("T", out var typeId);
        var f = MB.Field(typeId, "Fields", Int32());
        model = model with { Fields = [f] };

        var result = RunNaming(model);
        Assert.Equal("Fields_", result.Model.Fields[0].EmitName);
        Assert.Contains(result.SymbolsMap, e => e.Kind == "Field" && e.OriginalName == "Fields" && e.EmittedName == "Fields_");
    }

    [Fact]
    public void Method_And_Field_SameRawName_BothInMemberScope_OneGetsSuffixed()
    {
        var model = SingleTypeModel("T", out var typeId);
        var f = MB.Field(typeId, "target", Int32());
        var m = MB.Method(typeId, "System.Void", "target", Void(), []);
        model = model with { Fields = [f], Methods = [m] };

        var result = RunNaming(model);
        var fieldName = result.Model.Fields[0].EmitName;
        var methodName = result.Model.Methods[0].EmitName;
        Assert.NotEqual(fieldName, methodName);
        Assert.True(fieldName is "target" or "target_");
        Assert.True(methodName is "target" or "target_");
    }

    // ---- doc 07 §6 (coordinator review): the __il2zig-prefixed namespace is reserved end to end ---

    [Fact]
    public void Method_NamedWithIl2zigPrefix_NeverKeepsThatEmittedName()
    {
        // klassOf() emits locals named __il2zig_k / __il2zig_outer / __il2zig_n1 (KlassOfEmitter).
        // A C# member whose raw name happens to already be one of those must never be assigned that
        // exact emitted name, or the emitted local inside klassOf() would shadow this member's own
        // sibling declaration and fail to compile for that one type.
        var model = SingleTypeModel("T", out var typeId);
        var m = MB.Method(typeId, "System.Void", "__il2zig_k", Void(), []);
        model = model with { Methods = [m] };

        var result = RunNaming(model);
        var name = result.Model.Methods[0].EmitName!;
        Assert.False(name.StartsWith("__il2zig", StringComparison.Ordinal), $"got {name}");
    }

    [Fact]
    public void MembersNamed_k_outer_n1_And_Il2zigK_AllResolveToNonReservedDistinctNames()
    {
        // The exact hazard the coordinator flagged: an obfuscated game with sibling members named
        // "k", "outer", "n1", and (adversarially) "__il2zig_k" on the very type whose klassOf() we
        // emit. None of these may end up starting with "__il2zig", and all four must be distinct
        // members-scope names.
        var model = SingleTypeModel("T", out var typeId);
        var k = MB.Method(typeId, "System.Void", "k", Void(), []);
        var outer = MB.Method(typeId, "System.Void", "outer", Void(), []);
        var n1 = MB.Method(typeId, "System.Void", "n1", Void(), []);
        var reserved = MB.Method(typeId, "System.Void", "__il2zig_k", Void(),
            [MB.Param("v", Int32())]); // distinct signature so overload naming doesn't collide k vs __il2zig_k by accident
        model = model with { Methods = [k, outer, n1, reserved] };

        var result = RunNaming(model);
        var names = result.Model.Methods.ToDictionary(x => x.Id, x => x.EmitName!);

        Assert.Equal("k", names[k.Id]);
        Assert.Equal("outer", names[outer.Id]);
        Assert.Equal("n1", names[n1.Id]);
        Assert.False(names[reserved.Id].StartsWith("__il2zig", StringComparison.Ordinal), $"got {names[reserved.Id]}");

        var distinct = names.Values.ToHashSet(StringComparer.Ordinal);
        Assert.Equal(names.Count, distinct.Count);
    }

    // ---- doc 06 §3.5 / doc 07 §2.3: flat-scope collisions ---------------------------------------

    [Fact]
    public void FlatName_NoCollision_IsNamespaceUnderscoreJoinedName()
    {
        var image = MB.Image("Game.dll");
        var t = MB.Type("Game.dll", "Game.Systems", "Inventory");
        var model = new SymbolModel(MB.Provenance(), [image with { Types = [t.Id] }], [t], [], [], [], []);

        var result = NamingPass.Run(model, NamingOptions.Default, new DiagnosticBag());
        Assert.Equal("Game_Systems_Inventory", result.Model.Types[0].FlatName);
    }

    [Fact]
    public void FlatName_NestedType_FoldsDeclaringTypeIntoName()
    {
        var image = MB.Image("Game.dll");
        var outer = MB.Type("Game.dll", "Game", "Outer");
        var inner = MB.Type("Game.dll", "Game", "Inner", declaringType: outer.Id);
        var model = new SymbolModel(
            MB.Provenance(), [image with { Types = [outer.Id, inner.Id] }], [outer, inner], [], [], [], []);

        var result = NamingPass.Run(model, NamingOptions.Default, new DiagnosticBag());
        var innerFlat = result.Model.Types.Single(t => t.Id == inner.Id).FlatName;
        Assert.Equal("Game_Outer_Inner", innerFlat);
    }

    [Fact]
    public void FlatName_SameFullNameDifferentAssemblies_SortedFirstKeepsBareName()
    {
        var imageA = MB.Image("Alpha.dll"); // sorts first
        var imageB = MB.Image("Zed.dll");
        var typeA = MB.Type("Alpha.dll", "Game", "Item");
        var typeB = MB.Type("Zed.dll", "Game", "Item");
        var model = new SymbolModel(
            MB.Provenance(),
            [imageA with { Types = [typeA.Id] }, imageB with { Types = [typeB.Id] }],
            [typeA, typeB], [], [], [], []);

        var result = NamingPass.Run(model, NamingOptions.Default, new DiagnosticBag());
        var flatA = result.Model.Types.Single(t => t.Id == typeA.Id).FlatName;
        var flatB = result.Model.Types.Single(t => t.Id == typeB.Id).FlatName;
        Assert.Equal("Game_Item", flatA);
        Assert.Equal("Zed_Game_Item", flatB);
    }

    [Fact]
    public void FlatName_DotUnderscoreAmbiguity_SameImage_ResolvedBySuffix()
    {
        // Game.Player_Controller vs Game_Player.Controller both -> "Game_Player_Controller".
        var image = MB.Image("Game.dll");
        var t1 = MB.Type("Game.dll", "Game", "Player_Controller");
        var t2 = MB.Type("Game.dll", "Game_Player", "Controller");
        var model = new SymbolModel(
            MB.Provenance(), [image with { Types = [t1.Id, t2.Id] }], [t1, t2], [], [], [], []);

        var result = NamingPass.Run(model, NamingOptions.Default, new DiagnosticBag());
        var flat1 = result.Model.Types.Single(t => t.Id == t1.Id).FlatName;
        var flat2 = result.Model.Types.Single(t => t.Id == t2.Id).FlatName;
        Assert.NotEqual(flat1, flat2);
        Assert.True(flat1 == "Game_Player_Controller" || flat2 == "Game_Player_Controller");
        Assert.True(flat1 is "Game_Player_Controller" or "Game_Player_Controller_" or "Game_Player_Controller_2");
        Assert.True(flat2 is "Game_Player_Controller" or "Game_Player_Controller_" or "Game_Player_Controller_2");
    }

    // ---- diagnostics ------------------------------------------------------------------------------

    [Fact]
    public void RenameSummary_IsAlwaysReported_EvenWithZeroRenames()
    {
        var image = MB.Image("Game.dll");
        var t = MB.Type("Game.dll", "Game", "Simple");
        var model = new SymbolModel(MB.Provenance(), [image with { Types = [t.Id] }], [t], [], [], [], []);
        var bag = new DiagnosticBag();

        NamingPass.Run(model, NamingOptions.Default, bag);

        Assert.Contains(bag, d => d.Code == DiagnosticCodes.NamingRenameSummary && d.Severity == Severity.Info);
    }

    [Fact]
    public void RenameRateHigh_Warns_WhenManySuffixCollisions()
    {
        // 20 types, each with one field literally named "Fields" -- each collides with its own
        // type's reserved-member-name list (member scope, always a _/_N suffix rename, never an
        // image-prefix one) independently of every other type. 20 suffix renames out of
        // 20 types + 20 fields = 40 total symbols is 50%, well over the 0.1% threshold.
        var image = MB.Image("Game.dll");
        var allTypes = new List<TypeSymbol>();
        var allFields = new List<FieldSymbol>();
        for (var i = 0; i < 20; i++)
        {
            var t = MB.Type("Game.dll", "Game", $"Type{i}");
            var f = MB.Field(t.Id, "Fields", Int32());
            t = t with { Fields = [f.Id] };
            allTypes.Add(t);
            allFields.Add(f);
        }

        var model = new SymbolModel(
            MB.Provenance(), [image with { Types = [.. allTypes.Select(t => t.Id)] }],
            [.. allTypes], [], [.. allFields], [], []);
        var bag = new DiagnosticBag();
        NamingPass.Run(model, NamingOptions.Default, bag);

        Assert.Contains(bag, d => d.Code == DiagnosticCodes.NamingRenameRateHigh && d.Severity == Severity.Warning);
        Assert.Contains(bag, d => d.Code == DiagnosticCodes.NamingRenameSummary
            && d.Message.Contains("20 _/_N suffix", StringComparison.Ordinal)
            && d.Message.Contains("0 image-prefix", StringComparison.Ordinal));
    }

    [Fact]
    public void RenameRateHigh_DoesNotWarn_WhenOnlyImagePrefixRenames()
    {
        // Coordinator review (M3): the same full name colliding across many images (e.g. every
        // image's own <Module>, or Sentry-style shimmed BCL type names) is entirely handled by the
        // doc 06 §3.5 step-1 image prefix and must NOT count toward the >0.1% warning -- it is the
        // design's expected, common-case handling, not a sign of a systematic naming problem.
        var images = new List<ImageSymbol>();
        var allTypes = new List<TypeSymbol>();
        for (var i = 0; i < 20; i++)
        {
            var imgName = $"Img{i:D2}.dll";
            var img = MB.Image(imgName);
            var t = MB.Type(imgName, "Game", "Item");
            images.Add(img with { Types = [t.Id] });
            allTypes.Add(t);
        }

        var model = new SymbolModel(MB.Provenance(), [.. images], [.. allTypes], [], [], [], []);
        var bag = new DiagnosticBag();
        NamingPass.Run(model, NamingOptions.Default, bag);

        Assert.Contains(bag, d => d.Code == DiagnosticCodes.NamingRenameSummary
            && d.Message.Contains("19 image-prefix", StringComparison.Ordinal));
        Assert.DoesNotContain(bag, d => d.Code == DiagnosticCodes.NamingRenameRateHigh);
    }

    // ---- determinism ------------------------------------------------------------------------------

    [Fact]
    public void Determinism_ShuffledInput_ProducesIdenticalNames()
    {
        var image = MB.Image("Game.dll");
        var t1 = MB.Type("Game.dll", "Game", "Player_Controller");
        var t2 = MB.Type("Game.dll", "Game_Player", "Controller");
        var t3 = MB.Type("Game.dll", "Game", "Item");
        var m1 = MB.Method(t3.Id, "System.Void", "Add", Void(), [MB.Param("v", Int32())]);
        var m2 = MB.Method(t3.Id, "System.Void", "Add", Void(), []);
        var f1 = MB.Field(t3.Id, "Fields", Int32());

        SymbolModel Build(TypeSymbol[] types, MethodSymbol[] methods, FieldSymbol[] fields) => new(
            MB.Provenance(), [image with { Types = [.. types.Select(x => x.Id)] }],
            [.. types], [.. methods], [.. fields], [], []);

        var original = Build([t1, t2, t3], [m1, m2], [f1]);
        var shuffled = Build([t3, t1, t2], [m2, m1], [f1]);

        var r1 = NamingPass.Run(original, NamingOptions.Default, new DiagnosticBag());
        var r2 = NamingPass.Run(shuffled, NamingOptions.Default, new DiagnosticBag());

        var flat1 = r1.Model.Types.ToDictionary(t => t.Id, t => t.FlatName);
        var flat2 = r2.Model.Types.ToDictionary(t => t.Id, t => t.FlatName);
        Assert.Equal(flat1, flat2);

        var methodNames1 = r1.Model.Methods.ToDictionary(m => m.Id, m => m.EmitName);
        var methodNames2 = r2.Model.Methods.ToDictionary(m => m.Id, m => m.EmitName);
        Assert.Equal(methodNames1, methodNames2);
    }

    [Fact]
    public void Determinism_RunTwice_IdenticalResult()
    {
        var model = SingleTypeModel("T", out var typeId);
        var m = MB.Method(typeId, "System.Void", "Add", Void(), [MB.Param("v", Int32())]);
        var m2 = MB.Method(typeId, "System.Void", "Add", Void(), []);
        model = model with { Methods = [m, m2] };

        var r1 = RunNaming(model);
        var r2 = RunNaming(model);

        Assert.Equal(
            r1.Model.Methods.Select(x => x.EmitName),
            r2.Model.Methods.Select(x => x.EmitName));
    }

    // ---- doc 06 §3.3: conversion operators encode their return type ------------------------------

    private static TypeRef.Primitive Prim(PrimitiveKind kind) => new(kind);

    [Theory]
    [InlineData("op_Implicit")]
    [InlineData("op_Explicit")]
    public void ConversionOperators_DifferingOnlyByReturnType_GetDistinctNames_NotCollisionSuffixes(string op)
    {
        var model = SingleTypeModel("T", out var typeId);
        var toInt = MB.Method(typeId, "System.Int32", op, Prim(PrimitiveKind.I32), [MB.Param("v", Prim(PrimitiveKind.F32))]);
        var toLong = MB.Method(typeId, "System.Int64", op, Prim(PrimitiveKind.I64), [MB.Param("v", Prim(PrimitiveKind.F32))]);
        model = model with { Methods = [toInt, toLong] };

        var result = RunNaming(model);

        var names = result.Model.Methods.ToDictionary(x => x.Id, x => x.EmitName);
        Assert.Equal(op + "__Single_to_Int32", names[toInt.Id]);
        Assert.Equal(op + "__Single_to_Int64", names[toLong.Id]);
        Assert.Empty(result.SymbolsMap); // an overload suffix, not a collision rename
    }

    [Fact]
    public void ConversionOperators_SameShortNameInTwoNamespaces_PrependNamespaceSegments_ReturnTypeIncluded()
    {
        // op_Explicit(A.Foo) -> B.Foo and op_Explicit(B.Foo) -> A.Foo. With short names alone both
        // would be op_Explicit__Foo_to_Foo; the return type is disambiguated with the parameters.
        var model = SingleTypeModel("T", out var typeId);
        var aFoo = MB.Type("Game.dll", "A", "Foo");
        var bFoo = MB.Type("Game.dll", "B", "Foo");
        var aToB = MB.Method(typeId, "B.Foo", "op_Explicit", new TypeRef.Definition(bFoo.Id), [MB.Param("v", new TypeRef.Definition(aFoo.Id))]);
        var bToA = MB.Method(typeId, "A.Foo", "op_Explicit", new TypeRef.Definition(aFoo.Id), [MB.Param("v", new TypeRef.Definition(bFoo.Id))]);
        model = model with { Types = [.. model.Types, aFoo, bFoo], Methods = [aToB, bToA] };

        var result = RunNaming(model);

        var names = result.Model.Methods.ToDictionary(x => x.Id, x => x.EmitName);
        Assert.Equal("op_Explicit__A_Foo_to_B_Foo", names[aToB.Id]);
        Assert.Equal("op_Explicit__B_Foo_to_A_Foo", names[bToA.Id]);
    }

    [Fact]
    public void ConversionOperators_IdenticalSignatures_StillFallThroughToCollisionSuffix()
    {
        // Not expressible in C#, possible in IL (a modreq the metadata drops): the §3.5 resolver
        // still makes them unique.
        var model = SingleTypeModel("T", out var typeId);
        var a = MB.Method(typeId, "System.Int32", "op_Implicit", Prim(PrimitiveKind.I32), [MB.Param("v", Prim(PrimitiveKind.F32))]);
        var b = a with { Id = new MethodId("ffffffffffffffff") };
        model = model with { Methods = [a, b] };

        var result = RunNaming(model);

        var names = result.Model.Methods.Select(x => x.EmitName!).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["op_Implicit__Single_to_Int32", "op_Implicit__Single_to_Int32_"], names); // §3.5 step 2
        Assert.Single(result.SymbolsMap);
    }

    [Fact]
    public void ConversionOperator_UniqueName_IsBareInAuto_AndCarriesReturnTypeInAlways()
    {
        var model = SingleTypeModel("T", out var typeId);
        var m = MB.Method(typeId, "System.Int32", "op_Implicit", Prim(PrimitiveKind.I32), [MB.Param("v", Prim(PrimitiveKind.F32))]);
        model = model with { Methods = [m] };

        Assert.Equal("op_Implicit", RunNaming(model).Model.Methods[0].EmitName);
        Assert.Equal("op_Implicit__Single_to_Int32", RunNaming(model, OverloadNaming.Always).Model.Methods[0].EmitName);
    }

    [Fact]
    public void OtherOperators_AreUnchanged_ParametersOnly()
    {
        var model = SingleTypeModel("T", out var typeId);
        var add1 = MB.Method(typeId, "System.Int32", "op_Addition", Prim(PrimitiveKind.I32), [MB.Param("a", Int32()), MB.Param("b", Int32())]);
        var add2 = MB.Method(typeId, "System.Int64", "op_Addition", Prim(PrimitiveKind.I64), [MB.Param("a", Prim(PrimitiveKind.I64))]);
        model = model with { Methods = [add1, add2] };

        var names = RunNaming(model).Model.Methods.ToDictionary(x => x.Id, x => x.EmitName);
        Assert.Equal("op_Addition__Int32_Int32", names[add1.Id]);
        Assert.Equal("op_Addition__Int64", names[add2.Id]);
    }

    // ---- helpers ------------------------------------------------------------------------------

    private static TypeRef.Primitive Void() => new(PrimitiveKind.Void);

    private static TypeRef.Primitive Int32() => new(PrimitiveKind.I32);
}
