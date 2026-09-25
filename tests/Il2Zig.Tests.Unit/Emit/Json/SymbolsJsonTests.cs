using System.Collections.Immutable;
using Il2Zig.Core.Binary.Discovery;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Emit.Json;
using Il2Zig.Core.Model;
using Il2Zig.Tests.Unit.Model;
using MB = Il2Zig.Tests.Unit.Model.ModelTestBuilders;

namespace Il2Zig.Tests.Unit.Emit.Json;

/// <summary>I-1: <see cref="SymbolsJson"/> round-trips a whole <see cref="SymbolModel"/> losslessly,
/// including every <see cref="TypeRef"/>/<see cref="ConstantValue"/> variant, a <c>ulong</c> above
/// <see cref="long.MaxValue"/>, nullable ids, and obfuscated names with lone UTF-16 surrogates.
/// Uses <see cref="SymbolModelDeepEqual"/> because <c>ImmutableArray&lt;T&gt;</c>-holding records
/// don't have structural equality.</summary>
public class SymbolsJsonTests
{
    [Fact]
    public void RoundTrip_KitchenSinkModel_IsLosslessAndDeepEqual()
    {
        var model = BuildKitchenSinkModel();

        var json = SymbolsJson.WriteToString(model);
        var back = SymbolsJson.ReadFromString(json);

        SymbolModelDeepEqual.AssertEqual(model, back);
    }

    [Fact]
    public void Write_IsDeterministic_ByteIdenticalAcrossRuns()
    {
        var model = BuildKitchenSinkModel();
        var json1 = SymbolsJson.WriteToString(model);
        var json2 = SymbolsJson.WriteToString(model);
        Assert.Equal(json1, json2);
    }

    [Fact]
    public void RoundTrip_UInt64AboveLongMaxValue_IsExact()
    {
        var big = ulong.MaxValue - 5; // well above long.MaxValue
        var model = ModelWithOneLiteralField(new ConstantValue.UInt(big));

        var back = SymbolsJson.ReadFromString(SymbolsJson.WriteToString(model));

        Assert.Equal(big, ((ConstantValue.UInt)back.Fields[0].ConstantValue!).Value);
    }

    /// <summary>Real constants include <c>float.NaN</c> and the infinities (Ethyrial has both), which
    /// a plain JSON number cannot hold; they are written as named literals and come back bit-exact
    /// (for the canonical NaN, the only one C# constants decode to). -0.0 keeps its sign.</summary>
    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(-0.0)]
    [InlineData(double.Epsilon)]
    [InlineData(double.MaxValue)]
    [InlineData(3.4028234663852886E+38)] // float.MaxValue widened
    public void RoundTrip_FloatSpecials_AreBitExact(double value)
    {
        var model = ModelWithOneLiteralField(new ConstantValue.Float(value));

        var back = SymbolsJson.ReadFromString(SymbolsJson.WriteToString(model));

        var roundTripped = Assert.IsType<ConstantValue.Float>(back.Fields.Single().ConstantValue);
        Assert.Equal(BitConverter.DoubleToInt64Bits(value), BitConverter.DoubleToInt64Bits(roundTripped.Value));
    }

    [Fact]
    public void RoundTrip_LoneSurrogateInName_PreservedExactly()
    {
        var nasty = "x" + '\uD800' + "y"; // lone high surrogate, invalid UTF-8 if written naively
        var image = MB.Image("Game.dll");
        var t = MB.Type("Game.dll", nasty, "T");
        var model = new SymbolModel(MB.Provenance(), [image with { Types = [t.Id] }], [t], [], [], [], []);

        var json = SymbolsJson.WriteToString(model);
        var back = SymbolsJson.ReadFromString(json);

        Assert.Equal(nasty, back.Types[0].Namespace);
    }

    [Fact]
    public void RoundTrip_LoneSurrogateInStringConstant_PreservedExactly()
    {
        var nasty = "a" + '\uDC00' + "b"; // lone low surrogate
        var model = ModelWithOneLiteralField(new ConstantValue.String(nasty));

        var back = SymbolsJson.ReadFromString(SymbolsJson.WriteToString(model));

        Assert.Equal(nasty, ((ConstantValue.String)back.Fields[0].ConstantValue!).Value);
    }

    [Fact]
    public void RoundTrip_NullableIds_PreservedAsNull()
    {
        var image = MB.Image("Game.dll");
        var t = MB.Type("Game.dll", "Game", "Root"); // no DeclaringType, no BaseType
        var model = new SymbolModel(MB.Provenance(), [image with { Types = [t.Id] }], [t], [], [], [], []);

        var back = SymbolsJson.ReadFromString(SymbolsJson.WriteToString(model));

        Assert.Null(back.Types[0].DeclaringType);
        Assert.Null(back.Types[0].BaseType);
        Assert.Null(back.Types[0].FlatName);
    }

    [Fact]
    public void Read_WrongFormatVersion_Throws()
    {
        var model = ModelWithOneLiteralField(new ConstantValue.Null());
        var json = SymbolsJson.WriteToString(model).Replace(
            $"\"SymbolsFormatVersion\":\"{SymbolsJson.SymbolsFormatVersion}\"",
            "\"SymbolsFormatVersion\":\"999\"");

        Assert.Throws<System.Text.Json.JsonException>(() => SymbolsJson.ReadFromString(json));
    }

    // ---- fixtures -----------------------------------------------------------------------------

    private static SymbolModel ModelWithOneLiteralField(ConstantValue value)
    {
        var image = MB.Image("Game.dll");
        var t = MB.Type("Game.dll", "Game", "Holder");
        var field = MB.Field(t.Id, "Value", new TypeRef.Primitive(PrimitiveKind.I32)) with
        {
            Storage = FieldStorage.Literal,
            ConstantValue = value,
            Offset = null,
        };
        t = t with { Fields = [field.Id] };
        return new SymbolModel(MB.Provenance(), [image with { Types = [t.Id] }], [t], [], [field], [], []);
    }

    private static SymbolModel BuildKitchenSinkModel()
    {
        var gameImage = MB.Image("Game.dll");
        var mscorlibImage = MB.Image("mscorlib.dll");

        var objectType = MB.Type("mscorlib.dll", "System", "Object");
        var listType = MB.Type("mscorlib.dll", "System.Collections.Generic", "List`1");
        var itemType = MB.Type("Game.dll", "Game", "Item");

        var interfaceType = MB.Type("Game.dll", "Game", "IUpdatable", kind: TypeKind.Interface);

        var enumType = MB.Type("Game.dll", "Game", "Rarity", kind: TypeKind.Enum) with
        {
            Enum = new EnumInfo(PrimitiveKind.I32),
        };

        var opaqueRef = new TypeRef.Opaque("System.Reflection.MethodBase", "excluded by filter");

        var field1 = MB.Field(default, "target", new TypeRef.Pointer(new TypeRef.Definition(itemType.Id)));
        var field2 = MB.Field(default, "items", new TypeRef.SzArray(new TypeRef.Definition(itemType.Id)));
        var field3 = MB.Field(default, "grid", new TypeRef.MdArray(new TypeRef.Primitive(PrimitiveKind.I32), 2));
        var field4 = MB.Field(default, "list",
            new TypeRef.GenericInstance(listType.Id, [new TypeRef.Definition(itemType.Id)]));
        var field5 = MB.Field(default, "opaqueField", opaqueRef);
        var field6 = MB.Field(default, "constField", new TypeRef.Primitive(PrimitiveKind.I32)) with
        {
            Storage = FieldStorage.Literal,
            Offset = null,
            ConstantValue = new ConstantValue.Int(-42),
        };
        var field7 = MB.Field(default, "unsignedConst", new TypeRef.Primitive(PrimitiveKind.U64)) with
        {
            Storage = FieldStorage.Literal,
            Offset = null,
            ConstantValue = new ConstantValue.UInt(ulong.MaxValue),
        };
        var field8 = MB.Field(default, "floatConst", new TypeRef.Primitive(PrimitiveKind.F64)) with
        {
            Storage = FieldStorage.Literal,
            Offset = null,
            ConstantValue = new ConstantValue.Float(3.14159),
        };
        var field9 = MB.Field(default, "boolConst", new TypeRef.Primitive(PrimitiveKind.Bool)) with
        {
            Storage = FieldStorage.Literal,
            Offset = null,
            ConstantValue = new ConstantValue.Bool(true),
        };
        var field10 = MB.Field(default, "charConst", new TypeRef.Primitive(PrimitiveKind.Char)) with
        {
            Storage = FieldStorage.Literal,
            Offset = null,
            ConstantValue = new ConstantValue.Char('Z'),
        };
        var field11 = MB.Field(default, "strConst", new TypeRef.Primitive(PrimitiveKind.I32)) with
        {
            Storage = FieldStorage.Literal,
            Offset = null,
            ConstantValue = new ConstantValue.String("hello \"world\" \\ 日本語"),
        };
        var field12 = MB.Field(default, "nullConst", new TypeRef.Definition(itemType.Id)) with
        {
            Storage = FieldStorage.Literal,
            Offset = null,
            ConstantValue = new ConstantValue.Null(),
        };
        var field13 = MB.Field(default, "threadStatic", new TypeRef.Primitive(PrimitiveKind.I32)) with
        {
            Storage = FieldStorage.ThreadStatic,
            Offset = null,
        };

        var allRawFields = new[] { field1, field2, field3, field4, field5, field6, field7, field8, field9, field10, field11, field12, field13 };

        var methodParam1 = MB.Param("v", new TypeRef.ByRef(new TypeRef.Primitive(PrimitiveKind.I32)), ParamModifier.Ref);
        var methodParam2 = MB.Param("name", new TypeRef.Primitive(PrimitiveKind.I32)) with
        {
            DefaultValue = new ConstantValue.String("back\\slash \"quote\""),
        };
        var genericMethodParam = new TypeRef.GenericParameter(0, IsMethodParameter: true, Name: "T");

        var method1 = MB.Method(default, "System.Void", "DoThing", new TypeRef.Primitive(PrimitiveKind.Void),
            [methodParam1, methodParam2]) with
        {
            GenericParameters = [new GenericParam(0, "T", System.Reflection.GenericParameterAttributes.None)],
            ReturnType = genericMethodParam,
            RequiresRealMethodInfo = true,
            Rva = null,
            AdjustorThunkRva = 0x2000,
            VTableSlot = 3,
        };
        var ctor = MB.Method(default, "System.Void", ".ctor", new TypeRef.Primitive(PrimitiveKind.Void), [])
            with { Kind = MethodKind.Constructor };

        var holderType = MB.Type(
            "Game.dll", "Game", "Holder",
            baseType: new TypeRef.Definition(objectType.Id),
            interfaces: [new TypeRef.Definition(interfaceType.Id)],
            fields: [.. allRawFields.Select(f => f.Id)],
            methods: [method1.Id, ctor.Id],
            nestedTypes: [enumType.Id]) with
        {
            GenericParameters = [new GenericParam(0, "T", System.Reflection.GenericParameterAttributes.Covariant)],
        };

        var fields = allRawFields.Select(f => f with { DeclaringType = holderType.Id }).ToImmutableArray();
        var methods = ImmutableArray.Create(
            method1 with { DeclaringType = holderType.Id },
            ctor with { DeclaringType = holderType.Id });

        var genericInstance = new GenericInstanceSymbol(
            listType.Id, [new TypeRef.Definition(itemType.Id)], "System_Collections_Generic_List_1_Game_Item_");

        var diagnostics = ImmutableArray.Create(
            new Diagnostic(Severity.Info, "IL2240", "3 symbols renamed", null, null),
            new Diagnostic(Severity.Warning, "IL2020", "non-UTF8 identifiers", "global-metadata.dat: string blob", "use --exclude"));

        var images = ImmutableArray.Create(
            gameImage with { Types = [holderType.Id, itemType.Id, interfaceType.Id, enumType.Id] },
            mscorlibImage with { Types = [objectType.Id, listType.Id] });

        var types = ImmutableArray.Create(holderType, itemType, interfaceType, enumType, objectType, listType);

        return new SymbolModel(MB.Provenance(), images, types, methods, fields, [genericInstance], diagnostics);
    }
}
