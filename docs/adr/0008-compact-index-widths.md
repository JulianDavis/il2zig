# ADR-0008 — Compact index widths are per file, and the schema says how to size them

**Status:** accepted · **Date:** 2026-09-22 · **Supersedes part of** [doc 04 §2.3](../04-metadata-reader.md#23-type-vocabulary)
and the `:<width>` suffix introduced by M1

## Context

M1 found that v39's on-disk structs are narrower than the C structs in Unity's
`GlobalMetadataFileInternals.h` (`Il2CppTypeDefinition` is 84 bytes in the header, 82 in the file),
and handled it by pinning the narrow fields in `schemas/v39.toml` with a width suffix:
`GenericContainerIndex:i16`, `TypeDefinitionIndex:u16`. Every width was measured against
[Ethyrial](../verified-games.md), and every one was correct — **for Ethyrial**.

The widths are not a property of the metadata version. Unity 6000.3.11f1 ships the code that
decides them, in `Editor/Data/il2cpp/libil2cpp/vm/`:

- `MetadataDeserialization.cpp` — one `Deserialize*` function per struct, reading every field in
  order. This is the authoritative on-disk layout, and its own comment says it is kept in sync with
  the serializer (`Unity.IL2CPP/Metadata.Dat/Serialization/*.cs`).
- `GetIndexSize(n)` in the same file: **1 byte if `n <= 255`, 2 if `n <= 65535`, else 4.**
- `ReadIndex<T>` in `MetadataDeserialization.h`: the value is read **unsigned**, and the all-ones
  value (`0xFF`, `0xFFFF`, `0xFFFFFFFF`) means `-1` (invalid).
- `GlobalMetadata.cpp` (`s_SerializedIndexSizes`) sizes exactly four index kinds, per file:

| Index kind | Width is `GetIndexSize(...)` of |
|---|---|
| `TypeIndex` | `Il2CppMetadataRegistration.typesCount` — **a count that lives in the binary** |
| `TypeDefinitionIndex` | `typeDefinitions.count` |
| `GenericContainerIndex` | `genericContainers.count` |
| `ParameterIndex` | `parameters.count` |

Every other index (`FieldIndex`, `MethodIndex`, `StringIndex`, …) stays a fixed `i32`.

So the v39 layout of `Il2CppTypeDefinition`, `Il2CppMethodDefinition`, `Il2CppImageDefinition` and
several other structs is a function of four numbers that differ from game to game. A game with
more than 65,535 type definitions, or fewer than 256 generic containers, has a different layout
from Ethyrial under the same metadata version. `schemas/v39.toml` as written would misread it,
and the size checks would catch that only if the resulting stride happened not to divide the table.

There is also a latent signedness bug in the current schema. `:i16` reads the sentinel `0xFFFF`
correctly as `-1`, but by accident: indices from 32,768 to 65,534 would read negative.

Independently confirmed: Il2CppInspectorRedux (2026.2, `Metadata.cs` and
`Next/Indexing/Il2CppMetadataIndex.cs`) implements the same rule and reports this game as
`39.0-TypeDefinitionSize2_GenericContainerSize2_TypeSize4_ParameterSize4`, which matches every
width M1 measured.

## Decision

**A schema declares which index kinds are compact and what each one is sized from.** The reader
resolves the widths once per file, before binding any struct.

```toml
# schemas/v39.toml
[compact_indices]
TypeDefinitionIndex   = { count = "typeDefinitions" }
GenericContainerIndex = { count = "genericContainers" }
ParameterIndex        = { count = "parameters" }
TypeIndex             = { infer_from = [
  { struct = "Il2CppInterfaceOffsetPair", table = "interfaceOffsets" },
  { struct = "Il2CppFieldRef",            table = "fieldRefs" },
] }
```

- **Fields name the bare semantic type** — `{ name = "typeStart", type = "TypeDefinitionIndex" }`.
  When the type is listed in `[compact_indices]` its width is resolved per file, it is read
  unsigned, and all-ones decodes to `-1`. The `:<width>` suffix is removed from these fields. It
  stays in the vocabulary only for a field that is genuinely fixed-narrow, and none is known today.
- **`count = "<table>"`** names a header section. Its element count goes through `GetIndexSize`
  exactly as Unity writes it (`<=`, not `<`: at exactly 255 or 65,535 elements the narrower width
  still applies, because the largest real index is one less than the count and all-ones stays free
  for the sentinel).
- **`TypeIndex` is sized from the binary**, which the metadata reader does not have (stage 2 reads
  the metadata alone, [doc 03](../03-architecture.md)). `infer_from` names a list of struct/table
  candidates to try in order — **each entry names both the struct and the header section that holds
  its records** (`table`), because that pairing is not derivable from the struct name alone (compare
  `Il2CppFieldRef` → `fieldRefs` against `Il2CppInterfaceOffsetPair` → `interfaceOffsets`: no shared
  rule). An earlier draft of this ADR named only the struct and left the reader to guess the table by
  a hardcoded lookup — that was underspecified, and hardcoding it violates the same
  [non-negotiable #3](../README.md#non-negotiables) the rest of this ADR exists to uphold: a new
  Unity version's new `infer_from` candidate must be a schema edit, not a code change. Because a
  candidate's table's stride is `size / count` from the header, there is exactly one width that makes
  the struct fit, and the reader solves for it. `Il2CppInterfaceOffsetPair` is `{ TypeIndex, i32 }`,
  so the width is `stride - 4`. If a candidate's table is empty, the reader tries the next candidate
  in the list. A width that is not 1, 2 or 4 — or a list with no non-empty table at all — is
  `IL2010`.
- **Stage 3 confirms the inferred width.** Once the registration structs are found,
  `GetIndexSize(metadataRegistration.typesCount)` must equal the inferred `TypeIndex` width. A
  mismatch is a hard error (allocate an `IL21xx` code). It is a check, not a re-read. It is not the
  [doc 04 §5](../04-metadata-reader.md#5-minor-version-inference) backward edge, and must not
  become one.
- **Struct sizes become per file.** `StructReader` binds after the widths are known, still once per
  read and never per record. `IL2010` (`size % structSize`) and the ADR-0007 count cross-check use
  the per-file size, which makes them the check that catches a wrong width.
- **Schemas without `[compact_indices]`** (everything before v38) behave exactly as today: every
  field is its declared fixed width. Nothing branches on the version number.

## Consequences

- **The open `typeStart` question is closed:** it is a `TypeDefinitionIndex`, read unsigned, with
  `0xFFFF` meaning `-1`. The same holds for `exportedTypeStart`, `Il2CppMethodDefinition.declaringType`
  and both `genericContainerIndex` fields.
- **`MetadataDeserialization.cpp` is the source of truth for on-disk layout**, ahead of both
  `GlobalMetadataFileInternals.h` (which describes the in-memory structs) and measurement against
  a real file (which can only confirm the widths one game happens to use). Real-file measurement
  becomes the cross-check it should have been. `il2zig schema import` (M-8) must read this file,
  not just the header.
- **The fixture forge must be able to write each compact kind at each width,** and there must be
  at least one fixture per width (1, 2, 4) for the kinds a fixture can control
  (`TypeDefinitionIndex`, `GenericContainerIndex`, `ParameterIndex`), including the all-ones
  sentinel and the exact 255/256 and 65,535/65,536 boundaries. `TypeIndex` needs forge support for
  choosing `typesCount`, so that the stage-3 confirmation has both a passing and a failing fixture.
- **Other v38+ structs gain compact fields** that the current schema does not describe at all,
  because M1 did not read them: `Il2CppEventDefinition`, `Il2CppFieldDefaultValue`,
  `Il2CppParameterDefaultValue`, `Il2CppFieldMarshaledSize`, `Il2CppInterfaceOffsetPair`,
  `Il2CppFieldRef`, `Il2CppGenericParameter` and `Il2CppWindowsRuntimeTypeNamePair`. Add each when
  the pipeline first reads it, taking the field list from `MetadataDeserialization.cpp`.
  `Il2CppInterfaceOffsetPair` is needed immediately, because `infer_from` depends on it.

## Alternatives considered

**One schema file per width combination** (`v39-td2-gc2-t4-p4.toml`, …). There would be up to
3⁴ = 81 files per version, all identical except for widths, chosen by probing. Rejected: it turns a
rule Unity states in twenty lines into combinatorial data, and choosing between the files is
exactly the inference the schema exists to remove.

**Infer each width from table strides by brute force**, the way M1 measured them. Rejected as the
mechanism, because the rule is known and deterministic. Kept as the check: `IL2010` fails loudly
when a declared rule and the file disagree.

**Hard-code the four kinds and `GetIndexSize` in the reader.** This is tempting because it is
twenty lines. Rejected under [non-negotiable 3](../README.md#non-negotiables): which kinds are
compact already differs between versions. Il2CppInspectorRedux adds `EventIndex`,
`InterfacesIndex`, `NestedTypeIndex`, `PropertyIndex`, `MethodIndex`, `FieldIndex` and more for
later versions. That list must be schema data, or every new Unity release becomes a code change.
The sizing rule (`GetIndexSize` and the sentinel) stays in code, because it has not changed since
it was introduced. If it ever does, that becomes a schema key too.
