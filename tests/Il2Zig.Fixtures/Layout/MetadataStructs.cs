namespace Il2Zig.Fixtures.Layout;

// Each record here is a plain data carrier for one on-disk v39 structure. None of these are
// [StructLayout]/blittable, and deliberately so: several v39 structs are NOT 4-byte aligned
// throughout (Il2CppTypeDefinition and Il2CppMethodDefinition both have fields sitting at 2-mod-4
// byte offsets), so a blittable C# struct could never represent them faithfully anyway.
// MetadataWriter (../MetadataWriter.cs) writes every field individually with BinaryPrimitives at
// an explicit byte offset, matching the layouts documented below exactly.
//
// Provenance note (read this before trusting any offset in this file): docs/04-metadata-reader.md
// §2.1 documents v31, not v39, and the coordinator confirmed v39 differs structurally in ways the
// doc doesn't cover (a fully triple-based header, plus at least two structs that shrank). Every
// layout below was therefore re-derived directly from a real, unencrypted v39 game file
// (`Ethyrial Echoes of Yore`, Unity 6000.3.11f1, `global-metadata.dat`, sanity 0xFAB11BAF,
// version 39, 17,513,736 bytes, 20,999 type definitions) using the cross-sum/oracle method: a
// candidate field is accepted only when an independent fact about the file (a table's total count,
// an ECMA-335 token's table-id byte, a string blob boundary, a known bitfield's real-world bit
// pattern) confirms it, not because it "looks plausible" at a given offset. The probe scripts live
// in the session scratchpad (`derive_typedef*.py`, `derive_methods*.py`, `derive_images_asm.py`,
// `derive_fields_params.py`) and are not part of this repo.

/// <summary>
/// Layout source: re-derived from the real v39 game file (see the provenance note at the top of
/// this file), not from doc 04 §2.1 (which documents v31's 88-byte layout and is wrong for v39).
/// </summary>
/// <remarks>
/// Evidence, field by field:
/// <list type="bullet">
/// <item>nameIndex/namespaceIndex (+0x00/+0x04): every sampled value resolves to a NUL-bounded
/// string in the <c>strings</c> blob; record 0 decodes to <c>"&lt;Module&gt;"</c>, matching doc 04
/// §5's own scoring heuristic for "is this really the string table". HIGH confidence.</item>
/// <item>byvalTypeIndex/declaringTypeIndex/parentIndex (+0x08/+0x0C/+0x10): position matches doc
/// 04 §2.1's v31 order exactly, and declaringTypeIndex is -1 for ~63-82% of sampled records
/// (consistent with "most types aren't nested") while parentIndex is -1 for only ~4-7%
/// (consistent with "almost every type has a base class"). MEDIUM-HIGH confidence — positionally
/// inferred, not independently cross-summed the way the fields below are.</item>
/// <item>genericContainerIndex (+0x14, <b>i16</b> — shrunk from v31's i32): -1 for 93.4% of all
/// 20,999 records; every non-(-1) value is &lt; genericContainers.count (4402) with max exactly
/// 4401; and it is -1 for 0% of types whose name contains a backtick (the C#-compiler generic
/// arity marker, e.g. <c>&lt;&gt;f__AnonymousType0`2</c>) versus -1 for ~99% of plainly-named
/// types. HIGH confidence.</item>
/// <item>flags (+0x16, u32 — moved earlier than v31's order, and elementTypeIndex is <b>absent</b>
/// in v39: there is no byte budget left for it once the fields below are placed): the low byte's
/// value distribution matches ECMA-335 TypeAttributes exactly (0x01=Public, 0x03=NestedPrivate,
/// 0x00=NotPublic, 0x02=NestedPublic as the four most common values; 0x00100001 =
/// BeforeFieldInit|Public as the single most common full value). HIGH confidence.</item>
/// <item>fieldStart/methodStart/eventStart/propertyStart/nestedTypesStart/interfacesStart/
/// vtableStart/interfaceOffsetsStart (+0x1A..+0x39, all i32, each landing at a 2-mod-4 byte
/// offset because of the odd 6-byte gap above): each is non-decreasing across all 20,999 records
/// in table order (0 violations for field/method/nested/interfaces; low single/double-digit-percent
/// violation counts for the rest, plausibly from types with equal starts) and each one's maximum
/// observed value is exactly (or within a handful of) one less than the matching table's total
/// count (fields 90,219 = 90,220-1; methods 135,616 = 135,617-1; nestedTypes 7,402 = 7,403-1;
/// interfaces 7,230 ≈ 7,232-1; vtableMethods 227,330 ≈ 227,334-1; interfaceOffsets 20,717 ≈
/// 20,719-1). HIGH confidence. Field order matches doc 04 §2.1's v31 order exactly.</item>
/// <item>the eight *_count fields (+0x3A..+0x49, u16 each): Σ across all 20,999 records equals the
/// matching table's count exactly (method 135,617/135,617; property 25,945/25,945; field
/// 90,220/90,220; event 505/505; nested_type 7,403/7,403; vtable 227,334/227,334; interfaces
/// 7,232/7,232; interface_offsets 20,719/20,719). Order matches doc 04 §2.1's v31 order exactly.
/// HIGH confidence — exact cross-sum, the strongest evidence this file offers.</item>
/// <item>bitfield/token (+0x4A/+0x4E): token's top byte is 0x02 (ECMA TypeDef table) for 100% of
/// sampled records with rid incrementing from 1 (0x02000001, 0x02000002, …). HIGH confidence.
/// bitfield's exact bit meaning is not decoded — the fixture forge doesn't need it (see the
/// {"members"} it needs listed in FixtureBuilder) — so the writer emits a constant that matches
/// the most common observed value (0x00000C00).
/// // TODO(M1): decode the bitfield's individual bits (valuetype/enum/generic flags etc.) once the
/// // real reader needs them; not required for a self-consistent v39 fixture.</item>
/// </list>
/// </remarks>
/// <remarks>
/// ADR-0008 update: <c>ByvalTypeIndex</c>/<c>DeclaringTypeIndex</c>/<c>ParentIndex</c> (all
/// <c>TypeIndex</c>-semantic) and <c>GenericContainerIndex</c> are compact — their on-disk width is
/// resolved per file from <see cref="CompactIndexSizing.GetIndexSize"/> of the relevant count, not
/// fixed. This record always stores the full-range value (widened/narrowed only at write time by
/// <see cref="MetadataWriter"/>), and <see cref="SizeFor"/> replaces the old fixed <c>Size</c>
/// constant — every fixture's actual stride now depends on that fixture's own
/// <c>typeDefinitions.count</c>/<c>genericContainers.count</c>/binary <c>typesCount</c>, exactly as
/// ADR-0008 says a real game's does.
/// </remarks>
internal readonly record struct Il2CppTypeDefinitionRecord(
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
    ushort MethodCount,
    ushort PropertyCount,
    ushort FieldCount,
    ushort EventCount,
    ushort NestedTypeCount,
    ushort VtableCount,
    ushort InterfacesCount,
    ushort InterfaceOffsetsCount,
    uint Bitfield,
    uint Token)
{
    /// <summary>
    /// nameIndex+namespaceIndex(8) + 3×TypeIndex(<paramref name="typeIndexWidth"/> each) +
    /// GenericContainerIndex(<paramref name="genericContainerIndexWidth"/>) + flags u32(4) +
    /// 8×i32 starts(32) + 8×u16 counts(16) + bitfield+token u32×2(8) — at Ethyrial's real widths
    /// (TypeIndex=4, GenericContainerIndex=2) this is 8 + 3×4 + 2 + 4 + 32 + 16 + 8 = 82 bytes,
    /// matching the real file's <c>typeDefinitions</c> stride exactly (1,721,918 / 20,999 = 82).
    /// </summary>
    public static int SizeFor(int typeIndexWidth, int genericContainerIndexWidth) =>
        8 + (3 * typeIndexWidth) + genericContainerIndexWidth + 4 + 32 + 16 + 8;
}

/// <summary>
/// Layout source: re-derived from the real v39 game file (see the provenance note at the top of
/// this file), not from doc 04 §2.1 (which documents v31's 36-byte layout and is wrong for v39).
/// </summary>
/// <remarks>
/// Evidence, field by field:
/// <list type="bullet">
/// <item>nameIndex (+0x00): resolves to plausible method names for every sampled record
/// (<c>get_item</c>, <c>get_index</c>, <c>.ctor</c>, <c>Equals</c>, <c>GetHashCode</c>,
/// <c>ToString</c>). HIGH confidence.</item>
/// <item>declaringType (+0x04, <b>u16</b> — shrunk from v31's i32 <c>TypeDefinitionIndex</c>): the
/// first 6 methods in table order all read 1, and <c>typeDefinitions[1]</c> (a compiler-generated
/// anonymous type) has <c>method_count == 6</c> — i.e. exactly the 6 methods whose declaringType
/// is 1 are the first 6 methods in the table, which is exactly what "methods are laid out
/// contiguously per declaring type, in typeDefinitions order" predicts. HIGH confidence.</item>
/// <item>returnType (+0x06, i32, at a 2-mod-4 offset because declaringType only took 2 bytes):
/// each sampled method's value matches the <c>typeIndex</c> of the like-named backing field
/// elsewhere in the file (e.g. method 0 <c>get_item</c> returnType=2929, and the field named
/// <c>&lt;item&gt;i__Field</c> has typeIndex=2930; method 0's setter-parameter equivalent
/// <c>item</c> has typeIndex=2929 exactly) — i.e. the same C# property's getter return type,
/// backing field type and setter parameter type all point at consistent (near-)identical registry
/// slots. HIGH confidence.</item>
/// <item>returnParameterToken (+0x0A, u32 — present, confirming doc 04's claim this is a v31+
/// field and still true at v39): top byte is 0x08 (ECMA Param table) for 100% of sampled records;
/// most ordinary methods carry rid=0 (a table-tagged-but-ridless token, i.e. "no explicit
/// return-parameter row" — rid 0 is otherwise invalid per doc 04 §2.3/IL2019, so this is the
/// documented "absent" encoding, not a real reference). HIGH confidence.</item>
/// <item>parameterStart (+0x0E, i32): 0 monotonicity violations across all 135,617 records in
/// table order, and the maximum value is exactly 142,610 = parameters.count (142,611) - 1.
/// HIGH confidence — exact cross-sum, the strongest evidence for this struct.</item>
/// <item>genericContainerIndex (+0x12, i16 — shrunk exactly like Il2CppTypeDefinition's): -1 for
/// 98% of records; every non-(-1) value ≤ genericContainers.count-1 (4401). HIGH confidence.</item>
/// <item>token (+0x14, u32): top byte 0x06 (ECMA MethodDef table) for 100% of sampled records.
/// HIGH confidence.</item>
/// <item>flags (+0x18, u16): sampled value 0x886 for a compiler-generated property getter decodes
/// exactly to ECMA-335 MethodAttributes <c>Public | HideBySig | SpecialName</c> — the textbook
/// flag set the C# compiler emits for property accessors. HIGH confidence.</item>
/// <item>iflags/slot/parameterCount (+0x1A/+0x1C/+0x1E, u16 each): position matches doc 04 §2.1's
/// v31 tail exactly; values observed (iflags=0, slot=-1 i.e. "no vtable slot") are unsurprising
/// for non-virtual instance methods. MEDIUM confidence — plausible, not independently
/// cross-summed.</item>
/// </list>
/// <para>
/// Net size change vs v31: <c>declaringType</c> 4→2 bytes and <c>genericContainerIndex</c> 4→2
/// bytes removes exactly 4 bytes, taking 36 (doc 04 §2.1, v31) down to 32 (this file, v39) with
/// every other field's byte width unchanged. That both structs shrank the same two kinds of field
/// (a *DefinitionIndex and genericContainerIndex, both to i16) is corroborating, not coincidental —
/// it is the same size-optimisation applied consistently across the schema.
/// </para>
/// </remarks>
/// <remarks>
/// ADR-0008 update: <c>DeclaringType</c> (<c>TypeDefinitionIndex</c>-semantic), <c>ReturnType</c>
/// (<c>TypeIndex</c>), <c>ParameterStart</c> (<c>ParameterIndex</c>) and
/// <c>GenericContainerIndex</c> are all compact — see the remarks on
/// <see cref="Il2CppTypeDefinitionRecord"/> for why this record now stores full-range values and
/// exposes <see cref="SizeFor"/> instead of a fixed <c>Size</c>.
/// </remarks>
internal readonly record struct Il2CppMethodDefinitionRecord(
    int NameIndex,
    int DeclaringType,
    int ReturnType,
    uint ReturnParameterToken,
    int ParameterStart,
    int GenericContainerIndex,
    uint Token,
    ushort Flags,
    ushort Iflags,
    ushort Slot,
    ushort ParameterCount)
{
    /// <summary>
    /// i32(4) + TypeDefinitionIndex(<paramref name="typeDefinitionIndexWidth"/>) + TypeIndex
    /// (<paramref name="typeIndexWidth"/>) + u32(4) + ParameterIndex
    /// (<paramref name="parameterIndexWidth"/>) + GenericContainerIndex
    /// (<paramref name="genericContainerIndexWidth"/>) + u32(4) + 4×u16(8). At Ethyrial's real
    /// widths (TypeDefinitionIndex=2, TypeIndex=4, ParameterIndex=4, GenericContainerIndex=2) this
    /// is 4+2+4+4+4+2+4+8 = 32 bytes, matching the real file's <c>methods</c> stride exactly
    /// (4,339,744 / 135,617 = 32).
    /// </summary>
    public static int SizeFor(int typeDefinitionIndexWidth, int typeIndexWidth, int parameterIndexWidth, int genericContainerIndexWidth) =>
        4 + typeDefinitionIndexWidth + typeIndexWidth + 4 + parameterIndexWidth + genericContainerIndexWidth + 4 + 8;
}

/// <summary>
/// Layout source: re-derived from the real v39 game file; the fields themselves are unchanged from
/// Perfare/Il2CppDumper's <c>Il2CppFieldDefinition</c> (with the v31-era
/// <c>[Version(Max=24)] customAttributeIndex</c> already gone). Confirmed directly: +0x00
/// resolves to plausible field names (<c>&lt;item&gt;i__Field</c>, <c>NullableFlags</c>, …); +0x08's
/// top byte is 0x04 (ECMA FieldDef table) for 100% of sampled records. HIGH confidence.
/// </summary>
internal readonly record struct Il2CppFieldDefinitionRecord(
    int NameIndex,
    int TypeIndex,
    uint Token)
{
    /// <summary>i32(4) + TypeIndex(<paramref name="typeIndexWidth"/>) + u32(4) — 12 bytes at
    /// Ethyrial's real TypeIndex width (4), matching the real file's <c>fields</c> stride
    /// exactly.</summary>
    public static int SizeFor(int typeIndexWidth) => 4 + typeIndexWidth + 4;
}

/// <summary>
/// Layout source: re-derived from the real v39 game file; unchanged from Perfare/Il2CppDumper's
/// <c>Il2CppParameterDefinition</c> shape. Confirmed directly: +0x00 resolves to plausible
/// parameter names (<c>item</c>, <c>index</c>, <c>value</c>); +0x04's top byte is 0x08 (ECMA Param
/// table) for 100% of sampled records; +0x08 matches the same type-index space as method return
/// types and field types (e.g. parameter <c>item</c>'s typeIndex is 2929, identical to method 0
/// <c>get_item</c>'s returnType). HIGH confidence.
/// </summary>
internal readonly record struct Il2CppParameterDefinitionRecord(
    int NameIndex,
    uint Token,
    int TypeIndex)
{
    /// <summary>i32(4) + u32(4) + TypeIndex(<paramref name="typeIndexWidth"/>) — 12 bytes at
    /// Ethyrial's real TypeIndex width (4), matching the real file's <c>parameters</c> stride
    /// exactly.</summary>
    public static int SizeFor(int typeIndexWidth) => 4 + 4 + typeIndexWidth;
}

/// <summary>
/// Layout source: Unity 6000.3.11f1's <c>GlobalMetadataFileInternals.h</c> for field order and
/// names, reconciled against the real v39 game file for widths and offsets — the header declares
/// ten i32/u32 fields (40 bytes) where the file stores 36, so it cannot be transcribed directly.
/// All ten fields are now placed; see the correction note below for the one that was wrong.
/// </summary>
/// <remarks>
/// Confirmed fields:
/// <list type="bullet">
/// <item>nameIndex (+0x00): resolves to real image file names (<c>Game.dll</c>,
/// <c>mscorlib.dll</c>, <c>UnityEngine.UIElementsModule.dll</c>, …). HIGH confidence.</item>
/// <item>assemblyIndex (+0x04): reads 0, 1, 2, 3, 4 for the first five records in table order —
/// i.e. image N pairs with assembly N, matching doc 04 §6's IL2018 expectation that images and
/// assemblies are 1:1. HIGH confidence.</item>
/// <item>token (+0x18): constant <c>0x00000001</c> (ECMA Module table, rid 1) across every sampled
/// record — every IL2CPP image is one assembly's one module. HIGH confidence, and it's the value
/// <see cref="MetadataConstants.ImageToken"/> already assumed before this file was available for
/// checking, now confirmed rather than guessed.</item>
/// </list>
/// <para>
/// <b>Corrected in M1 — the original derivation was wrong, and how it was wrong is worth keeping.</b>
/// This struct first placed <c>typeStart</c>/<c>typeCount</c> at +0x1C/+0x20, on the strength of a
/// chain that really does hold in the real file: <c>rec[n].0x1C == rec[n-1].0x1C + rec[n-1].0x20</c>,
/// running 0→8441→10202→13636→15505. The chain is real; the labels were not. 8,441 is not a count
/// of types — the whole game has 20,999 — it is a count of custom attributes, and the pair at
/// +0x1C/+0x20 is <c>customAttributeStart</c>/<c>customAttributeCount</c>. Finding *a* valid
/// partition is not the same as finding the *intended* one, and a second (start, count) pair in the
/// same struct is exactly where that distinction bites.
/// </para>
/// <para>
/// The real layout, established in M1 against both Unity 6000.3.11f1's
/// <c>GlobalMetadataFileInternals.h</c> (field order and names) and the real file (widths and
/// offsets, which the header does <i>not</i> predict — it declares 40 bytes of i32 where the file
/// stores 36): <c>nameIndex</c> i32 +0x00, <c>assemblyIndex</c> i32 +0x04, <c>typeStart</c> <b>i16</b>
/// +0x08, <c>typeCount</c> u32 +0x0A, <c>exportedTypeStart</c> <b>i16</b> +0x0E,
/// <c>exportedTypeCount</c> u32 +0x10, <c>entryPointIndex</c> i32 +0x14, <c>token</c> u32 +0x18,
/// <c>customAttributeStart</c> i32 +0x1C, <c>customAttributeCount</c> u32 +0x20. Two independent
/// exact partitions confirm it: types tile [0, 20,999) across all 162 images with zero gaps, and
/// custom attributes tile their own range. A 32-bit read at +0x08 yields 0x0AE50000, which is what
/// pins <c>typeStart</c> to 16 bits rather than leaving it a matter of taste.
/// </para>
/// <para>
/// // TODO: <c>typeStart</c> being i16 caps a file at 32,767 types if it is signed (65,535 if it is
/// // really u16 — this file cannot tell, since Ethyrial's 20,999 fits comfortably in either). No
/// // sanity check currently notices an overflow here, because IL2015 sums <c>typeCount</c>, which
/// // is unaffected. Worth a partition check rather than a sum check when a bigger game turns up.
/// </para>
/// </remarks>
/// <remarks>
/// ADR-0008 update: <c>TypeStart</c>/<c>ExportedTypeStart</c> are both compact
/// <c>TypeDefinitionIndex</c>-semantic fields (confirmed directly against
/// <c>MetadataDeserialization.cpp</c>'s <c>DeserializeImageDefinition</c>, which reads both with
/// <c>ReadIndex&lt;TypeDefinitionIndex&gt;</c>) — not a fixed, signed <c>i16</c>. See the remarks on
/// <see cref="Il2CppTypeDefinitionRecord"/> for why this record stores full-range values and exposes
/// <see cref="SizeFor"/> instead of a fixed <c>Size</c>.
/// </remarks>
internal readonly record struct Il2CppImageDefinitionRecord(
    int NameIndex,
    int TypeStart,
    uint TypeCount,
    int ExportedTypeStart,
    uint ExportedTypeCount,
    int AssemblyIndex,
    int EntryPointIndex,
    uint Token,
    int CustomAttributeStart,
    uint CustomAttributeCount)
{
    /// <summary>
    /// i32(4) + TypeDefinitionIndex(<paramref name="typeDefinitionIndexWidth"/>) + u32(4) +
    /// TypeDefinitionIndex(<paramref name="typeDefinitionIndexWidth"/>) + u32(4) + i32(4) + i32(4) +
    /// u32(4) + i32(4) + u32(4) — 36 bytes at Ethyrial's real TypeDefinitionIndex width (2),
    /// matching the real file's <c>images</c> stride (5,832 / 162) exactly.
    /// </summary>
    public static int SizeFor(int typeDefinitionIndexWidth) => 4 + typeDefinitionIndexWidth + 4 + typeDefinitionIndexWidth + 4 + 4 + 4 + 4 + 4 + 4;
}

/// <summary>
/// Layout source: re-derived from the real v39 game file. The nested
/// <see cref="Il2CppAssemblyNameDefinitionRecord"/> half is unchanged from
/// Perfare/Il2CppDumper's <c>Il2CppAssemblyDefinition</c> shape; one extra i32 field appears
/// between <c>token</c> and the referenced-assembly pair compared to the pre-v39 shape.
/// </summary>
/// <remarks>
/// Confirmed: imageIndex (+0x00) reads 0, 1, 2 for the first three records, matching
/// <c>images[n].assemblyIndex</c> 1:1 (IL2018). token (+0x04) has top byte 0x20 (ECMA Assembly
/// table) with rid incrementing from 1 (0x20000001, 0x20000002, 0x20000003, …). aname.nameIndex
/// (at +0x14, i.e. after 3 leading i32 fields, not the 2 the pre-v39 shape had) resolves to the
/// assembly's simple name (<c>"Game"</c>, <c>"mscorlib"</c>) — confirming both that an
/// Il2CppAssemblyNameDefinition genuinely starts at +0x14 and that the struct grew one extra field.
/// HIGH confidence for all of the above.
/// <para>
/// <b>Resolved in M1.</b> The "one unidentified extra field" is <c>moduleToken</c>, and it sits at
/// +0x08 — <i>before</i> the referenced-assembly pair, not after it, so the original guess had all
/// three fields in the wrong slots. Unity's own header gives the order
/// (<c>imageIndex, token, moduleToken, referencedAssemblyStart, referencedAssemblyCount, aname</c>)
/// and the real file confirms the value: <c>moduleToken</c> is a constant <c>0x00000001</c> — the
/// ECMA Module table, rid 1 — across all 162 assemblies. The forge previously wrote <c>0</c> there,
/// which would have tripped doc 04 §6's IL2019 (<c>rid &gt;= 1</c>) the moment a reader looked at it.
/// </para>
/// </remarks>
internal readonly record struct Il2CppAssemblyDefinitionRecord(
    int ImageIndex,
    uint Token,
    uint ModuleToken,
    int ReferencedAssemblyStart,
    int ReferencedAssemblyCount,
    Il2CppAssemblyNameDefinitionRecord Name)
{
    /// <summary>
    /// 5×4 (imageIndex, token, moduleToken, refStart, refCount = 20) +
    /// sizeof(Il2CppAssemblyNameDefinitionRecord) (48) = 68 bytes, matching the real file's
    /// <c>assemblies</c> stride (11,016 / 162) exactly.
    /// </summary>
    public const int Size = 20 + Il2CppAssemblyNameDefinitionRecord.Size;
}

/// <summary>
/// Layout source: Perfare/Il2CppDumper, <c>Il2CppAssemblyNameDefinition</c>, with the
/// <c>[Version(Max=24.3)] hashValueIndex</c> field already dropped (as it is for every version
/// this task could target). Its start offset within <see cref="Il2CppAssemblyDefinitionRecord"/>
/// (+0x14) and total size (48 bytes, ending exactly at the struct's 68-byte stride) are confirmed
/// against the real v39 file; the individual field-by-field order below is carried over from the
/// pre-v39 shape unchanged and was not independently re-derived byte-by-byte beyond nameIndex
/// (confirmed) and the overall 48-byte span (confirmed).
/// </summary>
/// <remarks>
/// // TODO(M1): hash_alg/flags/major/minor/build/revision/publicKeyToken are placed by position
/// // only; a synthetic fixture has no real signing key or version info, so the writer emits 0 for
/// // all of them, which is self-consistent regardless of their true semantics.
/// </remarks>
internal readonly record struct Il2CppAssemblyNameDefinitionRecord(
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
    ulong PublicKeyToken) // opaque 8 bytes; a synthetic fixture has no real signing key
{
    /// <summary>10×4 + 8 (byte[8] public_key_token) = 40 + 8 = 48 bytes.</summary>
    public const int Size = 48;
}

/// <summary>
/// ADR-0008: one <c>interfaceOffsets</c> row (<c>MetadataDeserialization.cpp</c>'s
/// <c>DeserializeInterfaceOffsetPair</c>: <c>interfaceTypeIndex</c> a compact <c>TypeIndex</c>,
/// <c>offset</c> a fixed <c>i32</c>). The forge writes this table's records purely so
/// <c>[compact_indices].TypeIndex.infer_from</c> has a non-empty table to solve a width from —
/// this project's pipeline does not otherwise read interface-offset data (out of scope, ADR-0008's
/// "Consequences" list).
/// </summary>
internal readonly record struct Il2CppInterfaceOffsetPairRecord(int InterfaceTypeIndex, int Offset)
{
    /// <summary>TypeIndex(<paramref name="typeIndexWidth"/>) + i32(4).</summary>
    public static int SizeFor(int typeIndexWidth) => typeIndexWidth + 4;
}

/// <summary>
/// ADR-0008: one <c>fieldRefs</c> row (<c>MetadataDeserialization.cpp</c>'s
/// <c>DeserializeFieldRef</c>: <c>typeIndex</c> a compact <c>TypeIndex</c>, <c>fieldIndex</c> a
/// fixed <c>FieldIndex</c>/<c>i32</c>). Only ever written by the forge as the fallback
/// <c>infer_from</c> table in tests that deliberately leave <c>interfaceOffsets</c> empty.
/// </summary>
internal readonly record struct Il2CppFieldRefRecord(int TypeIndex, int FieldIndex)
{
    /// <summary>TypeIndex(<paramref name="typeIndexWidth"/>) + i32(4).</summary>
    public static int SizeFor(int typeIndexWidth) => typeIndexWidth + 4;
}

/// <summary>
/// ADR-0008: one <c>genericContainers</c> row. Unlike every struct above, this one is <b>not</b> in
/// <c>MetadataDeserialization.cpp</c> at all — Unity 6000.3.11f1's own
/// <c>GlobalMetadataFileInternals.h</c> declares it as four plain <c>int32_t</c> fields with no
/// <c>ReadIndex</c>/compact narrowing (<c>ownerIndex</c>, <c>type_argc</c>, <c>is_method</c>,
/// <c>genericParameterStart</c>: <c>GenericParameterIndex</c>, itself never a compact kind), so
/// it's fixed-width regardless of the file's own counts. The forge writes real, self-consistent
/// records purely so <c>genericContainers</c>' header size/count/stride agree with each other (doc
/// 11 §2: a fixture is ground truth) — nothing in the M1 pipeline reads this table's content.
/// </summary>
internal readonly record struct Il2CppGenericContainerRecord(int OwnerIndex, int TypeArgc, int IsMethod, int GenericParameterStart)
{
    /// <summary>4×i32 = 16 bytes, fixed — see the remarks above for why this one never varies.</summary>
    public const int Size = 16;
}

/// <summary>
/// M3 slice A1(a): one <c>properties</c> row. Unlike every ADR-0008-compact struct above, this one
/// is not in <c>MetadataDeserialization.cpp</c> at all — <c>GlobalMetadata.cpp</c>'s
/// <c>GetPropertyDefinitionFromIndex</c> casts <c>properties.offset</c> directly to <c>const
/// Il2CppPropertyDefinition*</c> and indexes by <c>sizeof(Il2CppPropertyDefinition)</c>, so it is
/// fixed-width regardless of the file's own counts (nameIndex/get/set/attrs/token are all plain
/// 4-byte fields; none is one of ADR-0008's four compact kinds anyway).
/// </summary>
internal readonly record struct Il2CppPropertyDefinitionRecord(int NameIndex, int Get, int Set, uint Attrs, uint Token)
{
    /// <summary>5×4 = 20 bytes, fixed.</summary>
    public const int Size = 20;
}

/// <summary>
/// M3 slice A1(a): one <c>events</c> row. <c>MetadataDeserialization.cpp</c>'s
/// <c>DeserializeEventDefinition</c> reads every field with the fixed <c>Read&lt;T&gt;</c> EXCEPT
/// <c>typeIndex</c>, which goes through <c>ReadIndex&lt;TypeIndex&gt;(sizes.typeIndex)</c> — so,
/// unlike <see cref="Il2CppPropertyDefinitionRecord"/>, this struct's stride varies with the file's
/// resolved compact <c>TypeIndex</c> width. Confirmed by <c>GlobalMetadata.cpp</c>'s
/// <c>GetEventDefinitionFromIndex</c> computing <c>serializedSize = events.size / events.count</c>
/// at runtime (a variable stride), rather than a fixed <c>sizeof()</c> cast.
/// </summary>
internal readonly record struct Il2CppEventDefinitionRecord(int NameIndex, int TypeIndex, int Add, int Remove, int Raise, uint Token)
{
    /// <summary>nameIndex(4) + TypeIndex(<paramref name="typeIndexWidth"/>) + add(4) + remove(4) +
    /// raise(4) + token(4) = 20 + <paramref name="typeIndexWidth"/>.</summary>
    public static int SizeFor(int typeIndexWidth) => 20 + typeIndexWidth;
}

/// <summary>
/// M3 slice A1(a): one <c>nestedTypes</c> entry — a raw <c>TypeDefinitionIndex</c> (plain
/// <c>int32_t</c> typedef), always fixed-width. <c>GlobalMetadata.cpp</c>'s
/// <c>GetNestedTypeFromOffset</c>/<c>GetNestedTypes</c> cast <c>nestedTypes.offset</c> directly to
/// <c>const TypeDefinitionIndex*</c> and index by <c>sizeof(TypeDefinitionIndex)</c> (4) — this
/// array bypasses <c>ReadIndex</c> entirely, so it is NEVER ADR-0008-compact even though
/// <c>TypeDefinitionIndex</c> is compact everywhere it's read through <c>Il2CppImageDefinition</c>'s
/// <c>typeStart</c>/<c>exportedTypeStart</c>. Every entry is a real, valid index (no -1 sentinel).
/// </summary>
internal readonly record struct Il2CppNestedTypeIndexRecord(int Value)
{
    /// <summary>1×i32 = 4 bytes, fixed.</summary>
    public const int Size = 4;
}

/// <summary>
/// M3 slice A1(a): one <c>interfaces</c> entry — a compact <c>TypeIndex</c>, the mirror image of
/// <see cref="Il2CppNestedTypeIndexRecord"/>. <c>GlobalMetadata.cpp</c>'s
/// <c>GetInterfaceFromOffset</c> reads it with <c>DeserializeIndex&lt;TypeIndex&gt;(interfaceIndices
/// + index * typeIndexSize, typeIndexSize)</c> — genuinely ADR-0008-compact, unlike nestedTypes.
/// </summary>
internal readonly record struct Il2CppInterfaceIndexRecord(int Value)
{
    /// <summary>TypeIndex(<paramref name="typeIndexWidth"/>).</summary>
    public static int SizeFor(int typeIndexWidth) => typeIndexWidth;
}

/// <summary>
/// M3 slice A1(b): one <c>genericParameters</c> row. <c>DeserializeGenericParameter</c> reads
/// <c>ownerIndex</c> with <c>ReadIndex&lt;GenericContainerIndex&gt;</c> (compact) and every other
/// field with the fixed <c>Read&lt;T&gt;</c>, including <c>constraintsStart</c> — a
/// <c>GenericParameterConstraintIndex</c>, which <c>il2cpp-metadata.h</c> typedefs as
/// <c>int16_t</c>, NOT the 4 bytes every other <c>*Index</c> alias in this schema defaults to.
/// </summary>
internal readonly record struct Il2CppGenericParameterRecord(
    int OwnerIndex, int NameIndex, short ConstraintsStart, short ConstraintsCount, ushort Num, ushort Flags)
{
    /// <summary>GenericContainerIndex(<paramref name="genericContainerIndexWidth"/>) + nameIndex(4)
    /// + constraintsStart(2) + constraintsCount(2) + num(2) + flags(2).</summary>
    public static int SizeFor(int genericContainerIndexWidth) => genericContainerIndexWidth + 4 + 2 + 2 + 2 + 2;
}
