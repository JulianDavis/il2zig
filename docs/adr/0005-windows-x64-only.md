# ADR-0005 — Windows x86-64 only

**Status:** accepted · **Date:** 2026-09-20

## Context

Every existing IL2CPP tool is cross-platform: Il2CppDumper handles PE, ELF, ELF64, Mach-O, NSO and
WASM; Il2CppInspector adds FSELF and fat binaries; both handle x86, x64, ARMv7, Thumb-2 and ARM64,
and ingest APK/AAB/XAPK/IPA archives.

That breadth is most of the surface area of those tools, and essentially all of the fiddly parts:
ELF relocation processing, Thumb bit handling, fat-binary slice selection, NSO decompression,
variable pointer sizes, variable object-header sizes, per-architecture instruction decoding for
`il2cpp_init` flow analysis.

This project runs on one Windows x86-64 PC, against Windows x86-64 game builds.

## Decision

**Windows x86-64 only.** Host and target. PE32+ input, x64 output, one calling convention.

Architecture abstraction is not to be added "for later". Code that reintroduces a
`switch (arch)` or an `IBinaryImage` interface with one implementation should be rejected in
review.

## What this removes

| Removed | Consequence |
|---|---|
| ELF, Mach-O, fat Mach-O, NSO, WASM readers | One `PeImage.cs`, a few hundred lines |
| APK / AAB / XAPK / IPA ingest | Ingest is "find two files in a directory" |
| Variable pointer size | `ptr` is always 8; no `pointer_size` in schemas |
| Variable object header | `HEADER = 16`, a constant, not a computation |
| ARM Thumb bit on method pointers | No `Decode(p)` step, no `IsThumb` on the IR |
| ELF dynamic relocations | PE registration pointers are literal in the file |
| Big-endian | Every read is little-endian |
| arm64 `ADRP`/`ADD`, arm32 literal pools | Flow analysis, if ever built, is x64-only — and it isn't needed for v1 |
| x86 `stdcall`/`cdecl` distinction | `callconv(.c)` is unambiguously Win64 |

That is a large fraction of the total complexity of a general IL2CPP tool, deleted rather than
deferred.

## Consequences

- **Faster to a working tool**, with fewer places for a subtle correctness bug to hide.
- **Constants instead of computations** in the two most dangerous places: the 16-byte object header
  ([doc 06 §4](../06-symbol-model.md#4-field-offset-adjustment)) and the 8-byte pointer size. Both
  are prime sites for silent corruption when parameterised.
- **Adding a platform later is a fork or a significant rewrite**, not a plugin. Accepted
  knowingly. The alternative — carrying unused generality for years — costs more.
- The generated project targets `x86_64-windows-gnu` by default and
  `x86_64-windows-msvc` when PDBs are wanted
  ([doc 08 §6](../08-generated-project.md#6-debugging)). Both are x64.
- A non-x64 input is a hard error (`IL2100`), not a warning. Half-parsing an unsupported image and
  producing wrong offsets would be strictly worse than refusing.

## Alternatives considered

**Keep an `IBinaryImage` interface with a single `PeImage` implementation**, "so ELF is easy
later". Rejected: an interface with one implementation is speculative generality that makes every
call site harder to read, and the real cost of ELF support isn't the interface — it's relocations,
program headers, and symbol tables. The abstraction wouldn't help with any of that.

**Support x86 (32-bit) as well**, since some older Unity games ship 32-bit Windows builds.
Rejected: it reintroduces variable pointer size and header size — exactly the parameterisation this
ADR exists to delete — for games that are not being targeted.
