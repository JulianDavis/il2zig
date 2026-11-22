using System.Text.Json.Serialization;

namespace Il2Zig.Core.Emit.Json;

// The on-disk shape of symbols.json (I-1). Deliberately NOT the Model/ records themselves:
// - Model/ records use ImmutableArray<T>, which System.Text.Json source generation cannot bind
//   constructor parameters for without a hand-written converter per closed generic instantiation;
//   these DTOs use plain arrays (T[]), which the source generator supports natively.
// - TypeRef and ConstantValue are abstract record hierarchies. Rather than lean on STJ's
//   [JsonDerivedType] polymorphism (which needs one attribute per subtype on the shared base and
//   has AOT/source-gen rough edges for deeply recursive hierarchies), each gets one flat DTO with a
//   string "Kind" discriminator and the union of every subtype's fields, all nullable except the
//   ones the active Kind needs. This keeps the JSON self-describing and the mapping code
//   (SymbolsJson.cs) trivial to audit for completeness against Model/TypeRef.cs and
//   Model/ConstantValue.cs.
// Every string property is read/written through LosslessStringConverter (registered on
// SymbolsJsonContext) so obfuscated names with lone UTF-16 surrogates still round-trip.

public sealed record SymbolModelDto(
    string SymbolsFormatVersion,
    ProvenanceDto Provenance,
    ImageSymbolDto[] Images,
    TypeSymbolDto[] Types,
    MethodSymbolDto[] Methods,
    FieldSymbolDto[] Fields,
    GenericInstanceSymbolDto[] GenericInstances,
    DiagnosticDto[] Diagnostics);

public sealed record ProvenanceDto(
    string ToolVersion,
    string BinarySha256,
    string BinaryFileName,
    ulong ImageBase,
    string MetadataSha256,
    string MetadataVersion,
    string SchemaId,
    string DiscoveryStrategy,
    string Confidence,
    DateTimeOffset? GeneratedAtUtc,
    string CommandLine);

public sealed record ImageSymbolDto(
    string Id,
    string Name,
    string AssemblyName,
    string[] Types,
    uint Token);

public sealed record TypeSymbolDto(
    string Id,
    string Image,
    string Namespace,
    string Name,
    string FullName,
    string? FlatName,
    string? DeclaringType,
    TypeRefDto? BaseType,
    TypeRefDto[] Interfaces,
    string Kind,
    string Flags,
    string Attributes,
    int? InstanceSize,
    int? StaticSize,
    string[] Fields,
    string[] Methods,
    string[] NestedTypes,
    GenericParamDto[] GenericParameters,
    EnumInfoDto? Enum,
    uint Token,
    string Layout,
    string Emit);

public sealed record GenericParamDto(int Index, string Name, string Attributes);

public sealed record EnumInfoDto(string UnderlyingType);

public sealed record FieldSymbolDto(
    string Id,
    string DeclaringType,
    string Name,
    string? EmitName,
    TypeRefDto Type,
    int? Offset,
    string Storage,
    ConstantValueDto? ConstantValue,
    string Attributes,
    uint Token);

public sealed record MethodSymbolDto(
    string Id,
    string DeclaringType,
    string Name,
    string? EmitName,
    TypeRefDto ReturnType,
    ParamSymbolDto[] Parameters,
    string Kind,
    uint? Rva,
    uint? AdjustorThunkRva,
    bool RequiresRealMethodInfo,
    GenericParamDto[] GenericParameters,
    string Attributes,
    string ImplAttributes,
    uint Token,
    int VTableSlot);

public sealed record ParamSymbolDto(string Name, TypeRefDto Type, string Modifier, ConstantValueDto? DefaultValue);

public sealed record GenericInstanceSymbolDto(string Open, TypeRefDto[] Arguments, string? FlatName);

public sealed record DiagnosticDto(string Severity, string Code, string Message, string? Context, string? Suggestion);

/// <summary>
/// One <see cref="Model.TypeRef"/> node. <c>Kind</c> is one of: <c>Primitive</c>, <c>Definition</c>,
/// <c>Pointer</c>, <c>ByRef</c>, <c>SzArray</c>, <c>MdArray</c>, <c>GenericInstance</c>,
/// <c>GenericParameter</c>, <c>Opaque</c> — the fields each one uses:
/// <list type="table">
/// <item><c>Primitive</c> — <c>PrimitiveKind</c></item>
/// <item><c>Definition</c> — <c>DefinitionId</c></item>
/// <item><c>Pointer</c> — <c>Inner</c> (the pointee)</item>
/// <item><c>ByRef</c> — <c>Inner</c> (the referent)</item>
/// <item><c>SzArray</c> — <c>Inner</c> (the element)</item>
/// <item><c>MdArray</c> — <c>Inner</c> (the element), <c>Rank</c></item>
/// <item><c>GenericInstance</c> — <c>GenericOpenId</c>, <c>GenericArgs</c></item>
/// <item><c>GenericParameter</c> — <c>ParamIndex</c>, <c>IsMethodParameter</c>, <c>ParamName</c></item>
/// <item><c>Opaque</c> — <c>OpaqueOriginalName</c>, <c>OpaqueReason</c></item>
/// </list>
/// </summary>
public sealed record TypeRefDto(
    string Kind,
    string? PrimitiveKind = null,
    string? DefinitionId = null,
    TypeRefDto? Inner = null,
    int? Rank = null,
    string? GenericOpenId = null,
    TypeRefDto[]? GenericArgs = null,
    int? ParamIndex = null,
    bool? IsMethodParameter = null,
    string? ParamName = null,
    string? OpaqueOriginalName = null,
    string? OpaqueReason = null);

/// <summary>One <see cref="Model.ConstantValue"/>. <c>Kind</c> is one of: <c>Int</c>, <c>UInt</c>,
/// <c>Float</c>, <c>Bool</c>, <c>Char</c>, <c>String</c>, <c>Null</c>. <c>CharCodeUnit</c> stores a
/// <see cref="Model.ConstantValue.Char"/> as its raw UTF-16 code unit (not a JSON string) so an
/// unpaired-surrogate <c>char</c> value — reachable via <c>[MarshalAs]</c>-free obfuscated
/// metadata — still round-trips exactly. <c>FloatValue</c> is written as a JSON number, or as the
/// string <c>"NaN"</c>, <c>"Infinity"</c> or <c>"-Infinity"</c> (real constants include
/// <c>float.NaN</c> and <c>double.PositiveInfinity</c>, which plain JSON numbers cannot express). A
/// NaN comes back as the canonical NaN; every NaN the metadata decoder produces from a C# constant is
/// canonical already.</summary>
public sealed record ConstantValueDto(
    string Kind,
    long? IntValue = null,
    ulong? UIntValue = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowNamedFloatingPointLiterals)] double? FloatValue = null,
    bool? BoolValue = null,
    ushort? CharCodeUnit = null,
    string? StringValue = null);
