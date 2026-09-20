# ADR-0001 — Generator implementation language

**Status:** accepted · **Date:** 2026-09-20

## Context

The `il2zig` tool has to parse a versioned binary file format, read PE images, build a ~200k-node
symbol graph with heavy cross-indexing, and emit a few hundred megabytes of formatted source. The
*output* is Zig — that is settled and non-negotiable — but the tool itself could be written in
anything.

Constraints:

- Runs on Windows x64 only ([ADR-0005](0005-windows-x64-only.md)).
- The hardest correctness problem is IL2CPP metadata layouts across ~20 versions, and every
  existing reference implementation of that knowledge is **C#** (Il2CppDumper, Il2CppInspector,
  Il2CppInspectorRedux, LibCpp2IL).
- Private project, so distribution and runtime dependencies barely matter.

## Decision

**C# on .NET 10**, published AOT to a single native executable.

## Rationale

1. **Porting, not reimplementing.** Il2CppDumper's `MetadataClass.cs` and `Il2CppClass.cs` encode
   years of hard-won knowledge about struct layouts and registration search heuristics. In C# that
   knowledge transfers by reading and adapting; in another language it's a rewrite, and a rewrite
   is where subtle layout bugs get introduced.
2. **It is a data-processing tool.** Dictionaries, LINQ for one-off index building, records with
   value equality, `Span<T>`/`MemoryMarshal` for the hot loops, and a GC that makes a
   200k-node cyclic object graph a non-event. This is squarely C#'s sweet spot.
3. **Speed of writing.** TOML/JSON/SHA-256/memory-mapped files/glob matching are all either in the
   BCL or one package away. None of this is interesting work and none of it should be hand-rolled.
4. **AOT closes the only real gap.** `dotnet publish -p:PublishAot=true` gives a self-contained
   `il2zig.exe` with no runtime install, which satisfies "point some binary at the metadata".

## Consequences

- Contributors need the .NET SDK. Acceptable.
- Two languages in the repo (C# generator, Zig runtime library + templates). Mitigated by a clean
  boundary: `Il2Zig.Runtime.Zig/` and `Il2Zig.Templates/` are *content*, built and tested by the
  compile gate ([doc 11 §3](../11-testing.md#3-the-compile-gate)), never generated string-by-string
  from C#.
- AOT constrains reflection. This matters in exactly one place — the schema-driven `StructReader`
  ([doc 04 §3](../04-metadata-reader.md#3-reader-implementation)) — which should use a
  **source generator or expression trees compiled at startup**, not `System.Reflection` field
  walking, for performance reasons anyway. Verify AOT compatibility early; don't discover it at
  packaging time.

## Alternatives considered

**Zig, for the whole thing.** Appealing — one language, dogfooding, a tiny dependency-free binary.
Rejected because: no porting path from the C# prior art; manual memory management for a large
cyclic graph is real work with no payoff here; the stdlib would have us hand-rolling TOML and glob
matching; and Zig's own breaking changes would then hit the generator *and* the templates
simultaneously, doubling the blast radius of every upgrade (risk [R4](../13-risks-and-open-questions.md#r4--zig-breaks-the-templates)).

**Rust.** Strong candidate: `goblin`/`object` for PE, excellent error handling, good performance,
single static binary. Rejected only because it shares Zig's "no porting path" problem while being
slower to write than C# for graph-shaped code. If the C# choice ever becomes painful, Rust is the
successor, not Zig.

**Python.** Fast to prototype; far too slow for a 400 MB scan plus 200k-symbol modelling, and the
type discipline matters when a wrong `int` is a memory-corruption bug in someone's game.

## Revisiting

This is a cheap decision to revisit *before* M3 and an expensive one after. If the first schema
implementation in M1 feels like fighting the language, say so then.
