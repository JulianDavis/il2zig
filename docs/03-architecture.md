# 03 — Architecture

## 1. The pipeline

Five stages, each a pure function of the previous one's output. This is the single most important
structural decision in the project: **nothing downstream may reach back upstream.**

```
  ┌────────────┐   ┌────────────┐   ┌────────────┐   ┌────────────┐   ┌────────────┐
  │  1. INGEST │──▶│  2. PARSE  │──▶│  3. RESOLVE│──▶│  4. MODEL  │──▶│  5. EMIT   │
  └────────────┘   └────────────┘   └────────────┘   └────────────┘   └────────────┘
   apk/ipa/zip/     metadata tables   join metadata    the IR:          Zig source tree
   loose files      + binary image    ↔ binary;        types, methods,  + symbols.json
   ↓                ↓                 compute RVAs     fields, with     + drift report
   Inputs           MetadataFile      ↓                stable ids       ↓
                    + BinaryImage     ResolvedImage    ↓                Output
                                                       SymbolModel
```

| Stage | Input | Output | Spec |
|---|---|---|---|
| 1. Ingest | Paths, or a game directory | `Inputs { binary, metadata }` | [doc 05 §2](05-binary-analysis.md#2-ingest) |
| 2. Parse | `Inputs` | `MetadataFile`, `PeImage` | [doc 04](04-metadata-reader.md), [doc 05](05-binary-analysis.md) |
| 3. Resolve | both of the above | `ResolvedImage` — registration structs located, address map built | [doc 05 §5](05-binary-analysis.md#5-registration-discovery) |
| 4. Model | `ResolvedImage` | `SymbolModel` — the IR | [doc 06](06-symbol-model.md) |
| 5. Emit | `SymbolModel` + `EmitOptions` | files on disk | [doc 07](07-zig-emitter.md), [doc 08](08-generated-project.md) |

### Why this shape

- **Stage 5 is the only stage that knows Zig exists.** If someone wants a Rust or C++ emitter
  later, they write one file set and touch nothing else.
- **Stage 4 is the only stage that knows about naming.** Mangling, collision resolution and
  filtering happen exactly once, in one place, and are therefore testable in one place.
- **Stages 2–3 are the only stages that know about metadata versions.** Above stage 3, the
  version number is *gone* — the IR has no `if (version >= 27)` in it, ever. This is enforced by a
  lint: the string `version` may not appear in `Model/` or `Emit/` outside of comments and the
  provenance record.
- **`SymbolModel` is serialisable.** It round-trips to `symbols.json`. That gives us golden-file
  testing for stages 1–4 without touching the emitter, and emitter testing without touching a
  binary. It is also the format you'll actually grep when you want to answer a question about a
  game without generating anything.

## 2. Component map

```
src/
  Il2Zig.Cli/                  CLI entry point, argument parsing, diagnostics rendering
  Il2Zig.Core/
    Ingest/                    input discovery (--game dir scan), file sniffing
    Schema/                    version schema loading; the schema DSL; Unity header importer
    Metadata/                  global-metadata.dat reader, driven by Schema
    Binary/
      PeImage.cs               PE32+ reader, sections, exports, VA↔offset
      Discovery/               registration search strategies
    Resolve/                   joins Metadata + Binary → ResolvedImage
    Model/                     the IR; naming; filtering; diffing
    Emit/
      Zig/                     the Zig emitter
      Json/                    symbols.json writer
      Report/                  drift report writer
  Il2Zig.Runtime.Zig/          the hand-written Zig support library (doc 09) — shipped as content
  Il2Zig.Templates/            static template files for the generated project (doc 08)
tests/
  Il2Zig.Fixtures/             the fixture forge — synthesises valid metadata files
  Il2Zig.Tests.Unit/
  Il2Zig.Tests.Golden/
  Il2Zig.Tests.Integration/    runs `zig build` over generated output
schemas/
  v24.0.toml  v24.1.toml  ...  v110.toml
```

Language: **C# / .NET 10**, published AOT to a single native binary. Rationale and alternatives in
[ADR-0001](adr/0001-generator-language.md).

## 3. Key data structures

### 3.1 `MetadataFile` (stage 2)

A dumb, faithful representation of the file. No interpretation, no joining, no name resolution.

```csharp
sealed class MetadataFile {
    MetadataVersion Version { get; }          // e.g. 24.3, 106.1 — an opaque key, see below
    VersionSchema   Schema  { get; }
    ReadOnlyMemory<byte> StringBlob { get; }
    ImmutableArray<Il2CppTypeDefinition>   TypeDefinitions { get; }
    ImmutableArray<Il2CppMethodDefinition> Methods { get; }
    // ... one array per table
    string GetString(int index);              // NUL-terminated read from StringBlob
}
```

`MetadataVersion` is a **struct with major/minor, ordered only within a known table** — it does
*not* implement `<`/`>` as arithmetic. `106 < 31` is false in Unity's numbering but true in
integer arithmetic, and that class of bug must be impossible to write. Comparisons go through
`Schema.Has(Feature.X)`.

### 3.2 `PeImage` (stage 2)

A concrete class, not an interface — there is exactly one container format
([ADR-0005](adr/0005-windows-x64-only.md)). Full surface in
[doc 05 §3](05-binary-analysis.md#3-pe-reader).

```csharp
sealed class PeImage {
    ulong ImageBase { get; }
    IReadOnlyList<Section> Sections { get; }
    IReadOnlyDictionary<string, ulong> Exports { get; }   // il2cpp_* API, g_CodeRegistration, ...
    bool  TryMapVaToFileOffset(ulong va, out long offset);
    ulong ReadPointer(ulong va);                          // always 8 bytes
    T     Read<T>(ulong va) where T : unmanaged;
}
```

### 3.3 `ResolvedImage` (stage 3)

```csharp
sealed class ResolvedImage {
    MetadataFile Metadata { get; }
    PeImage      Binary { get; }
    Il2CppCodeRegistration     CodeRegistration { get; }
    Il2CppMetadataRegistration MetadataRegistration { get; }

    ulong?  GetMethodVa(int methodDefIndex);          // null = no code (abstract/extern/stripped)
    ulong?  GetAdjustorThunkVa(int methodDefIndex);
    int     GetFieldOffset(int typeDefIndex, int fieldIndexInType);
    int     GetTypeSize(int typeDefIndex);
    IReadOnlyList<GenericMethodInstance> GenericInstances { get; }
    Confidence DiscoveryConfidence { get; }           // how we found the registrations, and how sure
}
```

### 3.4 `SymbolModel` (stage 4)

The IR. Fully specified in [doc 06](06-symbol-model.md). Sketch:

```csharp
sealed class SymbolModel {
    Provenance Provenance { get; }            // tool version, input hashes, schema used, timestamp
    ImmutableArray<ImageSymbol>  Images  { get; }   // = assemblies
    ImmutableArray<TypeSymbol>   Types   { get; }
    ImmutableArray<MethodSymbol> Methods { get; }
    ImmutableArray<FieldSymbol>  Fields  { get; }
}
```

Every symbol carries a **stable id** (doc 06 §7) used for drift reports and for `symbols.json`
diffing.

## 4. Error model

Failures in a reverse-engineering tool are normal, not exceptional. The design treats them as
data.

### 4.1 Diagnostics, not exceptions

Every stage accumulates `Diagnostic { Severity, Code, Message, Context, Suggestion }` rather than
throwing, except for genuinely unrecoverable conditions (file not found, out of memory).

| Severity | Meaning | Effect |
|---|---|---|
| `Info` | Notable but fine | Printed with `-v` |
| `Warning` | We handled it, but you should know | Printed; exit code still 0 |
| `Degraded` | A symbol or group of symbols could not be produced; the rest is fine | Printed; **exit code 3**; the affected symbols are omitted or emitted as opaque |
| `Error` | The output would be wrong | Printed; **no files written**; exit code 4+ |

Codes are stable and documented (`IL2001`, `IL2002`, …) so users can search for them and scripts
can match on them. Full table in [doc 10 §6](10-cli-and-config.md#6-diagnostics).

### 4.2 Degrade, don't die

A game with 180,000 methods where 40 have unresolvable signatures must still produce a working
project with 179,960 bindings. The rules:

- **Unknown type in a signature** → emit `*anyopaque`, attach a doc comment saying what it really
  is, record a `Degraded` diagnostic.
- **Method with no code address** → emit the type/signature metadata but no callable binding; the
  `M.Foo` entry exists with `.rva == null` so hooking code fails at comptime with a clear message
  rather than jumping to `base + 0`.
- **Type whose field offsets are inconsistent** → emit the type as `opaque {}` with a size
  assertion, not as a struct with wrong offsets. *Wrong offsets are worse than no offsets.*
- **Whole assembly fails** → skip the assembly, emit the rest, loud warning.

### 4.3 Never emit plausible garbage

The failure mode that destroys trust is a project that compiles, runs, and corrupts memory because
an offset was silently wrong. Guardrails:

- Every emitted type carries a `comptime` size assertion against the metadata's
  `Il2CppTypeDefinitionSizes` value, gated behind `-Dverify-layout` (on by default in `Debug`).
- Discovery confidence is recorded in `symbols.json` and printed. Low-confidence results require
  `--allow-low-confidence` to write output.
- Sanity checks in the metadata reader are *hard gates*, not warnings (doc 04 §6).

## 5. Extension points

Two. Resist adding more — this is a single-user tool and every extension point is indirection you
pay for on every read of the code.

### 5.1 Schema files (`schemas/*.toml`)
The primary mechanism, and the reason the project exists. Adding metadata version support is
dropping a file here. See [ADR-0002](adr/0002-declarative-version-schema.md) and
[doc 04 §2](04-metadata-reader.md#2-the-version-schema).

### 5.2 Metadata pre-processing
For the day a game ships an encrypted `global-metadata.dat`. Not a plugin system — just one
switch in `Ingest/Preprocess.cs`:

```csharp
static byte[] Preprocess(byte[] raw, string? profile) => profile switch {
    null         => raw,
    "xor-test"   => XorDecrypt(raw, 0x5A),          // the fixture case, keeps the path alive
    // add a case here when you hit a game that needs it
    _            => throw new UsageException($"unknown --decrypt profile '{profile}'")
};
```

Invoked with `--decrypt <profile>`, or automatically when the sanity check fails and exactly one
profile claims the input. Keep the per-game hacks in this one file, dated and commented with which
game they were for.

## 6. Threading & performance

Target: 150k methods / 25k types in **< 60 s** (success criterion S5). That is not demanding if we
avoid two specific mistakes.

- **Mistake 1: string allocation.** The string blob is read millions of times. Read it once into a
  `byte[]`, index it with `ReadOnlySpan<byte>`, and intern via a
  `Dictionary<int, string>` keyed on *blob offset*, not on content. Never `Encoding.UTF8.GetString`
  in a loop over the same offsets.
- **Mistake 2: per-symbol LINQ.** `methods.Where(m => m.DeclaringType == t)` inside a loop over
  types is O(n²) and will take ten minutes. Build the reverse indices once, in stage 4.

Parallelism:
- Stage 2 (metadata tables) — parallel per table.
- Stage 4 (model) — parallel per image.
- Stage 5 (emit) — **parallel per output file**, which is the biggest win. Each emitted `.zig`
  file is independent; write them on a `Parallel.ForEach`.
- Stage 3 (discovery) — sequential; it's fast once the right strategy hits, and the strategies are
  ordered by confidence, so racing them would mean discarding a better answer.

Memory: hold the metadata file and the binary as memory-mapped files, not `byte[]`. A 400 MB
`GameAssembly.dll` plus a 100 MB metadata file should not mean 500 MB of managed heap.

## 7. What the generated project depends on

Deliberately, almost nothing:

| Dependency | Required? | Note |
|---|---|---|
| Zig 0.16.x | Yes | Pinned in `build.zig.zon` via `minimum_zig_version`. See [doc 08 §7](08-generated-project.md#7-zig-version-policy) |
| A C compiler | No | zhook builds its vendored MinHook with `zig cc` |
| The `zhook` package | Yes, unless `--no-hooks` | A local path dependency; no network fetch |
| Visual Studio | No | Only if you want the MSVC target for PDB debugging |
| Network access | No | Everything is vendored into the output directory |
| The `il2zig` tool at build time | No | Generation and building are fully decoupled |

That last row matters: a generated project is a self-contained artifact. You can commit it, come
back to it in a year, and build it without the generator being around or still working.
