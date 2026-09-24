# S-1 — Is a 150k-decl Zig tree usable?

**Status:** ☑ **resolved** · build side 2026-09-20 (conclusion corrected on review, see §Review) ·
ZLS side 2026-09-24 (see §ZLS completion latency — measured)
**Date:** 2026-09-20, 2026-09-24   **Zig:** 0.16.0   **ZLS:** 0.16.0

> **ZLS result (2026-09-24, read this first).** Completion passes the S6 budget (p95 < 500 ms).
> Member completion (`app.Foo.`, `obj.`) takes under 1 ms p95. The whole-barrel `app.` list scales
> linearly with barrel size. At 25,000 types with realistic name lengths it is 449–475 ms p95, just
> under budget. At the ~8,000 types a default preset gives Ethyrial it is 126–128 ms p95. Sharding
> granularity makes no difference to ZLS either. Details and caveats in the last section.

> **Reviewer's note (build side).** The measurements in this write-up are sound and
> reproduce. **The mechanism conclusion is not.** The laziness tests below used a *bare undeclared
> identifier* as the planted error, which fails at AstGen time for every file in the import graph
> and therefore cannot distinguish lazy from eager analysis. Re-tested with a Sema-level error,
> **laziness does hold**, and [R1](../13-risks-and-open-questions.md#r1--the-zig-tree-is-too-big-to-be-usable-)'s
> redesign trigger is **not** met. The practical conclusion that sharding is not a performance
> lever survives, for a different reason. Full detail in §Review.

## Question

Doc 07 §11 / §2.1: does the flat `app.zig` barrel stay lazy — does referencing one type pull in
only its shard? And is a 25k-line `app.zig` fast enough, for `zig build` and (separately) for ZLS
completion, at three sharding granularities: (a) 1 file for all 25,000 types, (b) 125 shards of
200 (doc 07's current default), (c) 1250 shards of 20?

This is flagged in doc 12 as the single riskiest assumption in the whole plan, to be resolved
*before* writing the emitter, and [doc 13 (R1)](../13-risks-and-open-questions.md) says: if
per-file laziness doesn't hold the way §2 assumes, stop and redesign the module layout before
writing any emitter code. ~~**It does not hold**, as measured below.~~ **Corrected on review: it does
hold.** See §Review.

## Method

`spikes/s1-sharding/generate.ps1` (PowerShell, chosen over a Zig generator to avoid depending on
Zig 0.16's own churned `std.Io`/`std.process` APIs — see S-6 — for a throwaway tool) emits a
synthetic project matching doc 07 §2's layout: a flat `app.zig` barrel re-exporting 25,000
`extern struct` types, each with a `Fields` sub-struct (2 fields, one of them a cross-shard pointer
`?*_r.Type_NNNNN` exactly per doc 07 §2.2) and 6 method wrappers (`M0`..`M5`, each backed by a
`il2cpp.Method(rva, Fn)` comptime instantiation, mirroring doc 07 §5.3's real shape). It was run
three times to produce:

- `spikes/s1-sharding/a-1x25000/` — 1 shard file, all 25,000 types
- `spikes/s1-sharding/b-125x200/` — 125 shards × 200 types (doc 07's current default)
- `spikes/s1-sharding/c-1250x20/` — 1250 shards × 20 types

`src/main.zig` in every variant references exactly **2** types (`Type_00001` and the roughly-
midpoint `Type_12500`), reads one field on each, and does nothing else — matching the spike's
"reference 2 types" instruction. `lib/il2cpp/il2cpp.zig` is a minimal stand-in for doc 09 (no
`zhook` dependency — not relevant to this question). `build.zig` mirrors the verified-correct S-6
shape (`createModule` + `addImport` + `addExecutable`).

Commands, run from each variant's directory:

```powershell
Remove-Item -Recurse -Force .zig-cache, zig-out   # cold
& "C:\zig-x86_64-windows-0.16.0\zig.exe" build
& "C:\zig-x86_64-windows-0.16.0\zig.exe" build     # warm (no changes) — for reference only
# append a real one-line content change to src/main.zig, then:
& "C:\zig-x86_64-windows-0.16.0\zig.exe" build     # incremental
```

**Wall time** via `System.Diagnostics.Stopwatch` around the whole `zig build` invocation.
**Peak RSS**: `zig build` launches a cached `build.exe` runner which shells out to `zig.exe` to do
the actual compiling (visible in every error transcript in this and the S-6 write-up). We polled
every 200 ms, for the duration of the build, for every live process named `zig` or `build`, reading
`.PeakWorkingSet64` (the OS-tracked peak working set, via `GetProcessMemoryInfo`) — script:
`spikes/s1-sharding/measure.ps1`. We report the single largest peak observed among any one process
in that tree (in every run, `zig.exe` itself) — not a sum across the tree, and not the small,
short-lived parent driver.

**Laziness test**: `generate.ps1 -ErrorTypeIndex 25000` plants a field of a type that does not
exist anywhere (`bogus: ThisTypeDoesNotExist_S1DeliberateError`) inside `Type_25000` — the very
last type, in the very last shard, never referenced by `main.zig` or by any other type's `next`
pointer. If shard/type-level laziness holds, `zig build` should succeed despite this. Before
building the 25k-type trees, the same question was tested in three minimal, standalone (no
modules, no build.zig) single-file reproductions — `spikes/s1-sharding/laziness_check{1,2,3}.zig`
— to establish whether any observed behavior was general Zig behavior or an artifact of this
project's specific module/barrel structure.

**ZLS completion latency: not measured.** Driving `zls.exe` over stdio LSP (`initialize`,
`didOpen`, 20+ `textDocument/completion` samples at both `app.` and `app.Foo_Bar.`, for three
variants) is a multi-hour harness-building effort on its own, and — as the Results section below
explains — the headline finding here changes what that number would even mean. Per the brief's own
instruction, this is reported honestly as not measured rather than estimated.

## Results

### The laziness assumption does not hold

Three escalating tests, all confirming the same thing:

1. **Minimal, standalone, no build.zig, no modules** (`laziness_check.zig`): a single file with an
   entirely unreferenced `const A = struct { x: DoesNotExist };` next to a used `const B`. **Compile
   fails** on `A`'s bad field, even though `A` is never instantiated, never named outside its own
   declaration, and nothing imports or aliases it.
2. **Nested `pub const` (not a field)** (`laziness_check3.zig`): `const A = struct { y: i32; pub
   const Bad = ThisDoesNotExistEither; };`, `Bad` never referenced. **Also fails.** Container-level
   declarations *inside* a struct are just as eager as fields.
3. **Function bodies, by contrast, genuinely are lazy** (`laziness_check2.zig`): an unreferenced,
   uncalled method whose body has a hard type error (`self.y = "not an i32";`) **compiles clean**.

So the precise, empirically confirmed rule for Zig 0.16 is: **struct field types and nested
container-level declarations are resolved as soon as the struct type itself is constructed — which
happens whenever the file/container declaring it is reached during analysis, regardless of whether
that specific type is ever used. Only *function bodies* are genuinely deferred until called.**

This directly contradicts doc 07 §2's central claim ("each shard loads only when a type in it is
referenced, because Zig analyses container-level declarations lazily"). The mechanism doc 07 relies
on protects unused *methods* (confirmed — see S-6's and this spike's `M0`..`M5` wrappers, which are
plain `pub inline fn`s), but not unused *types*.

Confirmed at full 25,000-type scale, twice:

- **`b-125x200`, error planted in `Type_25000` (shard 124 of 125, never referenced):** `zig build`
  **fails**, reporting exactly that error, after 10.2 s / 471 MB peak RSS — i.e., the compiler
  worked its way through the barrel far enough to reach and fully resolve a type in the very last,
  wholly unreferenced shard.
- Removing the deliberate error and rebuilding clean succeeds in a comparable 12.4 s / 578 MB (see
  table below) — consistent with "the error was caught as part of the same full-tree work that a
  normal build already does," not some separate, more expensive path.

### Build cost scales with total type count, not referenced type count — and sharding does not change that

All three variants generate and reference only 2 of 25,000 types from `main.zig`. If doc 07 §2's
laziness claim held, (a)/(b)/(c) would differ enormously (variant (a) forced to parse one 24 MB
file per build; (c) able to skip 1249 of 1250 shard files). They do not differ enormously — all
three cost is dominated by the same full-tree resolution:

| Variant | Cold build | Warm build (no change) | Incremental (real 1-line change to `main.zig`) |
|---|---|---|---|
| (a) 1 × 25,000 | **14.14 s**, 556 MB peak | 0.30 s, 17 MB | 3.72 s, 387 MB |
| (b) 125 × 200 (doc default) | **12.40 s**, 578 MB peak | 0.29 s, 17 MB | 3.79 s, 379 MB |
| (c) 1250 × 20 | **13.77 s**, 604 MB peak | 0.51 s, 16 MB | 4.18 s, 380 MB |

Cold-build wall time and peak memory are within ~13% of each other across a 62x difference in
shard count (1 file vs. 1250 files). Sharding granularity is not a meaningful lever here — the
dominant cost is resolving all 25,000 types' fields and all 150,000 `il2cpp.Method(rva, Fn)`
comptime instantiations (6 per type), which happens regardless of how the source is split into
files. (Peak RSS trending slightly *upward* with more shards, (c) > (b) > (a), is consistent with
per-file overhead from opening/parsing 1250 separate files rather than 1, but it's a small effect
next to the dominant cost.)

Warm (no-op) rebuilds are near-instant in all three (fully cached, ~0.3–0.5 s) — unsurprising and
not a useful data point on its own; included for completeness. The incremental number (a genuine
one-line content change to `src/main.zig`, forcing real re-analysis, not just a cache-hit check) is
more informative: ~3.7–4.2 s across all three, comfortably under doc 07 §10's <10 s budget for this
specific scenario — but note this still re-touches the same ~25,000-type barrel cost, just with a
warm on-disk cache for the parts that didn't change.

### On-disk size and line count

| Variant | `gen/` size | `gen/` file count | Total generated lines |
|---|---|---|---|
| (a) | 38.17 MB | 2 (`app.zig` + 1 shard) | 775,007 |
| (b) | 38.18 MB | 126 (`app.zig` + 125 shards) | 775,503 |
| (c) | 38.34 MB | 1251 (`app.zig` + 1250 shards) | 780,003 |

Total size and line count are essentially identical across variants (shard-file header boilerplate
— 4 lines/file — is the only per-shard cost, negligible even at 1250 files). `app.zig` itself is
~25,003 lines in every variant, matching doc 07 §2's "~25k lines" estimate almost exactly.

**Context supplied after this spike started:** the first real target game turned out to be
metadata v39 with 20,999 types and 135,617 methods — 6.46 methods/type on average. This spike's
synthetic 25,000 types × 6 methods is within a few percent of the real ratio and a plausible
upper bound on type count, which is good news for this spike's external validity.

### ZLS completion latency

**Not measured.** See Method above for the reasoning. Given the headline finding — that `app.zig`
being loaded at all appears to force full-tree type resolution — a ZLS number here would likely
have shown the *same* problem (ZLS re-uses the compiler's Sema for completion, so if `zig build`
can't stay lazy, ZLS almost certainly can't either), making the specific latency figure less
decision-relevant than the mechanism finding above. This should still be measured before the
emitter ships, ideally by someone building the LSP harness as dedicated work rather than a spike
extension.

## Decision

**This changes the design, not just a parameter.** Recommendations, in priority order:

1. **Doc 07 §2's laziness claim needs to be corrected or the module layout redesigned before the
   emitter is written**, per doc 13 R1's own stated trigger condition. The flat-barrel-of-25k-
   `pub const`-aliases shape, as specced, does not give "predictable per-type laziness" — it gives
   full-tree field/const resolution on every build that touches the `app` module at all, which in
   this measurement is ~12–14 s and ~550–600 MB for 25,000 types. For a real game at the same order
   of magnitude (v39: 21k types, 136k methods) this is a **fixed tax paid on every cold build and
   every incremental build that touches `app.zig`'s dependency chain**, not something
   `--max-decls-per-file` can tune away.
2. **`--max-decls-per-file` (200 in doc 07 §2.1 vs. 400 in doc 10 §2 — flagging the contradiction
   as instructed) is not the lever doc 07 assumed it was.** Sharding granularity changed cold-build
   time and peak RSS by roughly ±13% across a 62x range of shard count — noise next to the
   dominant full-tree-resolution cost. Recommend resolving the doc 07/doc 10 numeric contradiction
   in favor of whichever value is better for *other* reasons (file count / diff locality on
   regeneration, per doc 07 §2.1's own stated rationale) rather than performance, since performance
   doesn't discriminate between them at this scale.
3. **Splitting the barrel file itself would not fix this on its own.** The mechanism is "a struct
   type's fields/nested-consts are resolved as soon as the struct is constructed, and every type in
   `app.zig` gets constructed via its `pub const TypeXXXXX = @import(...).TypeXXXXX;` alias the
   moment `app.zig` is loaded as a module" — splitting `app.zig` into multiple barrel files would
   still load all of them if anything imports "the barrel" as a whole. A real fix needs one of:
   generating far fewer eagerly-resolved declarations per type (e.g., can the 6 `M0..M5`
   `il2cpp.Method(...)` instantiations be deferred somehow — inline functions alone stayed lazy in
   this spike, so a design where method *addresses* are computed inline in the wrapper function
   rather than via a container-level `pub const` might dodge part of this cost); restructuring the
   barrel so a type's *alias* doesn't force full construction of the aliased struct (needs a Zig
   expert / Zig-team consultation — this may not be achievable within the language as used here);
   or accepting the fixed cost and re-budgeting doc 07 §10's performance table around "one flat
   ~12–14 s / ~600 MB tax per cold build regardless of what's referenced," which may still be
   perfectly livable for a single-developer tool, just not the sub-linear scaling doc 07 implies.
4. Given (3), **whoever owns doc 07 should re-read this spike before finalizing §2**, ideally with
   a short, targeted follow-up spike specifically probing *why* the alias pattern forces
   construction (a minimal repro without game-shaped data, isolating whether it's the `@import(...)
   .TypeXXXXX` re-export idiom specifically, versus any container-level struct-typed constant) and
   whether an alternate idiom (e.g., a comptime-generated `switch` or a function-based lookup
   instead of one `pub const` per type) avoids it. That is follow-up work, not something this spike
   resolves.

## Caveats

- **ZLS completion latency was not measured at all** — see Method/Results. This is an open item,
  not a "fine either way" one, since doc 07 §10 makes ZLS p95 < 500 ms a named success criterion.
- The synthetic types are structurally uniform (every type: 2 fields, 6 methods, one cross-shard
  pointer). Real IL2CPP types vary hugely in field/method count; this spike says nothing about
  variance, only about the mechanism and its rough per-type cost.
- Peak RSS was measured as "the single largest one-process peak observed via 200 ms polling," which
  can under-count a very short-lived spike that occurs entirely between two polls, and reports one
  process's peak, not a sum across any concurrent worker processes (in this Zig version, compiling
  appears single-process for a project this size, but that wasn't independently verified against
  Zig's own multi-threading docs).
- The three standalone `laziness_check*.zig` repros pin down the *field vs. function-body* laziness
  distinction convincingly, but did not exhaustively test every declaration shape (e.g., an
  unreferenced top-level `var`, an unreferenced `pub fn` returning a type — i.e. a generic-style
  type factory — were not separately tested). The barrel's actual idiom
  (`pub const X = @import("f.zig").X;`) was tested directly and definitively at full scale, which
  is the case that matters.
- No attempt was made to determine whether a different Zig incremental-compilation mode (e.g. the
  experimental incremental compiler backend, if enabled some other way) changes this behavior —
  only the default `zig build` path, matching how the generated project's `build.zig` template
  (S-6) actually invokes the compiler, was measured.
- `--release=safe` builds were not separately re-measured for S-1 (S-6 already established the
  flag works); all S-1 numbers are Debug-mode builds, matching `b.standardOptimizeOption(.{})`'s
  default with no `--release` flag passed.
- Disk-size/line-count numbers are exact (computed by the generator itself while writing, not
  estimated or re-scanned), but reflect this spike's specific per-type template size (~30 lines),
  not doc 07's actual planned emitter output shape, which will differ once real doc comments, C#
  signatures, and field encoding rules (doc 07 §4) are added.

---

# Review

**Reviewed 2026-09-20. Measurements accepted; mechanism conclusion overturned.**

## The confound

Every laziness test above plants a **bare undeclared identifier** as the deliberate error —
`ThisTypeDoesNotExist_S1DeliberateError`, `x: DoesNotExist`, `pub const Bad = ThisDoesNotExistEither`.

That is an **AstGen-level** error. Zig parses and generates ZIR for every file reachable through
the import graph, eagerly, before any semantic analysis happens. "Use of undeclared identifier" is
resolved at that stage. So such an error fails the build whether analysis is lazy or not — the test
cannot distinguish the two hypotheses, and its failure is not evidence about laziness.

The fair test uses an error that can **only** surface in Sema: a field access on an identifier that
*is* declared. `?*_r.ThisTypeDoesNotExist` passes AstGen (`_r` is a real import) and fails only if
Sema actually analyses the declaration.

## Re-test, same file, same position, same scale

Two types appended to `gen/types/t0124.zig` in `b-125x200` (shard 124 of 125, the last one), both
re-exported through `gen/app.zig`, neither referenced by `src/main.zig`:

| Planted error | Stage it fails at | `zig build` |
|---|---|---|
| `bogus: ?*_r.ThisTypeDoesNotExist_SemaLevel` | Sema | **exit 0 — succeeds** |
| `bogus: ?*BareUndeclaredIdentifier` | AstGen | **exit 1 — fails** |

Identical file, identical nesting, identical 25,000-type tree. The only variable is the error kind.
Reproduced first in a 3-file minimal case, then at full scale.

**Conclusion: Sema-level laziness holds.** An unreferenced type's field types are not resolved.
Doc 07 §2's claim — that each shard's types are analysed only when referenced — is correct as
written for semantic analysis, which is the part that governs correctness.

What is *not* lazy is AstGen: every `.zig` file in the import graph is read and parsed on every
cold build regardless of what is referenced.

## What this changes, and what it doesn't

**The redesign trigger is not met.** [R1](../13-risks-and-open-questions.md#r1--the-zig-tree-is-too-big-to-be-usable-)
says to stop and redesign the module layout if per-file laziness doesn't work the way doc 07 §2
assumes. It does. **Do not redesign the module layout on the strength of this spike.** Recommendation 1
of the Decision section above is withdrawn.

This also matters for correctness, not just speed: because Sema is lazy, degraded types
([doc 03 §4.2](../03-architecture.md#42-degrade-dont-die)) and the inevitable long tail of
imperfect signatures in a 21k-type game cost nothing unless someone actually touches them. A
generated project stays buildable even where parts of it are wrong — which is exactly the property
the degradation strategy depends on.

**The practical conclusion survives, with a corrected cause.** Cold-build cost really is flat
across shard granularity (I reproduced 12.06 s against the reported 12.40 s for `b-125x200`), and
sharding really is not a performance lever — but because AstGen cost tracks **total source bytes**,
which sharding does not change, not because types are eagerly resolved. The lever for build time is
therefore **emitting less source** — i.e. filters and `--preset`
([doc 06 §6](../06-symbol-model.md#6-filtering)) — which is already R1's first listed fallback.

**On the numbers themselves: this is a pass, not a failure.** Measured against the project's own
budgets:

| Criterion | Budget | Measured | |
|---|---|---|---|
| [S5](../00-vision-scope.md#success-criteria) `zig build` | < 120 s | 12.4–14.1 s cold | **pass, ~9× headroom** |
| Doc 07 §10 incremental | < 10 s | 3.7–4.2 s | **pass** |
| [S6](../00-vision-scope.md#success-criteria) ZLS completion p95 | < 500 ms | ~127 ms at a default-preset barrel; 449–475 ms unfiltered (measured 2026-09-24, see below) | **pass** |

## What is still genuinely open

**ZLS.** It remains unmeasured, and it is now the *only* unresolved part of S-1 — but the reasoning
given above for deprioritising it ("ZLS re-uses the compiler's Sema, so if `zig build` can't stay
lazy, ZLS almost certainly can't either") rests on the overturned premise and does not hold.
`zig build` *does* stay lazy. ZLS's behaviour is an independent question, and ZLS is in fact the
risk that R1 is actually about — [G2](../00-vision-scope.md#goals) calls slow completion a P1 bug,
and build time was never the worry at this scale.

ZLS 0.16.0-dev is installed (see the path in
[the toolchain notes](../../README.md#toolchain-notes)). Measuring it needs a small stdio LSP
harness. **This should be done before the emitter ships**, and it is the one piece of S-1 that
still gates anything.

*Done 2026-09-24. See the next section.*

## Note on `--max-decls-per-file`

The doc 07 §2.1 (200) vs. doc 10 §2 (400) contradiction is real and correctly flagged. This spike
shows performance does not discriminate between them, so resolve it on diff-locality and
file-count grounds — unchanged from the write-up's own recommendation 2.

---

# ZLS completion latency — measured

**2026-09-24 · ZLS 0.16.0 (release) · Zig 0.16.0**

## Harness

`spikes/s1-sharding/zls-bench/` is a standalone .NET console app, not part of `il2zig.sln`. It
drives `zls.exe` over stdio LSP the way an editor does:

1. `initialize` with the spike project as the workspace root, then `initialized`. The only ZLS
   config is `zig_exe_path` (the pinned Zig) and `enable_build_on_save = false`.
2. `didOpen` on `src/main.zig`, with one probe line inserted inside `main()`.
3. **Cold:** request completion at `app.` repeatedly (100 ms apart) until the answer contains the
   whole barrel. The early answers are empty while ZLS runs the build runner to learn that `app` is
   a module.
4. **Warm:** for each of three probe sites, 30 × (full-text `didChange` of `main.zig`, then one
   `textDocument/completion`). That makes ZLS re-analyse the edited document each time, the way it
   does while someone types.

The probe sites are `app.` (the whole barrel), `app.<Type>.` (static members) and `b.` (instance
members of a local whose type is a barrel type).

Latency is measured on the client, from the request being written to the response being parsed.
That includes serialising and parsing the JSON response, so it is slightly pessimistic, which is
the right direction for a budget check. Repro:

```
cd spikes/s1-sharding/zls-bench
dotnet run -c Release -- <zls.exe> <zig.exe> ../b-125x200 30
```

## Results

**Synthetic names** (`Type_00001`, 10 characters), 25,000 types, the three variants from above:

| Variant | `app.` p50 / p95 / max | `app.Type_12500.` p95 | `b.` p95 | `app.` response | ZLS peak RSS |
|---|---|---|---|---|---|
| (a) 1 × 25,000 | 345 / 390 / 410 ms | 0.3 ms | 0.3 ms | 5.2 MB | 431 MB |
| (b) 125 × 200 | 363 / 425 / 428 ms | 0.3 ms | 0.4 ms | 5.2 MB | 432 MB |
| (c) 1250 × 20 | 352 / 381 / 382 ms | 0.3 ms | 0.4 ms | 5.2 MB | 467 MB |

**Realistic names.** Ethyrial's mangled `Namespace_Type` names average **30.6 characters** (max
114). Every item repeats its name four times (label, sortText, filterText, newText), so name length
drives response size. These runs are the (b) layout with every type renamed to
`Some_Namespace_Path_Type_NNNNN` (30 characters). Two runs each:

| Barrel size | `app.` p50 / p95 / max | member p95 | `app.` response | ZLS peak RSS |
|---|---|---|---|---|
| 25,000 types | 375 / 449 / 607 ms · 388 / 475 / 478 ms | 0.3–0.4 ms | 7.0 MB | 441 MB |
| 8,000 types | 108 / 126 / 126 ms · 105 / 128 / 160 ms | 0.3–0.4 ms | 2.2 MB | 143 MB |

**Cold open:** the first time ZLS ever sees a project it takes 9–15 s to produce the full `app.`
list. That is almost all ZLS compiling and running the build runner. Once that is cached, reopening
any variant takes **0.7–1.9 s**. This cost is paid once per project, not per keystroke.

## What it means

- **S6 passes.** S6 is defined "with default filters". Under any plausible default preset,
  Ethyrial's barrel holds 4,400–8,000 types (see the preset finding below), which gives **~127 ms
  p95, about 4× headroom**. Even the unfiltered worst case (all 21k types, realistic names) stays
  under 500 ms p95. It has little margin, though, and one sample reached 607 ms.
- **Only the whole-barrel `app.` list is expensive**, and it costs roughly **16 µs per type**.
  Member completion stays under a millisecond at every scale, because ZLS resolves one type's
  members lazily. The editor filters the `app.` list on the client as you keep typing (`app.Pla…`),
  so only the keystroke right after `app.` pays the cost.
- **Sharding is not a ZLS lever either.** (a), (b) and (c) are within noise of each other, which
  matches the build side. Resolve `--max-decls-per-file` on diff-locality grounds, as above.
- **The levers that do work, if a bigger game needs them:** a smaller barrel (filters) and shorter
  names. R1's fallback order stands, and nothing needs redesigning.
- **ZLS's own memory scales with barrel size** too: ~440 MB at 25k types, ~140 MB at 8k.

## Finding for M3: the `game` preset misses this game's code

Doc 06 §6 defines `--preset game` as `Assembly-CSharp*` + `Assembly-CSharp-firstpass*` +
`UnityEngine.CoreModule`. **Ethyrial has no `Assembly-CSharp.dll`.** Its game code is split across
assembly-definition assemblies: `Game.dll` (2,789 types, the largest image in the build),
`RPGLibrary.dll` (568), `AdministrationTools.dll`, `RPGAdministration.dll`, `PowerBooks.dll` and
others. So as written, the default preset would emit `UnityEngine.CoreModule` and none of the
game's own code.

Unity projects that use assembly definitions are common, so this isn't a quirk of one game. The
preset needs a rule that doesn't depend on the name `Assembly-CSharp`. One option is "every image
that isn't a known framework assembly" (`System*`, `Unity*`, `UnityEngine*`, `mscorlib`, `Mono*`,
`netstandard`, `Microsoft*`, …) + `UnityEngine.CoreModule`. On Ethyrial that is **8,045 types**,
which is the 8k barrel measured above. This is I-8's decision to make in M3, and
[Q4](../13-risks-and-open-questions.md#2-open-questions) now carries it.

## Caveats

- The types are synthetic: 2 fields and 6 methods each. That doesn't matter for the `app.` list,
  whose items are names only; the barrel lines carry no doc comments in doc 07 §2's shape either.
  Real types have more members, so `app.Foo.` lists will be longer than 9 items, but that stays
  per type and small.
- Measured on one machine, with no other editor load. ZLS was driven directly, not through VS
  Code. The editor adds its own rendering and filtering on top, which this does not measure.
- The unfiltered 25k case is close enough to budget that a game much bigger than Ethyrial, run
  with `--preset all`, would exceed it. That is a filtering problem, and R1's first fallback
  already covers it.
