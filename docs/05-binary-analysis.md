# 05 — Binary Analysis

**Owns:** `Il2Zig.Core/Ingest/`, `Il2Zig.Core/Binary/`, `Il2Zig.Core/Resolve/`
**Produces:** `PeImage` (stage 2), `ResolvedImage` (stage 3)
**Scope:** **Windows x86-64 PE only.** See [ADR-0005](adr/0005-windows-x64-only.md).

---

## 1. What this means in practice

Because the target is fixed, a lot of the complexity that dominates other IL2CPP tools simply
doesn't exist here:

| Thing other tools must handle | Us |
|---|---|
| ELF, Mach-O, fat binaries, NSO, WASM | **PE32+ only** |
| APK / AAB / XAPK / IPA extraction | Loose files in a game directory |
| Pointer size 4 or 8 | **Always 8** |
| Object header 8 or 16 bytes | **Always 16** |
| ARM Thumb bit on method pointers | Doesn't exist |
| ELF dynamic relocations for registration pointers | Doesn't exist — PE data is literal in the file |
| Big-endian | Doesn't exist |
| arm64 `ADRP`/`ADD` decoding, arm32 literal pools | x64 `LEA rip-relative` only |
| Multiple calling conventions | Win64 only |

**Do not add architecture abstraction "for later".** If a second platform is ever wanted, that's a
fork or a rewrite, and it'll be cheaper than maintaining unused generality now.

## 2. Ingest

```
il2zig generate --binary GameAssembly.dll --metadata global-metadata.dat --out ./MyMod
il2zig generate --game "C:\Steam\steamapps\common\SomeGame" --out ./MyMod
```

`--game <dir>` is the ergonomic path and should be the one used day to day. It looks for:

```
<dir>/GameAssembly.dll
<dir>/<AnyName>_Data/il2cpp_data/Metadata/global-metadata.dat
```

and reports exactly what it found:

```
found binary   C:\...\SomeGame\GameAssembly.dll           (PE32+ x64, 412.3 MB, sha256 9f2a…)
found metadata C:\...\SomeGame\SomeGame_Data\il2cpp_data\Metadata\global-metadata.dat
                                                           (v31, 84.1 MB, sha256 c410…)
```

If several `*_Data` directories exist, pick the one whose sibling `.exe` name matches, else error
with the list. If the binary is not a PE32+ x64 image, fail immediately with `IL2100` — don't
half-parse an unsupported file.

## 3. PE reader

`Il2Zig.Core/Binary/PeImage.cs`. Nothing exotic is needed; this is a few hundred lines.

Must provide:

```csharp
sealed class PeImage {
    ulong ImageBase { get; }                  // from OptionalHeader (a *preferred* base; ASLR moves it)
    IReadOnlyList<Section> Sections { get; }  // name, VA, virtual size, raw offset, raw size, characteristics
    IReadOnlyDictionary<string, ulong> Exports { get; }   // il2cpp_* API + the occasional g_CodeRegistration

    bool  TryMapVaToFileOffset(ulong va, out long offset);
    bool  TryMapFileOffsetToVa(long offset, out ulong va);
    Section? SectionContaining(ulong va);
    bool  IsInExecutableSection(ulong va);    // IMAGE_SCN_MEM_EXECUTE
    bool  IsInDataSection(ulong va);          // .data/.rdata/.bss-equivalents — discovery leans on this

    T     Read<T>(ulong va) where T : unmanaged;
    ulong ReadPointer(ulong va);              // always 8 bytes
    ReadOnlySpan<byte> Slice(ulong va, int len);
}
```

Implementation notes:

- **Memory-map the file** (`MemoryMappedFile` + a single `MemoryMappedViewAccessor`, or
  `File.ReadAllBytes` only if you've measured and it's fine). A 400 MB `GameAssembly.dll` should
  not become 400 MB of managed heap.
- Parse: DOS header → `e_lfanew` → `PE\0\0` → COFF header → `IMAGE_OPTIONAL_HEADER64`
  (verify magic `0x20B`; anything else → `IL2100`) → section table → export directory from
  `DataDirectory[0]`.
- Sections whose raw size is smaller than their virtual size have a zero-filled tail. Reads past
  the raw data must return zeros, not throw and not read the next section's bytes.
- Il2CppDumper's `PE.cs` is a good structural reference if you'd rather port than write.

## 4. Addresses

Everything internal speaks **VA**. The emitter writes **RVA** (`va - ImageBase`), because at
runtime the DLL does:

```zig
const base = @intFromPtr(GetModuleHandleW(L"GameAssembly.dll"));
const f: *const FnType = @ptrFromInt(base + rva);
```

Convert exactly once, in `Resolve`. The IR stores RVAs; `symbols.json` stores RVA plus the
`ImageBase` that was used, so VAs are recoverable without guessing.

## 5. Registration discovery

Find `Il2CppCodeRegistration` and `Il2CppMetadataRegistration` in a binary that is stripped and
may be mangled. Three strategies, tried **in descending order of confidence**; stop at the first
that passes validation (§5.4). Record which one won in `ResolvedImage.DiscoveryConfidence`.

### 5.1 Strategy A — exported symbols (`Certain`)

Check the export table for `g_CodeRegistration` / `g_MetadataRegistration`. Rare on retail
Windows builds but free to try, and an instant win when present.

### 5.2 Strategy B — data-section scan (`High`) — **the workhorse**

This is what actually finds the structs in practice, and it should be implemented first.

The insight: we already know from the metadata exactly how many of several things there should be.
Scan every 8-byte-aligned position in the data sections and test whether the bytes there form a
struct whose count fields match.

```
for each 8-byte-aligned va in data sections:

    // --- Il2CppMetadataRegistration ---
    if read_i32(va + off_typeDefinitionsSizesCount) != metadata.typeDefinitions.Count : continue
    if read_i32(va + off_fieldOffsetsCount)         != metadata.typeDefinitions.Count : continue
    if any count field is negative or > LIMIT (0x50000)                               : continue
    if any pointer field does not land in a mapped section                            : continue
    → MetadataRegistration candidate

    // --- Il2CppCodeRegistration ---
    if read_i32(va + off_codeGenModulesCount) != metadata.images.Count                : continue
    if !ReadPointer(va + off_codeGenModules) is in a data section                     : continue
    → CodeRegistration candidate
```

> **`fieldOffsetsCount`'s expected value, measured (M2):** the pseudocode above compares it against
> `typeDefinitions.Count` unconditionally, which is exactly right for `FieldOffsetMode.Pointers`
> (one pointer slot per type) but not for `FieldOffsetMode.Values` (doc 05 §6), whose flat array is
> sized by total field count instead. Implemented as accepting *either*
> `typeDefinitions.Count` or `fields.Count` — both real-world shapes stay discoverable, and which one
> actually matched is left for §6's detector to decide, not guessed here.

Three signals make this nearly false-positive-free:

1. `codeGenModulesCount == metadata.images.Count` — decisive on its own for v24.2+.
2. Each `codeGenModules[i]->moduleName` string matches an image name from the metadata.
3. **(v27+) `codeGenModules[i]->codeRegistration` points back at the candidate itself.** A perfect
   self-consistency check. When the schema says this field exists, use it — it eliminates false
   positives entirely.

> **Signal 3, measured (M2):** both back-pointer fields are documented in
> `il2cpp-class-internals.h` as "per-assembly mode only," and Ethyrial: Echoes of Yore's real
> `GameAssembly.dll` is not built in that mode — every module's `codeRegistration` back-pointer
> reads zero. Signal 3 is used *when populated* (checked, and required to match, the moment any
> module's back-pointer is non-zero), but a game that never populates it falls back to signal 2
> (`moduleName` matching) as the confirming check instead of failing to discover at all. Still fully
> data-driven — no version branching, no assumption about which build mode a given game used.

Struct field offsets come from the schema ([doc 04 §4](04-metadata-reader.md#4-structures-on-the-binary-side)),
so this code contains no version branching.

Performance: a 400 MB binary has ~50M aligned positions, but the data sections are a fraction of
that, and the first `i32` comparison rejects almost everything. Should run in a couple of seconds.
**Do not allocate per candidate** — read fields with `MemoryMarshal` over the mapped view.

### 5.3 Strategy C — user-supplied addresses (`UserAsserted`)

```
il2zig generate ... --code-registration 0x1810B8A20 --metadata-registration 0x1810B4160
```

Accepts VAs, or `+0x...` for RVAs. Skips discovery, still runs validation, warns loudly on
failure but proceeds with `--allow-low-confidence`. The escape hatch for a game whose registration
structs are deliberately obfuscated — find the addresses in IDA/Ghidra using Redux's scripts and
paste them in.

> An `il2cpp_init` code-flow strategy (disassemble forward from the export, recover the `rcx`/`rdx`
> arguments to `MetadataCache::Register` from `lea rip+disp` pairs) is a reasonable **later**
> addition if Strategy B ever fails on a game you care about. It is not needed for v1 — B handles
> retail Windows builds. Don't build it speculatively.

### 5.4 Validation (mandatory for all strategies)

Before accepting any candidate pair:

1. Every pointer field lands inside a mapped section of the right kind.
2. `metadataRegistration.typeDefinitionsSizesCount == metadata.typeDefinitions.Count`.
3. `codeRegistration.codeGenModulesCount == metadata.images.Count` (when the feature is present).
4. Sample 64 random method definitions, resolve each to a code VA (§7); **≥ 95% must land in an
   executable section.**
5. Sample 64 types with fields; every field offset must be `< typeDefinitionsSizes[type].instance_size`
   and `>= 16` for reference types.

**Check 4 is the real test** and catches nearly every wrong answer, including a wrong *minor*
version. Log the pass rate — it's the most useful number when something goes wrong.

> **Check 5, implemented (M2):** two refinements the summary above doesn't spell out, both needed
> to make "must be" actually mean zero tolerance rather than a fudge factor:
> - **Static and literal (`const`) fields are excluded entirely**, not just tolerated — they have
>   no per-instance storage offset at all, so there is no bound to check. Decided per field from its
>   own `Il2CppType.attrs` (a `FieldAttributes` value, reached via the field's `typeIndex` into
>   `metadataRegistration.types`), using the doc 04 §4.1 bitfield decoder. An open generic type
>   definition's whole set of fields is skipped the same way, one level up: its
>   `typeDefinitionsSizes[type].instance_size` is legitimately `0` (no concrete layout exists for an
>   unresolved generic), confirmed directly against the real game — every `instance_size == 0` type
>   with fields has `genericContainerIndex != -1`.
> - **Every field of every type with fields is checked, not a sample of 64 types.** Cheap enough
>   (one pointer chase and one bitfield read per field; ~90k fields on the real target game, well
>   under the discovery time budget) that there's no reason to leave detection power on the table.
> - The `>= 16` reference-type lower bound is decided from the *declaring type's own* `valuetype`
>   bit (`typeDefinition.byvalTypeIndex` → `types[]`), never by name.
>
> Measured on Ethyrial: Echoes of Yore's real `GameAssembly.dll`: 56,711 instance fields checked,
> 29,853 skipped as static/literal/generic-definition, **0 violations**.

On total failure:

```
IL2140 could not locate IL2CPP registration structures.
  Tried: exports    (no g_CodeRegistration)
         data scan  (0 candidates matched codeGenModulesCount=71 across 3 data sections)
  This usually means the binary is packed or the registration structs are obfuscated.
  Workaround: find the addresses in IDA/Ghidra and pass
              --code-registration <VA> --metadata-registration <VA>
```

## 6. Field offset mode detection

`MetadataRegistration.fieldOffsets` is either `int32_t**` (per-type arrays) or a flat `int32_t*`.

```
mode = Pointers
for i in 0 .. min(fieldOffsetsCount, 64):
    v = ReadPointer(fieldOffsets + i*8)
    if v == 0: continue                       // types with no fields are null in pointer mode
    if !IsInAnySection(v) || v < ImageBase: { mode = Values; break; }
```

Cross-check: in `Values` mode the first non-zero entry should be a small number (< the type's
instance size, typically < 0x1000); in `Pointers` mode it's a full VA. If the two heuristics
disagree, emit `IL2150` and require `--field-offset-mode=pointers|values`.

> **This is a top-3 source of catastrophic silent corruption.** Getting it backwards yields offsets
> that look reasonable and are completely wrong. Both modes need a fixture, and any change to this
> function requires both to pass.

## 7. Method address resolution

Implements `ResolvedImage.GetMethodVa`. Branches on **schema features**, never on version numbers.

```csharp
ulong? GetMethodVa(int methodDefIndex) {
    var m = metadata.Methods[methodDefIndex];

    if (schema.Has(Feature.CodeGenModules)) {          // v24.2+
        var module = codeGenModuleForImage[imageOfType[m.declaringType]];
        var rid    = (m.token & 0x00FFFFFF) - 1;
        if (rid >= module.methodPointerCount) return null;
        var p = image.ReadPointer(module.methodPointers + rid * 8);
        return p == 0 ? null : p;
    } else {
        if (m.methodIndex < 0) return null;
        var p = image.ReadPointer(codeRegistration.methodPointers + m.methodIndex * 8);
        return p == 0 ? null : p;
    }
}
```

Two subtleties, each worth a day if missed:

1. **Module matching is by string, not by index.** Match `Il2CppCodeGenModule.moduleName` against
   `Il2CppImageDefinition.nameIndex` through a `Dictionary<string,int>` built once. The arrays are
   *not* guaranteed to be in the same order, and assuming they are produces a project where every
   method in every assembly calls a method in a different assembly — which mostly "works" until it
   catastrophically doesn't.
2. **Null pointers are normal.** Abstract, interface, `extern`/icall and stripped methods all have
   null entries. Return `null`, don't warn per-method. Report the total once:
   `IL2160 12,304 of 183,921 methods have no code (abstract/interface/icall/stripped)`.

### 7.1 Adjustor thunks

When `Feature.GenericAdjustorThunks` is present, `Il2CppCodeGenModule.adjustorThunks` is an array
of `Il2CppTokenAdjustorThunkPair { u32 token; ptr adjustorThunk; }`, **sorted by token** — binary
search it. A value-type instance method with a thunk gets both addresses in the IR; the emitter
exposes the unboxed entry as the primary binding and the thunk as `M.Foo.adjustor_rva`.

### 7.2 Generic method instantiations

`MetadataRegistration.methodSpecs` (`Il2CppMethodSpec { methodDefinitionIndex, classIndexIndex,
methodIndexIndex }`) joined with `CodeRegistration.genericMethodPointers` via
`MetadataRegistration.genericMethodTable` gives concrete code addresses for each **closed**
generic instantiation IL2CPP actually compiled.

Resolve type arguments through `genericInsts` (`Il2CppGenericInst { type_argc, type_argv }`) to
produce names like `List_1_Int32_.Add`. High-value output — a lot of interesting game code lives
in generic instantiations — but an **M5** feature, not M2.

### 7.3 The `Il2CppType` decoder (M-7)

`Il2Zig.Core.Resolve.Il2CppTypeDecoder` decodes `metadataRegistration.types[]` — doc 04 §4.1's
`Il2CppType` struct, one entry per distinct type the binary references. `DecodeAll` binds every
native struct's field offsets once (`Il2CppType`/`Il2CppArrayType`/`Il2CppGenericClass`/
`Il2CppGenericInst`) and reuses them across all 70k+ entries, not per entry — `StructReader.Bind`
+ `IndexOf` in a hot loop is exactly the "dictionary lookup per field" doc 04 §3 step 5 forbids.

The payload is shallow by design: a pointee/element/generic-argument reference is captured as a VA,
not recursively decoded, since `types[]` already has a flat entry for everything a caller might
want next.

**The primitive-klass finding**, worth restating here since it affects anyone resolving a
`TypeRef` from a decoded entry: `vm/Class.cpp`'s `FromIl2CppTypeEnum` resolves the ~18 primitive-
shorthand tags (`STRING`, `I4`, `OBJECT`, `VOID`, `I`/`U`, ...) via well-known runtime globals
(`il2cpp_defaults.string_class` etc.), never touching the `Il2CppType`'s own `data` union for them.
The union holds a real, correct `TypeDefinitionIndex` there anyway — confirmed exhaustively against
Ethyrial, every primitive-tagged `types[]` entry, not a sample — so the decoder exposes it as a
`Klass` payload for these tags too. A `TypeRef` resolver built on top of this decoder should
**not** rely on the klass payload to distinguish "this is `System.String`" from "this is a
primitive" — check the type enum first (primitive tags map to `TypeRef.Primitive` directly) and
only fall through to the klass payload for `CLASS`/`VALUETYPE`, per doc 06 §1's `TypeRef` shape.

## 8. Work breakdown

| Task | Size | Depends on | Acceptance |
|---|---|---|---|
| B-1 `PeImage` + address map + exports | M | — | VA↔offset round-trips on a real `GameAssembly.dll`; exports list contains `il2cpp_init` |
| B-2 Ingest: `--binary`/`--metadata`/`--game` | S | — | Finds inputs in 3 differently-named game dirs; rejects non-x64 PE with `IL2100` |
| B-3 Strategy B (data scan) | L | B-1, doc 04 | Finds both registrations in a real stripped x64 game in < 5 s |
| B-4 Strategy A (exports) | S | B-1 | Finds registrations in an unstripped fixture |
| B-5 Validation suite §5.4 | M | B-3 | Rejects a deliberately-wrong candidate; ≥ 95% exec-section rate on a good one |
| B-6 Field offset mode detection | S | B-3 | Both modes covered by fixtures |
| B-7 Method VA resolution (both paths) | M | B-3 | 100 sampled methods match Il2CppDumper's output on the same input |
| B-8 Strategy C (manual addresses) | S | B-5 | Bypasses discovery; still validates |
| B-9 Adjustor thunks + generic instances | M | B-7 | Generic instantiation addresses match a known dump |
