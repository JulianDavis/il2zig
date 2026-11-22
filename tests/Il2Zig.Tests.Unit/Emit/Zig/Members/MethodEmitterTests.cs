using System.Collections.Immutable;
using System.Reflection;
using Il2Zig.Core.Emit;
using Il2Zig.Core.Emit.Zig;
using Il2Zig.Core.Model;
using static Il2Zig.Tests.Unit.Emit.Zig.Members.MembersTestModel;

namespace Il2Zig.Tests.Unit.Emit.Zig.Members;

/// <summary>
/// E-6/E-10 acceptance (task brief): unit tests over small hand-built models for instance/static/
/// ctor/cctor/operator/getter methods, every <c>NoCode</c> reason, <c>RequiresRealMethodInfo</c>,
/// an unrepresentable signature, and parameter renaming (including shadowing).
/// </summary>
public class MethodEmitterTests
{
    private static readonly ImageSymbol Img = Image("Game.dll");

    private static (EmitContext Ctx, TypeSymbol Type) BuildSingleMethodModel(TypeSymbol type, params MethodSymbol[] methods)
    {
        var withMethods = type.WithMethods([.. methods.Select(m => m.Id)]);
        var model = BuildModel(Img, withMethods);
        var ctx = ContextOf(model, [.. methods]);
        return (ctx, withMethods);
    }

    private static string EmitToString(EmitContext ctx, TypeSymbol type, EmitLog? log = null)
    {
        var w = new ZigSourceWriter();
        var scope = new MemberScope(type, ctx.FormOf(type.Id), EmitContext.ShardFileScopeNames);
        MethodEmitter.Emit(scope, w, ctx, log ?? new EmitLog());
        w.Line(); // close any open Block manually isn't needed — MethodEmitter balances its own blocks
        return w.ToString();
    }

    [Fact]
    public void InstanceMethod_EmitsMEntryAndInlineWrapper()
    {
        var type = Type("Game.dll", "Game", "PlayerController", "Game_PlayerController");
        var method = Method(type.Id, "TakeDamage", "TakeDamage", VoidT,
            [Param("amount", SingleT)], rva: 0x1234560);
        var (ctx, t) = BuildSingleMethodModel(type, method);

        var text = EmitToString(ctx, t);

        Assert.Contains("pub const TakeDamage = il2cpp.Method(0x01234560, fn (", text, StringComparison.Ordinal);
        Assert.Contains("self: *Self,", text, StringComparison.Ordinal);
        Assert.Contains("amount: f32,", text, StringComparison.Ordinal);
        Assert.Contains("method: ?*const il2cpp.MethodInfo,", text, StringComparison.Ordinal);
        Assert.Contains(") callconv(.c) void);", text, StringComparison.Ordinal);
        Assert.Contains("pub inline fn TakeDamage(self: *Self, amount: f32) void {", text, StringComparison.Ordinal);
        Assert.Contains("return M.TakeDamage.ptr()(self, amount, null);", text, StringComparison.Ordinal);
    }

    [Fact]
    public void StaticMethod_DropsSelf()
    {
        var type = Type("Game.dll", "Game", "Utils", "Game_Utils");
        var method = Method(type.Id, "Clamp", "Clamp", Int32T, [Param("v", Int32T)],
            attributes: MethodAttributes.Public | MethodAttributes.Static);
        var (ctx, t) = BuildSingleMethodModel(type, method);

        var text = EmitToString(ctx, t);

        Assert.DoesNotContain("self:", text, StringComparison.Ordinal);
        Assert.Contains("pub inline fn Clamp(v: i32) i32 {", text, StringComparison.Ordinal);
        Assert.Contains("return M.Clamp.ptr()(v, null);", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Constructor_TakesSelf_LikeAnInstanceMethod()
    {
        var type = Type("Game.dll", "Game", "PlayerController", "Game_PlayerController");
        var ctor = Method(type.Id, ".ctor", "_ctor", VoidT, [Param("startingHealth", Int32T)], kind: MethodKind.Constructor);
        var (ctx, t) = BuildSingleMethodModel(type, ctor);

        var text = EmitToString(ctx, t);

        Assert.Contains("pub inline fn _ctor(self: *Self, startingHealth: i32) void {", text, StringComparison.Ordinal);
        Assert.Contains("`public PlayerController(int startingHealth)`", text, StringComparison.Ordinal);
    }

    [Fact]
    public void StaticConstructor_NoSelf_NoParameters()
    {
        var type = Type("Game.dll", "Game", "PlayerController", "Game_PlayerController");
        var cctor = Method(type.Id, ".cctor", "_cctor", VoidT, kind: MethodKind.StaticConstructor,
            attributes: MethodAttributes.Private | MethodAttributes.Static);
        var (ctx, t) = BuildSingleMethodModel(type, cctor);

        var text = EmitToString(ctx, t);

        Assert.Contains("pub inline fn _cctor() void {", text, StringComparison.Ordinal);
        Assert.Contains("`static PlayerController()`", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Operator_UsesRealOperatorSyntaxInDocComment()
    {
        var type = Type("Game.dll", "Game", "Vector3", "Game_Vector3", kind: TypeKind.Struct);
        var op = Method(type.Id, "op_Addition", "op_Addition", new TypeRef.Definition(type.Id),
            [Param("a", new TypeRef.Definition(type.Id)), Param("b", new TypeRef.Definition(type.Id))],
            kind: MethodKind.Operator, attributes: MethodAttributes.Public | MethodAttributes.Static);
        var (ctx, t) = BuildSingleMethodModel(type, op);

        var text = EmitToString(ctx, t);

        Assert.Contains("`public static Vector3 operator +(Vector3 a, Vector3 b)`", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Getter_PrintsAsPropertyInDocComment_ButKeepsRealNameInZig()
    {
        var type = Type("Game.dll", "Game", "PlayerController", "Game_PlayerController");
        var getter = Method(type.Id, "get_Health", "get_Health", SingleT, kind: MethodKind.Getter);
        var (ctx, t) = BuildSingleMethodModel(type, getter);

        var text = EmitToString(ctx, t);

        Assert.Contains("`public float Health { get; }`", text, StringComparison.Ordinal);
        Assert.Contains("pub inline fn get_Health(self: *Self) f32 {", text, StringComparison.Ordinal);
        Assert.DoesNotContain("pub inline fn Health(", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, false, false, false, "interface method")]
    [InlineData(false, true, false, false, "abstract")]
    [InlineData(false, false, true, false, "internal call")]
    [InlineData(false, false, false, true, "generic method definition")]
    public void NoRva_EmitsNoCodeWithTheRightReason(bool interfaceType, bool isAbstract, bool isIcall, bool isGeneric, string expectedReason)
    {
        var declType = Type("Game.dll", "Game", "IFoo", "Game_IFoo",
            kind: interfaceType ? TypeKind.Interface : TypeKind.Class);

        var attrs = MethodAttributes.Public | (isAbstract ? MethodAttributes.Abstract | MethodAttributes.Virtual : 0);
        var impl = isIcall ? MethodImplAttributes.InternalCall : MethodImplAttributes.Managed;
        var generics = isGeneric ? ImmutableArray.Create(new GenericParam(0, "T", default)) : default;

        var method = Method(declType.Id, "Do", "Do", VoidT, rva: null, attributes: attrs,
            implAttributes: impl, genericParameters: generics);

        var (ctx, t) = BuildSingleMethodModel(declType, method);
        var log = new EmitLog();
        var text = EmitToString(ctx, t, log);

        Assert.Contains("pub const Do = il2cpp.NoCode(\"" + expectedReason + "\");", text, StringComparison.Ordinal);
        Assert.DoesNotContain("pub inline fn Do(", text, StringComparison.Ordinal);
        Assert.Equal(1, log.CountOf(Il2Zig.Core.Emit.DiagnosticCodes.MethodNoCodeSummary));
    }

    [Fact]
    public void NoRva_FallsBackTo_NoCodeInThisBuild_WhenNothingElseExplainsIt()
    {
        var type = Type("Game.dll", "Game", "Stripped", "Game_Stripped");
        var method = Method(type.Id, "Do", "Do", VoidT, rva: null);
        var (ctx, t) = BuildSingleMethodModel(type, method);

        var text = EmitToString(ctx, t);

        Assert.Contains("il2cpp.NoCode(\"no code in this build\")", text, StringComparison.Ordinal);
    }

    [Fact]
    public void RequiresRealMethodInfo_WrapperTakesRequiredTrailingParameter()
    {
        var type = Type("Game.dll", "System.Collections.Generic", "List`1", "System_Collections_Generic_List_1");
        var method = Method(type.Id, "Add", "Add", VoidT, [Param("item", Int32T)], requiresRealMethodInfo: true);
        var (ctx, t) = BuildSingleMethodModel(type, method);
        var log = new EmitLog();

        var text = EmitToString(ctx, t, log);

        Assert.Contains("pub inline fn Add(self: *Self, item: i32, method: *const il2cpp.MethodInfo) void {", text, StringComparison.Ordinal);
        Assert.Contains("return M.Add.ptr()(self, item, method);", text, StringComparison.Ordinal);
        Assert.Contains("method: ?*const il2cpp.MethodInfo,", text, StringComparison.Ordinal); // M entry stays optional (raw ABI)
        Assert.Contains("Shared generic code", text, StringComparison.Ordinal);
        Assert.Equal(1, log.CountOf(Il2Zig.Core.Emit.DiagnosticCodes.MethodRequiresRealMethodInfoSummary));
    }

    [Fact]
    public void UnrepresentableSignature_SkipsWrapper_LeavesOneLineComment_NeverGuesses()
    {
        var type = Type("Game.dll", "Game", "Weird", "Game_Weird");
        // TypeRef.Opaque is genuinely not representable in any position (ZigTypeExprs.Of always
        // returns ZigTypeExpr.No for it) — a type the model could not resolve at all.
        var method = Method(type.Id, "Get", "Get", new TypeRef.Opaque("Some.Unresolvable", "excluded by filter"));
        var (ctx, t) = BuildSingleMethodModel(type, method);
        var log = new EmitLog();

        var text = EmitToString(ctx, t, log);

        Assert.Contains("// Get: not emitted", text, StringComparison.Ordinal);
        Assert.DoesNotContain("il2cpp.Method(", text, StringComparison.Ordinal);
        Assert.DoesNotContain("pub inline fn Get(", text, StringComparison.Ordinal);
        Assert.Equal(1, log.CountOf(Il2Zig.Core.Emit.DiagnosticCodes.MethodSignatureUnrepresentable));
    }

    [Fact]
    public void UnrepresentableParameter_AlsoSkipsTheMethod()
    {
        var type = Type("Game.dll", "Game", "Weird", "Game_Weird");
        var method = Method(type.Id, "Set", "Set", VoidT, [Param("v", new TypeRef.Opaque("Some.Unresolvable", "excluded by filter"))]);
        var (ctx, t) = BuildSingleMethodModel(type, method);

        var text = EmitToString(ctx, t);

        Assert.Contains("// Set: not emitted", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ParameterNamed_Self_IsRenamed_ToAvoidShadowingTheSyntheticSelf()
    {
        var type = Type("Game.dll", "Game", "PlayerController", "Game_PlayerController");
        var method = Method(type.Id, "Copy", "Copy", VoidT, [Param("self", Int32T)]);
        var (ctx, t) = BuildSingleMethodModel(type, method);

        var text = EmitToString(ctx, t);

        // "self" is reserved for the synthesised receiver; the C# parameter must be renamed, not dropped.
        Assert.Contains("pub inline fn Copy(self: *Self, self_: i32) void {", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ParameterNamed_AfterASiblingMethod_IsRenamed()
    {
        var type = Type("Game.dll", "Game", "PlayerController", "Game_PlayerController");
        var sibling = Method(type.Id, "Update", "Update", VoidT, disambiguator: 1);
        var method = Method(type.Id, "Copy", "Copy", VoidT, [Param("Update", Int32T)], disambiguator: 2);
        var withMethods = type.WithMethods(sibling.Id, method.Id);
        var model = BuildModel(Img, withMethods);
        var ctx = ContextOf(model, [sibling, method]);

        var text = EmitToString(ctx, withMethods);

        // "Update" is a sibling pub inline fn — a parameter with that name would shadow it.
        Assert.Contains("pub inline fn Copy(self: *Self, Update_: i32) void {", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ParameterNamed_AfterAFieldOnTheSameType_IsNotRenamed()
    {
        // doc 07 work item: fields are NOT container-scope declarations in Zig (verified against
        // the pinned Zig 0.16.0 compiler — see ParameterNames' remarks), so a parameter is free to
        // reuse a field's name without shadowing anything.
        var type = Type("Game.dll", "Game", "PlayerController", "Game_PlayerController");
        var method = Method(type.Id, "SetHealth", "SetHealth", VoidT, [Param("health", SingleT)]);
        var (ctx, t) = BuildSingleMethodModel(type, method);

        var text = EmitToString(ctx, t);

        Assert.Contains("pub inline fn SetHealth(self: *Self, health: f32) void {", text, StringComparison.Ordinal);
    }

    [Fact]
    public void EmptyParameterName_BecomesArgN()
    {
        var type = Type("Game.dll", "Game", "Stripped", "Game_Stripped");
        var method = Method(type.Id, "Do", "Do", VoidT, [Param("", Int32T), Param("", SingleT)]);
        var (ctx, t) = BuildSingleMethodModel(type, method);

        var text = EmitToString(ctx, t);

        Assert.Contains("pub inline fn Do(self: *Self, arg0: i32, arg1: f32) void {", text, StringComparison.Ordinal);
    }

    [Fact]
    public void DuplicateRenamedParameters_GetDistinctNames()
    {
        var type = Type("Game.dll", "Game", "PlayerController", "Game_PlayerController");
        var method = Method(type.Id, "M", "M", VoidT, [Param("self", Int32T), Param("self", SingleT)]);
        var (ctx, t) = BuildSingleMethodModel(type, method);

        var text = EmitToString(ctx, t);

        Assert.Contains("pub inline fn M(self: *Self, self_: i32, self__: f32) void {", text, StringComparison.Ordinal);
    }
}
