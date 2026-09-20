using System.Collections.Immutable;

namespace Il2Zig.Core.Schema;

/// <summary>
/// A fully parsed schema file: a complete, literal description of exactly one metadata version's
/// on-disk layout (doc 04 §2, ADR-0002). Deliberately contains no version predicates — everything
/// here is either data (fields, offsets-by-construction) or a named feature flag
/// (<see cref="Features"/>).
/// </summary>
public sealed class VersionSchema
{
    public VersionSchema(
        SchemaMeta meta,
        FeatureSet features,
        HeaderSchema header,
        ImmutableDictionary<string, StructDef> structs)
    {
        Meta = meta;
        Features = features;
        Header = header;
        Structs = structs;
    }

    public SchemaMeta Meta { get; }

    public FeatureSet Features { get; }

    public HeaderSchema Header { get; }

    /// <summary>Every <c>[struct.*]</c> block, keyed by struct name (e.g. <c>"Il2CppTypeDefinition"</c>).</summary>
    public ImmutableDictionary<string, StructDef> Structs { get; }

    /// <summary>
    /// Looks up a struct definition, throwing a clear message rather than a bare
    /// <see cref="KeyNotFoundException"/> if this schema doesn't declare it — every caller needs
    /// this struct to exist to make progress, so failing loudly here is more useful than a
    /// generic dictionary exception (doc 03 §4.3).
    /// </summary>
    public StructDef GetStruct(string name) => Structs.TryGetValue(name, out var def)
        ? def
        : throw new KeyNotFoundException(
            $"schema '{Meta.Version}' has no struct named '{name}'. Known structs: {string.Join(", ", Structs.Keys)}");
}
