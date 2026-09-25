using System.Collections.Immutable;
using System.Reflection;

namespace Il2Zig.Core.Model;

/// <summary>
/// One type definition (doc 06 §1.1). Generic <i>instances</i> are not types in this sense; they are
/// <see cref="TypeRef.GenericInstance"/> references (and, from M5, <see cref="GenericInstanceSymbol"/>s).
/// </summary>
/// <param name="Id">Stable id; see <see cref="TypeId"/>.</param>
/// <param name="Image">The declaring image.</param>
/// <param name="Namespace">The original, unmangled namespace (<c>"Game.Systems"</c>, or <c>""</c>).
/// A nested type reports its outermost declaring type's namespace; the metadata stores an empty one.</param>
/// <param name="Name">The original simple name, arity marker included (<c>"List`1"</c>, <c>"&lt;&gt;c"</c>).</param>
/// <param name="FullName">
/// <c>Namespace + "." + Name</c> (just <c>Name</c> in the global namespace). A nested type is its
/// declaring type's <c>FullName + "+" + Name</c>: <c>"Game.Outer+Inner"</c>. Generic arguments never
/// appear. Stable ids hash this string, so its format is part of the contract.
/// </param>
/// <param name="FlatName">The globally unique, unescaped emitted identifier
/// (<c>"Game_Systems_Inventory_ItemStack"</c>; doc 06 §3.2, doc 07 §2.3). <see langword="null"/> until
/// the naming pass runs. Zig's <c>@"…"</c> quoting is applied at emit time, not stored here.</param>
/// <param name="DeclaringType">The enclosing type, for nested types.</param>
/// <param name="BaseType">The base type, or <see langword="null"/> for <c>System.Object</c>, interfaces
/// and <c>&lt;Module&gt;</c>. A <see cref="TypeRef"/>, not a <see cref="TypeId"/>, because a base type
/// can be a generic instance (<c>class Foo : List&lt;int&gt;</c>).</param>
/// <param name="Interfaces">Directly implemented interfaces, in metadata order; generic instances allowed.</param>
/// <param name="Kind">What sort of type this is.</param>
/// <param name="Flags">Derived convenience flags.</param>
/// <param name="Attributes">The raw ECMA-335 <c>TypeAttributes</c>.</param>
/// <param name="InstanceSize"><c>Il2CppTypeDefinitionSizes.instance_size</c>, or <see langword="null"/>
/// when the binary has no size record for this type. For a value type this is the boxed size.</param>
/// <param name="StaticSize"><c>Il2CppTypeDefinitionSizes.static_fields_size</c>, or <see langword="null"/>.</param>
/// <param name="Fields">Declared fields, in metadata order. Not inherited ones.</param>
/// <param name="Methods">Declared methods, in metadata order.</param>
/// <param name="NestedTypes">Directly nested types, in metadata order.</param>
/// <param name="GenericParameters">Empty unless this is a generic type definition.</param>
/// <param name="Enum">Present exactly when <paramref name="Kind"/> is <see cref="TypeKind.Enum"/>.</param>
/// <param name="Token">The type's metadata token.</param>
/// <param name="Layout">How far the emitter may trust the field offsets (doc 06 §1.1, doc 07 §4.4).</param>
/// <param name="Emit">What the filter pass decided to emit. <see cref="Emission.Full"/> until filtering runs.</param>
public sealed record TypeSymbol(
    TypeId Id,
    ImageId Image,
    string Namespace,
    string Name,
    string FullName,
    string? FlatName,
    TypeId? DeclaringType,
    TypeRef? BaseType,
    ImmutableArray<TypeRef> Interfaces,
    TypeKind Kind,
    TypeFlags Flags,
    TypeAttributes Attributes,
    int? InstanceSize,
    int? StaticSize,
    ImmutableArray<FieldId> Fields,
    ImmutableArray<MethodId> Methods,
    ImmutableArray<TypeId> NestedTypes,
    ImmutableArray<GenericParam> GenericParameters,
    EnumInfo? Enum,
    uint Token,
    LayoutStatus Layout,
    Emission Emit);

/// <summary>What sort of type a <see cref="TypeSymbol"/> is.</summary>
public enum TypeKind
{
    Class,
    Struct,
    Enum,
    Interface,
    Delegate,
}

/// <summary>Convenience flags derived from <see cref="TypeAttributes"/> and the type's shape.</summary>
[Flags]
public enum TypeFlags
{
    None = 0,
    Abstract = 1 << 0,
    Sealed = 1 << 1,

    /// <summary>C# <c>static class</c>: abstract and sealed.</summary>
    Static = 1 << 2,

    /// <summary>A generic type definition (has generic parameters).</summary>
    Generic = 1 << 3,
    Nested = 1 << 4,

    /// <summary>Compiler-generated: the name contains <c>&lt;</c> (closures, iterators, anonymous types).</summary>
    CompilerGenerated = 1 << 5,
}

/// <summary>How far the emitter may trust a type's field offsets (doc 06 §1.1).</summary>
public enum LayoutStatus
{
    /// <summary>Every instance field offset is known and consistent with the instance size.
    /// Emit a real <c>extern struct</c> with padding.</summary>
    Exact,

    /// <summary>An open generic type, or one with a field of unknown size. Emit the fields known to
    /// be right, stop at the first uncertainty, and pad the rest.</summary>
    Approximate,

    /// <summary>Emit <c>opaque {}</c>. Never guess.</summary>
    Unknown,
}

/// <summary>
/// What the filter pass (doc 06 §6) decided to emit for a type. Methods and fields have no setting of
/// their own: a type's methods are emitted only when it is <see cref="Full"/>, and its fields when it
/// is <see cref="Full"/> or <see cref="LayoutOnly"/>.
/// </summary>
public enum Emission
{
    /// <summary>Not emitted. A <see cref="TypeRef.Definition"/> pointing at this type is emitted as an
    /// opaque pointer, with a doc comment naming the original type.</summary>
    None,

    /// <summary>Name and field layout only, no methods: a referenced-but-excluded type under
    /// <c>depth = "signatures"</c>.</summary>
    LayoutOnly,

    /// <summary>Everything.</summary>
    Full,
}

/// <summary>A generic parameter of a type or method definition.</summary>
/// <param name="Index">Position within its owner's parameter list.</param>
/// <param name="Name">The declared name (<c>"T"</c>, <c>"TResult"</c>).</param>
/// <param name="Attributes">Variance and constraint flags.</param>
public sealed record GenericParam(int Index, string Name, GenericParameterAttributes Attributes);

/// <summary>An enum's underlying type. Its members are its <see cref="FieldStorage.Literal"/> fields,
/// each with a <see cref="FieldSymbol.ConstantValue"/>; the instance field <c>value__</c> holds the value.</summary>
public sealed record EnumInfo(PrimitiveKind UnderlyingType);

/// <summary>One field (doc 06 §1.2).</summary>
/// <param name="Id">Stable id; see <see cref="FieldId"/>.</param>
/// <param name="DeclaringType">The type that declares it.</param>
/// <param name="Name">The original C# name, verbatim.</param>
/// <param name="EmitName">The unescaped member identifier after member-scope collision resolution
/// (doc 06 §3.5). <see langword="null"/> until the naming pass runs.</param>
/// <param name="Type">The field's type.</param>
/// <param name="Offset">
/// Byte offset, <b>already header-adjusted</b> (doc 06 §4): relative to the type's <c>Fields</c>
/// struct for instance fields, and to the static storage block for static fields. The emitter never
/// adjusts it. <see langword="null"/> for <see cref="FieldStorage.Literal"/> and
/// <see cref="FieldStorage.ThreadStatic"/> fields, and whenever the offset is not known.
/// </param>
/// <param name="Storage">Where the field lives.</param>
/// <param name="ConstantValue">The value of a <see cref="FieldStorage.Literal"/> field; otherwise <see langword="null"/>.</param>
/// <param name="Attributes">The raw ECMA-335 <c>FieldAttributes</c>.</param>
/// <param name="Token">The field's metadata token.</param>
public sealed record FieldSymbol(
    FieldId Id,
    TypeId DeclaringType,
    string Name,
    string? EmitName,
    TypeRef Type,
    int? Offset,
    FieldStorage Storage,
    ConstantValue? ConstantValue,
    FieldAttributes Attributes,
    uint Token);

/// <summary>Where a field's value lives.</summary>
public enum FieldStorage
{
    Instance,
    Static,

    /// <summary><c>[ThreadStatic]</c>: a static whose raw <c>fieldOffsets</c> entry has the sign bit
    /// set (<c>0x80000000 | offsetInThreadStaticBlock</c>; the runtime turns it into -1). Accessed
    /// through <c>il2cpp_field_get_value</c>, never by offset (doc 06 §4.1).</summary>
    ThreadStatic,

    /// <summary>A compile-time constant (C# <c>const</c>, and enum members). No storage at all.</summary>
    Literal,
}

/// <summary>One method (doc 06 §1.3).</summary>
/// <param name="Id">Stable id; see <see cref="MethodId"/>.</param>
/// <param name="DeclaringType">The type that declares it.</param>
/// <param name="Name">The original C# name, verbatim (<c>".ctor"</c>, <c>"get_Health"</c>).</param>
/// <param name="EmitName">The unescaped member identifier after overload suffixing and collision
/// resolution (<c>"Add__Int32"</c>, <c>"_ctor"</c>; doc 06 §3.3–§3.5). <see langword="null"/> until
/// the naming pass runs.</param>
/// <param name="ReturnType">The return type (<see cref="PrimitiveKind.Void"/> for none).</param>
/// <param name="Parameters">Declared parameters. Never includes <c>this</c> or the trailing <c>MethodInfo*</c>.</param>
/// <param name="Kind">The method's role. Static/virtual/abstract are in <paramref name="Attributes"/>.</param>
/// <param name="Rva">Code address relative to the image base, or <see langword="null"/> when the
/// method has no compiled body (abstract, interface, icall, stripped — normal, not an error).</param>
/// <param name="AdjustorThunkRva">The boxed-<c>this</c> entry point of a value-type instance method.
/// Always <see langword="null"/> until B-9 (M5).</param>
/// <param name="RequiresRealMethodInfo">True when the compiled body may read its <c>MethodInfo*</c>,
/// so passing null would crash (doc 06 §5).</param>
/// <param name="GenericParameters">Empty unless this is a generic method definition.</param>
/// <param name="Attributes">The raw ECMA-335 <c>MethodAttributes</c>.</param>
/// <param name="ImplAttributes">The raw ECMA-335 <c>MethodImplAttributes</c> (<c>InternalCall</c> marks an icall).</param>
/// <param name="Token">The method's metadata token.</param>
/// <param name="VTableSlot">The vtable slot, or -1 for none.</param>
public sealed record MethodSymbol(
    MethodId Id,
    TypeId DeclaringType,
    string Name,
    string? EmitName,
    TypeRef ReturnType,
    ImmutableArray<ParamSymbol> Parameters,
    MethodKind Kind,
    uint? Rva,
    uint? AdjustorThunkRva,
    bool RequiresRealMethodInfo,
    ImmutableArray<GenericParam> GenericParameters,
    MethodAttributes Attributes,
    MethodImplAttributes ImplAttributes,
    uint Token,
    int VTableSlot);

/// <summary>
/// A method's role. Doc 06 §1.3 mixed role (getter, constructor) with dispatch (static, virtual) in
/// one enum; they are orthogonal (a getter can be static or virtual), so dispatch stays in
/// <see cref="MethodSymbol.Attributes"/> and icall in <see cref="MethodSymbol.ImplAttributes"/>.
/// </summary>
public enum MethodKind
{
    Ordinary,

    /// <summary><c>.ctor</c>.</summary>
    Constructor,

    /// <summary><c>.cctor</c>.</summary>
    StaticConstructor,

    /// <summary>A property's getter, paired through the property table.</summary>
    Getter,

    /// <summary>A property's setter, paired through the property table.</summary>
    Setter,

    /// <summary>An event's add/remove/raise accessor, paired through the event table.</summary>
    EventAccessor,

    /// <summary>A user-defined operator: a static, special-name <c>op_*</c> method.</summary>
    Operator,
}

/// <summary>One declared parameter.</summary>
/// <param name="Name">The declared name. May be empty in stripped metadata.</param>
/// <param name="Type">The parameter's type. For <c>ref</c>/<c>out</c>/<c>in</c> this is a <see cref="TypeRef.ByRef"/>.</param>
/// <param name="Modifier">How the parameter is passed.</param>
/// <param name="DefaultValue">The declared default value, if the parameter has one.</param>
public sealed record ParamSymbol(string Name, TypeRef Type, ParamModifier Modifier, ConstantValue? DefaultValue);

/// <summary>
/// How a parameter is passed. Doc 06 §1.3 also lists <c>Params</c>; that needs custom-attribute
/// decoding (<c>ParamArrayAttribute</c>), which is M5, so it is not representable until then.
/// </summary>
public enum ParamModifier
{
    None,
    Ref,
    Out,
    In,
}

/// <summary>
/// A generic instantiation IL2CPP compiled, e.g. <c>List&lt;int&gt;</c> (doc 06 §3.6). Populated
/// from B-9 (M5); always empty before then.
/// </summary>
/// <param name="Open">The generic type definition.</param>
/// <param name="Arguments">The type arguments.</param>
/// <param name="FlatName">The unescaped emitted identifier (<c>"System_Collections_Generic_List_1_Int32_"</c>).</param>
public sealed record GenericInstanceSymbol(TypeId Open, ImmutableArray<TypeRef> Arguments, string? FlatName);
