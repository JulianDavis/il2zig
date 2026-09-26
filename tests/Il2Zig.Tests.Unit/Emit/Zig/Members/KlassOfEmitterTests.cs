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
        Assert.Contains("@atomicStore(?*il2cpp.Il2CppClass, &__il2zig.klass, __il2zig_outer, .release);", text, StringComparison.Ordinal);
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
        Assert.Contains("il2cpp.nestedClass(__il2zig_outer, \"Inner\")", text, StringComparison.Ordinal);
        Assert.Contains("@atomicStore(?*il2cpp.Il2CppClass, &__il2zig.klass, __il2zig_k, .release);", text, StringComparison.Ordinal);
    }

    [Fact]
    public void DoublyNestedType_WalksTwoLevels()
    {
        var outer = Type("Game.dll", "Game", "Outer", "Game_Outer");
        var mid = Type("Game.dll", "Game", "Mid", "Game_Outer_Mid", declaringType: outer.Id);
        var inner = Type("Game.dll", "Game", "Inner", "Game_Outer_Mid_Inner", declaringType: mid.Id);
        var text = Emit(inner, outer, mid);

        Assert.Contains("il2cpp.classFromName(\"Game.dll\", \"Game\", \"Outer\")", text, StringComparison.Ordinal);
        Assert.Contains("il2cpp.nestedClass(__il2zig_outer, \"Mid\")", text, StringComparison.Ordinal);
        Assert.Contains("il2cpp.nestedClass(__il2zig_n1, \"Inner\")", text, StringComparison.Ordinal);
    }

    [Fact]
    public void HostileMemberNames_DoNotChangeGeneratedLocalNames()
    {
        // The klassOf() locals are always __il2zig_-prefixed regardless of the type's own member
        // names — even when the game has members literally named "k", "outer", "n1" or
        // "__il2zig_k" (obfuscated games routinely produce short/adversarial names). Those names
        // never appear as C# members in klassOf's own emitted text since klassOf takes no
        // parameters and declares no C#-sourced locals; this test exists to document and pin the
        // fixed, never-colliding vocabulary klassOf uses. See NamingPassTests for proof that
        // NamingPass itself refuses to assign a member an emitted name starting with "__il2zig".
        var outer = Type("Game.dll", "Game", "Outer", "Game_Outer");
        var mid = Type("Game.dll", "Game", "Mid", "Game_Outer_Mid", declaringType: outer.Id);
        var inner = Type("Game.dll", "Game", "Inner", "Game_Outer_Mid_Inner", declaringType: mid.Id);
        var text = Emit(inner, outer, mid);

        Assert.Contains("__il2zig_outer", text, StringComparison.Ordinal);
        Assert.Contains("__il2zig_n1", text, StringComparison.Ordinal);
        Assert.Contains("__il2zig_k", text, StringComparison.Ordinal);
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
