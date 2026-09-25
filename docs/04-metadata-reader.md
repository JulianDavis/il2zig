# 04 — Metadata Reader & the Version Schema

**Owns:** `Il2Zig.Core/Schema/`, `Il2Zig.Core/Metadata/`
**Produces:** `MetadataFile` (doc 03 §3.1)
**Depends on:** nothing but the input bytes

This is the component that decides whether the project lives up to its central promise — that
supporting a new Unity release is a data change, not a code change.

---

## 1. The problem with the obvious approach

The obvious approach — the one both Il2CppDumper and Il2CppInspector take — is one C# class per
metadata struct, with `[Version(Min=, Max=)]` attributes on fields, and a reflection-driven reader
that skips fields outside the current version's range.

It works. It is also why both tools need a **code change and a release** for every new Unity
version, and why the knowledge of "what changed in v39" lives in a diff rather than in a document.

Two additional problems that are specific to *now*:

1. **The version numbers stopped being ordinal.** Unity 6 uses 35, 38, 39, 104, 105, 106, 106.1,
   107, 108, 110. `Min`/`Max` ranges over these are a minefield: a range of `Min=27` intended to
   mean "modern" accidentally includes 104 (correct) — but a range `Max=31` intended to mean
   "before Unity 6" excludes 35 (correct) *and* is silently wrong the moment someone writes
   `Max=39` meaning "up to and including the 30s".
2. **Minor versions aren't in the file.** `24.1` through `24.5` all write `24` into the header.
   Inference is unavoidable, and it must be principled rather than a pile of `if`s.

## 2. The version schema

A schema is a TOML file describing the on-disk layout of every structure for exactly one metadata
version. `schemas/v29.1.toml`, `schemas/v106.1.toml`, and so on.

### 2.1 Format

```toml
# schemas/v31.toml
[meta]
version        = "31"
unity          = ["2022.3.33", "2023.1", "2023.2"]
derived_from   = "unity-header"      # unity-header | il2cppdumper | manual | inferred
source_note    = "Unity 2022.3.33f1 Editor/Data/il2cpp/libil2cpp/vm/GlobalMetadataFileInternals.h"
verified_by    = ["fixture:v31-synthetic", "game:sample-2022.3.33"]

# Feature predicates — the ONLY thing downstream code may branch on.
[features]
code_gen_modules            = true    # ≥24.2 : per-assembly, token-keyed method pointers
metadata_usages             = false   # 19..24.5 only
attribute_data_blob         = true    # ≥29    : attributeData/attributeDataRange
attribute_index_table       = false   # 21..27.2
windows_runtime_strings     = true    # ≥27
generic_adjustor_thunks     = true    # 24.5, ≥27.1
split_unresolved_calls      = true    # ≥29.1
return_parameter_token      = true    # ≥31
type_bits_layout            = "v27_2" # v16 | v27_2  — Il2CppType bitfield packing
exported_type_definitions   = true    # ≥24

# ---------------------------------------------------------------------------
# The file header: an ordered list of entries. Order IS the layout, and omitting
# an entry means that version doesn't have it.
#
# `entry` declares the shape of one entry -- see ADR-0007. v31 uses the historical
# 8-byte (offset:i32, size:i32) pair; v39+ uses Unity's 12-byte Il2CppSectionMetadata
# (offset:i32, size:i32, count:i32). This is NOT inferred from the version number.
# ---------------------------------------------------------------------------
[header]
entry  = "offset_size"               # offset_size | offset_size_count  (ADR-0007)
fields = [
  "sanity:u32", "version:i32",
  "stringLiteral", "stringLiteralData", "string",
  "events", "properties", "methods",
  "parameterDefaultValues", "fieldDefaultValues", "fieldAndParameterDefaultValueData",
  "fieldMarshaledSizes", "parameters", "fields",
  "genericParameters", "genericParameterConstraints", "genericContainers",
  "nestedTypes", "interfaces", "vtableMethods", "interfaceOffsets",
  "typeDefinitions", "images", "assemblies",
  "fieldRefs", "referencedAssemblies",
  "attributeData", "attributeDataRange",
  "unresolvedVirtualCallParameterTypes", "unresolvedVirtualCallParameterRanges",
  "windowsRuntimeTypeNames", "windowsRuntimeStrings",
  "exportedTypeDefinitions",
]

# ---------------------------------------------------------------------------
# Raw byte blobs the reader consumes: role = the [header] section holding it.
# ---------------------------------------------------------------------------
[blobs]
strings = "string"                   # the identifier string blob (§3.1); v39 calls it "strings"

# ---------------------------------------------------------------------------
# Structures. Field order is layout order. Types are explicit.
# ---------------------------------------------------------------------------
[struct.Il2CppTypeDefinition]
table  = "typeDefinitions"           # the [header] section holding its records
fields = [
  { name = "nameIndex",            type = "StringIndex" },
  { name = "namespaceIndex",       type = "StringIndex" },
  { name = "byvalTypeIndex",       type = "TypeIndex"   },
  { name = "declaringTypeIndex",   type = "TypeIndex"   },
  { name = "parentIndex",          type = "TypeIndex"   },
  { name = "elementTypeIndex",     type = "TypeIndex"   },
  { name = "genericContainerIndex",type = "GenericContainerIndex" },
  { name = "flags",                type = "u32"         },
  { name = "fieldStart",           type = "FieldIndex"  },
  { name = "methodStart",          type = "MethodIndex" },
  { name = "eventStart",           type = "EventIndex"  },
  { name = "propertyStart",        type = "PropertyIndex" },
  { name = "nestedTypesStart",     type = "NestedTypeIndex" },
  { name = "interfacesStart",      type = "InterfacesIndex" },
  { name = "vtableStart",          type = "VTableIndex" },
  { name = "interfaceOffsetsStart",type = "InterfaceOffsetsIndex" },
  { name = "method_count",         type = "u16" },
  { name = "property_count",       type = "u16" },
  { name = "field_count",          type = "u16" },
  { name = "event_count",          type = "u16" },
  { name = "nested_type_count",    type = "u16" },
  { name = "vtable_count",         type = "u16" },
  { name = "interfaces_count",     type = "u16" },
  { name = "interface_offsets_count", type = "u16" },
  { name = "bitfield",             type = "u32" },
  { name = "token",                type = "u32" },
]

[struct.Il2CppMethodDefinition]
table  = "methods"                   # not "methodDefinitions" -- no naming rule
fields = [
  { name = "nameIndex",             type = "StringIndex" },
  { name = "declaringType",         type = "TypeDefinitionIndex" },
  { name = "returnType",            type = "TypeIndex" },
  { name = "returnParameterToken",  type = "u32" },     # v31+ only; absent from v29.1's file
  { name = "parameterStart",        type = "ParameterIndex" },
  { name = "genericContainerIndex", type = "GenericContainerIndex" },
  { name = "token",                 type = "u32" },
  { name = "flags",                 type = "u16" },
  { name = "iflags",                type = "u16" },
  { name = "slot",                  type = "u16" },
  { name = "parameterCount",        type = "u16" },
]

# ... Il2CppFieldDefinition, Il2CppImageDefinition, Il2CppAssemblyDefinition,
#     Il2CppCodeRegistration, Il2CppMetadataRegistration, Il2CppCodeGenModule, ...
```

A `[struct.*]` block may also carry `layout = "native"`:

```toml
[struct.Il2CppCodeRegistration]
layout = "native"
fields = [
  { name = "reversePInvokeWrapperCount", type = "u32" },
  { name = "reversePInvokeWrappers",     type = "ptr" },
  # ...
]
```

Omitting `layout` (every metadata-side struct) means the historical **packed** behaviour: each
field's offset is the running sum of the widths of the fields before it, no padding, exactly as
Unity's own metadata serializer writes them — several v39 structs land fields at offsets that are
not multiples of 4 (§4). `layout = "native"` instead means **MSVC x64 natural alignment**: each
field is aligned to its own width, and the struct's total size is rounded up to its widest
member's alignment — the real ABI a binary-side struct (§4) has, because it is a C struct MSVC
actually compiled into `GameAssembly.dll`, not something Unity's metadata writer serialized. No
schema ever writes an explicit padding field for `native` layout; the gaps are computed by
`StructReader.Bind`, the same way a C compiler computes them. An unrecognised `layout` value is
`IL2008`.

A metadata-side struct that is read from a header section says which one with `table`. The
pairing is schema data because there is no rule to derive it from: `Il2CppMethodDefinition` lives
in `methods`, `Il2CppInterfaceOffsetPair` in `interfaceOffsets`. Section names also change between
versions (v31's `string` and `stringLiteral` are v39's `strings` and `stringLiterals`). The reader
knows the struct names it binds and looks their tables up in the schema, so a renamed section is a
schema edit ([non-negotiable #3](README.md#non-negotiables)). The loader rejects each of these with
`IL2008` and the `table` key's `file:line:column`:

- a `table` that is not a `[header].fields` section;
- two structs that claim the same section;
- a `table` on a `layout = "native"` struct (binary-side structs are found by registration
  discovery, [doc 05](05-binary-analysis.md), not read from the header);
- a struct whose `table` disagrees with an ADR-0008 `infer_from` entry naming the same struct.

A struct the reader needs but whose block has no `table` is `IL2008` at read time.

A section that holds a raw blob rather than records has no struct, so `table` cannot name it. The
`[blobs]` table names it instead: each key is a blob role the reader knows, and each value is the
header section holding that blob. The only role today is `strings`, the identifier string blob of
§3.1 (`"string"` in v31, `"strings"` in v39). The loader rejects each of these with `IL2008` and the
key's `file:line:column`:

- a key that is not a known role;
- a value that is not a string naming a `[header].fields` section;
- a section that a `[struct.*].table` already claims (a section holds records or a blob, not both).

A schema with no `[blobs].strings` is `IL2008` at read time.

### 2.2 Why "no ranges"

Note that **a schema file contains no version predicates at all.** There is no `Min=`/`Max=`
anywhere. Each file is a complete, literal description of one version. Consequences:

- **You cannot write a range bug.** There are no ranges.
- **Diffing two versions is `diff schemas/v29.1.toml schemas/v31.toml`** — a readable, reviewable
  artifact that documents the change forever.
- **Adding v111 is `cp v110.toml v111.toml` + edit + test.** A first-week junior can do it.
- The cost is duplication across ~20 files. That is the correct trade: these files are generated
  and diffed, not hand-maintained prose. If duplication ever hurts, add `inherits = "v110"` with
  field-level overrides — but **do not do this until it hurts**, because inheritance re-introduces
  exactly the indirection we're removing.

### 2.3 Type vocabulary

| Schema type | Size | Notes |
|---|---|---|
| `u8 u16 u32 i8 i16 i32 u64 i64` | fixed | little-endian, always |
| `ptr` | 8 | binary-side structs only; x64 means this is never 4 |
| `StringIndex`, `TypeIndex`, `FieldIndex`, `MethodIndex`, … | `i32` by default | semantic aliases; the reader validates them against table bounds and against `kInvalidIndex` (`-1`) |
| `Token` | `u32` | validated as `(table<<24)|rid`, rid ≥ 1 |

Semantic aliases are not cosmetic — they drive the automatic **bounds validation** in §6, which is
where most "wrong schema" bugs get caught.

**A semantic alias's width is not always fixed at `i32`.** [ADR-0008](adr/0008-compact-index-widths.md)
lets a schema declare a `[compact_indices]` table naming which semantic kinds are sized *per file*
instead — v39's `TypeIndex`, `TypeDefinitionIndex`, `GenericContainerIndex` and `ParameterIndex`,
resolved from the file's own table counts (or, for `TypeIndex`, from a struct whose stride implies
it) before any struct binds. A field of a compact kind is always read **unsigned**, with the
all-ones value for its resolved width decoding to `-1` — see the ADR for the full mechanism and why
it replaced an earlier, version-pinned `":<width>"` schema override. A schema that never declares
`[compact_indices]` (everything before v38) is unaffected: every semantic alias stays a fixed `i32`,
exactly as this section originally specified.

## 3. Reader implementation

```csharp
sealed class MetadataReader {
    public static Result<MetadataFile> Read(ReadOnlyMemory<byte> bytes, SchemaSet schemas, ReadOptions opts);
}
```

Algorithm:

1. **Sniff** — check `sanity == 0xFAB11BAF`. If not, run the preprocessor plugin chain
   (doc 03 §5.2); if still not, emit `IL2001 metadata sanity check failed` with a hexdump of the
   first 32 bytes and a hint about encrypted metadata. Stop.
2. **Read `version`** at `0x04`.
3. **Candidate schemas** — every schema whose major version matches, ordered by minor ascending.
   Usually 1; for `24` it's 6 (24.0 … 24.5).
4. **Select** — §5.
5. **Bind** — build a `StructReader` per struct from the schema: a compiled array of
   `(fieldName, kind, offset)` plus a total size. Do this once; do not interpret TOML per record.
   *Use a source generator or a cached `ILGenerator`/expression-tree emit so the hot loop is a
   straight `MemoryMarshal.Read`, not a dictionary lookup per field.*
6. **Read tables** — for each header entry, slice `bytes[offset .. offset+size]` and divide by the
   struct size to get the count. **Assert `size % structSize == 0`** — this is the single highest-
   value sanity check in the entire reader, because it catches a wrong schema immediately and
   unambiguously. Emit `IL2010 table 'methods' size 8123456 is not a multiple of struct size 40
   (schema v29.1) — wrong metadata version?`
7. **Validate** — §6.
8. **Return** `MetadataFile`.

### 3.1 The string blob

`GetString(int index)` reads a NUL-terminated UTF-8 string starting at `stringBlob[index]`.

Performance rules (this is called ~10⁷ times):

- Keep the blob as a single `ReadOnlyMemory<byte>`. Never copy it.
- Cache `int -> string` in a `Dictionary<int,string>` with capacity pre-sized to
  `typeCount*2 + methodCount + fieldCount + paramCount`.
- Strings are *not* deduplicated by content in the file, but the same index is referenced many
  times — hence caching by index, not by content.
- Invalid UTF-8 happens (obfuscators). Decode with a replacement-char fallback and emit
  `IL2020 non-UTF8 identifier at string index N` once per 100 occurrences, not once each.

### 3.2 Tables bound since M1 (M3 slice A1)

M1 bound the six core tables (`typeDefinitions`, `methods`, `fields`, `parameters`, `images`,
`assemblies`). M3 slice A1 added the rest of the tables the symbol model needs:
`properties`/`events` (§ "the two tables look alike but are not" in
`schemas/v39.toml`'s remarks — one is fixed-width, the other ADR-0008-compact, and a property's
`get`/`set` and an event's `add`/`remove`/`raise` are indices **relative to the declaring type's own
`methodStart`**, not absolute `methods` indices — this cost a real bug once, see
`src/Il2Zig.Core/Metadata/MetadataReader.cs`'s `ValidateNewTables` remarks), `nestedTypes`/
`interfaces` (raw index arrays — see §4.1's wrapper-struct convention note above),
`genericContainers`/`genericParameters`, and `fieldDefaultValues`/`parameterDefaultValues` plus the
raw `fieldAndParameterDefaultValueData` blob (rows and bytes only — decoding a `dataIndex` into a
typed constant is a separate track).

## 4. Structures on the binary side

`Il2CppCodeRegistration`, `Il2CppMetadataRegistration`, `Il2CppCodeGenModule`, `Il2CppType`,
`Il2CppGenericInst`, `Il2CppMethodSpec`, `Il2CppGenericMethodFunctionsDefinitions`,
`Il2CppTokenAdjustorThunkPair`, `Il2CppTypeDefinitionSizes` live in the **same schema file** under
`[struct.*]`, because they version in lock-step with the metadata and because discovery (doc 05)
needs their sizes.

They use `ptr` fields, sized from the binary's architecture, not from the schema, and declare
`layout = "native"` (§2.1) — MSVC x64 natural alignment, computed, never hand-padded.

### 4.1 `Il2CppType` — the one special case

```c
struct Il2CppType {
    union { void* dummy; TypeDefinitionIndex klassIndex; Il2CppMetadataTypeHandle typeHandle;
            Il2CppGenericClass* generic_class; Il2CppArrayType* array; ... } data;
    unsigned int attrs     : 16;
    Il2CppTypeEnum type    : 8;
    unsigned int num_mods  : 5;   // ← moves at 27.2
    unsigned int byref     : 1;   // ← moves at 27.2
    unsigned int pinned    : 1;   // ← moves at 27.2
    unsigned int valuetype : 1;   // present only in some layouts
};
```

The bitfield packing changed at **27.2**. Represent this in the schema as
`type_bits_layout = "v16" | "v27_2"` and implement exactly two decoders. Do not try to express
bitfields in the generic schema DSL — it is one special case and a dedicated decoder is clearer
and faster than a general bit-slicing mini-language.

`Il2CppTypeEnum` values (`IL2CPP_TYPE_VOID = 1`, `_BOOLEAN = 2`, … `_OBJECT = 0x1c`,
`_SZARRAY = 0x1d`, `_VAR = 0x13`, `_MVAR = 0x1e`, `_GENERICINST = 0x15`, …) are the ECMA-335
`ELEMENT_TYPE_*` values and are **stable across every version**. Hard-code them in one enum; they
do not belong in the schema.

**M-7 implemented this** (`Il2Zig.Core.Resolve.Il2CppTypeDecoder`, M3 slice A2.0): decodes every
`metadataRegistration.types[]` entry into a `DecodedIl2CppType` (kind, byref/pinned/valuetype,
attrs, and a resolved union payload — klass index, pointee VA, array shape, generic instantiation,
or generic parameter index). One finding worth recording here because it isn't obvious from the
header alone: the ~18 primitive-shorthand tags (`STRING`, `I4`, `OBJECT`, `VOID`, ...) carry a real,
correct `TypeDefinitionIndex` in `data.__klassIndex` too, even though `vm/Class.cpp`'s
`FromIl2CppTypeEnum` resolves them via well-known globals (`il2cpp_defaults.string_class` etc.)
without ever reading it back. Confirmed exhaustively against Ethyrial (every primitive-tagged
`types[]` entry's klassIndex resolves to the correct ECMA type, not a sample) — this project's
symbol model needs `System.String`'s real `TypeDefinitionIndex` the way the runtime's fast path
doesn't, so the decoder exposes it for these tags too, not just `CLASS`/`VALUETYPE`.

**Convention for a raw index array that isn't a real Unity struct** (`nestedTypes`, `interfaces`):
give it a synthetic one-field `[struct.*]` block (e.g. `[struct.Il2CppNestedTypeIndex]` with a
single `value` field) purely so `StructReader` has something to bind — the field name is this
schema's own invention, not a name Unity uses anywhere. State the struct's true on-disk width
(fixed vs. ADR-0008 compact) in its remarks, since the two raw arrays this project has bound so far
disagree with each other on exactly that point (`schemas/v39.toml`'s `[struct.Il2CppNestedTypeIndex]`/
`[struct.Il2CppInterfaceIndex]` remarks have the full derivation).

## 5. Minor version inference

The file says `24`. We need to know whether it's `24.0` … `24.5`. Same for `27`/`27.1`/`27.2`,
`29`/`29.1`, `106`/`106.1`.

**Algorithm — structural scoring.** For each candidate schema, in ascending minor order:

1. Compute the struct sizes implied by the schema.
2. For each table in the header, check `size % structSize == 0`. Any failure → score = −∞,
   candidate rejected outright.
3. Score the survivors:
   - `+10` per table whose implied count is within 1% of a count cross-checked from another
     table (e.g. `sum(typeDef.method_count) == methods.Count`). These cross-checks are the real
     discriminators. List them in §6.
   - `+5` if `typeDefinitions[0]` decodes to a plausible type (`<Module>` in most builds).
   - `+5` if every `StringIndex` sampled from 1000 random records lands on a byte whose
     predecessor is `0` or which is index 0.
   - `−20` per sampled index that is out of bounds and not `-1`.
4. Pick the highest score. If the top two are within 10 points, emit
   `IL2011 ambiguous minor version: v24.3 (score 180) vs v24.4 (score 175)` and require
   `--force-version` to proceed. **Ambiguity must never be resolved silently.**

**Binary-assisted disambiguation.** Some minors are only distinguishable from the *binary* side
(24.5's `genericAdjustorThunks`, 29.1's split unresolved-call pointers). So the reader exposes:

```csharp
MetadataFile.RefineVersion(IBinaryImage binary, RegistrationCandidates candidates)
```

called by stage 3 once the registration structs are located, which re-scores using
`CodeRegistration` field counts. If refinement changes the selected minor, tables are re-read.
This is the one permitted backward edge in the pipeline, and it is confined to a single explicit
method — **document it at the call site**, because it violates the "no upstream reach-back" rule
in doc 03 §1 and reviewers will (correctly) flag it otherwise.

## 6. Sanity checks (hard gates)

Run all of these after binding. Any failure is `Error`, not `Warning` — see doc 03 §4.3.

| Check | Diagnostic |
|---|---|
| `sanity == 0xFAB11BAF` | `IL2001` |
| Every header `offset + size <= fileLength` | `IL2002` |
| No two tables overlap (excluding intentionally-shared blobs) | `IL2003` |
| `size % structSize == 0` for every struct table | `IL2010` |
| `Σ typeDef.method_count == methods.Count` | `IL2012` |
| `Σ typeDef.field_count == fields.Count` | `IL2013` |
| `Σ method.parameterCount == parameters.Count` | `IL2014` |
| `Σ image.typeCount == typeDefinitions.Count` | `IL2015` |
| Every `StringIndex < stringBlob.Length` | `IL2016` |
| Every `TypeIndex < types.Count` or `== -1` | `IL2017` |
| `images.Count == assemblies.Count` (v24+) | `IL2018` |
| Every `token` has `rid >= 1` | `IL2019` |

> These cross-sum checks (`IL2012`–`IL2015`) are worth their weight in gold. A wrong schema almost
> always fails at least one of them, and they cost one pass over four arrays.

## 7. API surface extraction

Unity's `il2cpp-api-functions.h` is a list of macro invocations:

```c
DO_API(void, il2cpp_init, (const char* domain_name));
DO_API(Il2CppClass*, il2cpp_class_from_name, (const Il2CppImage* image, const char* namespaze, const char *name));
DO_API(Il2CppString*, il2cpp_string_new, (const char* str));
...
```

`il2zig schema import` parses these (a ~60-line regex-and-paren-matching job — the file is
machine-generated and extremely regular) and emits `schemas/api/<version>.toml`:

```toml
[[fn]]
name = "il2cpp_class_from_name"
ret  = "Il2CppClass*"
args = ["const Il2CppImage*", "const char*", "const char*"]
```

which the emitter turns into `lib/il2cpp/api.zig` bindings (doc 09 §2). We also **verify against
the binary's actual export table** and emit only functions that are present — games built with a
trimmed API surface exist, and binding a missing export would crash at init.

## 8. `il2zig schema import`

```
il2zig schema import --unity "C:\Program Files\Unity\Hub\Editor\6000.0.30f1" --out schemas/
il2zig schema import --headers ./libil2cpp --version 110 --out schemas/
```

Reads `GlobalMetadataFileInternals.h`, `il2cpp-class-internals.h`, `il2cpp-blob.h`,
`il2cpp-metadata.h` and `il2cpp-api-functions.h`; emits a schema TOML + an API TOML.

**Implementation note:** do not write a C parser. These headers are plain, macro-light struct
declarations. A tolerant line-oriented reader that understands `struct X {`, `type name;`,
`type name : bits;`, `#if`/`#endif` (which you can mostly ignore — take the non-`IL2CPP_TINY`
branch), and `};` handles all of them. Budget two days, not two weeks. If the header defeats the
tolerant reader, emit a partial schema plus `TODO:` markers and let a human finish it — a schema
that is 90% auto-derived is still a 10× improvement.

**Provenance:** always stamp `[meta] derived_from`, `source_note` (file + Unity version) and the
importer's own version into the output. Don't commit a schema whose `verified_by` is empty — an
unverified schema that silently produces wrong offsets is worse than no schema at all.

## 9. Work breakdown

| Task | Size | Depends on | Acceptance |
|---|---|---|---|
| M-1 Schema TOML model + loader | S | — | Round-trips a hand-written v29.1 schema; rejects malformed with line numbers |
| M-2 `StructReader` codegen | M | M-1 | Benchmark: reads 150k `Il2CppMethodDefinition` in < 50 ms |
| M-3 Header + table reading | M | M-2 | Reads a v29.1 fixture; all counts match expectations |
| M-4 String blob + cache | S | M-3 | 10⁷ `GetString` calls in < 300 ms |
| M-5 Sanity checks IL2001–IL2019 | M | M-3 | Every check has a fixture that trips it and one that passes |
| M-6 Minor version inference | M | M-5 | Correctly picks 24.0–24.5 across 6 synthetic fixtures; flags a deliberately ambiguous one |
| M-7 `Il2CppType` decoders (v16, v27_2) | S | M-2 | Unit tests over known bit patterns |
| M-8 Schema import from Unity headers | L | M-1 | Produces a schema for 3 locally installed editors that byte-for-byte matches the hand-written one |
| M-9 Write schemas v24.0 … v110 | L | M-8 | Each has ≥1 fixture and non-empty `verified_by` |
| M-10 Metadata pre-processing hook | S | M-3 | A stub XOR decrypt function, wired in, decrypts a deliberately-XORed fixture |
