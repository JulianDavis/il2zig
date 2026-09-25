using System.Collections.Immutable;
using System.Reflection;
using Il2Zig.Core.Binary.Discovery;
using Il2Zig.Core.Model;

namespace Il2Zig.Tests.Unit.Model;

/// <summary>
/// Small factories for hand-built <see cref="SymbolModel"/>s, shared by the naming/select/json test
/// suites so each test only states what it actually varies. Ids are the real stable-id hashes
/// (<see cref="StableIds"/>) rather than synthetic strings, so ordering tests
/// (doc 06 §3.5 "ordered by stable id") exercise the real ordering a build would produce.
/// </summary>
internal static class ModelTestBuilders
{
    public static Provenance Provenance() => new(
        ToolVersion: "test",
        BinarySha256: "0000000000000000000000000000000000000000000000000000000000000",
        BinaryFileName: "GameAssembly.dll",
        ImageBase: 0x180000000,
        MetadataSha256: "1111111111111111111111111111111111111111111111111111111111111",
        MetadataVersion: "39",
        SchemaId: "v39",
        DiscoveryStrategy: "data-scan",
        Confidence: Confidence.High,
        GeneratedAtUtc: new DateTimeOffset(2026, 9, 24, 0, 0, 0, TimeSpan.Zero),
        CommandLine: "il2zig generate --game X");

    public static ImageSymbol Image(string name, ImmutableArray<TypeId> types = default) => new(
        StableIds.Image(name), name, System.IO.Path.GetFileNameWithoutExtension(name),
        types.IsDefault ? [] : types, Token: 1);

    public static TypeSymbol Type(
        string image,
        string ns,
        string name,
        TypeKind kind = TypeKind.Class,
        TypeId? declaringType = null,
        TypeRef? baseType = null,
        ImmutableArray<TypeRef> interfaces = default,
        ImmutableArray<FieldId> fields = default,
        ImmutableArray<MethodId> methods = default,
        ImmutableArray<TypeId> nestedTypes = default,
        Emission emit = Emission.Full)
    {
        var fullName = ns.Length == 0 ? name : ns + "." + name;
        return new TypeSymbol(
            StableIds.Type(image, fullName), StableIds.Image(image), ns, name, fullName, null,
            declaringType, baseType, interfaces.IsDefault ? [] : interfaces, kind, TypeFlags.None,
            TypeAttributes.Public, InstanceSize: 16, StaticSize: 0,
            fields.IsDefault ? [] : fields, methods.IsDefault ? [] : methods,
            nestedTypes.IsDefault ? [] : nestedTypes, [], null, Token: 1,
            LayoutStatus.Exact, emit);
    }

    public static FieldSymbol Field(TypeId declaringType, string name, TypeRef type, int offset = 0) => new(
        StableIds.Field(declaringType, name), declaringType, name, null, type, offset,
        FieldStorage.Instance, null, FieldAttributes.Public, Token: 1);

    public static MethodSymbol Method(
        TypeId declaringType,
        string returnTypeFullNameForId,
        string name,
        TypeRef returnType,
        ImmutableArray<ParamSymbol> parameters = default,
        MethodKind kind = MethodKind.Ordinary) => new(
        StableIds.Method(declaringType, name, returnTypeFullNameForId, parameters.IsDefault ? [] : parameters),
        declaringType, name, null, returnType, parameters.IsDefault ? [] : parameters, kind,
        Rva: 0x1000, AdjustorThunkRva: null, RequiresRealMethodInfo: false, [],
        MethodAttributes.Public, MethodImplAttributes.Managed, Token: 1, VTableSlot: -1);

    public static ParamSymbol Param(string name, TypeRef type, ParamModifier modifier = ParamModifier.None)
        => new(name, type, modifier, null);

    public static readonly TypeRef Int32 = new TypeRef.Primitive(PrimitiveKind.I32);
    public static readonly TypeRef StringType = new TypeRef.Primitive(PrimitiveKind.I32); // placeholder unused
}

/// <summary>Doc 06 §7's stable-id formulas, reproduced for tests so ordering assertions use real ids.</summary>
internal static class StableIds
{
    public static ImageId Image(string name) => new(Hash("I|" + name));

    public static TypeId Type(string image, string fullName) => new(Hash("T|" + image + "|" + fullName));

    public static FieldId Field(TypeId typeId, string fieldName) => new(Hash("F|" + typeId.Value + "|" + fieldName));

    public static MethodId Method(TypeId typeId, string name, string returnTypeFullName, ImmutableArray<ParamSymbol> parameters)
    {
        var paramNames = string.Join(",", parameters.Select(p => TypeRefFullNameForId(p.Type)));
        return new MethodId(Hash("M|" + typeId.Value + "|" + name + "|" + returnTypeFullName + "|" + paramNames));
    }

    private static string TypeRefFullNameForId(TypeRef r) => r switch
    {
        TypeRef.Primitive p => p.Kind.ToString(),
        _ => r.ToString() ?? "?",
    };

    private static string Hash(string input)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes)[..16].ToLowerInvariant();
    }
}
