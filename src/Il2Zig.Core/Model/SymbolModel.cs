using System.Collections.Immutable;
using Il2Zig.Core.Binary.Discovery;
using Il2Zig.Core.Diagnostics;

namespace Il2Zig.Core.Model;

/// <summary>
/// The IR (doc 06): a language-neutral description of the whole app, and the single source of
/// truth for every output. It contains no Zig, no metadata version (outside
/// <see cref="Provenance"/>) and no file paths. If the emitter needs to ask the metadata a
/// question, that is a bug in this layer.
/// </summary>
/// <remarks>
/// <para>
/// The model is always <b>complete</b>: filtering sets <see cref="TypeSymbol.Emit"/> and never
/// deletes a symbol (doc 06 §6), so <c>symbols.json</c> describes the whole app regardless of
/// filters.
/// </para>
/// <para>
/// Symbols cross-reference each other by stable id, never by array index. Every array is sorted by
/// its elements' metadata order (image order, then type-definition index, then member index), so
/// two runs over the same inputs produce the same model element for element.
/// </para>
/// <para>
/// Built in the order doc 06 §2 fixes: index, resolve type references, adjust offsets, classify
/// methods, compute <see cref="MethodSymbol.RequiresRealMethodInfo"/>, assign stable ids, name
/// (over the <i>unfiltered</i> set), then filter. Before naming, <see cref="TypeSymbol.FlatName"/>
/// and every <c>EmitName</c> are <see langword="null"/>. Before filtering, every
/// <see cref="TypeSymbol.Emit"/> is <see cref="Emission.Full"/>.
/// </para>
/// </remarks>
public sealed record SymbolModel(
    Provenance Provenance,
    ImmutableArray<ImageSymbol> Images,
    ImmutableArray<TypeSymbol> Types,
    ImmutableArray<MethodSymbol> Methods,
    ImmutableArray<FieldSymbol> Fields,
    ImmutableArray<GenericInstanceSymbol> GenericInstances,
    ImmutableArray<Diagnostic> Diagnostics);

/// <summary>
/// Where a model came from, exactly enough to reproduce it (doc 06 §1). Written into
/// <c>symbols.json</c>, the generated <c>README.md</c>, and the header of every generated file.
/// This is the only record in <c>Model/</c> allowed to carry the metadata version.
/// </summary>
/// <remarks><paramref name="GeneratedAtUtc"/> is <see langword="null"/> for <c>il2zig generate</c>,
/// whose <paramref name="CommandLine"/> is also the constant regenerate command: <c>gen/symbols.json</c>
/// must be byte-identical across runs with unchanged inputs (doc 10 §7.3, C-7), so it records only
/// what the inputs determine. <c>il2zig symbols</c> records both for real.</remarks>
public sealed record Provenance(
    string ToolVersion,
    string BinarySha256,
    string BinaryFileName,
    ulong ImageBase,
    string MetadataSha256,
    string MetadataVersion,
    string SchemaId,
    string DiscoveryStrategy,
    Confidence Confidence,
    DateTimeOffset? GeneratedAtUtc,
    string CommandLine);

/// <summary>One image (= assembly), e.g. <c>Game.dll</c>.</summary>
/// <param name="Id">Stable id; see <see cref="ImageId"/>.</param>
/// <param name="Name">The image name as the metadata spells it, extension included (<c>"Game.dll"</c>).
/// Image filters (<c>[select].images</c>) match against this with the extension stripped.</param>
/// <param name="AssemblyName">The assembly's simple name (<c>"Game"</c>).</param>
/// <param name="Types">Every type this image declares, in metadata order.</param>
/// <param name="Token">The image's metadata token.</param>
public sealed record ImageSymbol(
    ImageId Id,
    string Name,
    string AssemblyName,
    ImmutableArray<TypeId> Types,
    uint Token);
