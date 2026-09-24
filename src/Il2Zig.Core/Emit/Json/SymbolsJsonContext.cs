using System.Text.Json.Serialization;

namespace Il2Zig.Core.Emit.Json;

/// <summary>
/// AOT-safe (source-generated, no reflection — <c>Directory.Build.props</c>'s
/// <c>IsAotCompatible</c>) serialization metadata for the <c>symbols.json</c> DTO tree. Only the
/// root type needs a <c>[JsonSerializable]</c> attribute; the generator walks everything reachable
/// from it.
/// </summary>
[JsonSerializable(typeof(SymbolModelDto))]
internal sealed partial class SymbolsJsonContext : JsonSerializerContext;
