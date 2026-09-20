using System.Collections.Immutable;

namespace Il2Zig.Fixtures;

/// <summary>
/// The result of <see cref="FixtureBuilder.Build"/>: the written <c>global-metadata.dat</c> bytes,
/// plus every index the writer assigned, exposed so T-2 (the synthetic PE writer) can plant
/// matching registration data, and so tests can inspect/corrupt the fixture directly.
/// </summary>
public sealed class Fixture
{
    internal Fixture(
        string schemaVersion,
        ImmutableArray<byte> globalMetadataBytes,
        ImmutableArray<FixtureImage> images,
        ImmutableArray<FixtureType> types,
        ImmutableArray<FixtureMethod> methods,
        ImmutableArray<FixtureField> fields,
        ImmutableArray<TypeRefEntry> typeRefs)
    {
        SchemaVersion = schemaVersion;
        GlobalMetadataBytes = globalMetadataBytes;
        Images = images;
        Types = types;
        Methods = methods;
        Fields = fields;
        TypeRefs = typeRefs;
    }

    /// <summary>The metadata version this fixture was built for. M0 only ever produces "v39".</summary>
    public string SchemaVersion { get; }

    /// <summary>The exact bytes <see cref="WriteTo"/> writes as <c>global-metadata.dat</c>.</summary>
    public ImmutableArray<byte> GlobalMetadataBytes { get; }

    /// <summary>Every image, in declaration order, plus the auto-vivified external-stub image if
    /// any <c>Ref</c>/<c>Extends</c> named a type this builder never defined.</summary>
    public ImmutableArray<FixtureImage> Images { get; }

    /// <summary>Every <c>typeDefinitions</c> row, in table order (declared types first, then any
    /// external stubs) — i.e. indexed by <c>TypeDefinitionIndex</c>.</summary>
    public ImmutableArray<FixtureType> Types { get; }

    /// <summary>Every <c>methods</c> row, in table order — indexed by <c>MethodIndex</c>.</summary>
    public ImmutableArray<FixtureMethod> Methods { get; }

    /// <summary>Every <c>fields</c> row, in table order — indexed by <c>FieldIndex</c>.</summary>
    public ImmutableArray<FixtureField> Fields { get; }

    /// <summary>
    /// The type-reference registry — see the remarks on <see cref="TypeRefEntry"/> for why this
    /// exists and what it stands in for.
    /// </summary>
    public ImmutableArray<TypeRefEntry> TypeRefs { get; }

    public int TotalTypeCount => Types.Length;
    public int TotalMethodCount => Methods.Length;
    public int TotalFieldCount => Fields.Length;

    /// <summary>
    /// Writes <c>global-metadata.dat</c> into <paramref name="directory"/> (created if missing).
    /// T-2 (a separate task) writes <c>GameAssembly.dll</c> beside it — that seam is deliberately
    /// not stubbed out here; a caller wanting a full fixture directory calls both writers.
    /// </summary>
    public void WriteTo(string directory)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "global-metadata.dat");
        File.WriteAllBytes(path, [.. GlobalMetadataBytes]);
    }
}

/// <summary>One row of the (synthesised) <c>images</c> table, plus the assembly index it pairs with 1:1.</summary>
public sealed record FixtureImage(
    int ImageIndex,
    string Name,
    int AssemblyIndex,
    int TypeStart,
    int TypeCount,
    bool IsSyntheticExternal);

/// <summary>One row of the <c>typeDefinitions</c> table.</summary>
public sealed record FixtureType(
    int TypeDefinitionIndex,
    string Namespace,
    string Name,
    int OwningImageIndex,
    bool IsExternalStub,
    uint Token,
    int FieldStart,
    int FieldCount,
    int MethodStart,
    int MethodCount,
    int ByvalTypeIndex);

/// <summary>One row of the <c>methods</c> table, plus the RVA the fluent API accepted (binary-side
/// data — see <see cref="Il2Zig.Fixtures.Layout.Il2CppMethodDefinitionRecord"/> — carried here only
/// for T-2's benefit, never written into global-metadata.dat).</summary>
public sealed record FixtureMethod(
    int MethodIndex,
    string Name,
    uint Token,
    int DeclaringTypeDefinitionIndex,
    int OwningImageIndex,
    bool IsStatic,
    int Rva);

/// <summary>One row of the <c>fields</c> table, plus the offset the fluent API accepted (binary-side
/// data — real <c>Il2CppFieldDefinition</c> has no offset field; see
/// <see cref="Il2Zig.Fixtures.Layout.Il2CppFieldDefinitionRecord"/> — carried here only for T-2's
/// benefit).</summary>
public sealed record FixtureField(
    int FieldIndex,
    string Name,
    int DeclaringTypeDefinitionIndex,
    int Offset);

/// <summary>What kind of thing a <see cref="TypeRefEntry"/> stands for.</summary>
public enum TypeRefKind
{
    /// <summary>A built-in ECMA-335 primitive — no backing <c>Il2CppTypeDefinition</c>.</summary>
    Primitive,

    /// <summary>A type this builder defined with <c>.Type(...)</c>.</summary>
    Defined,

    /// <summary>
    /// A type named by <c>Ref</c>/<c>Extends</c> that no <c>.Image(...)</c> in this builder ever
    /// defined (e.g. <c>UnityEngine.MonoBehaviour</c> in doc 11 §2's example). The builder
    /// auto-vivifies a minimal stub <c>Il2CppTypeDefinition</c> for it — see the remarks on this
    /// type for why.
    /// </summary>
    External,
}

/// <summary>
/// One entry in the fixture's type-reference registry: every distinct type ever named as a field
/// type, parameter type, return type or base type gets exactly one <see cref="TypeIndex"/>.
/// </summary>
/// <remarks>
/// <para>
/// This registry is a fixture-forge invention, not something doc 04 names directly — flagged here
/// because it's the least doc-literal design decision in this task. Real IL2CPP's
/// <c>byvalTypeIndex</c>/<c>parentIndex</c> (both typed <c>TypeIndex</c>) and a
/// field/parameter/return type's <c>typeIndex</c> are indices into
/// <c>Il2CppMetadataRegistration.types</c> — an array of <c>Il2CppType*</c> that lives entirely on
/// the <b>binary</b> side (doc 04 §4: "Structures on the binary side... live in the same schema
/// file... because discovery needs their sizes"; doc 03 §3.3's <c>ResolvedImage</c> is what joins
/// metadata and binary). <c>global-metadata.dat</c> itself has no "types" table in its header at
/// all — confirmed directly against the real v39 game file this task targets (31 header sections,
/// none named anything like "types"; see <see cref="Il2Zig.Fixtures.Layout.MetadataConstants.TableOrder"/>)
/// — so a metadata-only writer cannot itself allocate real <c>Il2CppType</c> rows. (v39 also has no
/// separate <c>elementTypeIndex</c> field on <c>Il2CppTypeDefinition</c> at all — see the
/// provenance remarks on <c>Il2CppTypeDefinitionRecord</c> — so <c>byvalTypeIndex</c>/
/// <c>parentIndex</c> are the only TypeIndex-typed fields that survive on a type definition.)
/// </para>
/// <para>
/// What T-1 <i>can</i> do, and does: assign every type reference a stable index deterministically,
/// in first-use order, and publish it here so T-2 (the PE writer, a separate task) can build the
/// binary-side <c>types</c> array to match. <see cref="TypeIndex"/> is therefore a promise about
/// what T-2 must produce, not a table this fixture's <c>global-metadata.dat</c> bytes contain.
/// <see cref="FixtureVerifier"/>'s IL2017 check validates <c>TypeIndex</c> bounds against this
/// registry's count for the same reason — it is the best available second opinion until the PE
/// half of the fixture forge exists.
/// </para>
/// </remarks>
public sealed record TypeRefEntry(
    int TypeIndex,
    TypeRefKind Kind,
    Prim? Primitive,
    string? Namespace,
    string? Name,
    int? TypeDefinitionIndex);
