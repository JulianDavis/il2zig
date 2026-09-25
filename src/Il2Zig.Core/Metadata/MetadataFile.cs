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
        ImmutableArray<Il2CppAssemblyDefinition> assemblies,
        ImmutableDictionary<SemanticKind, FieldKind>? compactIndexWidths = null,
        ImmutableArray<Il2CppPropertyDefinition> properties = default,
        ImmutableArray<Il2CppEventDefinition> events = default,
        ImmutableArray<int> nestedTypes = default,
        ImmutableArray<int> interfaces = default,
        ImmutableArray<Il2CppGenericContainer> genericContainers = default,
        ImmutableArray<Il2CppGenericParameter> genericParameters = default,
        ImmutableArray<Il2CppFieldDefaultValue> fieldDefaultValues = default,
        ImmutableArray<Il2CppParameterDefaultValue> parameterDefaultValues = default,
        byte[]? defaultValueData = null)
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
        CompactIndexWidths = compactIndexWidths ?? ImmutableDictionary<SemanticKind, FieldKind>.Empty;
        Properties = properties.IsDefault ? ImmutableArray<Il2CppPropertyDefinition>.Empty : properties;
        Events = events.IsDefault ? ImmutableArray<Il2CppEventDefinition>.Empty : events;
        NestedTypes = nestedTypes.IsDefault ? ImmutableArray<int>.Empty : nestedTypes;
        Interfaces = interfaces.IsDefault ? ImmutableArray<int>.Empty : interfaces;
        GenericContainers = genericContainers.IsDefault ? ImmutableArray<Il2CppGenericContainer>.Empty : genericContainers;
        GenericParameters = genericParameters.IsDefault ? ImmutableArray<Il2CppGenericParameter>.Empty : genericParameters;
        FieldDefaultValues = fieldDefaultValues.IsDefault ? ImmutableArray<Il2CppFieldDefaultValue>.Empty : fieldDefaultValues;
        ParameterDefaultValues = parameterDefaultValues.IsDefault ? ImmutableArray<Il2CppParameterDefaultValue>.Empty : parameterDefaultValues;
        DefaultValueData = defaultValueData ?? [];
    }

    public MetadataVersion Version { get; }

    public VersionSchema Schema { get; }

    /// <summary>
    /// ADR-0008's per-file resolved widths for every semantic index kind this file's schema
    /// declares in <c>[compact_indices]</c> — empty for a schema that doesn't (every schema before
    /// v38). Keyed by semantic kind (<c>TypeIndex</c>, <c>TypeDefinitionIndex</c>,
    /// <c>GenericContainerIndex</c>, <c>ParameterIndex</c> for v39); the value is the
    /// <see cref="FieldKind"/> the field actually bound at (<c>U8</c>/<c>U16</c>/<c>U32</c>),
    /// never the fixed <c>i32</c> a non-compact semantic field defaults to. Use
    /// <see cref="GetIndexWidthBytes"/> for the plain byte-count most callers (e.g. <c>il2zig
    /// inspect</c>'s SCHEMA section, ADR-0008's stage-3 check) actually want.
    /// </summary>
    public ImmutableDictionary<SemanticKind, FieldKind> CompactIndexWidths { get; }

    /// <summary>Byte width (1/2/4) of <paramref name="kind"/> in this file — the resolved
    /// <see cref="CompactIndexWidths"/> entry if this schema declares <paramref name="kind"/>
    /// compact, or 4 (doc 04 §2.3's fixed default for every semantic index alias) otherwise.</summary>
    public int GetIndexWidthBytes(SemanticKind kind) =>
        CompactIndexWidths.TryGetValue(kind, out var fieldKind) ? fieldKind.Width() : 4;

    public ImmutableArray<Il2CppTypeDefinition> TypeDefinitions { get; }

    public ImmutableArray<Il2CppMethodDefinition> Methods { get; }

    public ImmutableArray<Il2CppFieldDefinition> Fields { get; }

    public ImmutableArray<Il2CppParameterDefinition> Parameters { get; }

    public ImmutableArray<Il2CppImageDefinition> Images { get; }

    public ImmutableArray<Il2CppAssemblyDefinition> Assemblies { get; }

    /// <summary>Every <c>properties</c> row (M3 slice A1(a)) — indexed by <c>PropertyIndex</c>.</summary>
    public ImmutableArray<Il2CppPropertyDefinition> Properties { get; }

    /// <summary>Every <c>events</c> row (M3 slice A1(a)) — indexed by <c>EventIndex</c>.</summary>
    public ImmutableArray<Il2CppEventDefinition> Events { get; }

    /// <summary>The raw <c>nestedTypes</c> array: each entry is a <c>TypeDefinitionIndex</c> of a
    /// nested type, indexed by <c>NestedTypeIndex</c> (<c>typeDef.nestedTypesStart + offset</c>).
    /// Always fixed-width on disk — see <c>schemas/v39.toml</c>'s <c>[struct.Il2CppNestedTypeIndex]</c>
    /// remarks.</summary>
    public ImmutableArray<int> NestedTypes { get; }

    /// <summary>The raw <c>interfaces</c> array: each entry is a <c>TypeIndex</c>, indexed by
    /// <c>InterfacesIndex</c> (<c>typeDef.interfacesStart + offset</c>). ADR-0008 compact — see
    /// <c>schemas/v39.toml</c>'s <c>[struct.Il2CppInterfaceIndex]</c> remarks.</summary>
    public ImmutableArray<int> Interfaces { get; }

    /// <summary>Every <c>genericContainers</c> row (M3 slice A1(b)) — indexed by
    /// <c>GenericContainerIndex</c>.</summary>
    public ImmutableArray<Il2CppGenericContainer> GenericContainers { get; }

    /// <summary>Every <c>genericParameters</c> row (M3 slice A1(b)) — indexed by
    /// <c>GenericParameterIndex</c> (<c>container.genericParameterStart + offset</c>).</summary>
    public ImmutableArray<Il2CppGenericParameter> GenericParameters { get; }

    /// <summary>Every <c>fieldDefaultValues</c> row (M3 slice A1(c)) — one per field that has a
    /// compile-time default/const value. <c>DataIndex</c> is a raw offset into
    /// <see cref="DefaultValueData"/>; decoding it into a typed value is
    /// <see cref="Resolve.DefaultValueDecoder"/>'s job, not this reader's.</summary>
    public ImmutableArray<Il2CppFieldDefaultValue> FieldDefaultValues { get; }

    /// <summary>Every <c>parameterDefaultValues</c> row (M3 slice A1(c)) — one per optional
    /// parameter's default value. Same <c>DataIndex</c>/<see cref="DefaultValueData"/> relationship
    /// as <see cref="FieldDefaultValues"/>.</summary>
    public ImmutableArray<Il2CppParameterDefaultValue> ParameterDefaultValues { get; }

    /// <summary>The raw <c>fieldAndParameterDefaultValueData</c> blob (M3 slice A1(c)) —
    /// <see cref="FieldDefaultValues"/>/<see cref="ParameterDefaultValues"/>' <c>DataIndex</c>
    /// values are byte offsets into this array. Exposed as raw bytes only; decoding per libil2cpp's
    /// <c>BlobReader</c> encoding into a typed constant is <see cref="Resolve.DefaultValueDecoder"/>'s job.</summary>
    public byte[] DefaultValueData { get; }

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
