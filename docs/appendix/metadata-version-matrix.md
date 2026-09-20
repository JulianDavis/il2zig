# Appendix — Metadata version matrix

Working reference for [doc 04](../04-metadata-reader.md). **Treat every row as a starting point,
not as truth** — the authoritative source for a given version is Unity's own
`GlobalMetadataFileInternals.h` ([doc 01 §6](../01-il2cpp-primer.md#6-where-the-authoritative-truth-lives)),
and every schema must be verified against a fixture before it's committed.

---

## 1. Unity → metadata version

| Unity | Metadata version | Notes |
|---|---|---|
| 5.3.0 – 5.3.1 | 16 | |
| 5.3.2 | 19 | |
| 5.3.3 – 5.4.6 | 20 – 21 | |
| 5.5.0 – 5.6.7 | 22 – 23 | |
| 2017.1 – 2019.4 | 24 – 24.5 | The long-lived 24.x family; six minors, none recorded in the file |
| 2020.1 – 2020.3 | 24.3 – 27.1 | Overlaps 24.x — version alone doesn't identify the Unity release |
| 2021.1 – 2021.2 | 27.2 – 29 | |
| 2021.3+ (LTS) | 29.1 | Very widely deployed |
| 2022.3.33 – 6000.x | 31, 35, 38, 39, 104, 105, 106, 106.1, 107, 108, 110 | Unity 6 era; **non-contiguous and non-ordinal** |

Sourced from the [Il2CppInspectorRedux](https://github.com/LukeFZ/Il2CppInspectorRedux) support
table. The Unity-side column is approximate: patch releases within a minor sometimes bump the
metadata version (2022.3.33 is the usual example).

**Our support target:** 24.0 → 110. Below 24 is pre-2017 and not worth the schema work unless a
specific game demands it.

## 2. Structural change log

What actually moves, and where it bites. Field-level detail derived from Il2CppDumper's
`[Version]` attributes; cross-check against Unity headers when writing each schema.

### v19
- `token` added to `Il2CppTypeDefinition`, `Il2CppMethodDefinition`, `Il2CppFieldDefinition`,
  `Il2CppImageDefinition`.
- `metadataUsageLists` / `metadataUsagePairs` introduced.
- `fieldRefs` introduced.
- `Il2CppMetadataRegistration.methodReferences` removed (was ≤16).

### v20
- `referencedAssemblies` added to the header and to `Il2CppAssemblyDefinition`.

### v21
- `attributesInfo` / `attributeTypes` introduced.
- `ccwFunctionIndex`, `guidIndex` added to `Il2CppTypeDefinition` (removed again after 22).
- `Il2CppCodeRegistration.guids` added (removed after 22).

### v22
- `reversePInvokeWrappers` and `unresolvedVirtualCallPointers` added to `Il2CppCodeRegistration`.
- `delegateWrappersFromManagedToNative`, `marshalingFunctions` removed.
- `Il2CppTypeDefinition.delegateWrapper*` / `marshalingFunctionsIndex` removed.

### v23
- `windowsRuntimeTypeNames` added.
- `Il2CppCodeRegistration.interopData` added.

### v24
- `exportedTypeDefinitions` added.
- `Il2CppImageDefinition.exportedTypeStart` / `exportedTypeCount` added.
- `customAttributeIndex` removed from type/method/field/assembly definitions (was ≤24).

### v24.1
- `Il2CppAssemblyDefinition.token` added.
- `Il2CppImageDefinition.customAttributeStart` / `customAttributeCount` added.
- `rgctxEntries` removed from the header; `rgctxStartIndex`/`rgctxCount` removed from
  `Il2CppTypeDefinition` and `Il2CppMethodDefinition`.

### v24.2 ⚠ **the method-lookup watershed**
- `Il2CppCodeRegistration.methodPointers` **removed**.
- `codeGenModules` / `codeGenModulesCount` added.
- Method code is now found per-assembly, keyed by metadata token:
  `module.methodPointers[(token & 0x00FFFFFF) - 1]`
  ([doc 05 §7](../05-binary-analysis.md#7-method-address-resolution)).
- `Il2CppMethodDefinition.methodIndex` / `invokerIndex` are gone (were ≤24.1).

### v24.3
- `Il2CppCodeRegistration.windowsRuntimeFactoryTable` added.

### v24.5
- `genericAdjustorThunks` added to `Il2CppCodeRegistration` and `Il2CppCodeGenModule`
  — then **removed in 27.0 and re-added in 27.1**. A classic range trap, and a good argument for
  [ADR-0002](../adr/0002-declarative-version-schema.md).
- `Il2CppTypeDefinition.byrefTypeIndex` removed after this version.
- Last version with `metadataUsageLists` / `metadataUsagePairs`.

### v27 ⚠ **the modern era**
- `metadataUsages` tables **gone**. Anything relying on `Foo__TypeInfo` data slots breaks here —
  this is why we resolve classes through the runtime API
  ([doc 01 §5.3](../01-il2cpp-primer.md#53-v27--metadata-usages-die)).
- `Il2CppGenericClass.typeDefinitionIndex` → `type` pointer.
- `Il2CppCodeGenModule` gains `moduleInitializer`, `staticConstructorTypeIndices`, and
  **back-pointers to `metadataRegistration` and `codeRegistration`** — the best self-consistency
  check available to discovery ([doc 05 §5.2](../05-binary-analysis.md#52-strategy-b--data-section-scan-high--the-workhorse)).
- `windowsRuntimeStrings` added.
- `Il2CppCodeRegistration.customAttributeGenerators` removed (was ≤24.5).

### v27.1
- `genericAdjustorThunks` re-added.

### v27.2
- **`Il2CppType` bitfield packing changes.** `num_mods` / `byref` / `pinned` move. Needs a separate
  decoder ([doc 04 §4.1](../04-metadata-reader.md#41-il2cpptype--the-one-special-case)).

### v29
- **Custom attributes re-encoded.** `attributesInfo` + `attributeTypes` → `attributeData` +
  `attributeDataRange` (blob-based, decoded per token).

### v29.1
- `unresolvedVirtualCallPointers` splits into `unresolvedVirtualCallPointers`,
  `unresolvedInstanceCallPointers`, `unresolvedStaticCallPointers` in `Il2CppCodeRegistration`.
  Affects discovery struct sizes.

### v31
- `Il2CppMethodDefinition.returnParameterToken` added.
  Small change, large blast radius: it shifts every subsequent field, so a v31 file read as v29.1
  yields total garbage. A useful canary for the cross-sum sanity checks
  ([doc 04 §6](../04-metadata-reader.md#6-sanity-checks-hard-gates)).

### v39

**The primary development target** ([Ethyrial: Echoes of Yore](../verified-games.md), Unity
6000.3.11f1). Catalogued here, unlike its neighbours, because M0–M4 are built against it. Every
statement below was measured against that game's real `global-metadata.dat`, not derived from a
header.

- **The header entry shape changes.** Up to and including v31 a header entry is a
  `(offset:i32, size:i32)` pair. v39 uses Unity's
  `Il2CppSectionMetadata { int32 offset; int32 size; int32 count; }` — **12 bytes, with an explicit
  count**. See [ADR-0007](../adr/0007-header-entry-shape.md); this is why the schema DSL has to
  describe the entry shape rather than assume it.
- **31 sections**, so the header is `8 + 31*12 = 380` bytes — and the first table starts at exactly
  380, which is how the section count was confirmed.
- Section order is Unity 6000.6's `Il2CppGlobalMetadataHeader` **minus `typeInlineArrays`**
  (a 10x-series addition) and stopping after `exportedTypeDefinitions`:

  ```
   0 stringLiterals          11 fields                      22 fieldRefs
   1 stringLiteralData       12 genericParameters           23 referencedAssemblies
   2 strings                 13 genericParameterConstraints 24 attributeData
   3 events                  14 genericContainers           25 attributeDataRanges
   4 properties              15 nestedTypes                 26 unresolvedIndirectCallParameterTypes
   5 methods                 16 interfaces                  27 unresolvedIndirectCallParameterRanges
   6 parameterDefaultValues  17 vtableMethods               28 windowsRuntimeTypeNames
   7 fieldDefaultValues      18 interfaceOffsets            29 windowsRuntimeStrings
   8 fieldAndParameterDefaultValueData                      30 exportedTypeDefinitions
   9 fieldMarshaledSizes     19 typeDefinitions
  10 parameters              20 images     21 assemblies
  ```

  Including `typeInlineArrays` shifts everything from index 20 on, which makes `fieldRefs` land on
  a nonsensical stride, `attributeData` stop looking like a byte blob, and
  `exportedTypeDefinitions` miss the end of the file. All three snap into place when it is dropped.
- `Il2CppTypeDefinition` is **82 bytes** — *not* a multiple of 4, so the record is not uniformly
  4-byte aligned and part of it must be read off a 2-byte grid.
- `Il2CppMethodDefinition` is **32 bytes**, against 36 for the v31 layout in
  [doc 04 §2.1](../04-metadata-reader.md#21-format). The struct changed; port nothing.
- The v31 canary still applies in reverse: these size changes mean a v39 file read with a v31
  schema fails `size % structSize == 0` immediately, which is the intended behaviour
  ([doc 04 §6](../04-metadata-reader.md#6-sanity-checks-hard-gates)).

> Deriving a layout from a real file is not the same as deriving it from the vendor's header. The
> cross-sums make a *count* field near-certain, but they say nothing about a field they do not
> touch. Anything in the schema not backed by a cross-sum or a string/index oracle stays marked
> until [`schema import`](../04-metadata-reader.md#8-il2zig-schema-import) can check it against
> Unity 6000.3.11f1's own `GlobalMetadataFileInternals.h`.

### v35, v38, v104 – v110 (Unity 6)
Not catalogued here — derive each from the matching Unity install with
[`il2zig schema import`](../04-metadata-reader.md#8-il2zig-schema-import) and record the diff in the
schema file's `[meta] source_note`. That is the whole point of the schema design: this section
should never need to grow.

Known facts worth carrying in:
- The numbering is **non-contiguous and non-ordinal**. `104 > 39` chronologically *and*
  numerically, but `35 > 31` and `106.1` is a minor of `106`. Never do arithmetic on version
  numbers ([doc 01 §5.7](../01-il2cpp-primer.md#57-v35--v38--v39-and-the-10x-series--unity-6)).
- Il2CppDumper upstream stops around v31 / Unity 2022.2 — for anything above, Redux is the
  reference.

## 3. Minor versions are not in the file

| Major written to the file | Minors to disambiguate |
|---|---|
| 24 | 24.0, 24.1, 24.2, 24.3, 24.4, 24.5 |
| 27 | 27.0, 27.1, 27.2 |
| 29 | 29.0, 29.1 |
| 106 | 106.0, 106.1 |

Disambiguated by structural scoring ([doc 04 §5](../04-metadata-reader.md#5-minor-version-inference)),
with binary-assisted refinement for the minors that only differ on the `Il2CppCodeRegistration`
side (24.5, 29.1).

## 4. Schema checklist

When adding a schema, confirm every one of these before setting `verified_by`:

- [ ] `[meta] source_note` names a specific Unity version and file
- [ ] Every table's `size % structSize == 0` on a real file of that version
- [ ] Cross-sums pass: `Σ typeDef.method_count == methods.Count`, and the three siblings
      (`IL2012`–`IL2015`)
- [ ] `typeDefinitions[0]` decodes to a sane type name
- [ ] Registration discovery reaches HIGH confidence
- [ ] Method spot-check ≥ 95% in executable sections
- [ ] A fixture exists and round-trips write → read
- [ ] `[features]` block reviewed field by field against the previous version's schema
