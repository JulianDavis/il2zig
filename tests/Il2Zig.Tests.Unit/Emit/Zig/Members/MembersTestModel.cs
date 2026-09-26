using System.Collections.Immutable;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Il2Zig.Core.Emit.Zig;
using Il2Zig.Core.Model;

namespace Il2Zig.Tests.Unit.Emit.Zig.Members;

/// <summary>
/// Minimal, fully-explicit model builder for the members track's own unit tests: unlike
/// <c>tests/Il2Zig.Tests.Unit/Model/ModelTestBuilders.cs</c> (which leaves <c>EmitName</c>/<c>FlatName</c>
/// null, since the naming pass fills them in), these tests need real, distinct emit names to drive
/// <see cref="MethodEmitter"/> and <see cref="KlassOfEmitter"/> directly, without running the full
/// naming pass. Ids are still real stable-id hashes so id-based sorting/equality behaves like a real
/// build would.
/// </summary>
internal static class MembersTestModel
{
    public static TypeId TypeId(string image, string fullName) => new(Hash("T|" + image + "|" + fullName));

    public static ImageId ImageId(string name) => new(Hash("I|" + name));

    public static MethodId MethodId(TypeId declaringType, string name, int disambiguator) =>
        new(Hash("M|" + declaringType.Value + "|" + name + "|#" + disambiguator.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    public static FieldId FieldId(TypeId declaringType, string name) => new(Hash("F|" + declaringType.Value + "|" + name));

    public static readonly TypeRef VoidT = new TypeRef.Primitive(PrimitiveKind.Void);
    public static readonly TypeRef Int32T = new TypeRef.Primitive(PrimitiveKind.I32);
    public static readonly TypeRef SingleT = new TypeRef.Primitive(PrimitiveKind.F32);
    public static readonly TypeRef BoolT = new TypeRef.Primitive(PrimitiveKind.Bool);

    public static TypeSymbol Type(
        string image,
        string ns,
        string name,
        string flatName,
        TypeKind kind = TypeKind.Class,
        TypeId? declaringType = null,
        TypeRef? baseType = null,
        ImmutableArray<TypeId> nestedTypes = default,
        Emission emit = Emission.Full,
        TypeAttributes attributes = TypeAttributes.Public,
        int instanceSize = 24)
    {
        var fullName = ns.Length == 0 ? name : ns + "." + name;
        var id = TypeId(image, fullName);
        return new TypeSymbol(
            id, ImageId(image), ns, name, fullName, flatName, declaringType, baseType, [],
            kind, TypeFlags.None, attributes, instanceSize, 0, [],
            [], // Methods — set afterward via WithMethods (needs this type's own id first)
            nestedTypes.IsDefault ? [] : nestedTypes, [], null, 1, LayoutStatus.Exact, emit);
    }

    /// <summary>Builds a type and lets the caller attach method ids afterward (TypeSymbol.Methods is
    /// populated by <see cref="WithMethods"/> since a method's id needs the declaring type's id first).</summary>
    public static TypeSymbol WithMethods(this TypeSymbol type, params MethodId[] methods) => type with { Methods = [.. methods] };

    public static MethodSymbol Method(
        TypeId declaringType,
        string name,
        string emitName,
        TypeRef returnType,
        ImmutableArray<ParamSymbol> parameters = default,
        MethodKind kind = MethodKind.Ordinary,
        uint? rva = 0x1000,
        bool requiresRealMethodInfo = false,
        MethodAttributes attributes = MethodAttributes.Public,
        MethodImplAttributes implAttributes = MethodImplAttributes.Managed,
        ImmutableArray<GenericParam> genericParameters = default,
        int vtableSlot = -1,
        int disambiguator = 0) => new(
        MethodId(declaringType, name, disambiguator), declaringType, name, emitName, returnType,
        parameters.IsDefault ? [] : parameters, kind, rva, null, requiresRealMethodInfo,
        genericParameters.IsDefault ? [] : genericParameters, attributes, implAttributes, 1, vtableSlot);

    public static ParamSymbol Param(string name, TypeRef type, ParamModifier modifier = ParamModifier.None, ConstantValue? defaultValue = null)
        => new(name, type, modifier, defaultValue);

    public static ImageSymbol Image(string name) => new(ImageId(name), name, System.IO.Path.GetFileNameWithoutExtension(name), [], 1);

    public static SymbolModel BuildModel(ImageSymbol image, params TypeSymbol[] types) => new(
        new Provenance("test", "", "GameAssembly.dll", 0x180000000, "", "39", "39", "test", Il2Zig.Core.Binary.Discovery.Confidence.High, DateTimeOffset.UnixEpoch, "test"),
        [image], [.. types], [], [], [], []);

    public static EmitContext ContextOf(SymbolModel model, ImmutableArray<MethodSymbol> methods, ImmutableArray<FieldSymbol> fields = default) =>
        new(model with { Methods = methods, Fields = fields.IsDefault ? [] : fields }, [], ZigEmitOptions.Default);

    private static string Hash(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes)[..16].ToLowerInvariant();
    }
}
