using System.Collections.Immutable;
using Il2Zig.Core.Schema;

namespace Il2Zig.Core.Metadata;

/// <summary>
/// A dumb, faithful representation of one <c>global-metadata.dat</c> file (doc 03 §3.1). No
/// interpretation, no joining, no name resolution — stage 3 (<c>Resolve</c>) does that. Produced
/// only by <see cref="MetadataReader.Read"/>.
/// </summary>
public sealed class MetadataFile
{
    private readonly StringBlob _strings;

    internal MetadataFile(
        MetadataVersion version,
        VersionSchema schema,
        StringBlob strings,
        ImmutableArray<Il2CppTypeDefinition> typeDefinitions,
        ImmutableArray<Il2CppMethodDefinition> methods,
        ImmutableArray<Il2CppFieldDefinition> fields,
        ImmutableArray<Il2CppParameterDefinition> parameters,
        ImmutableArray<Il2CppImageDefinition> images,
        ImmutableArray<Il2CppAssemblyDefinition> assemblies)
    {
        Version = version;
        Schema = schema;
        _strings = strings;
        TypeDefinitions = typeDefinitions;
        Methods = methods;
        Fields = fields;
        Parameters = parameters;
        Images = images;
        Assemblies = assemblies;
    }

    public MetadataVersion Version { get; }

    public VersionSchema Schema { get; }

    public ImmutableArray<Il2CppTypeDefinition> TypeDefinitions { get; }

    public ImmutableArray<Il2CppMethodDefinition> Methods { get; }

    public ImmutableArray<Il2CppFieldDefinition> Fields { get; }

    public ImmutableArray<Il2CppParameterDefinition> Parameters { get; }

    public ImmutableArray<Il2CppImageDefinition> Images { get; }

    public ImmutableArray<Il2CppAssemblyDefinition> Assemblies { get; }

    /// <summary>Reads a NUL-terminated UTF-8 string from the string blob at
    /// <paramref name="index"/> (doc 04 §3.1). Cached by offset — see <see cref="StringBlob"/>.</summary>
    public string GetString(int index) => _strings.Get(index);
}

/// <summary>
/// Options for <see cref="MetadataReader.Read"/>. Empty in M1 — a placeholder for later CLI
/// overrides such as <c>--force-version</c> (doc 10 §2), which needs minor-version inference
/// (doc 04 §5, M-6) to matter and is out of scope for this milestone.
/// </summary>
public readonly record struct ReadOptions;
