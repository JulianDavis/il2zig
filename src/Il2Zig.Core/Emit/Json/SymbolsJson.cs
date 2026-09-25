using System.Collections.Immutable;
using System.Text.Json;
using Il2Zig.Core.Binary.Discovery;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Model;

namespace Il2Zig.Core.Emit.Json;

/// <summary>
/// I-1: a lossless, deterministic <c>symbols.json</c> writer/reader for the whole
/// <see cref="SymbolModel"/> — every field, including polymorphic <see cref="TypeRef"/>/
/// <see cref="ConstantValue"/>, <c>ulong</c> constants above <see cref="long.MaxValue"/>, and
/// nullable ids. The format carries its own version (<see cref="SymbolsFormatVersion"/>), separate
/// from the metadata/tool version doc 06 keeps out of <c>Model/</c>. Serialization goes through
/// <see cref="SymbolsJsonContext"/>'s source-generated <c>JsonTypeInfo&lt;SymbolModelDto&gt;</c>
/// exclusively (the <see cref="JsonSerializer"/> overload that takes a <c>JsonTypeInfo</c>
/// directly), so this stays AOT-safe with no reflection fallback.
/// </summary>
public static class SymbolsJson
{
    /// <summary>The <c>symbols.json</c> format's own version, bumped whenever the DTO shape in
    /// <see cref="SymbolsJsonDto"/> changes in a way that isn't backward compatible. Not the
    /// metadata version and not the tool version — see <c>ModelVersionLintTests</c>'s allow-list.</summary>
    public const string SymbolsFormatVersion = "1";

    public static void Write(SymbolModel model, Stream destination)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(destination);
        var dto = ToDto(model);
        JsonSerializer.Serialize(destination, dto, SymbolsJsonContext.Default.SymbolModelDto);
    }

    public static string WriteToString(SymbolModel model)
    {
        using var stream = new MemoryStream();
        Write(model, stream);
        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    public static SymbolModel Read(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var dto = JsonSerializer.Deserialize(source, SymbolsJsonContext.Default.SymbolModelDto)
            ?? throw new JsonException("symbols.json root was JSON null");

        if (dto.SymbolsFormatVersion != SymbolsFormatVersion)
        {
            throw new JsonException(
                $"symbols.json format version '{dto.SymbolsFormatVersion}' is not supported by this "
                + $"build of il2zig (expects '{SymbolsFormatVersion}').");
        }

        return FromDto(dto);
    }

    public static SymbolModel ReadFromString(string json)
    {
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
        return Read(stream);
    }

    // ---------------------------------------------------------------------------------------- //
    // Model -> Dto. Every string that came from the game (names, messages — anything that is not
    // a hex id or a member of one of our own fixed vocabularies) goes through E()/EN() so a lone
    // UTF-16 surrogate survives the UTF-8 round trip (see LosslessStrings).
    // ---------------------------------------------------------------------------------------- //

    private static string E(string s) => LosslessStrings.Encode(s);

    private static string? EN(string? s) => s is null ? null : LosslessStrings.Encode(s);

    private static SymbolModelDto ToDto(SymbolModel m) => new(
        SymbolsFormatVersion,
        ToDto(m.Provenance),
        [.. m.Images.Select(ToDto)],
        [.. m.Types.Select(ToDto)],
        [.. m.Methods.Select(ToDto)],
        [.. m.Fields.Select(ToDto)],
        [.. m.GenericInstances.Select(ToDto)],
        [.. m.Diagnostics.Select(ToDto)]);

    private static ProvenanceDto ToDto(Provenance p) => new(
        E(p.ToolVersion), E(p.BinarySha256), E(p.BinaryFileName), p.ImageBase, E(p.MetadataSha256),
        E(p.MetadataVersion), E(p.SchemaId), E(p.DiscoveryStrategy), p.Confidence.ToString(),
        p.GeneratedAtUtc, E(p.CommandLine));

    private static ImageSymbolDto ToDto(ImageSymbol i) => new(
        i.Id.Value, E(i.Name), E(i.AssemblyName), [.. i.Types.Select(t => t.Value)], i.Token);

    private static TypeSymbolDto ToDto(TypeSymbol t) => new(
        t.Id.Value, t.Image.Value, E(t.Namespace), E(t.Name), E(t.FullName), EN(t.FlatName),
        t.DeclaringType?.Value,
        t.BaseType is null ? null : ToDto(t.BaseType),
        [.. t.Interfaces.Select(ToDto)],
        t.Kind.ToString(), t.Flags.ToString(), t.Attributes.ToString(),
        t.InstanceSize, t.StaticSize,
        [.. t.Fields.Select(f => f.Value)],
        [.. t.Methods.Select(mm => mm.Value)],
        [.. t.NestedTypes.Select(n => n.Value)],
        [.. t.GenericParameters.Select(ToDto)],
        t.Enum is null ? null : new EnumInfoDto(t.Enum.UnderlyingType.ToString()),
        t.Token, t.Layout.ToString(), t.Emit.ToString());

    private static GenericParamDto ToDto(GenericParam g) => new(g.Index, E(g.Name), g.Attributes.ToString());

    private static FieldSymbolDto ToDto(FieldSymbol f) => new(
        f.Id.Value, f.DeclaringType.Value, E(f.Name), EN(f.EmitName), ToDto(f.Type), f.Offset,
        f.Storage.ToString(), f.ConstantValue is null ? null : ToDto(f.ConstantValue),
        f.Attributes.ToString(), f.Token);

    private static MethodSymbolDto ToDto(MethodSymbol m) => new(
        m.Id.Value, m.DeclaringType.Value, E(m.Name), EN(m.EmitName), ToDto(m.ReturnType),
        [.. m.Parameters.Select(ToDto)], m.Kind.ToString(), m.Rva, m.AdjustorThunkRva,
        m.RequiresRealMethodInfo, [.. m.GenericParameters.Select(ToDto)],
        m.Attributes.ToString(), m.ImplAttributes.ToString(), m.Token, m.VTableSlot);

    private static ParamSymbolDto ToDto(ParamSymbol p) => new(
        E(p.Name), ToDto(p.Type), p.Modifier.ToString(), p.DefaultValue is null ? null : ToDto(p.DefaultValue));

    private static GenericInstanceSymbolDto ToDto(GenericInstanceSymbol g) => new(
        g.Open.Value, [.. g.Arguments.Select(ToDto)], EN(g.FlatName));

    private static DiagnosticDto ToDto(Diagnostic d) => new(
        d.Severity.ToString(), d.Code, E(d.Message), EN(d.Context), EN(d.Suggestion));

    private static TypeRefDto ToDto(TypeRef r) => r switch
    {
        TypeRef.Primitive p => new TypeRefDto("Primitive", PrimitiveKind: p.Kind.ToString()),
        TypeRef.Definition d => new TypeRefDto("Definition", DefinitionId: d.Id.Value),
        TypeRef.Pointer p => new TypeRefDto("Pointer", Inner: ToDto(p.Pointee)),
        TypeRef.ByRef b => new TypeRefDto("ByRef", Inner: ToDto(b.Referent)),
        TypeRef.SzArray a => new TypeRefDto("SzArray", Inner: ToDto(a.Element)),
        TypeRef.MdArray a => new TypeRefDto("MdArray", Inner: ToDto(a.Element), Rank: a.Rank),
        TypeRef.GenericInstance g => new TypeRefDto(
            "GenericInstance", GenericOpenId: g.Open.Value, GenericArgs: [.. g.Arguments.Select(ToDto)]),
        TypeRef.GenericParameter gp => new TypeRefDto(
            "GenericParameter", ParamIndex: gp.Index, IsMethodParameter: gp.IsMethodParameter, ParamName: E(gp.Name)),
        TypeRef.Opaque o => new TypeRefDto("Opaque", OpaqueOriginalName: E(o.OriginalName), OpaqueReason: E(o.Reason)),
        _ => throw new ArgumentOutOfRangeException(nameof(r), r, "unknown TypeRef kind"),
    };

    private static ConstantValueDto ToDto(ConstantValue c) => c switch
    {
        ConstantValue.Int i => new ConstantValueDto("Int", IntValue: i.Value),
        ConstantValue.UInt u => new ConstantValueDto("UInt", UIntValue: u.Value),
        ConstantValue.Float f => new ConstantValueDto("Float", FloatValue: f.Value),
        ConstantValue.Bool b => new ConstantValueDto("Bool", BoolValue: b.Value),
        ConstantValue.Char ch => new ConstantValueDto("Char", CharCodeUnit: ch.Value),
        ConstantValue.String s => new ConstantValueDto("String", StringValue: E(s.Value)),
        ConstantValue.Null => new ConstantValueDto("Null"),
        _ => throw new ArgumentOutOfRangeException(nameof(c), c, "unknown ConstantValue kind"),
    };

    // ---------------------------------------------------------------------------------------- //
    // Dto -> Model
    // ---------------------------------------------------------------------------------------- //

    private static string D(string s) => LosslessStrings.Decode(s);

    private static string? DN(string? s) => s is null ? null : LosslessStrings.Decode(s);

    private static SymbolModel FromDto(SymbolModelDto d) => new(
        FromDtoProvenance(d.Provenance),
        [.. d.Images.Select(FromDto)],
        [.. d.Types.Select(FromDto)],
        [.. d.Methods.Select(FromDto)],
        [.. d.Fields.Select(FromDto)],
        [.. d.GenericInstances.Select(FromDto)],
        [.. d.Diagnostics.Select(FromDto)]);

    private static Provenance FromDtoProvenance(ProvenanceDto p) => new(
        D(p.ToolVersion), D(p.BinarySha256), D(p.BinaryFileName), p.ImageBase, D(p.MetadataSha256),
        D(p.MetadataVersion), D(p.SchemaId), D(p.DiscoveryStrategy), ParseEnum<Confidence>(p.Confidence),
        p.GeneratedAtUtc, D(p.CommandLine));

    private static ImageSymbol FromDto(ImageSymbolDto i) => new(
        new ImageId(i.Id), D(i.Name), D(i.AssemblyName), [.. i.Types.Select(t => new TypeId(t))], i.Token);

    private static TypeSymbol FromDto(TypeSymbolDto t) => new(
        new TypeId(t.Id), new ImageId(t.Image), D(t.Namespace), D(t.Name), D(t.FullName), DN(t.FlatName),
        t.DeclaringType is null ? null : new TypeId(t.DeclaringType),
        t.BaseType is null ? null : FromDto(t.BaseType),
        [.. t.Interfaces.Select(FromDto)],
        ParseEnum<TypeKind>(t.Kind), ParseFlags<TypeFlags>(t.Flags),
        ParseFlags<System.Reflection.TypeAttributes>(t.Attributes),
        t.InstanceSize, t.StaticSize,
        [.. t.Fields.Select(f => new FieldId(f))],
        [.. t.Methods.Select(mm => new MethodId(mm))],
        [.. t.NestedTypes.Select(n => new TypeId(n))],
        [.. t.GenericParameters.Select(FromDto)],
        t.Enum is null ? null : new EnumInfo(ParseEnum<PrimitiveKind>(t.Enum.UnderlyingType)),
        t.Token, ParseEnum<LayoutStatus>(t.Layout), ParseEnum<Emission>(t.Emit));

    private static GenericParam FromDto(GenericParamDto g)
        => new(g.Index, D(g.Name), ParseFlags<System.Reflection.GenericParameterAttributes>(g.Attributes));

    private static FieldSymbol FromDto(FieldSymbolDto f) => new(
        new FieldId(f.Id), new TypeId(f.DeclaringType), D(f.Name), DN(f.EmitName), FromDto(f.Type), f.Offset,
        ParseEnum<FieldStorage>(f.Storage), f.ConstantValue is null ? null : FromDto(f.ConstantValue),
        ParseFlags<System.Reflection.FieldAttributes>(f.Attributes), f.Token);

    private static MethodSymbol FromDto(MethodSymbolDto m) => new(
        new MethodId(m.Id), new TypeId(m.DeclaringType), D(m.Name), DN(m.EmitName), FromDto(m.ReturnType),
        [.. m.Parameters.Select(FromDto)], ParseEnum<MethodKind>(m.Kind), m.Rva, m.AdjustorThunkRva,
        m.RequiresRealMethodInfo, [.. m.GenericParameters.Select(FromDto)],
        ParseFlags<System.Reflection.MethodAttributes>(m.Attributes),
        ParseFlags<System.Reflection.MethodImplAttributes>(m.ImplAttributes),
        m.Token, m.VTableSlot);

    private static ParamSymbol FromDto(ParamSymbolDto p) => new(
        D(p.Name), FromDto(p.Type), ParseEnum<ParamModifier>(p.Modifier),
        p.DefaultValue is null ? null : FromDto(p.DefaultValue));

    private static GenericInstanceSymbol FromDto(GenericInstanceSymbolDto g) => new(
        new TypeId(g.Open), [.. g.Arguments.Select(FromDto)], DN(g.FlatName));

    private static Diagnostic FromDto(DiagnosticDto d) => new(
        ParseEnum<Severity>(d.Severity), d.Code, D(d.Message), DN(d.Context), DN(d.Suggestion));

    private static TypeRef FromDto(TypeRefDto d) => d.Kind switch
    {
        "Primitive" => new TypeRef.Primitive(ParseEnum<PrimitiveKind>(d.PrimitiveKind!)),
        "Definition" => new TypeRef.Definition(new TypeId(d.DefinitionId!)),
        "Pointer" => new TypeRef.Pointer(FromDto(d.Inner!)),
        "ByRef" => new TypeRef.ByRef(FromDto(d.Inner!)),
        "SzArray" => new TypeRef.SzArray(FromDto(d.Inner!)),
        "MdArray" => new TypeRef.MdArray(FromDto(d.Inner!), d.Rank!.Value),
        "GenericInstance" => new TypeRef.GenericInstance(
            new TypeId(d.GenericOpenId!), [.. d.GenericArgs!.Select(FromDto)]),
        "GenericParameter" => new TypeRef.GenericParameter(d.ParamIndex!.Value, d.IsMethodParameter!.Value, D(d.ParamName!)),
        "Opaque" => new TypeRef.Opaque(D(d.OpaqueOriginalName!), D(d.OpaqueReason!)),
        _ => throw new JsonException($"unknown TypeRef Kind '{d.Kind}'"),
    };

    private static ConstantValue FromDto(ConstantValueDto d) => d.Kind switch
    {
        "Int" => new ConstantValue.Int(d.IntValue!.Value),
        "UInt" => new ConstantValue.UInt(d.UIntValue!.Value),
        "Float" => new ConstantValue.Float(d.FloatValue!.Value),
        "Bool" => new ConstantValue.Bool(d.BoolValue!.Value),
        "Char" => new ConstantValue.Char((char)d.CharCodeUnit!.Value),
        "String" => new ConstantValue.String(D(d.StringValue!)),
        "Null" => new ConstantValue.Null(),
        _ => throw new JsonException($"unknown ConstantValue Kind '{d.Kind}'"),
    };

    private static TEnum ParseEnum<TEnum>(string value) where TEnum : struct, Enum
        => Enum.Parse<TEnum>(value, ignoreCase: false);

    /// <summary>Same as <see cref="ParseEnum{TEnum}"/> but named separately for BCL <c>[Flags]</c>
    /// enums (ECMA-335 attribute bitfields) at the call site — behaviour is identical
    /// (<see cref="Enum.Parse{TEnum}(string)"/> already parses comma-separated flag combinations
    /// and the zero-value member name <c>ToString()</c> renders for an all-zero bitfield).</summary>
    private static TEnum ParseFlags<TEnum>(string value) where TEnum : struct, Enum
        => Enum.Parse<TEnum>(value, ignoreCase: false);
}
