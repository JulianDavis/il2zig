# Verified games

One line per game the tool has been pointed at, so a regression is recognisable as new
([doc 11 §4.1](11-testing.md#41-real-games)). Paths live in the git-ignored `samples.local.json`,
never here.

| Game | Unity | Metadata | Discovery | Result |
|---|---|---|---|---|
| Ethyrial: Echoes of Yore | 6000.3.11f1 | **39** | — | Header parsed by hand; reader not built yet |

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

### Not yet established

- Anything on the binary side. `GameAssembly.dll` has not been parsed; registration discovery,
  field-offset mode and method RVAs are all unverified.
- `Il2CppTypeDefinition.bitfield`'s individual bits are not decoded.
- Three fields of `Il2CppImageDefinition` and part of `Il2CppAssemblyDefinition` remain unknown;
  they are written as zero by the fixture forge and marked `TODO(M1)`.
- No cross-check against Il2CppDumper or Redux on this file yet. The M1/M2 done-criteria
  ([doc 12](12-roadmap.md)) both require one, and until then every count above is self-consistent
  rather than independently confirmed.
