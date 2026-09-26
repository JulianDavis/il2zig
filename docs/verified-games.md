# Verified games

One line per game the tool has been pointed at, so a regression is recognisable as new
([doc 11 §4.1](11-testing.md#41-real-games)). Paths live in the git-ignored `samples.local.json`,
never here.

| Game | Unity | Metadata | Discovery | Result |
|---|---|---|---|---|
| Ethyrial: Echoes of Yore | 6000.3.11f1 | **39** | data scan, High | Metadata reads clean and matches Il2CppInspectorRedux on every row of all six bound tables; binary parses; registration discovered in ~350-450 ms; 64/64 executable-section spot-check; 119,263/135,617 methods resolved to a code address; 100/100 sampled RVAs match an independent Il2CppInspectorRedux dump |

---

## Ethyrial: Echoes of Yore

**The primary development target.** Chosen 2026-09-20 as the first real game; M0–M4 are being built
against it.

`C:\SteamLibrary\steamapps\common\Ethyrial Echoes of Yore` — a standard Unity IL2CPP Windows x64
build, laid out exactly as [doc 05 §2](05-binary-analysis.md#2-ingest) expects:

```
GameAssembly.dll                                            93,188,608 bytes
Ethyrial_Data/il2cpp_data/Metadata/global-metadata.dat      17,513,736 bytes
Ethyrial.exe
```

Metadata is **not encrypted** — `sanity == 0xFAB11BAF` reads straight out of the file, so no
`--decrypt` profile is needed ([doc 03 §5.2](03-architecture.md#52-metadata-pre-processing)).

### Scale

Read directly from the metadata header (see [the v39 entry](appendix/metadata-version-matrix.md#v39)
for how the header was decoded):

| Table | Count |
|---|---|
| typeDefinitions | 20,999 |
| methods | 135,617 |
| fields | 90,220 |
| parameters | 142,611 |
| properties | 25,945 |
| events | 505 |
| nestedTypes | 7,403 |
| interfaces | 7,232 |
| genericContainers | 4,402 |
| strings | 145,389 ¹ |
| images / assemblies | 162 / 162 |
| vtableMethods | 227,334 |
| metadataRegistration.types[] (binary-side, M-7) | 72,983 |

M3 slice A1 (2026-09-24) bound properties/events/nestedTypes/interfaces/genericContainers/
genericParameters/fieldDefaultValues/parameterDefaultValues and confirmed every count above against
Il2CppInspectorRedux's independent report for this exact file — exact match on every one, and every
new table's Σ cross-sum against `typeDefinitions`/`genericContainers` holds. M-7's `Il2CppType`
decoder decoded all 72,983 `types[]` entries with zero failures; every `typeDefinitions[*].byvalTypeIndex`
round-trips to its own index, and every `nestedTypes` entry's `declaringTypeIndex` resolves back to
its real parent (checked exhaustively, not sampled) — see `tests/Il2Zig.Tests.Unit/RealGameTypeDecoderTests.cs`
and `RealGameTests.cs`.

¹ The `count` the header declares for the `strings` section. Walking the blob yields 146,015
NUL-terminated entries (613 of them empty); Il2CppInspectorRedux counts the latter. Strings are
addressed by byte offset, so neither number is used for reading.

This is almost exactly the scale the success criteria were written against — [doc 00
S5](00-vision-scope.md#success-criteria) budgets for 150k methods / 25k types, and S-1's synthetic
25,000 types × 6 methods is within a few percent of this game's 20,999 × 6.46. Convenient: the
performance targets can be measured against the real thing rather than extrapolated.

### Checks that already pass

- `sanity == 0xFAB11BAF` (IL2001)
- Every section's `offset + size <= fileLength` (IL2002); the last section ends at **exactly** the
  file length, with zero slack
- `size % structSize == 0` for every fixed-stride section (IL2010)
- All four cross-sums (IL2012–IL2015) hold — `Σ typeDef.method_count == 135,617 == methods.count`
  and its three siblings
- `images.Count == assemblies.Count == 162` (IL2018)
- `typeDefinitions[0].nameIndex` decodes to `<Module>` — doc 04 §5's plausibility signal
- Tokens are `(0x02 << 24) | rid` with sequential rid ≥ 1 (IL2019)

### `Il2CppTypeDefinition` (82 bytes) — layout confirmed

Derived from this file and then independently re-verified. Full field-by-field evidence is in the
XML doc comments on `Il2Zig.Fixtures.Layout.MetadataStructs`.

| Offset | Field | Note |
|---|---|---|
| `+0x00` / `+0x04` | `nameIndex` / `namespaceIndex` | `i32`; record 0 decodes to `<Module>` |
| `+0x08` / `+0x0C` / `+0x10` | `byvalTypeIndex` / `declaringTypeIndex` / `parentIndex` | `i32` |
| `+0x14` | `genericContainerIndex` | **`i16`** — shrunk from v31's `i32` |
| `+0x16` | `flags` | `u32`, ECMA-335 `TypeAttributes` |
| `+0x1A` … `+0x36` | the 8 `*Start` fields | `i32`, each at a **2-mod-4** offset |
| `+0x3A` … `+0x48` | the 8 `*_count` fields | `u16` |
| `+0x4A` / `+0x4E` | `bitfield` / `token` | `u32`; token is `(0x02 << 24) \| rid` |

`elementTypeIndex` is **absent** in v39 — there is no byte budget for it, and the layout above
accounts for all 82 bytes exactly.

**The decisive check** was not any single field but a joint one: for each of the eight member
kinds, the `(start, count)` pairs across all 20,999 records form an **exact partition** of
`[0, tableCount)` — sorted by start, every range begins precisely where the previous ended.

| Member | Ranges | Gaps | Overlaps | Tiles to |
|---|---|---|---|---|
| field | 14,908 | 0 | 0 | 90,220 |
| method | 16,758 | 0 | 0 | 135,617 |
| event | 236 | 0 | 0 | 505 |
| property | 6,253 | 0 | 0 | 25,945 |
| nestedType | 2,738 | 0 | 0 | 7,403 |
| interface | 3,798 | 0 | 0 | 7,232 |
| vtable | 19,898 | 0 | 0 | 227,334 |
| interfaceOffset | 8,615 | 0 | 0 | 20,719 |

A one-byte error in any start *or* count offset shatters this, so it validates all sixteen offsets
and their pairing simultaneously.

> Watch out for the obvious-looking version of this check that does **not** work: member ranges are
> *not* ordered by typeDefinition index. Compiler-generated nested types (`<GetItemByName>d__7`)
> are declared after their enclosing type but allocated interleaved with it, so
> `start[i] == Σ count[0..i-1]` fails on a correct layout. Sort by start and test for a partition
> instead.

### `GameAssembly.dll` — section table

Read straight out of the file's own headers, independently of the reader that now parses it.
PE32+ (`0x20B`), `IMAGE_FILE_MACHINE_AMD64` (`0x8664`), preferred image base `0x180000000`.

| Section | VA | Virtual size | Raw size | Characteristics | |
|---|---|---|---|---|---|
| `.text` | `0x00001000` | `0x005E8CD4` | `0x005E8E00` | `0x60000020` | **executable** |
| `il2cpp` | `0x005EA000` | `0x03A2FA1C` | `0x03A2FC00` | `0x60000020` | **executable** |
| `.rdata` | `0x0401A000` | `0x0107457A` | `0x01074600` | `0x40000040` | |
| `.data` | `0x0508F000` | `0x00688734` | `0x003CA800` | `0xC0000040` | |
| `.pdata` | `0x05718000` | `0x0031CA58` | `0x0031CC00` | `0x40000040` | |
| `.fptable` | `0x05A35000` | `0x00000100` | `0x00000200` | `0xC0000040` | |
| `.reloc` | `0x05A36000` | `0x0016A778` | `0x0016A800` | `0x42000040` | |

Two facts here are worth carrying forward, because both contradict a reasonable first assumption:

- **There are two executable sections, not one.** Unity puts the compiled method bodies in a
  dedicated `il2cpp` section — ~61 MB of it, against `.text`'s ~6 MB — and both carry
  `IMAGE_SCN_MEM_EXECUTE`. Any code that special-cases the name `.text`, rather than testing the
  characteristics of whatever section contains the address, will reject the overwhelming majority
  of real method pointers. This applies directly to the ≥95% executable-section spot-check in
  [doc 05 §5.4](05-binary-analysis.md#54-validation-mandatory-for-all-strategies).
- **`.data`'s virtual size exceeds its raw size by ~2.9 MB.** The zero-filled-tail rule in
  [doc 05 §3](05-binary-analysis.md#3-pe-reader) is not a theoretical edge case on this binary; it
  is nearly three megabytes of address space for which naive `rawOffset + (va - sectionVa)`
  arithmetic yields a valid-looking file offset pointing at an unrelated section's bytes.

`il2cpp_init` is present in the export table (371 exports in total, the expected `il2cpp_*` API
surface plus zlib and WinRT activation entries) and resolves into an executable section.

### M2: registration discovery, field-offset mode, method resolution

Measured directly against this file's real `GameAssembly.dll` (M2 — doc 05, task brief; see
`Il2Zig.Tests.Unit.RealGameDiscoveryTests`), preferred image base `0x180000000`:

| Item | Value |
|---|---|
| Discovery strategy | data-scan (Strategy B, doc 05 §5.2) — no `g_CodeRegistration` export on this build |
| Discovery time | ~350-450 ms (budget: < 5 s) |
| `Il2CppCodeRegistration` | VA `0x1840DA490` — RVA `0x00_40DA490` |
| `Il2CppMetadataRegistration` | VA `0x1849FC510` — RVA `0x00_49FC510` |
| Confidence | HIGH |
| Executable-section spot-check | 64/64 (100%) |
| Field-offset mode | **Pointers** (`const int32_t**`, one array per type) |
| Methods with a resolved code address | 119,263 / 135,617 |
| Methods with no code (abstract/interface/icall/stripped) | 16,354 / 135,617 |
| Check 5 (field offsets, doc 05 §5.4) | 56,711 instance fields checked (exhaustive, zero tolerance), 29,853 skipped as static/literal/open-generic-definition, **0 violations** |

#### Independent cross-check (M2 gate, doc 12)

**Done — 2026-09-22.** Tool: **Il2CppInspectorRedux 2026.2** (commit `335c379`, classic CLI), run
independently against the same `GameAssembly.dll` / `global-metadata.dat` pair. Compared:

- **Registration VAs** — `Il2CppCodeRegistration` at `0x1840DA490`, `Il2CppMetadataRegistration` at
  `0x1849FC510`: exact match.
- **Every resolved method's code VA** — Redux resolves the same 119,263 methods with code as this
  project; joined by image/type/method name, **all 119,263 VAs matched exactly, in declaration
  order.**
- **Per-image `typeStart`/`typeCount` ranges** — all 162 images matched.
- **Field-offset mode** — Pointers, matched.
- **100-row spot check** (doc 12's stated M2 gate: "100 sampled RVAs match a known-good dump") —
  committed at `tests/Il2Zig.Tests.Unit/RealGame/ethyrial-method-rvas.tsv` and asserted in
  `Il2Zig.Tests.Unit.RealGameDiscoveryTests`: **100/100.**

This makes B-3, B-6 and B-7 independently confirmed, not just self-consistent — doc 12's M2 gate is
met.

**`.pdata`/`RUNTIME_FUNCTION`, now explained rather than merely observed.** An earlier pass of this
work used "does the resolved VA equal some `RUNTIME_FUNCTION.BeginAddress`" as a project-owned
substitute oracle, before the Redux cross-check existed. Only 82,757 / 119,263 (69.4%) resolved VAs
matched directly; the remaining 36,506 method references collapsed to 11,303 distinct shared
addresses (avg 3.2 methods/address, one address alone shared by 4,874 methods). Now that every one
of those addresses is independently confirmed *correct* (the Redux cross-check above), this gap is a
property of the **binary**, not of this project's resolution:

- **Leaf functions need no unwind data.** The x64 ABI exempts a function that allocates no stack
  frame and calls nothing from needing a `RUNTIME_FUNCTION` entry at all. IL2CPP's shared/generic
  dispatch trampolines are exactly this shape — trivial, leaf, and (by construction) reused by many
  `MethodDef` entries at once.
- **Identical-code folding shares bodies.** Multiple generic instantiations (or interface/virtual
  dispatch thunks) that compile to byte-identical machine code are folded by the linker into one
  physical function, referenced by many method pointers; only one `RUNTIME_FUNCTION` entry (if any)
  exists for the shared body regardless of how many `MethodDef`s point at it.

Kept in the test suite as a reported diagnostic only (not an assertion) — see
`RealGameDiscoveryTests.RealGame_MethodVasMatchKnownGoodDump_PdataObservationOnly`.

One real deviation from doc 05 §5.2's literal text, found by testing against this exact file:
`Il2CppCodeGenModule.metadataRegistration`/`.codeRegistaration` (the "per-assembly mode only"
back-pointers doc 05 §5.2 calls "a perfect self-consistency check") are **zero on every module in
this build** — `il2cpp-class-internals.h` documents both fields as per-assembly-mode-only, and this
build isn't in that mode. Discovery falls back to confirming `Il2CppCodeGenModule.moduleName`
against real image names instead (still data-driven, no version branching) — see
`Il2Zig.Core.Binary.Discovery.DataScanStrategy`'s remarks for the full account.

### Resolved by ADR-0008

- **`Il2CppImageDefinition.typeStart` is `i16` or `u16`? Neither.** It's a compact
  `TypeDefinitionIndex` (ADR-0008), read **unsigned** at this file's per-file resolved width, with
  `0xFFFF` (at that width) decoding to `-1`, not a fixed narrow signed/unsigned integer at all —
  confirmed directly against `MetadataDeserialization.cpp`'s `DeserializeImageDefinition`, which
  reads both `typeStart` and `exportedTypeStart` with `ReadIndex<TypeDefinitionIndex>`. The same
  holds for `Il2CppTypeDefinition.genericContainerIndex` and `Il2CppMethodDefinition.declaringType`/
  `.genericContainerIndex` — every field this file's M1 pass had pinned with a fixed `:i16`/`:u16`
  schema override turned out to be this same pattern, not a coincidence of four separately-narrow
  fields.
- **This file's actual resolved widths** (ADR-0008's `[compact_indices]`, confirmed by
  `RealGameTests.Read_RealEthyrialMetadata_CountsMatchVerifiedGamesDoc`): `TypeIndex` = 4 bytes
  (from `Il2CppMetadataRegistration.typesCount` = 72,983 on the binary side — confirmed directly by
  `RealGameDiscoveryTests`' stage-3 check), `TypeDefinitionIndex` = 2 bytes (from
  `typeDefinitions.count` = 20,999), `GenericContainerIndex` = 2 bytes (from
  `genericContainers.count`), `ParameterIndex` = 4 bytes (from `parameters.count` = 142,611).
  Independently confirmed by Il2CppInspectorRedux 2026.2, which reports this exact file as
  `39.0-TypeDefinitionSize2_GenericContainerSize2_TypeSize4_ParameterSize4` — an exact match with
  every width M1 originally measured by hand, now derived from the rule instead of pinned per game.

### M1: independent cross-check of the metadata

**Done — 2026-09-24.** Tool: **Il2CppInspectorRedux 2026.2** (commit `335c379`), loading this
`global-metadata.dat` through its own `Metadata` reader, with no input from il2zig. Both tools
dumped every row of the six tables `MetadataReader` binds to TSV. Strings were decoded, every
field was printed, and -1 sentinels were normalised. The two dumps were then diffed:

| Table | Rows | Differences |
|---|---|---|
| typeDefinitions | 20,999 | 0 |
| methods | 135,617 | 0 |
| fields | 90,220 | 0 |
| parameters | 142,611 | 0 |
| images | 162 | 0 |
| assemblies | 162 | 0 |

Every field compared is listed in the column header of
`tests/Il2Zig.Tests.Unit/RealGame/ethyrial-metadata-rows.tsv`. That covers all 26 typeDefinition
fields including `bitfield` and `token`, all 12 methodDefinition fields, and the whole nested
`Il2CppAssemblyNameDefinition` down to version and public-key token. The fixture keeps 140 sampled
Redux rows, and `RealGameTests.Read_RealEthyrialMetadata_RowsMatchIl2CppInspectorReduxDump`
asserts them. Redux also reports the same counts for the tables `MetadataReader` doesn't bind yet:
properties 25,945, events 505, vtableMethods 227,334, interfaceOffsets 20,719, nestedTypes 7,403,
interfaces 7,232, and genericContainers 4,402.

This meets doc 12's M1 gate. It also settles the old "placed by position only" caveat on
`Il2CppAssemblyNameDefinition`'s version and hash fields: Redux derives them from Unity's source,
and the two agree on every assembly.

### M3: the symbol model (slice A2)

**2026-09-24.** `SymbolModelBuilder.Build` over this file's `ResolvedImage`, then track B's
`NamingPass`, `FilterPass` and `symbols.json` over the result — see
`Il2Zig.Tests.Unit.Model.Build.RealGameSymbolModelBuilderTests`. Times are a Debug build on the
development machine.

| Item | Value |
|---|---|
| Build time | ~2.4 s at A2 (`SymbolModelBuilder.Build` alone; metadata read and discovery excluded); ~2.9 s since A3 added constants (~40 ms) and field layout (~0.25 s) |
| Images / types / methods / fields / parameters | 162 / 20,999 / 135,617 / 90,220 / 142,611 — every metadata row, per type, checked by token and name |
| Distinct ids | images 162, types 20,999, methods 135,617, fields 90,220 — all distinct; 0 stable-id collisions (IL2201), 0 declaration-order disambiguations (IL2203) |
| Opaque `TypeRef`s | 0 |
| Type kinds | Class 12,957 · Struct 3,965 · Enum 2,304 · Interface 941 · Delegate 832 |
| Method kinds | Ordinary 81,477 · Getter 25,177 · Constructor 15,086 · Setter 9,297 · StaticConstructor 2,384 · Operator 1,186 · EventAccessor 1,010 |
| Methods with an `Rva` | 119,263 (the same set M2 resolved); `MethodSymbol.Rva` matches Il2CppInspectorRedux on all 100 rows of `ethyrial-method-rvas.tsv` |
| `RequiresRealMethodInfo` | 12,275 / 135,617 (generic method or generic declaring type; the `unresolvedVirtualCallPointers` criterion is not implemented yet). The earlier count of 46,180 also flagged methods that share an RVA; M4 dropped that rule because all 4,340 shared groups are linker-folded non-generic code (doc 06 §5) |
| `NamingPass` | ~0.9 s; 826 renames: 692 image-prefix, 134 `_`/`_N` suffix (0.054% of 246,836 symbols, under IL2241's 0.1%) |
| `FilterPass` Full / LayoutOnly | `game` 7,343 / 768 · `minimal` 6,306 / 190 · `all` 20,999 / 0 |
| `symbols.json` | ~196 MiB; write + read ~6 s; lossless round trip (deep-equal) |

Three things this pass found in the builder, all fixed before these numbers were taken:

- **Six methods were missing.** They were not dropped by the metadata walk; each was replaced by
  a duplicate of a same-named generic overload. `void Foo()` and `void Foo<T>()` had the same
  stable-id input, and the builder keyed symbols by that input. Example:
  `BaseVerticalCollectionView.CreateVirtualizationController()` / `<T>()`. The id input now includes
  generic arity, and the builder no longer keys anything by input (doc 06 §7).
- **Every enum was a class.** An enum's `typeDefinition.parentIndex` names its underlying type,
  not `System.Enum` (libil2cpp's `GlobalMetadata.cpp`). Kind now comes from the bitfield's
  value-type/enum bits (doc 06 §2).
- **`Rva` was a truncated VA.** It is now `VA - 0x180000000`.

The 134 suffix renames are all member scope. 105 are methods. 69 of those are
`op_Explicit`/`op_Implicit` overloads that differ only by return type, which doc 06 §3.3's
parameter-only suffix cannot separate, so they fall through to `_2`, `_3`. 29 are fields, mostly
named after a reserved member (`token`, `klass`, `M`, `Fields`, `fields`, `Self`).

> **Superseded (M3, same day):** `op_Implicit`/`op_Explicit` suffixes now also encode the return
> type (`op_Implicit__Single_to_Int32`, doc 06 §3.3). Suffix renames fell from 134 to 65 and no
> method gets a `_N` suffix any more.

### M3: field layout and constant values (I-3, default-value decoder)

**2026-09-24, A3.** Computed inside `SymbolModelBuilder.Build`, so every number below is read off the
built model (`FieldSymbol.Offset`/`Storage`/`ConstantValue`, `ParamSymbol.DefaultValue`,
`TypeSymbol.Layout`/`InstanceSize`): `Il2Zig.Tests.Unit.Model.Layout.RealGameLayoutTests` and
`Il2Zig.Tests.Unit.RealGameDefaultValueTests`. The build reports no `Degraded` diagnostic on this game.

| Item | Value |
|---|---|
| Layout time | ~0.25 s for all 20,999 types (Debug), inside the ~2.9 s build |
| `LayoutStatus` | Exact 18,819 · Approximate 2,148 · Unknown 32 (own-fields verdict, M3 coordinator decision) |
| Guards that fire | only the overlap guard (IL2222, a Warning): 32 explicit-layout unions (`UnityEngine.Color32`, `System.Variant`, `Decimal+DecCalc+Buf12`, …); no offset below the header, past `instance_size`, inside a base type, or missing |
| Storage | 34 thread-static fields (raw `0x80000000`–`0x80000018`, four `0xFFFFFFFF` on generic definitions), 19,637 literals |
| Redux cross-check | all 90,220 field offsets agree (one-off full run); 508 fields of 88 types committed as `ethyrial-field-layout.tsv`, and all 20,999 instance sizes as `ethyrial-instance-sizes.tsv`, both asserted against the model |
| `fieldDefaultValues` | 20,071 rows: 19,637 literal constants + 434 field-RVA initialiser rows; 0 failures. Every literal has exactly one row; `HasDefault` is set on exactly the literals |
| `parameterDefaultValues` | 3,921 rows, 0 failures (926 are `dataIndex` -1: `null`, or `= default` for a value type) |
| Redux cross-check | 23,558 decoded values agree except 7 `I4` values encoded `0xFF` (`INT32_MIN`, e.g. `RegistryHive.ClassesRoot`), where Redux's `ReadCompressedInt32` returns `int.MaxValue` and libil2cpp returns `INT32_MIN`; 275 rows committed as `ethyrial-default-values.tsv` |
| `symbols.json` | the fully populated model round-trips deep-equal, floats bit for bit; it includes NaN, ±∞, `ulong.MaxValue`, `int.MinValue`, non-ASCII strings and the 34 thread statics. NaN/±∞ are written as the named literals `"NaN"`/`"Infinity"`/`"-Infinity"` (plain JSON numbers cannot hold them) |

### M3 gate: 21-type spot check

**Met 2026-09-25.** Doc 12's gate names dnSpy, but dnSpy cannot open an IL2CPP game directly: it
would read Il2CppDumper's dummy DLLs, i.e. a third tool's opinion. The reference used instead is
the same independent tool as M1/M2: **Il2CppInspectorRedux 2026.2**'s C# dump (`-c types.cs -e
none`) of this game, which prints every type with its `TypeDefIndex`, field offsets, constants
and method code ranges.

`il2zig symbols --game <Ethyrial> --preset all -o ethyrial-all.json` (Release): exit 0, 7.1 s,
198.9 MB, 0 Degraded. Then `spikes/m3-gate/spotcheck.py ethyrial-all.json types.cs <indices>`
compared 21 hand-picked types. It checks each type's kind and name; for every field, its name,
storage (instance/static/thread-static/literal), offset under Redux's reference point (class
instance +16, struct instance +0, static raw, thread-static mask bit) and constant value; the
whole set of method code addresses, including property and event accessors; and every ordinary
method name.

| Covers | Types (`TypeDefIndex`) |
|---|---|
| Game classes | `Item_Data` (6), `Item_Category_Data` (10), `EffectSettings` (80, events), `BeautifyEffect.Beautify` (2636, 256 fields / 445 methods) |
| Nested / compiler-generated | `Item_Category_Data+<GetItemByLookUp>d__6` (7, struct), `MECExtensionMethods2+<CancelWith>d__6`1` (244, generic) |
| Enum | `RPGLibrary.Rarities` (11503) |
| Structs | `UnityEngine.Vector3` (8780, float consts + statics), `System.Guid` (3030) |
| Explicit layout (Unknown) | `UnityEngine.Color32` (8771), `System.Decimal` (3287) |
| Open generics | `List`1` (4411), `Dictionary`2+Entry` (4386), `Nullable`1` (3074) |
| Engine / BCL classes | `UnityEngine.Transform` (8957), `UnityEngine.GameObject` (8881), `System.String` (2935), `System.Math` (3061) |
| Thread static | `System.Random` (3087, `t_threadRandom`) |
| Delegate, interface | `System.Action` (2946), `System.IDisposable` (3038) |

**Result: 21 types, 382 fields, 1,097 method code addresses, 0 mismatches.** A negative control
(one field offset in `Item_Data` changed by 4 in a copy of the JSON) was reported as a mismatch,
so the checks are live. Redux prints no offsets for open generic types, no members for delegates,
and no `value__` for enums; those are the only things not compared.

### Not yet established

- `Il2CppTypeDefinition.bitfield`: bits 0 (value type) and 1 (enum) are decoded (M3, see above,
  per libil2cpp's `kBitIsValueType`/`kBitIsEnum`). The rest are not. The raw value is confirmed.
  The 2,304 enum / 3,965 struct split has not been cross-checked against a second tool.

> M1 already found one derivation that was self-consistent and wrong: the fixture forge and its
> verifier agreed with each other about where `typeStart` lived, for as long as the only thing
> either was checked against was the other. See the correction note on
> `Il2CppImageDefinitionRecord`. That is exactly the class of error an independent cross-check
> catches and self-consistency alone cannot — which is why the Redux cross-checks above matter
> more than "the numbers looked right."
