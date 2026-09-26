using System.Collections.Immutable;
using System.Reflection;
using Il2Zig.Core.Emit.Zig;
using Il2Zig.Core.Model;
using static Il2Zig.Tests.Unit.Emit.Zig.Members.MembersTestModel;

namespace Il2Zig.Tests.Unit.Emit.Zig.Members;

/// <summary>
/// E-3 spot checks: one hand-built case per signature shape doc 07 §8 enumerates. Not the full
/// 200-signature golden test against Il2CppInspectorRedux (see
/// <c>tests/Il2Zig.Tests.Integration/EmitterMembersGateTests.cs</c>'s header for why that comparison
/// was not built in this pass and what was verified instead), but every construct doc 07 §8 names
/// gets at least one directly-asserted case here, independent of any real game install.
/// </summary>
public class CSharpSignaturesTests
{
    private static readonly ImageSymbol Img = Image("Game.dll");

    private static EmitContext Ctx(params TypeSymbol[] types)
    {
        var model = BuildModel(Img, types);
        return new EmitContext(model, [], ZigEmitOptions.Default);
    }

    [Fact]
    public void Class_WithBaseAndInterfaces()
    {
        var mono = Type("UnityEngine.dll", "UnityEngine", "MonoBehaviour", "UnityEngine_MonoBehaviour");
        var idmg = Type("Game.dll", "Game", "IDamageable", "Game_IDamageable", kind: TypeKind.Interface);
        var pc = Type("Game.dll", "Game", "PlayerController", "Game_PlayerController",
            baseType: new TypeRef.Definition(mono.Id)) with
        {
            Interfaces = [new TypeRef.Definition(idmg.Id)],
        };
        var ctx = Ctx(pc, mono, idmg);

        Assert.Equal("public class PlayerController : MonoBehaviour, IDamageable", CSharpSignatures.OfType(pc, ctx));
    }

    [Fact]
    public void SealedClass_NoBase()
    {
        var t = Type("Game.dll", "Game", "Foo", "Game_Foo", attributes: TypeAttributes.Public | TypeAttributes.Sealed);
        Assert.Equal("public sealed class Foo", CSharpSignatures.OfType(t, Ctx(t)));
    }

    [Fact]
    public void StaticClass()
    {
        var t = Type("Game.dll", "Game", "Utils", "Game_Utils", attributes: TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.Abstract) with
        {
            Flags = TypeFlags.Static,
        };
        Assert.Equal("public static class Utils", CSharpSignatures.OfType(t, Ctx(t)));
    }

    [Fact]
    public void Struct()
    {
        var t = Type("Game.dll", "Game", "Vector3", "Game_Vector3", kind: TypeKind.Struct);
        Assert.Equal("public struct Vector3", CSharpSignatures.OfType(t, Ctx(t)));
    }

    [Fact]
    public void Interface()
    {
        var t = Type("Game.dll", "Game", "IFoo", "Game_IFoo", kind: TypeKind.Interface, attributes: TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
        Assert.Equal("public interface IFoo", CSharpSignatures.OfType(t, Ctx(t)));
    }

    [Fact]
    public void Enum_WithByteUnderlyingType()
    {
        var t = Type("Game.dll", "Game", "WeaponType", "Game_WeaponType", kind: TypeKind.Enum) with
        {
            Enum = new EnumInfo(PrimitiveKind.U8),
        };
        Assert.Equal("public enum WeaponType : byte", CSharpSignatures.OfType(t, Ctx(t)));
    }

    [Fact]
    public void Enum_DefaultIntUnderlyingType_OmitsBaseClause()
    {
        var t = Type("Game.dll", "Game", "WeaponType", "Game_WeaponType", kind: TypeKind.Enum) with
        {
            Enum = new EnumInfo(PrimitiveKind.I32),
        };
        Assert.Equal("public enum WeaponType", CSharpSignatures.OfType(t, Ctx(t)));
    }

    [Fact]
    public void NestedType_UseSite_IsQualifiedWithDeclaringType()
    {
        var outer = Type("Game.dll", "Game", "Outer", "Game_Outer");
        var inner = Type("Game.dll", "Game", "Inner", "Game_Outer_Inner", declaringType: outer.Id);
        var ctx = Ctx(outer, inner);

        Assert.Equal("Outer.Inner", CSharpSignatures.TypeName(new TypeRef.Definition(inner.Id), ctx));
    }

    [Fact]
    public void GenericType_UseSite_ListOfInt()
    {
        var list = Type("mscorlib.dll", "System.Collections.Generic", "List`1", "System_Collections_Generic_List_1");
        var ctx = Ctx(list);
        var listOfInt = new TypeRef.GenericInstance(list.Id, [Int32T]);

        Assert.Equal("List<int>", CSharpSignatures.TypeName(listOfInt, ctx));
    }

    [Fact]
    public void GenericTypeDeclaration_PrintsTypeParameters()
    {
        var t = Type("mscorlib.dll", "System.Collections.Generic", "List`1", "System_Collections_Generic_List_1") with
        {
            GenericParameters = [new GenericParam(0, "T", default)],
        };
        Assert.Equal("public class List<T>", CSharpSignatures.OfType(t, Ctx(t)));
    }

    [Fact]
    public void NullableInstance_UseSite_PrintsQuestionMark()
    {
        var nullable = Type("mscorlib.dll", "System", "Nullable`1", "System_Nullable_1", kind: TypeKind.Struct) with
        {
            GenericParameters = [new GenericParam(0, "T", default)],
        };
        var ctx = Ctx(nullable);

        Assert.Equal("int?", CSharpSignatures.TypeName(new TypeRef.GenericInstance(nullable.Id, [Int32T]), ctx));
        Assert.Equal("T?", CSharpSignatures.TypeName(new TypeRef.GenericInstance(nullable.Id, [new TypeRef.GenericParameter(0, false, "T")]), ctx));
        Assert.Equal("int?[]", CSharpSignatures.TypeName(new TypeRef.SzArray(new TypeRef.GenericInstance(nullable.Id, [Int32T])), ctx));
    }

    [Fact]
    public void NullableNamedTypeOutsideSystem_IsNotAliased()
    {
        var nullable = Type("Game.dll", "Game", "Nullable`1", "Game_Nullable_1", kind: TypeKind.Struct);
        var ctx = Ctx(nullable);

        Assert.Equal("Nullable<int>", CSharpSignatures.TypeName(new TypeRef.GenericInstance(nullable.Id, [Int32T]), ctx));
    }

    [Fact]
    public void NestedTypeOfGenericType_UseSite_PutsOuterArgumentsOnOuterSegment()
    {
        var t = new GenericParam(0, "T", default);
        var list = Type("mscorlib.dll", "System.Collections.Generic", "List`1", "System_Collections_Generic_List_1") with
        {
            GenericParameters = [t],
        };
        var enumerator = Type("mscorlib.dll", "System.Collections.Generic", "Enumerator", "System_Collections_Generic_List_1_Enumerator",
            kind: TypeKind.Struct, declaringType: list.Id, attributes: TypeAttributes.NestedPublic) with
        {
            GenericParameters = [t],
        };
        var ctx = Ctx(list, enumerator);

        Assert.Equal("List<int>.Enumerator", CSharpSignatures.TypeName(new TypeRef.GenericInstance(enumerator.Id, [Int32T]), ctx));
        Assert.Equal("public struct Enumerator", CSharpSignatures.OfType(enumerator, ctx));
    }

    [Fact]
    public void GenericNestedInGenericType_SplitsArgumentsBetweenSegments()
    {
        // class Outer<K> { class Inner<V> { } } -- Inner`1's metadata params are [K, V].
        var outer = Type("Game.dll", "Game", "Outer`1", "Game_Outer_1") with
        {
            GenericParameters = [new GenericParam(0, "K", default)],
        };
        var inner = Type("Game.dll", "Game", "Inner`1", "Game_Outer_1_Inner_1", declaringType: outer.Id, attributes: TypeAttributes.NestedPublic) with
        {
            GenericParameters = [new GenericParam(0, "K", default), new GenericParam(1, "V", default)],
        };
        var ctx = Ctx(outer, inner);

        Assert.Equal("Outer<int>.Inner<bool>", CSharpSignatures.TypeName(new TypeRef.GenericInstance(inner.Id, [Int32T, BoolT]), ctx));
        Assert.Equal("public class Inner<V>", CSharpSignatures.OfType(inner, ctx));
    }

    [Fact]
    public void Array_And_Pointer_And_MultiDimArray()
    {
        var ctx = Ctx();
        Assert.Equal("int[]", CSharpSignatures.TypeName(new TypeRef.SzArray(Int32T), ctx));
        Assert.Equal("int*", CSharpSignatures.TypeName(new TypeRef.Pointer(Int32T), ctx));
        Assert.Equal("int[,]", CSharpSignatures.TypeName(new TypeRef.MdArray(Int32T, 2), ctx));
    }

    [Fact]
    public void Method_RefOutIn_Parameters()
    {
        var type = Type("Game.dll", "Game", "Foo", "Game_Foo");
        var m = Method(type.Id, "TryGet", "TryGet", BoolT,
            [Param("index", Int32T), Param("value", new TypeRef.ByRef(Int32T), ParamModifier.Out)]);
        var withM = type.WithMethods(m.Id);
        var ctx = ContextOf(BuildModel(Img, withM), [m]);

        Assert.Equal("public bool TryGet(int index, out int value)", CSharpSignatures.OfMethod(m, ctx));
    }

    [Fact]
    public void Method_DefaultValues_StringNullBoolFloat()
    {
        var type = Type("Game.dll", "Game", "Foo", "Game_Foo");
        var stringType = Type("mscorlib.dll", "System", "String", "System_String");
        var strType = new TypeRef.Definition(stringType.Id);
        var m = Method(type.Id, "Log", "Log", VoidT,
        [
            Param("msg", strType, defaultValue: new ConstantValue.String("hi\"there")),
            Param("obj", strType, defaultValue: new ConstantValue.Null()),
            Param("verbose", BoolT, defaultValue: new ConstantValue.Bool(true)),
            Param("scale", SingleT, defaultValue: new ConstantValue.Float(1.5)),
        ]);
        var withM = type.WithMethods(m.Id);
        var mscorlib = Image("mscorlib.dll");
        var model = BuildModel(Img, withM, stringType) with { Images = [Img, mscorlib] };
        var ctx = ContextOf(model, [m]);

        Assert.Equal(
            "public void Log(string msg = \"hi\\\"there\", string obj = null, bool verbose = true, float scale = 1.5f)",
            CSharpSignatures.OfMethod(m, ctx));
    }

    [Fact]
    public void Method_EnumDefaultValue_UsesMemberName_WhenOneMatches()
    {
        var enumType = Type("Game.dll", "Game", "WeaponType", "Game_WeaponType", kind: TypeKind.Enum) with
        {
            Enum = new EnumInfo(PrimitiveKind.I32),
        };
        var noneField = new FieldSymbol(FieldId(enumType.Id, "None"), enumType.Id, "None", "None",
            new TypeRef.Definition(enumType.Id), null, FieldStorage.Literal, new ConstantValue.Int(0),
            FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal, 1);
        var enumWithFields = enumType with { Fields = [noneField.Id] };

        var type = Type("Game.dll", "Game", "Foo", "Game_Foo");
        var m = Method(type.Id, "SetWeapon", "SetWeapon", VoidT,
            [Param("w", new TypeRef.Definition(enumType.Id), defaultValue: new ConstantValue.Int(0))]);
        var withM = type.WithMethods(m.Id);

        var model = BuildModel(Img, withM, enumWithFields);
        var ctx = ContextOf(model, [m], [noneField]);

        Assert.Equal("public void SetWeapon(WeaponType w = WeaponType.None)", CSharpSignatures.OfMethod(m, ctx));
    }

    [Fact]
    public void ConversionOperator_Implicit()
    {
        var fixedType = Type("Game.dll", "Game", "Fixed", "Game_Fixed", kind: TypeKind.Struct);
        var m = Method(fixedType.Id, "op_Implicit", "op_Implicit__Single_to_Int32", Int32T,
            [Param("f", new TypeRef.Definition(fixedType.Id))], kind: MethodKind.Operator,
            attributes: MethodAttributes.Public | MethodAttributes.Static);
        var withM = fixedType.WithMethods(m.Id);
        var ctx = ContextOf(BuildModel(Img, withM), [m]);

        Assert.Equal("public static implicit operator int(Fixed f)", CSharpSignatures.OfMethod(m, ctx));
    }

    [Fact]
    public void Field_StaticReadonly_And_Const()
    {
        var type = Type("Game.dll", "Game", "Foo", "Game_Foo");
        var ctx = Ctx(type);

        var staticReadonly = new FieldSymbol(FieldId(type.Id, "x"), type.Id, "x", "x", SingleT, 0,
            FieldStorage.Static, null, FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.InitOnly, 1);
        Assert.Equal("public static readonly float x", CSharpSignatures.OfField(staticReadonly, ctx));

        var constField = new FieldSymbol(FieldId(type.Id, "X"), type.Id, "X", "X", Int32T, null,
            FieldStorage.Literal, new ConstantValue.Int(5), FieldAttributes.Public | FieldAttributes.Literal | FieldAttributes.Static, 1);
        Assert.Equal("public const int X = 5", CSharpSignatures.OfField(constField, ctx));
    }

    [Fact]
    public void Field_PlainInstance()
    {
        var type = Type("Game.dll", "Game", "Foo", "Game_Foo");
        var ctx = Ctx(type);
        var f = new FieldSymbol(FieldId(type.Id, "health"), type.Id, "health", "health", SingleT, 8,
            FieldStorage.Instance, null, FieldAttributes.Public, 1);
        Assert.Equal("public float health", CSharpSignatures.OfField(f, ctx));
    }

    // ---- coordinator review (M4 track B, 94d27f6), item 2: modifier bugs -----------------------

    [Fact]
    public void ImplicitInterfaceImplementation_VirtualNewSlotFinal_PrintsNoModifier()
    {
        // public void Dispose() implementing IDisposable implicitly compiles to
        // Virtual|NewSlot|Final with no Abstract -- C# source has no keyword for this at all.
        var type = Type("Game.dll", "Game", "Foo", "Game_Foo");
        var m = Method(type.Id, "Dispose", "Dispose", VoidT, [],
            attributes: MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot | MethodAttributes.Final);
        var withM = type.WithMethods(m.Id);
        var ctx = ContextOf(BuildModel(Img, withM), [m]);

        Assert.Equal("public void Dispose()", CSharpSignatures.OfMethod(m, ctx));
    }

    [Fact]
    public void GenuineVirtual_NewSlot_PrintsVirtual()
    {
        var type = Type("Game.dll", "Game", "Foo", "Game_Foo");
        var m = Method(type.Id, "Attack", "Attack", VoidT, [],
            attributes: MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot);
        var withM = type.WithMethods(m.Id);
        var ctx = ContextOf(BuildModel(Img, withM), [m]);

        Assert.Equal("public virtual void Attack()", CSharpSignatures.OfMethod(m, ctx));
    }

    [Fact]
    public void Override_ReusesSlot_PrintsOverride_AndSealedOverride()
    {
        var type = Type("Game.dll", "Game", "Foo", "Game_Foo");
        var plain = Method(type.Id, "Attack", "Attack", VoidT, [],
            attributes: MethodAttributes.Public | MethodAttributes.Virtual, disambiguator: 1);
        var sealedOverride = Method(type.Id, "Defend", "Defend", VoidT, [],
            attributes: MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final, disambiguator: 2);
        var withM = type.WithMethods(plain.Id, sealedOverride.Id);
        var ctx = ContextOf(BuildModel(Img, withM), [plain, sealedOverride]);

        Assert.Equal("public override void Attack()", CSharpSignatures.OfMethod(plain, ctx));
        Assert.Equal("public sealed override void Defend()", CSharpSignatures.OfMethod(sealedOverride, ctx));
    }

    [Fact]
    public void InterfaceMethod_PrintsNoAccessModifier_NoAbstractOrVirtual()
    {
        var iface = Type("Game.dll", "Game", "IFoo", "Game_IFoo", kind: TypeKind.Interface,
            attributes: TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
        var m = Method(iface.Id, "DoThing", "DoThing", VoidT, [],
            attributes: MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot | MethodAttributes.Abstract);
        var withM = iface.WithMethods(m.Id);
        var ctx = ContextOf(BuildModel(Img, withM), [m]);

        Assert.Equal("void DoThing()", CSharpSignatures.OfMethod(m, ctx));
    }

    [Fact]
    public void InterfaceStaticMethod_KeepsStaticKeyword()
    {
        var iface = Type("Game.dll", "Game", "IFoo", "Game_IFoo", kind: TypeKind.Interface,
            attributes: TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
        var m = Method(iface.Id, "Create", "Create", VoidT, [],
            attributes: MethodAttributes.Public | MethodAttributes.Static);
        var withM = iface.WithMethods(m.Id);
        var ctx = ContextOf(BuildModel(Img, withM), [m]);

        Assert.Equal("static void Create()", CSharpSignatures.OfMethod(m, ctx));
    }

    [Fact]
    public void ExplicitInterfaceImplementation_PrintsInterfaceQualifiedName_NoAccessModifier()
    {
        var type = Type("Game.dll", "Game", "Foo", "Game_Foo");
        var m = Method(type.Id, "System.IDisposable.Dispose", "System_IDisposable_Dispose", VoidT, [],
            attributes: MethodAttributes.Private | MethodAttributes.Virtual | MethodAttributes.NewSlot | MethodAttributes.Final);
        var withM = type.WithMethods(m.Id);
        var ctx = ContextOf(BuildModel(Img, withM), [m]);

        Assert.Equal("void IDisposable.Dispose()", CSharpSignatures.OfMethod(m, ctx));
    }

    [Fact]
    public void ExplicitInterfacePropertyImplementation_PrintsInterfaceQualifiedPropertyName()
    {
        var type = Type("Game.dll", "Game", "Foo", "Game_Foo");
        var m = Method(type.Id, "System.Collections.IEnumerator.get_Current", "System_Collections_IEnumerator_get_Current",
            new TypeRef.Definition(TypeId("mscorlib.dll", "System.Object")), [],
            kind: MethodKind.Getter,
            attributes: MethodAttributes.Private | MethodAttributes.Virtual | MethodAttributes.NewSlot | MethodAttributes.Final);
        var objType = Type("mscorlib.dll", "System", "Object", "System_Object");
        var withM = type.WithMethods(m.Id);
        var ctx = ContextOf(BuildModel(Img, withM, objType), [m]);

        Assert.Equal("object IEnumerator.Current { get; }", CSharpSignatures.OfMethod(m, ctx));
    }

    [Fact]
    public void NewVirtual_HidingBaseMember_PrintsNewVirtual()
    {
        var baseType = Type("Game.dll", "Game", "Base", "Game_Base");
        var baseMethod = Method(baseType.Id, "Attack", "Attack", VoidT, [],
            attributes: MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot, disambiguator: 1);
        var withBaseM = baseType.WithMethods(baseMethod.Id);

        var derivedType = Type("Game.dll", "Game", "Derived", "Game_Derived", baseType: new TypeRef.Definition(baseType.Id));
        var hiding = Method(derivedType.Id, "Attack", "Attack", VoidT, [],
            attributes: MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot, disambiguator: 2);
        var withDerivedM = derivedType.WithMethods(hiding.Id);

        var model = BuildModel(Img, withBaseM, withDerivedM);
        var ctx = ContextOf(model, [baseMethod, hiding]);

        Assert.Equal("public new virtual void Attack()", CSharpSignatures.OfMethod(hiding, ctx));
    }

    [Fact]
    public void Delegate_UsesInvokeSignature()
    {
        var del = Type("Game.dll", "Game", "Callback", "Game_Callback", kind: TypeKind.Delegate);
        var invoke = Method(del.Id, "Invoke", "Invoke", VoidT, [Param("value", Int32T)]);
        var withInvoke = del.WithMethods(invoke.Id);
        var ctx = ContextOf(BuildModel(Img, withInvoke), [invoke]);

        Assert.Equal("public delegate void Callback(int value)", CSharpSignatures.OfType(withInvoke, ctx));
    }
}
