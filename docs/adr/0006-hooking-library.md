# ADR-0006 — Hooking library

**Status:** accepted · **Date:** 2026-09-20

## Context

Half the point of a DLL-injection project is intercepting game methods, not just calling them.
That needs a trampoline hooking library: patch the target's prologue with a jump, relocate the
displaced instructions into a trampoline, and hand back a callable "original".

On x64 this is genuinely hard to get right — RIP-relative instruction relocation, jumps that don't
fit in ±2 GB, instruction-boundary decoding, hot-patching a function another thread is executing.
Getting it subtly wrong produces crashes that look like anything but a hooking bug.

Options: vendor a proven C library, write one in Zig, or use one of the young Zig hooking packages.

## Decision

**Depend on `zhook`** — a separate, standalone Zig package at `C:\Users\Julian\git\zhook` that
vendors MinHook, compiles it via `zig cc`, and wraps it in a typed API.

zhook is **built and working**: `zig build test` passes 10 tests against Zig 0.16.0, including an
end-to-end hook (patch a real function, call it, call through the trampoline, disable, re-enable,
remove). il2zig consumes it as a normal package dependency; the generated project gets it through
`build.zig.zon`.

The split exists because hooking is not IL2CPP-specific. Pulling it out means it's reusable across
projects, and it's testable on its own — which immediately paid for itself by catching two bugs
that a vendored-inline copy would have buried (see *Consequences*).

## What lives where

| | zhook | il2zig |
|---|---|---|
| MinHook vendoring + build | ✅ | |
| `MH_STATUS` → Zig errors | ✅ | |
| `Hook(Fn)` / `StaticHook(key, Fn)`, typed trampolines | ✅ | |
| Batch queue, `enableAll`, API-by-name hooking | ✅ | |
| `il2cpp.Method(rva, Fn)` — RVA + module base, `MethodInfo*` conventions | | ✅ |
| Generated `M.Foo.hook(detour)` ergonomics | | ✅ |

`il2cpp.Method(rva, Fn).hook()` is a thin call into `zhook.Hook(Fn).installAt(base + rva, detour)`.

## Rationale

1. **It is the de-facto standard for x64 Windows game hooking**, with a decade of production use
   across every tool in this space. The instruction-relocation edge cases have been found by other
   people.
2. **It's tiny** — `buffer.c`, `hook.c`, `trampoline.c` and the HDE disassembler: a handful of C
   files, no build system, no dependencies. `addCSourceFiles` and it's done.
3. **`zig cc` compiles it with zero setup**, which preserves the "you only need Zig" property of
   the generated project ([ADR-0003](0003-no-msbuild-project-files.md)).
4. **The API is six functions**, so hand-writing the externs is trivial and avoids depending on
   `@cImport` (deprecated in Zig 0.16) or wiring `b.addTranslateC` into the build graph for six
   declarations.
5. **It solves the problems we'd otherwise discover in production:** a target too short to patch
   (`MH_ERROR_UNSUPPORTED_FUNCTION`, reported rather than silently corrupting), allocation of
   trampolines within ±2 GB of the target, and queued enable/disable for atomically applying many
   hooks (`MH_QueueEnableHook` / `MH_ApplyQueued`).

## Consequences

- The generated project gains one package dependency instead of a `lib/minhook/` directory. It
  still needs no system toolchain — zhook compiles MinHook with `zig cc` and sets `link_libc`
  itself.
- `--no-hooks` drops the zhook dependency and the `M.*.hook` machinery, for anyone who only wants
  to call and read.
- zhook handles `MH_Initialize` idempotently, so il2zig has no `ensureMinHookInit` to get wrong.
- **Two bugs were caught by building it standalone**, both of which would have been far worse
  inside a generated tree:
  1. `MH_ERROR_FUNCTION_NOT_FOUND` is `12`, not `13` — a transcription error in the status enum.
  2. **A comptime parameter that the returned struct does not capture contributes nothing to the
     type's identity.** `StaticHook("a", Fn)` and `StaticHook("b", Fn)` were *the same type*,
     silently sharing one trampoline. This is the exact mechanism
     [`il2cpp.Method(rva, Fn)`](../09-runtime-library.md#5-hookzig--method-and-nocode) relies on
     for per-method storage, so the same mistake there would have made **every hooked method in
     the game share one trampoline** — a catastrophic, near-undebuggable bug. zhook now has a
     regression test pinning the language behaviour, and doc 09 carries the warning.

## Alternatives considered

**Vendor MinHook directly into each generated project** (the original plan). Rejected once a
separate package was on the table: it duplicates the C sources into every generated tree, makes
the hooking layer untestable in isolation, and means bug fixes have to be regenerated into
projects rather than picked up as a dependency bump.

**Write a hooking engine in Zig.** Appealing for purity, and the naive version is only ~200 lines.
Rejected: the naive version is also wrong. The length-disassembler and relocation logic is where
all the difficulty lives, and reimplementing it buys nothing but bugs that surface as
irreproducible crashes inside a game.

**Detours (Microsoft).** Capable and well-tested, but a heavier build and an awkward fit for a
`zig cc` world.

**An existing third-party Zig hooking package.** The ecosystem has a few, but they're young
relative to something that patches executable memory in a process you don't control — which is
what motivated writing zhook over MinHook rather than adopting one. zhook's own backend boundary
(`src/minhook.zig`) is thin enough to swap later without touching its public API, let alone any
generated code.

**`--no-hooks` by default.** Rejected — hooking is a headline feature, and the cost is now a
single package dependency.
