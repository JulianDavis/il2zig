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
        ImmutableArray<TypeRefEntry> typeRefs,
        ImmutableArray<byte> gameAssemblyBytes,
        FixtureBinary binary)
    {
        SchemaVersion = schemaVersion;
        GlobalMetadataBytes = globalMetadataBytes;
        Images = images;
        Types = types;
        Methods = methods;
        Fields = fields;
        TypeRefs = typeRefs;
        GameAssemblyBytes = gameAssemblyBytes;
        Binary = binary;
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

    /// <summary>The exact bytes <see cref="WriteTo"/> writes as <c>GameAssembly.dll</c> (T-2).</summary>
    public ImmutableArray<byte> GameAssemblyBytes { get; }

    /// <summary>
    /// Where T-2 planted everything in <see cref="GameAssemblyBytes"/> — the registration VAs, the
    /// section layout, the field-offset mode, and the VA of every <see cref="TypeRefs"/> entry's
    /// <c>Il2CppType</c> — published so later discovery tests can assert against known truth rather
    /// than re-deriving it (task brief, T-2).
    /// </summary>
    public FixtureBinary Binary { get; }

    public int TotalTypeCount => Types.Length;
    public int TotalMethodCount => Methods.Length;
    public int TotalFieldCount => Fields.Length;

    /// <summary>
    /// Writes <c>global-metadata.dat</c> and <c>GameAssembly.dll</c> into
    /// <paramref name="directory"/> (created if missing).
    /// </summary>
    public void WriteTo(string directory)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "global-metadata.dat"), [.. GlobalMetadataBytes]);
        File.WriteAllBytes(Path.Combine(directory, "GameAssembly.dll"), [.. GameAssemblyBytes]);
    }
}

/// <summary>Which of the two real-world shapes <c>Il2CppMetadataRegistration.fieldOffsets</c> was
/// planted in (doc 05 §6). Selected on <see cref="FixtureBuilder"/>; both matter equally — doc 05
/// §6 calls getting this backwards a top-3 source of catastrophic silent corruption, and requires a
/// fixture for each.</summary>
public enum FieldOffsetMode
{
    /// <summary><c>const int32_t**</c> — one pointer per <c>TypeDefinitionIndex</c>, each either
    /// null (no fields) or pointing at that type's own <c>int32_t[fieldCount]</c> offset array.</summary>
    Pointers,

    /// <summary>A single flat <c>int32_t[]</c>, indexed by global <see cref="FixtureField.FieldIndex"/>
    /// rather than by type — see the remarks on <see cref="Il2Zig.Fixtures.PeWriter"/> for why this
    /// forge chose that indexing over the alternative doc 05 §6 leaves ambiguous.</summary>
    Values,
}

/// <summary>One planted PE section's facts, as T-2 actually wrote them — see the remarks on
/// <see cref="FixtureBinary"/>.</summary>
public sealed record FixtureSection(
    string Name,
    ulong Va,
    uint VirtualSize,
    uint RawOffset,
    uint RawSize);

/// <summary>
/// Everything T-2 planted in a <see cref="Fixture.GameAssemblyBytes"/>, published so a later
/// discovery/resolve test can assert against ground truth instead of re-deriving it by scanning.
/// </summary>
/// <param name="ImageBase">The image's preferred base VA (matches what <c>PeImage.ImageBase</c>
/// reads back).</param>
/// <param name="Sections">The three planted sections, in file order: <c>.text</c>, <c>.rdata</c>,
/// <c>.data</c>.</param>
/// <param name="Exports">Every exported name → VA this forge wrote, including <c>il2cpp_init</c>
/// (doc 05 §3's B-1 acceptance criterion).</param>
/// <param name="CodeRegistrationVa">VA of the planted <c>Il2CppCodeRegistration</c>.</param>
/// <param name="MetadataRegistrationVa">VA of the planted <c>Il2CppMetadataRegistration</c>.</param>
/// <param name="FieldOffsetMode">Which shape <c>fieldOffsets</c> was written in.</param>
/// <param name="TypeVas">VA of each <see cref="Fixture.TypeRefs"/> entry's planted <c>Il2CppType</c>,
/// indexed by <see cref="TypeRefEntry.TypeIndex"/> — the binary-side half of the seam
/// <see cref="TypeRefEntry"/>'s remarks describe.</param>
/// <param name="MethodVas">VA of each <see cref="Fixture.Methods"/> entry's planted code stub in
/// <c>.text</c>, indexed by <see cref="FixtureMethod.MethodIndex"/> — the exact address
/// <c>codeGenModules[...].methodPointers</c> resolves to for that method.</param>
public sealed record FixtureBinary(
    ulong ImageBase,
    ImmutableArray<FixtureSection> Sections,
    ImmutableDictionary<string, ulong> Exports,
    ulong CodeRegistrationVa,
    ulong MetadataRegistrationVa,
    FieldOffsetMode FieldOffsetMode,
    ImmutableArray<ulong> TypeVas,
    ImmutableArray<ulong> MethodVas);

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
/// <param name="IsStatic">M2 addition: true for a field declared via
/// <see cref="TypeBuilder.StaticField"/> — doc 05 §5.4 check 5 excludes these from the per-instance
/// offset bound entirely (they have none).</param>
public sealed record FixtureField(
    int FieldIndex,
    string Name,
    int DeclaringTypeDefinitionIndex,
    int Offset,
    bool IsStatic = false);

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
/// <param name="FieldAttrs">
/// M2 addition: <c>System.Reflection.FieldAttributes</c> bits to plant in this entry's
/// <c>Il2CppType.attrs</c> (doc 04 §4.1) — <c>0</c> (the default) for every ordinary type reference.
/// Real IL2CPP does not deduplicate <c>Il2CppType</c> records across usage sites (a field's
/// <c>typeIndex</c> gets its own record even when another field references the identical
/// underlying type), because <c>attrs</c> is usage-specific (a field's own attributes), not a
/// property of the type itself. This registry normally DOES deduplicate by (kind, namespace, name)
/// — a simplification that was harmless until doc 05 §5.4 check 5 needed to tell a static field's
/// <c>Il2CppType</c> apart from an instance field's — so a non-zero <see cref="FieldAttrs"/> entry
/// is deliberately never deduplicated with anything else (see <c>FixtureResolver</c>'s field-
/// resolution pass): each static-field declaration gets its own dedicated registry entry.
/// </param>
public sealed record TypeRefEntry(
    int TypeIndex,
    TypeRefKind Kind,
    Prim? Primitive,
    string? Namespace,
    string? Name,
    int? TypeDefinitionIndex,
    ushort FieldAttrs = 0);
