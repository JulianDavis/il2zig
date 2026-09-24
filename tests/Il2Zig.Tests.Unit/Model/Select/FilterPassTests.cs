using System.Collections.Immutable;
using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Select;
using Il2Zig.Tests.Unit.Model;
using MB = Il2Zig.Tests.Unit.Model.ModelTestBuilders;

namespace Il2Zig.Tests.Unit.Model.Select;

/// <summary>I-8: <see cref="FilterPass"/> over hand-built models -- every depth value, and the
/// three built-in presets' image selection (Q4, doc 13).</summary>
public class FilterPassTests
{
    private static readonly TypeRef Int32 = new TypeRef.Primitive(PrimitiveKind.I32);

    [Fact]
    public void ExcludedType_Emission_IsNone()
    {
        var image = MB.Image("Game.dll");
        var included = MB.Type("Game.dll", "Game", "Included");
        var excluded = MB.Type("Game.dll", "Game", "Excluded");
        var model = new SymbolModel(
            MB.Provenance(), [image with { Types = [included.Id, excluded.Id] }],
            [included, excluded], [], [], [], []);

        var options = new SelectOptions(SelectPreset.Custom, ["Game"], ["Game.Included"], [], SelectDepth.None);
        var result = FilterPass.Run(model, options);

        Assert.Equal(Emission.Full, result.Types.Single(t => t.Id == included.Id).Emit);
        Assert.Equal(Emission.None, result.Types.Single(t => t.Id == excluded.Id).Emit);
    }

    [Fact]
    public void Depth_None_ReferencedButExcludedType_StaysNone()
    {
        var image = MB.Image("Game.dll");
        var referenced = MB.Type("Game.dll", "Game", "Referenced");
        var field = MB.Field(default, "target", new TypeRef.Definition(referenced.Id));
        var included = MB.Type("Game.dll", "Game", "Included", fields: [field.Id]);
        field = field with { DeclaringType = included.Id };

        var model = new SymbolModel(
            MB.Provenance(), [image with { Types = [included.Id, referenced.Id] }],
            [included, referenced], [], [field], [], []);

        var options = new SelectOptions(SelectPreset.Custom, ["Game"], ["Game.Included"], [], SelectDepth.None);
        var result = FilterPass.Run(model, options);

        Assert.Equal(Emission.Full, result.Types.Single(t => t.Id == included.Id).Emit);
        Assert.Equal(Emission.None, result.Types.Single(t => t.Id == referenced.Id).Emit);
    }

    [Fact]
    public void Depth_Signatures_ReferencedType_BecomesLayoutOnly_NotTransitive()
    {
        var image = MB.Image("Game.dll");
        var farType = MB.Type("Game.dll", "Game", "Far"); // referenced only by "Referenced", not by "Included"
        var referencedField = MB.Field(default, "far", new TypeRef.Definition(farType.Id));
        var referenced = MB.Type("Game.dll", "Game", "Referenced", fields: [referencedField.Id]);
        referencedField = referencedField with { DeclaringType = referenced.Id };

        var includedField = MB.Field(default, "target", new TypeRef.Definition(referenced.Id));
        var included = MB.Type("Game.dll", "Game", "Included", fields: [includedField.Id]);
        includedField = includedField with { DeclaringType = included.Id };

        var model = new SymbolModel(
            MB.Provenance(), [image with { Types = [included.Id, referenced.Id, farType.Id] }],
            [included, referenced, farType], [], [includedField, referencedField], [], []);

        var options = new SelectOptions(SelectPreset.Custom, ["Game"], ["Game.Included"], [], SelectDepth.Signatures);
        var result = FilterPass.Run(model, options);

        Assert.Equal(Emission.Full, result.Types.Single(t => t.Id == included.Id).Emit);
        Assert.Equal(Emission.LayoutOnly, result.Types.Single(t => t.Id == referenced.Id).Emit);
        // "Far" is referenced by "Referenced" (LayoutOnly), not by "Included" (Full) -- one hop only.
        Assert.Equal(Emission.None, result.Types.Single(t => t.Id == farType.Id).Emit);
    }

    [Fact]
    public void Depth_Transitive_PullsInFullClosure()
    {
        var image = MB.Image("Game.dll");
        var farType = MB.Type("Game.dll", "Game", "Far");
        var referencedField = MB.Field(default, "far", new TypeRef.Definition(farType.Id));
        var referenced = MB.Type("Game.dll", "Game", "Referenced", fields: [referencedField.Id]);
        referencedField = referencedField with { DeclaringType = referenced.Id };

        var includedField = MB.Field(default, "target", new TypeRef.Definition(referenced.Id));
        var included = MB.Type("Game.dll", "Game", "Included", fields: [includedField.Id]);
        includedField = includedField with { DeclaringType = included.Id };

        var model = new SymbolModel(
            MB.Provenance(), [image with { Types = [included.Id, referenced.Id, farType.Id] }],
            [included, referenced, farType], [], [includedField, referencedField], [], []);

        var options = new SelectOptions(SelectPreset.Custom, ["Game"], ["Game.Included"], [], SelectDepth.Transitive);
        var result = FilterPass.Run(model, options);

        Assert.Equal(Emission.Full, result.Types.Single(t => t.Id == included.Id).Emit);
        Assert.Equal(Emission.Full, result.Types.Single(t => t.Id == referenced.Id).Emit);
        Assert.Equal(Emission.Full, result.Types.Single(t => t.Id == farType.Id).Emit);
    }

    [Fact]
    public void Referenced_IncludesGenericArgumentsArrayElementsAndBaseType()
    {
        var image = MB.Image("Game.dll");
        var argType = MB.Type("Game.dll", "Game", "Arg");
        var elemType = MB.Type("Game.dll", "Game", "Elem");
        var baseType = MB.Type("Game.dll", "Game", "Base");
        var listType = MB.Type("mscorlib.dll", "System.Collections.Generic", "List`1");

        var field1 = MB.Field(default, "list",
            new TypeRef.GenericInstance(listType.Id, [new TypeRef.Definition(argType.Id)]));
        var field2 = MB.Field(default, "arr", new TypeRef.SzArray(new TypeRef.Definition(elemType.Id)));
        var included = MB.Type(
            "Game.dll", "Game", "Included",
            baseType: new TypeRef.Definition(baseType.Id),
            fields: [field1.Id, field2.Id]);
        field1 = field1 with { DeclaringType = included.Id };
        field2 = field2 with { DeclaringType = included.Id };

        var allTypes = new[] { included, argType, elemType, baseType, listType };
        var model = new SymbolModel(
            MB.Provenance(), [image with { Types = [.. allTypes.Select(t => t.Id)] }],
            [.. allTypes], [], [field1, field2], [], []);

        var options = new SelectOptions(SelectPreset.Custom, ["Game"], ["Game.Included"], [], SelectDepth.Signatures);
        var result = FilterPass.Run(model, options);

        Assert.Equal(Emission.LayoutOnly, result.Types.Single(t => t.Id == argType.Id).Emit);
        Assert.Equal(Emission.LayoutOnly, result.Types.Single(t => t.Id == elemType.Id).Emit);
        Assert.Equal(Emission.LayoutOnly, result.Types.Single(t => t.Id == baseType.Id).Emit);
        Assert.Equal(Emission.LayoutOnly, result.Types.Single(t => t.Id == listType.Id).Emit);
    }

    [Fact]
    public void Exclude_TakesPrecedenceOverInclude()
    {
        var image = MB.Image("Game.dll");
        var t = MB.Type("Game.dll", "Game", "<>c__DisplayClass0_0");
        var model = new SymbolModel(MB.Provenance(), [image with { Types = [t.Id] }], [t], [], [], [], []);

        var options = new SelectOptions(SelectPreset.Custom, ["Game"], ["*"], ["*__DisplayClass*"], SelectDepth.None);
        var result = FilterPass.Run(model, options);

        Assert.Equal(Emission.None, result.Types.Single().Emit);
    }

    // ---- doc 06 §6.3: by-value layout closure (struct/enum fields are embedded, not referenced) ---

    [Fact]
    public void ByValueClosure_Signatures_ChainThroughLayoutOnlyStruct_ReachesSecondHop()
    {
        // Game.A (Full, selected) has a field `B b` (struct -> LayoutOnly under depth=signatures'
        // ordinary one-hop rule). B has a field `C c` (struct). Without the closure, C stays None
        // and B (LayoutOnly) can't be laid out -- the closure must walk B's fields too, even though
        // B itself was only reached via the by-value rule, not the original selection.
        var image = MB.Image("Game.dll");
        var typeC = MB.Type("Game.dll", "Game", "C", kind: TypeKind.Struct);
        var fieldBc = MB.Field(default, "c", new TypeRef.Definition(typeC.Id));
        var typeB = MB.Type("Game.dll", "Game", "B", kind: TypeKind.Struct, fields: [fieldBc.Id]);
        fieldBc = fieldBc with { DeclaringType = typeB.Id };
        var fieldAb = MB.Field(default, "b", new TypeRef.Definition(typeB.Id));
        var typeA = MB.Type("Game.dll", "Game", "A", fields: [fieldAb.Id]);
        fieldAb = fieldAb with { DeclaringType = typeA.Id };

        var allTypes = new[] { typeA, typeB, typeC };
        var model = new SymbolModel(
            MB.Provenance(), [image with { Types = [.. allTypes.Select(t => t.Id)] }],
            [.. allTypes], [], [fieldAb, fieldBc], [], []);

        var options = new SelectOptions(SelectPreset.Custom, ["Game"], ["Game.A"], [], SelectDepth.Signatures);
        var result = FilterPass.Run(model, options);

        Assert.Equal(Emission.Full, result.Types.Single(t => t.Id == typeA.Id).Emit);
        Assert.Equal(Emission.LayoutOnly, result.Types.Single(t => t.Id == typeB.Id).Emit);
        Assert.Equal(Emission.LayoutOnly, result.Types.Single(t => t.Id == typeC.Id).Emit);
    }

    [Fact]
    public void ByValueClosure_DepthNone_CrossImageStructField_StillGetsLayoutOnly()
    {
        // depth=none would normally leave a referenced-but-excluded type at None; a by-value struct
        // field from a wholly excluded image must still be pulled in, or the Full type can't be
        // laid out at all -- this is the "overrides depth=none" case.
        var gameImage = MB.Image("Game.dll");
        var otherImage = MB.Image("Other.dll");
        var structType = MB.Type("Other.dll", "Other", "Vec3", kind: TypeKind.Struct);
        var field = MB.Field(default, "position", new TypeRef.Definition(structType.Id));
        var included = MB.Type("Game.dll", "Game", "Included", fields: [field.Id]);
        field = field with { DeclaringType = included.Id };

        var model = new SymbolModel(
            MB.Provenance(),
            [gameImage with { Types = [included.Id] }, otherImage with { Types = [structType.Id] }],
            [included, structType], [], [field], [], []);

        var options = new SelectOptions(SelectPreset.Custom, ["Game"], ["*"], [], SelectDepth.None);
        var result = FilterPass.Run(model, options);

        Assert.Equal(Emission.Full, result.Types.Single(t => t.Id == included.Id).Emit);
        Assert.Equal(Emission.LayoutOnly, result.Types.Single(t => t.Id == structType.Id).Emit);
    }

    [Fact]
    public void ByValueClosure_CycleThroughPointer_Terminates()
    {
        // A pointer field breaks the by-value chain, so it must not be walked -- and even if it
        // were, a cycle through it (A -> *B, B -> *A) must not hang the closure.
        var image = MB.Image("Game.dll");
        var typeAId = StableIds.Type("Game.dll", "Game.A");
        var typeBId = StableIds.Type("Game.dll", "Game.B");

        var fieldAtoB = MB.Field(default, "b", new TypeRef.Pointer(new TypeRef.Definition(typeBId)));
        var fieldBtoA = MB.Field(default, "a", new TypeRef.Pointer(new TypeRef.Definition(typeAId)));
        var typeA = MB.Type("Game.dll", "Game", "A", kind: TypeKind.Struct, fields: [fieldAtoB.Id]);
        var typeB = MB.Type("Game.dll", "Game", "B", kind: TypeKind.Struct, fields: [fieldBtoA.Id]);
        fieldAtoB = fieldAtoB with { DeclaringType = typeA.Id };
        fieldBtoA = fieldBtoA with { DeclaringType = typeB.Id };

        var model = new SymbolModel(
            MB.Provenance(), [image with { Types = [typeA.Id, typeB.Id] }], [typeA, typeB],
            [], [fieldAtoB, fieldBtoA], [], []);

        var options = new SelectOptions(SelectPreset.Custom, ["Game"], ["Game.A"], [], SelectDepth.None);
        var result = FilterPass.Run(model, options); // must return, not hang

        Assert.Equal(Emission.Full, result.Types.Single(t => t.Id == typeA.Id).Emit);
        // B is only reachable through a pointer, which breaks the by-value chain -- stays excluded.
        Assert.Equal(Emission.None, result.Types.Single(t => t.Id == typeB.Id).Emit);
    }

    [Fact]
    public void ByValueClosure_ReferenceTypeField_DoesNotPullTypeIn_UnderDepthNone()
    {
        var image = MB.Image("Game.dll");
        var refType = MB.Type("Game.dll", "Game", "Widget", kind: TypeKind.Class); // a reference type
        var field = MB.Field(default, "widget", new TypeRef.Definition(refType.Id));
        var included = MB.Type("Game.dll", "Game", "Included", fields: [field.Id]);
        field = field with { DeclaringType = included.Id };

        var model = new SymbolModel(
            MB.Provenance(), [image with { Types = [included.Id, refType.Id] }],
            [included, refType], [], [field], [], []);

        var options = new SelectOptions(SelectPreset.Custom, ["Game"], ["Game.Included"], [], SelectDepth.None);
        var result = FilterPass.Run(model, options);

        Assert.Equal(Emission.Full, result.Types.Single(t => t.Id == included.Id).Emit);
        Assert.Equal(Emission.None, result.Types.Single(t => t.Id == refType.Id).Emit);
    }

    [Fact]
    public void ByValueClosure_GenericInstance_OpenStructType_GetsLayoutOnly_ArgumentsDoNot()
    {
        var image = MB.Image("Game.dll");
        var argType = MB.Type("Game.dll", "Game", "Arg", kind: TypeKind.Class);
        var structOpen = MB.Type("Game.dll", "Game", "Pair`2", kind: TypeKind.Struct);
        var field = MB.Field(default, "pair", new TypeRef.GenericInstance(structOpen.Id, [new TypeRef.Definition(argType.Id)]));
        var included = MB.Type("Game.dll", "Game", "Included", fields: [field.Id]);
        field = field with { DeclaringType = included.Id };

        var model = new SymbolModel(
            MB.Provenance(), [image with { Types = [included.Id, structOpen.Id, argType.Id] }],
            [included, structOpen, argType], [], [field], [], []);

        var options = new SelectOptions(SelectPreset.Custom, ["Game"], ["Game.Included"], [], SelectDepth.None);
        var result = FilterPass.Run(model, options);

        Assert.Equal(Emission.Full, result.Types.Single(t => t.Id == included.Id).Emit);
        Assert.Equal(Emission.LayoutOnly, result.Types.Single(t => t.Id == structOpen.Id).Emit);
        // arguments are approximate regardless (doc 06 §1.1) and are deliberately not walked.
        Assert.Equal(Emission.None, result.Types.Single(t => t.Id == argType.Id).Emit);
    }

    // ---- presets (Q4) --------------------------------------------------------------------------

    private static SymbolModel EthyrialLikeModel(out ImageId gameImage, out ImageId coreModule, out ImageId mscorlib)
    {
        var game = MB.Image("Game.dll");
        var core = MB.Image("UnityEngine.CoreModule.dll");
        var mscorlibImg = MB.Image("mscorlib.dll");
        gameImage = game.Id;
        coreModule = core.Id;
        mscorlib = mscorlibImg.Id;

        var gameType = MB.Type("Game.dll", "Game", "PlayerController");
        var coreType = MB.Type("UnityEngine.CoreModule.dll", "UnityEngine", "Transform");
        var mscorlibType = MB.Type("mscorlib.dll", "System", "Object");

        return new SymbolModel(
            MB.Provenance(),
            [game with { Types = [gameType.Id] }, core with { Types = [coreType.Id] }, mscorlibImg with { Types = [mscorlibType.Id] }],
            [gameType, coreType, mscorlibType], [], [], [], []);
    }

    [Fact]
    public void Preset_Game_IncludesNonFrameworkImages_AndCoreModule_ExcludesOtherFramework()
    {
        var model = EthyrialLikeModel(out var gameImage, out var coreModule, out var mscorlib);
        var result = FilterPass.Run(model, SelectOptions.Game);

        Assert.Equal(Emission.Full, result.Types.Single(t => t.Image == gameImage).Emit);
        Assert.Equal(Emission.Full, result.Types.Single(t => t.Image == coreModule).Emit);
        Assert.Equal(Emission.None, result.Types.Single(t => t.Image == mscorlib).Emit);
    }

    [Fact]
    public void Preset_Minimal_ExcludesCoreModuleToo()
    {
        var model = EthyrialLikeModel(out var gameImage, out var coreModule, out var mscorlib);
        var result = FilterPass.Run(model, SelectOptions.Minimal);

        Assert.Equal(Emission.Full, result.Types.Single(t => t.Image == gameImage).Emit);
        Assert.Equal(Emission.None, result.Types.Single(t => t.Image == coreModule).Emit);
        Assert.Equal(Emission.None, result.Types.Single(t => t.Image == mscorlib).Emit);
    }

    [Fact]
    public void Preset_All_IncludesEverything()
    {
        var model = EthyrialLikeModel(out _, out _, out _);
        var result = FilterPass.Run(model, SelectOptions.All);

        Assert.All(result.Types, t => Assert.Equal(Emission.Full, t.Emit));
    }

    [Theory]
    [InlineData("mscorlib")]
    [InlineData("netstandard")]
    [InlineData("System")]
    [InlineData("System.Core")]
    [InlineData("Mono.Security")]
    [InlineData("Microsoft.CSharp")]
    [InlineData("Unity.TextMeshPro")]
    [InlineData("UnityEngine")]
    [InlineData("UnityEngine.PhysicsModule")]
    public void FrameworkImages_ClassifiesKnownFrameworkNames(string imageName)
        => Assert.True(FrameworkImages.IsFramework(imageName));

    [Theory]
    [InlineData("Game")]
    [InlineData("RPGLibrary")]
    [InlineData("AdministrationTools")]
    public void FrameworkImages_DoesNotClassifyGameImages(string imageName)
        => Assert.False(FrameworkImages.IsFramework(imageName));

    [Fact]
    public void ImageNames_StripsExtension()
    {
        Assert.Equal("Game", ImageNames.WithoutExtension("Game.dll"));
        Assert.Equal("System.Private.CoreLib", ImageNames.WithoutExtension("System.Private.CoreLib.dll"));
        Assert.Equal("NoExtension", ImageNames.WithoutExtension("NoExtension"));
    }

    [Fact]
    public void ImageNames_SanitizedForFlatNamePrefix_ReplacesDots()
        => Assert.Equal("System_Private_CoreLib", ImageNames.SanitizedForFlatNamePrefix("System.Private.CoreLib.dll"));
}
