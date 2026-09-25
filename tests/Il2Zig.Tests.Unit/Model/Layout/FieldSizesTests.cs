using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Layout;

namespace Il2Zig.Tests.Unit.Model.Layout;

/// <summary>The size oracle against libil2cpp's <c>FieldLayout::GetTypeSizeAndAlignment</c>.</summary>
public class FieldSizesTests
{
    private static readonly Dictionary<TypeId, TypeShape> Shapes = new()
    {
        [new("Class")] = new(TypeKind.Class, 40, null, false),
        [new("Iface")] = new(TypeKind.Interface, 16, null, false),
        [new("Deleg")] = new(TypeKind.Delegate, 136, null, false),
        [new("Vec3")] = new(TypeKind.Struct, 28, null, false),
        [new("Empty")] = new(TypeKind.Struct, 17, null, false),
        [new("NoSize")] = new(TypeKind.Struct, null, null, false),
        [new("HeaderOnly")] = new(TypeKind.Struct, 16, null, false),
        [new("OpenStruct")] = new(TypeKind.Struct, 0, null, true),
        [new("OpenClass")] = new(TypeKind.Class, 0, null, true),
        [new("Byte")] = new(TypeKind.Enum, 17, PrimitiveKind.U8, false),
        [new("Long")] = new(TypeKind.Enum, 24, PrimitiveKind.I64, false),
        [new("NestedEnum")] = new(TypeKind.Enum, 0, PrimitiveKind.I16, true),
        [new("NoUnderlying")] = new(TypeKind.Enum, 20, null, false),
    };

    private static FieldSize Of(TypeRef type) => FieldSizes.Of(type, id => Shapes.TryGetValue(id, out var s) ? s : null);

    private static TypeRef.Definition Def(string id) => new(new TypeId(id));

    [Theory]
    [InlineData(PrimitiveKind.Bool, 1)]
    [InlineData(PrimitiveKind.I8, 1)]
    [InlineData(PrimitiveKind.U8, 1)]
    [InlineData(PrimitiveKind.Char, 2)]
    [InlineData(PrimitiveKind.I16, 2)]
    [InlineData(PrimitiveKind.U16, 2)]
    [InlineData(PrimitiveKind.I32, 4)]
    [InlineData(PrimitiveKind.U32, 4)]
    [InlineData(PrimitiveKind.F32, 4)]
    [InlineData(PrimitiveKind.I64, 8)]
    [InlineData(PrimitiveKind.U64, 8)]
    [InlineData(PrimitiveKind.F64, 8)]
    [InlineData(PrimitiveKind.IntPtr, 8)]
    [InlineData(PrimitiveKind.UIntPtr, 8)]
    public void Primitives_HaveTheirNaturalSize(PrimitiveKind kind, int size) =>
        Assert.Equal(size, Of(new TypeRef.Primitive(kind)).Size);

    [Fact]
    public void Void_IsUnknown() => Assert.Null(Of(new TypeRef.Primitive(PrimitiveKind.Void)).Size);

    [Fact]
    public void ReferencesPointersArraysAndByrefs_AreOnePointer()
    {
        var i32 = new TypeRef.Primitive(PrimitiveKind.I32);
        Assert.Equal(8, Of(Def("Class")).Size);
        Assert.Equal(8, Of(Def("Iface")).Size);
        Assert.Equal(8, Of(Def("Deleg")).Size);
        Assert.Equal(8, Of(new TypeRef.Pointer(i32)).Size);
        Assert.Equal(8, Of(new TypeRef.ByRef(Def("Vec3"))).Size);
        Assert.Equal(8, Of(new TypeRef.SzArray(Def("Vec3"))).Size);
        Assert.Equal(8, Of(new TypeRef.MdArray(i32, 2)).Size);
        Assert.Equal(8, Of(new TypeRef.GenericInstance(new TypeId("OpenClass"), [i32])).Size);
    }

    [Fact]
    public void Struct_IsInstanceSizeMinusTheHeader_AndNamesItself()
    {
        var vec3 = Of(Def("Vec3"));
        Assert.Equal(12, vec3.Size);
        Assert.Equal(new TypeId("Vec3"), vec3.ByValueStruct);
        Assert.Equal(1, Of(Def("Empty")).Size);
    }

    [Theory]
    [InlineData("NoSize")]
    [InlineData("HeaderOnly")]
    [InlineData("OpenStruct")]
    [InlineData("NotInTheModel")]
    public void Struct_WithoutAUsableSize_IsUnknown(string id)
    {
        var size = Of(Def(id));
        Assert.Null(size.Size);
        Assert.Null(size.ByValueStruct);
        Assert.NotNull(size.UnknownReason);
    }

    [Fact]
    public void Enum_IsItsUnderlyingSize_EvenAsAGenericInstance()
    {
        Assert.Equal(1, Of(Def("Byte")).Size);
        Assert.Equal(8, Of(Def("Long")).Size);
        Assert.Null(Of(Def("Long")).ByValueStruct);
        Assert.Equal(2, Of(new TypeRef.GenericInstance(new TypeId("NestedEnum"), [new TypeRef.Primitive(PrimitiveKind.I32)])).Size);
        Assert.Null(Of(Def("NoUnderlying")).Size);
    }

    [Fact]
    public void GenericParameters_GenericStructInstances_AndOpaques_AreUnknown()
    {
        Assert.Null(Of(new TypeRef.GenericParameter(0, false, "T")).Size);
        Assert.Null(Of(new TypeRef.GenericParameter(0, true, "TResult")).Size);
        Assert.Null(Of(new TypeRef.GenericInstance(new TypeId("OpenStruct"), [new TypeRef.Primitive(PrimitiveKind.I32)])).Size);
        Assert.Null(Of(new TypeRef.GenericInstance(new TypeId("NotInTheModel"), [])).Size);
        Assert.Null(Of(new TypeRef.Opaque("X", "why")).Size);
    }

    [Fact]
    public void TypeShape_From_ReadsTheSymbol()
    {
        var type = ModelTestBuilders.Type("Game.dll", "Game", "E", TypeKind.Enum) with
        {
            InstanceSize = 20,
            Enum = new EnumInfo(PrimitiveKind.I32),
            Flags = TypeFlags.Generic,
        };

        Assert.Equal(new TypeShape(TypeKind.Enum, 20, PrimitiveKind.I32, true), TypeShape.From(type));
    }
}
