# 12 — Roadmap

Eight milestones. Each one ends in something you can **run**, not a layer you can admire.

Task IDs refer to the work-breakdown tables at the end of each component doc:
`M-*` [metadata](04-metadata-reader.md#9-work-breakdown) ·
`B-*` [binary](05-binary-analysis.md#8-work-breakdown) ·
`I-*` [IR](06-symbol-model.md#8-work-breakdown) ·
`E-*` [emitter](07-zig-emitter.md#12-work-breakdown) ·
`R-*` [runtime](09-runtime-library.md#10-work-breakdown) ·
`C-*` [CLI](10-cli-and-config.md#8-work-breakdown) ·
`T-*` [testing](11-testing.md#8-work-breakdown)

---

## Sequencing principle

**Build a walking skeleton first.** M1–M4 deliberately support *exactly one* metadata version and
*one* game, end to end, rather than building each layer completely before moving on. A narrow
vertical slice that produces a working DLL in week 6 surfaces every bad assumption in the design.
Breadth (20 schemas, every edge case) comes after, when it's cheap.

**The one version is v39, and the one game is
[Ethyrial: Echoes of Yore](verified-games.md)** (Unity 6000.3.11f1). This originally read "v31",
chosen before there was a game to point at; it changed on 2026-09-20 when the first real target
turned out to be v39. The principle is *exactly one version, validated against a real game* — and
a version we cannot check against a real file validates nothing. It is also already the right
scale: 20,999 types and 135,617 methods, within a few percent of the [S5](00-vision-scope.md#success-criteria)
budget, so the performance criteria get measured rather than extrapolated.

The single riskiest assumption in this whole plan is [S-1](07-zig-emitter.md#11-spikes) — whether
a 150k-symbol Zig tree is usable in an editor at all. **Resolve it in M0, before writing the
emitter.** If the answer is bad, the sharding strategy or the default filters change, and it's far
cheaper to learn that in week 1.

---

## M0 — Foundations & spikes

**Goal:** know the unknowns, and have somewhere to put code.

- Repo scaffold: `Il2Zig.Cli`, `Il2Zig.Core`, test projects, `test.ps1`.
- Pin Zig 0.16.x; `scripts/compile-gate.ps1` skeleton.
- **T-1, T-2** — fixture forge (metadata writer + synthetic PE), targeting **v39 only**.
- Run the spikes:

| Spike | Question | Blocks |
|---|---|---|
| [S-1](07-zig-emitter.md#11-spikes) | Is a 150k-decl Zig tree usable? What sharding? | The whole emitter design |
| [S-3](08-generated-project.md#6-debugging) | Does `-windows-msvc` give VS-debuggable PDBs? | Default target, README |
| [S-5](07-zig-emitter.md#11-spikes) | Does `align(1)` defeat natural alignment in `extern struct`? | Explicit-layout types |
| [S-6](08-generated-project.md#2-buildzig) | Does the `build.zig` template compile against pinned Zig? | Everything downstream |

Write each up in `docs/spikes/S-N-<topic>.md`: what you ran, the numbers, the decision.

**Done when:** the fixture forge emits a v39 metadata file + PE that round-trip, and all four
spike write-ups exist with decisions recorded.

---

## M1 — Metadata reader (one version)

**Goal:** `il2zig inspect` prints correct table counts for a real game.

- **M-1, M-2, M-3, M-4** — schema model, `StructReader`, header/tables, string blob.
- **M-5** — sanity checks `IL2001`–`IL2019`, with **T-3** broken fixtures.
- **M-7** — `Il2CppType` decoders.
- Hand-write `schemas/v39.toml`, including the `[header] entry` key from
  [ADR-0007](adr/0007-header-entry-shape.md).
- **C-2** — diagnostics infrastructure.

**Done when:** `il2zig inspect --metadata <the Ethyrial v39 file>` prints the TABLES section from
[doc 10 §4](10-cli-and-config.md#4-inspect) with numbers that match Il2CppDumper (or
Il2CppInspectorRedux — upstream Dumper stops around v31, so Redux is the reference here) on the
same file.

> Reproducing self-consistent counts is necessary but not sufficient; the cross-check against a
> second tool is the actual gate. **Met 2026-09-24:** every row of all six bound tables matches
> Il2CppInspectorRedux ([verified-games.md](verified-games.md#m1-independent-cross-check-of-the-metadata)).

---

## M2 — Binary & resolve

**Goal:** method RVAs that match a known-good dump.

- **B-1, B-2** — `PeImage`, ingest.
- **B-3, B-4, B-5** — data-scan discovery, export discovery, validation.
- **B-6** — field-offset mode detection.
- **B-7** — method VA resolution (`codeGenModules` path).
- **C-3** — full `inspect` report.

**Done when:** for a real game, `inspect` reports HIGH confidence, 64/64 method spot-check, and
100 randomly sampled method RVAs match Il2CppDumper's `script.json` exactly.

> This is the milestone where a mismatch means *stop and find out why*. Don't proceed to M3 with
> "most of them match" — the ones that don't are telling you something about module matching or
> minor-version selection.

---

## M3 — Symbol model

**Goal:** a complete, correct `symbols.json`.

- **I-1, I-2** — IR types, JSON round-trip, type-reference resolution.
- **I-3** — field offset adjustment ([S-2](spikes/S-2-valuetype-offsets.md) resolved: value-type offsets include the header).
- **I-4, I-5** — method classification, `RequiresRealMethodInfo`.
- **I-6, I-7** — naming, with **T-6** hostile-name corpus.
- **I-8** — filtering and presets.
- **I-9** — stable ids.
- **C-1** — arg parsing, `il2zig.toml`.

**Done when:** `il2zig symbols` on a real game produces a JSON whose type/field/method names and
offsets you can spot-check against dnSpy for 20 hand-picked types, with zero mismatches.

> **Met 2026-09-25**, against Il2CppInspectorRedux rather than dnSpy (dnSpy can't read an IL2CPP
> game without a third tool's dummy DLLs): 21 types, 382 fields, 1,097 method addresses, 0
> mismatches, with a negative control
> ([verified-games.md](verified-games.md#m3-gate-21-type-spot-check)).

---

## M4 — First working DLL 🎯

**The milestone that matters.** Everything before this is preparation.

- **R-1 … R-5** — `types.zig`, init, `api.zig` generation, logging, thread attach.
- **R-6, R-7** — class resolution, strings, arrays.
- **E-1 … E-9** — the emitter: files, identifiers, signature printer, types, methods, `klassOf`,
  module layout, `verify.zig`.
- **C-4** — `generate` orchestration.
- Templates: `build.zig`, `build.zig.zon`, `src/main.zig`, `src/mod.zig`, `.vscode/**`.
- **T-5** — compile gate wired up.
- **R-8, E-10** — `Method.hook` over [zhook](adr/0006-hooking-library.md) (zhook is already built
  and tested, so this is wiring, not implementation).
- Injector (`lib/inject/main.zig`).

**Done when (T6, manually):** you generate a project from a real game, `zig build`, `zig build
inject`, and the log shows: a field read with the right value, a static method called
successfully, and a hook firing. `zig build verify` is green.

Write it up. This is the proof the design works.

---

## M5 — Ergonomics

**Goal:** it stops being a demo and becomes pleasant.

- **B-9** — adjustor thunks and generic instantiations.
- **E-5** — enums with named members, degraded types.
- **E-11** — `new__…` construction helpers.
- **E-7** — static field accessors, nested types (needs [S-4](07-zig-emitter.md#11-spikes)).
- **R-9** — `verifyOffsets` startup check.
- Attribute decoding (v29 blob + pre-29 index table) for `[Obsolete]`/`[SerializeField]` in doc
  comments — cut this if it's fighting you; it's the lowest-value item on the list.
- Generated `README.md` §3 "the five things you'll want first"
  ([doc 08 §10](08-generated-project.md#10-generated-readmemd)) — **write this by hand against a
  real game first**, then templatise.

**Done when:** you can write a non-trivial mod against a real game without reaching for
Il2CppDumper's output.

---

## M6 — The version matrix

**Goal:** the thing this project exists for — never being blocked by a Unity update again.

- **M-8** — `il2zig schema import` from Unity headers.
- **M-6** — minor-version inference and scoring.
- **M-9** — schemas for 24.0–24.5, 27, 27.1, 27.2, 29, 29.1, 31, 35, 38, 39, and the 10x series.
- **T-7** — sample Unity games across versions.
- Fixtures for every schema; `inspect` correct on all of them.

**Done when:** every schema has a passing fixture, and importing from a freshly installed Unity
editor produces a schema that byte-matches a hand-written one.

> Do M6 **after** M4/M5, not before. Version breadth is worthless until the pipeline produces
> something useful, and the schema format will change once you've used it in anger.

---

## M7 — Regeneration & drift

**Goal:** survive game updates without re-learning the codebase.

- **I-10, C-5** — model differ, `regen-report.md`.
- **C-6** — `src/**` reference scan.
- **C-7, T-9** — idempotence and determinism.
- Tmp-swap safety, `gen/symbols.prev.json`, the non-empty-directory guard
  ([doc 10 §7.4](10-cli-and-config.md#74-safety)).

**Done when:** you regenerate against a genuinely updated build of a real game and the report's
"referenced by your code and REMOVED" section matches what the compiler then tells you.

---

## M8 — Optional extras

Only if you want them. None of these block anything.

- Proxy-DLL loader ([doc 08 §9](08-generated-project.md#9-proxy-dll-loading-m6-optional)) —
  **spike first**.
- `il2zig diff` as a standalone command.
- Explicit-layout (`union`) type support.
- Emitting `[SerializeField]`/attribute info into doc comments, if skipped in M5.
- A `--dummy-dll` passthrough to Il2CppDumper for the analysis workflow.

---

## Rough shape

Assuming steady part-time work by one or two people:

| Milestone | Relative effort | Cumulative |
|---|---|---|
| M0 | ▓▓ | 2 |
| M1 | ▓▓▓ | 5 |
| M2 | ▓▓▓▓ | 9 |
| M3 | ▓▓▓ | 12 |
| M4 | ▓▓▓▓▓▓ | 18 |
| M5 | ▓▓▓ | 21 |
| M6 | ▓▓▓▓ | 25 |
| M7 | ▓▓ | 27 |

M4 is the big one and it's where estimates go wrong — the emitter is a lot of fiddly detail and
the first live injection always takes longer than expected. Budget accordingly and don't
compress it by skipping `verify.zig`.

## What can run in parallel

With two people:

| Person A | Person B |
|---|---|
| M1 metadata reader | M0 fixture forge, then M2 PE reader + discovery |
| M3 symbol model | M4 runtime library (`lib/il2cpp/**`) — needs no IR at all |
| M4 emitter | M4 templates + injector + compile gate |
| M6 schemas | M7 regeneration |

The runtime support library ([doc 09](09-runtime-library.md)) is the best parallel work: it's
hand-written Zig with no dependency on any of the C# pipeline, it can be developed and tested
against a real game immediately with hand-written bindings, and it de-risks M4 substantially.
Start it in M1 if there's a spare pair of hands.
