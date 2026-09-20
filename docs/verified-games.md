# Verified games

One line per game the tool has been pointed at, so a regression is recognisable as new
([doc 11 §4.1](11-testing.md#41-real-games)). Paths live in the git-ignored `samples.local.json`,
never here.

| Game | Unity | Metadata | Discovery | Result |
|---|---|---|---|---|
| Ethyrial: Echoes of Yore | 6000.3.11f1 | **39** | — | Metadata reads clean, every table count matches; binary parses; no registration discovery yet |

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
| strings | 145,389 |
| images / assemblies | 162 / 162 |
| vtableMethods | 227,334 |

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

### Not yet established

- Registration discovery, field-offset mode and method RVAs. The binary now parses — sections,
  exports and VA↔offset mapping are verified above — but nothing has yet located
  `Il2CppCodeRegistration` or resolved a single method address.
- `Il2CppTypeDefinition.bitfield`'s individual bits are not decoded.
- Whether `Il2CppImageDefinition.typeStart` is `i16` or `u16`. It is provably 16 bits wide — a
  32-bit read at `+0x08` yields `0x0AE50000` — but this game's 20,999 types fit comfortably in
  either, so the ceiling is 32,767 or 65,535 and this file cannot say which. Nothing currently
  notices an overflow either: IL2015 sums `typeCount`, which is unaffected by a truncated
  `typeStart`. A partition check rather than a sum check would catch it on a larger game.
- `Il2CppAssemblyNameDefinition`'s version/hash fields past `nameIndex` are placed by position
  only; a synthetic assembly has no real signing key to cross-check them against.
- **No cross-check against Il2CppDumper or Il2CppInspectorRedux on this file yet.** The M1 and M2
  done-criteria ([doc 12](12-roadmap.md)) both require one, and doc 12 is explicit that reproducing
  the counts here is *necessary but not sufficient* — the second tool is the actual gate. Every
  count above remains self-consistent rather than independently confirmed, so **M1 is not formally
  complete.**

> The last point is not a formality. M1 already found one derivation that was self-consistent and
> wrong: the fixture forge and its verifier agreed with each other about where `typeStart` lived,
> for as long as the only thing either was checked against was the other. See the correction note
> on `Il2CppImageDefinitionRecord`.
