namespace Il2Zig.Core.Metadata;

// A dumb, faithful representation of each v39 on-disk struct (doc 03 §3.1: "No interpretation, no
// joining, no name resolution"). Every index field keeps its raw value (StringIndex, TypeIndex,
// ...) — resolving a name or joining across tables is stage 3+'s job, not the reader's. Widths on
// disk vary (see schemas/v39.toml); every field here is widened to the natural C# integer type for
// its semantic role (e.g. a StringIndex is always `int` here even though v39 serializes some
// index fields narrower), because "dumb and faithful" describes the reader's *values*, not the
// bytes — MetadataFile is what downstream stages consume, and they should never need to know an
// on-disk width.

/// <summary>One <c>typeDefinitions</c> row (82 bytes on disk, v39). See
/// <c>schemas/v39.toml</c>'s <c>[struct.Il2CppTypeDefinition]</c> and docs/appendix/
/// metadata-version-matrix.md §v39.</summary>
public readonly record struct Il2CppTypeDefinition(
    int NameIndex,
    int NamespaceIndex,
    int ByvalTypeIndex,
    int DeclaringTypeIndex,
    int ParentIndex,
    int GenericContainerIndex,
    uint Flags,
    int FieldStart,
    int MethodStart,
    int EventStart,
    int PropertyStart,
    int NestedTypesStart,
    int InterfacesStart,
    int VtableStart,
    int InterfaceOffsetsStart,
    int MethodCount,
    int PropertyCount,
    int FieldCount,
    int EventCount,
    int NestedTypeCount,
    int VtableCount,
    int InterfacesCount,
    int InterfaceOffsetsCount,
    uint Bitfield,
    uint Token);

/// <summary>One <c>methods</c> row (32 bytes on disk, v39).</summary>
public readonly record struct Il2CppMethodDefinition(
    int NameIndex,
    int DeclaringType,
    int ReturnType,
    uint ReturnParameterToken,
    int ParameterStart,
    int GenericContainerIndex,
    uint Token,
    int Flags,
    int Iflags,
    int Slot,
    int ParameterCount);

/// <summary>One <c>fields</c> row (12 bytes on disk).</summary>
public readonly record struct Il2CppFieldDefinition(int NameIndex, int TypeIndex, uint Token);

/// <summary>One <c>parameters</c> row (12 bytes on disk).</summary>
public readonly record struct Il2CppParameterDefinition(int NameIndex, uint Token, int TypeIndex);

/// <summary>
/// One <c>images</c> row (36 bytes on disk, v39) — see <c>schemas/v39.toml</c>'s remarks on
/// <c>[struct.Il2CppImageDefinition]</c> for the derivation, including a correction to an earlier
/// pass that mis-split <see cref="TypeStart"/>/<see cref="TypeCount"/>. <see cref="CustomAttributeStart"/>/
/// <see cref="CustomAttributeCount"/> are positionally very likely but not fully confirmed — see
/// the schema's remarks for exactly what's still open.
/// </summary>
public readonly record struct Il2CppImageDefinition(
    int NameIndex,
    int AssemblyIndex,
    int TypeStart,
    uint TypeCount,
    int ExportedTypeStart,
    uint ExportedTypeCount,
    int EntryPointIndex,
    uint Token,
    int CustomAttributeStart,
    uint CustomAttributeCount);

/// <summary>One <c>properties</c> row (20 bytes on disk, v39, always fixed-width — see
/// <c>schemas/v39.toml</c>'s <c>[struct.Il2CppPropertyDefinition]</c> remarks for why this struct,
/// unlike <see cref="Il2CppEventDefinition"/>, never varies with ADR-0008's compact widths).
/// <see cref="Get"/>/<see cref="Set"/> are <c>-1</c> when the property has no getter/setter, and
/// otherwise are indices RELATIVE to the declaring <c>Il2CppTypeDefinition</c>'s own
/// <c>methodStart</c> (<c>GlobalMetadata.cpp</c>'s <c>GetPropertyInfo</c> resolves them as
/// <c>klass-&gt;methods[propertyDefinition-&gt;get]</c>, a per-class 0-based array) — never an
/// absolute index into the global <c>methods</c> table. The declaring type is the one whose
/// <c>[propertyStart, propertyStart+property_count)</c> range contains this record's own index.</summary>
public readonly record struct Il2CppPropertyDefinition(int NameIndex, int Get, int Set, uint Attrs, uint Token);

/// <summary>One <c>events</c> row (20 bytes + the file's compact <c>TypeIndex</c> width, v39). See
/// <c>schemas/v39.toml</c>'s <c>[struct.Il2CppEventDefinition]</c> remarks.
/// <see cref="Add"/>/<see cref="Remove"/>/<see cref="Raise"/> are relative to the declaring type's
/// own <c>methodStart</c>, exactly like <see cref="Il2CppPropertyDefinition.Get"/>/<see cref="Il2CppPropertyDefinition.Set"/>
/// — see that type's remarks.</summary>
public readonly record struct Il2CppEventDefinition(
    int NameIndex, int TypeIndex, int Add, int Remove, int Raise, uint Token);

/// <summary>One <c>genericContainers</c> row (16 bytes on disk, v39, always fixed-width — no
/// <c>Deserialize*</c> function exists for this struct in <c>MetadataDeserialization.cpp</c> at
/// all; see <c>schemas/v39.toml</c>'s <c>[struct.Il2CppGenericContainer]</c> remarks).
/// <see cref="IsMethod"/> is nonzero for a generic method's container, zero for a generic type
/// definition's.</summary>
public readonly record struct Il2CppGenericContainer(int OwnerIndex, int TypeArgc, int IsMethod, int GenericParameterStart);

/// <summary>One <c>genericParameters</c> row (the file's compact <c>GenericContainerIndex</c>
/// width + 10 bytes, v39). See <c>schemas/v39.toml</c>'s <c>[struct.Il2CppGenericParameter]</c>
/// remarks.</summary>
public readonly record struct Il2CppGenericParameter(
    int OwnerIndex, int NameIndex, short ConstraintsStart, short ConstraintsCount, ushort Num, ushort Flags);

/// <summary>One <c>fieldDefaultValues</c> row (the file's compact <c>TypeIndex</c> width + 8 bytes,
/// v39). See <c>schemas/v39.toml</c>'s <c>[struct.Il2CppFieldDefaultValue]</c> remarks.
/// <see cref="DataIndex"/> may legitimately be <c>-1</c> ("no default value data" —
/// <c>kDefaultValueIndexNull</c>), decoded from the raw bytes in
/// <see cref="MetadataFile.DefaultValueData"/> by <see cref="Resolve.DefaultValueDecoder"/>, not this
/// reader.</summary>
public readonly record struct Il2CppFieldDefaultValue(int FieldIndex, int TypeIndex, int DataIndex);

/// <summary>One <c>parameterDefaultValues</c> row (the file's compact <c>ParameterIndex</c> +
/// <c>TypeIndex</c> widths + 4 bytes, v39). See
/// <c>schemas/v39.toml</c>'s <c>[struct.Il2CppParameterDefaultValue]</c> remarks. <see cref="DataIndex"/>
/// has the same <c>-1</c> sentinel as <see cref="Il2CppFieldDefaultValue.DataIndex"/>.</summary>
public readonly record struct Il2CppParameterDefaultValue(int ParameterIndex, int TypeIndex, int DataIndex);

/// <summary>The nested <c>Il2CppAssemblyNameDefinition</c> (48 bytes on disk).</summary>
public readonly record struct Il2CppAssemblyName(
    int NameIndex,
    int CultureIndex,
    int PublicKeyIndex,
    uint HashAlg,
    int HashLen,
    uint Flags,
    int Major,
    int Minor,
    int Build,
    int Revision,
    ulong PublicKeyToken);

/// <summary>One <c>assemblies</c> row (68 bytes on disk, v39: imageIndex/token/moduleToken/
/// referencedAssembly{Start,Count} + a nested <see cref="Il2CppAssemblyName"/>).</summary>
public readonly record struct Il2CppAssemblyDefinition(
    int ImageIndex,
    uint Token,
    uint ModuleToken,
    int ReferencedAssemblyStart,
    int ReferencedAssemblyCount,
    Il2CppAssemblyName Name);
