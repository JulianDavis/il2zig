# ADR-0007 — The schema describes the header entry shape

**Status:** accepted · **Date:** 2026-09-20 · **Supersedes part of** [doc 04 §2.1](../04-metadata-reader.md#21-format)

## Context

[Doc 04 §2.1](../04-metadata-reader.md#21-format) describes the metadata file header as "an ordered
list of `(offset:i32, size_or_count:i32)` pairs", and the `[header] fields` list in a schema is
just section names in order. That was true for every version the design was written against.

It is **not** true for v39. Measured against
[Ethyrial: Echoes of Yore](../verified-games.md) (Unity 6000.3.11f1), v39 uses Unity's

```c
typedef struct Il2CppSectionMetadata {
    int32_t offset;
    int32_t size;
    int32_t count;     // <- new
} Il2CppSectionMetadata;
```

— 12 bytes per entry, carrying an explicit element count alongside the byte size.

The evidence is unambiguous. IL2CPP lays its tables out back to back, 4-byte aligned, so
`entry[n].offset` should equal `align4(entry[n-1].offset + entry[n-1].size)`. Read as 2-word
entries: **0 of 38** entries are contiguous. Read as 3-word entries: **29 of 41** are contiguous,
every `size` divides exactly by its `count`, and the header's own length (`8 + 31*12 = 380`) equals
the offset of the first table.

This is a structural property of the file, not a per-struct detail. Getting it wrong doesn't
produce slightly-wrong output — it produces a header walk where nothing lines up at all, which is
the failure mode the whole sanity-check suite exists to catch.

## Decision

**The entry shape is part of the schema, declared once per version:**

```toml
[header]
entry  = "offset_size_count"      # offset_size | offset_size_count
fields = [ "stringLiterals", "stringLiteralData", ... ]
```

`offset_size` keeps the historical 8-byte pair. `offset_size_count` is the 12-byte v39+ form. The
reader picks a header walker from this one key; nothing else in the pipeline branches on it.

`sanity` and `version` stay outside the list — they are two bare `u32`/`i32` at `0x00` and `0x04`
in every version, not sections.

## Consequences

- **`count` becomes a cross-check, not a source of truth.** Where the schema knows a struct's size,
  the reader must still compute `size / structSize` and assert it equals the file's `count`. A
  mismatch is a new hard gate (`IL2011`-adjacent; allocate a code when this lands in M1) and is an
  excellent wrong-schema detector — arguably better than `size % structSize == 0`, because it
  catches a schema whose struct size is wrong by a factor that happens to divide evenly.
- **Blob sections use `count` differently**, and the reader must not assume otherwise:
  `fieldAndParameterDefaultValueData` reports `count == size` (a byte blob), while `strings`
  reports the number of strings, not bytes. Treat `count` as authoritative only for fixed-stride
  tables.
- **Header length is derivable**, which gives a free structural check: `8 + n*entrySize` must equal
  the first section's offset. Cheap, and it pins the section count exactly. Worth a hard gate.
- The number of sections already varies per version, so `fields` was always load-bearing; this adds
  one key beside it rather than a new concept.

## Alternatives considered

**Infer the entry shape at read time** by trying both and scoring contiguity — exactly the probe
that discovered this. Rejected: it is a heuristic where a fact is available, and
[doc 04 §2.2](../04-metadata-reader.md#22-why-no-ranges) is explicit that a schema is a complete,
literal description of one version. Inference belongs in `schema import`, not in the reader. Keep
the probe as a **diagnostic** for the unknown-version path
([doc 00 S8](../00-vision-scope.md#success-criteria)), where suggesting the closest known schema is
the whole job.

**Derive it from the major version number** (`>= 35` means triples). Rejected on the same grounds
as version ranges generally — the numbering is non-contiguous and non-ordinal, and this is precisely
the class of bug [ADR-0002](0002-declarative-version-schema.md) exists to make unwritable. We do not
know without measuring whether v35 and v38 are pairs or triples.

## Follow-ups

- Doc 04 §2.1's prose and example still show the pair form. Update when M1 implements the header
  reader, so the doc and the code land together.
- The exact version at which the shape changed is **unknown**. v31 is pairs, v39 is triples; v35
  and v38 are unmeasured. Do not guess — record it in each schema as it is written (M6, M-9).
