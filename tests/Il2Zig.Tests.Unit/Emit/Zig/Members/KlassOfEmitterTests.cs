using Il2Zig.Core.Emit.Zig;
using Il2Zig.Core.Model;
using static Il2Zig.Tests.Unit.Emit.Zig.Members.MembersTestModel;

namespace Il2Zig.Tests.Unit.Emit.Zig.Members;

/// <summary>E-7 acceptance: <c>klassOf()</c> for a top-level type and for a nested-type walk.</summary>
public class KlassOfEmitterTests
{
    private static readonly ImageSymbol Img = Image("Game.dll");

    private static string Emit(TypeSymbol type, params TypeSymbol[] others)
    {
        var model = BuildModel(Img, [type, .. others]);
        var ctx = new EmitContext(model, [], ZigEmitOptions.Default);
        var w = new ZigSourceWriter();
        KlassOfEmitter.Emit(type, w, ctx);
        return w.ToString();
    }

    [Fact]
    public void TopLevelType_ResolvesDirectlyByName()
    {
        var type = Type("Game.dll", "Game", "PlayerController", "Game_PlayerController");
        var text = Emit(type);

        Assert.Contains("const __il2zig = struct {", text, StringComparison.Ordinal);
        Assert.Contains("var klass: ?*il2cpp.Il2CppClass = null;", text, StringComparison.Ordinal);
        Assert.Contains("pub fn klassOf() *il2cpp.Il2CppClass {", text, StringComparison.Ordinal);
        Assert.Contains("@atomicLoad(?*il2cpp.Il2CppClass, &__il2zig.klass, .acquire)", text, StringComparison.Ordinal);
        Assert.Contains("il2cpp.classFromName(\"Game.dll\", \"Game\", \"PlayerController\")", text, StringComparison.Ordinal);
        Assert.DoesNotContain("nestedClass", text, StringComparison.Ordinal);
        Assert.Contains("@atomicStore(?*il2cpp.Il2CppClass, &__il2zig.klass, outer, .release);", text, StringComparison.Ordinal);
    }

    [Fact]
    public void GlobalNamespaceType_UsesEmptyNamespace()
    {
        var type = Type("Game.dll", "", "TopLevel", "TopLevel");
        var text = Emit(type);

        Assert.Contains("il2cpp.classFromName(\"Game.dll\", \"\", \"TopLevel\")", text, StringComparison.Ordinal);
    }

    [Fact]
    public void NestedType_WalksThroughNestedClass()
    {
        var outer = Type("Game.dll", "Game", "Outer", "Game_Outer");
        var inner = Type("Game.dll", "Game", "Inner", "Game_Outer_Inner", declaringType: outer.Id);
        var text = Emit(inner, outer);

        Assert.Contains("il2cpp.classFromName(\"Game.dll\", \"Game\", \"Outer\")", text, StringComparison.Ordinal);
        Assert.Contains("il2cpp.nestedClass(outer, \"Inner\")", text, StringComparison.Ordinal);
        Assert.Contains("@atomicStore(?*il2cpp.Il2CppClass, &__il2zig.klass, k, .release);", text, StringComparison.Ordinal);
    }

    [Fact]
    public void DoublyNestedType_WalksTwoLevels()
    {
        var outer = Type("Game.dll", "Game", "Outer", "Game_Outer");
        var mid = Type("Game.dll", "Game", "Mid", "Game_Outer_Mid", declaringType: outer.Id);
        var inner = Type("Game.dll", "Game", "Inner", "Game_Outer_Mid_Inner", declaringType: mid.Id);
        var text = Emit(inner, outer, mid);

        Assert.Contains("il2cpp.classFromName(\"Game.dll\", \"Game\", \"Outer\")", text, StringComparison.Ordinal);
        Assert.Contains("il2cpp.nestedClass(outer, \"Mid\")", text, StringComparison.Ordinal);
        Assert.Contains("il2cpp.nestedClass(n1, \"Inner\")", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ImageOrNamespaceWithQuotes_IsEscaped()
    {
        var type = Type("Weird\"Image.dll", "Ga\"me", "Foo", "Foo");
        var model = BuildModel(Image("Weird\"Image.dll"), type);
        var ctx = new EmitContext(model, [], ZigEmitOptions.Default);
        var w = new ZigSourceWriter();
        KlassOfEmitter.Emit(type, w, ctx);
        var text = w.ToString();

        Assert.Contains("il2cpp.classFromName(\"Weird\\\"Image.dll\", \"Ga\\\"me\", \"Foo\")", text, StringComparison.Ordinal);
    }
}
