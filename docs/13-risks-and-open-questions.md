# 13 — Risks & Open Questions

---

## 1. Risks, worst first

### R1 — The Zig tree is too big to be usable ⚠ **highest**

150k `pub inline fn` across a few thousand files may make `zig build` slow, ZLS unresponsive, or
both. If completion takes 4 seconds, the project has failed at its stated purpose no matter how
correct the offsets are.

- **Likelihood:** medium. **Impact:** fatal.
- **Mitigation:** [SPIKE S-1](07-zig-emitter.md#11-spikes) **in M0, before the emitter is written.**
- **Already partly mitigated** by the flat-type layout
  ([ADR-0004](adr/0004-zig-binding-shape.md)): one barrel lookup per type instead of a resolved
  namespace chain, and per-type shard laziness instead of per-namespace.
- **Fallbacks, in order:** tighter default filters (`--preset minimal`) → finer sharding →
  emit method wrappers only for types matching an include list, and addresses-only (`M.*`) for the
  rest → a `--symbols-on-demand` mode where you name the types you want.
- **Tell:** if S-1 shows per-file laziness doesn't work the way §2 of doc 07 assumes, stop and
  redesign the module layout before writing any emitter code.
- **Status after [S-1](spikes/S-1-sharding.md) (2026-09-20):** this trigger did **not** fire.
  Semantic analysis of an unreferenced type's fields really is deferred, confirmed at full 25k-type
  scale, so the doc 07 §2 layout stands. Cold builds come in at 12–14 s against a 120 s budget.
  The residual risk is entirely on the **ZLS** side, which is still unmeasured — and since
  [G2](00-vision-scope.md#goals) makes slow completion a P1 bug, that is the part of R1 that was
  always the real danger. Measure it before the emitter ships.
- **Status after S-1's ZLS measurement (2026-09-24):** R1 has **not materialised** at Ethyrial's
  scale. Member completion is under 1 ms. The whole-barrel `app.` list costs about 16 µs per type.
  That gives ~127 ms p95 at a default-preset barrel (~8k types) and 449–475 ms p95 unfiltered (21k
  types with realistic names), both under the 500 ms budget. What's left of R1 is "a much bigger
  game with `--preset all`", and the existing first fallback (filters) covers it. R1 stays on the
  list because the margin in the unfiltered case is thin.

### R2 — Silently wrong field offsets

The failure mode that destroys trust: a project that builds, runs, and corrupts memory.

- **Likelihood:** high without defences. **Impact:** severe.
- **Mitigation:** `verify.zig` `@offsetOf` assertions ([doc 07 §7](07-zig-emitter.md#7-layout-verification));
  hard-gate cross-sum checks ([doc 04 §6](04-metadata-reader.md#6-sanity-checks-hard-gates));
  the 64-method executable-section spot check
  ([doc 05 §5.4](05-binary-analysis.md#54-validation-mandatory-for-all-strategies));
  `LayoutStatus.Unknown` → `opaque{}` rather than a guess;
  `il2cpp.verifyOffsets` at runtime ([doc 09 §6](09-runtime-library.md#6-classzig)).
- **The rule:** wrong is worse than missing. Every ambiguity resolves toward emitting less.

### R3 — Field-offset mode detected backwards

A specific, high-probability instance of R2. `fieldOffsets` as pointers-vs-values
([doc 05 §6](05-binary-analysis.md#6-field-offset-mode-detection)) produces plausible garbage when
wrong.

- **Mitigation:** two independent heuristics that must agree, else hard-fail and demand
  `--field-offset-mode`. Fixtures for both modes. Any change to that function requires both.

### R4 — Zig breaks the templates

Zig makes breaking language and `std.Build` changes every minor release. A template that doesn't
compile is the most damaging possible bug, because it hits before anything else can be evaluated.

- **Mitigation:** pin `minimum_zig_version`; run the compile gate against the pinned version on
  every commit ([doc 11 §3](11-testing.md#3-the-compile-gate)); treat a Zig upgrade as a deliberate
  task with its own testing pass, never as an incidental change.
- **Specifically at risk:** `b.addLibrary` / `createModule` signatures, `callconv` spelling,
  `@cImport` (already deprecated in 0.16), `build.zig.zon` required fields, and `std.os.windows`
  surface (0.16 moved a lot of it to direct NtDll).

### R5 — Module ↔ image mismatch

Matching `Il2CppCodeGenModule` to `Il2CppImageDefinition` by index instead of by name produces a
project where every method resolves to the wrong assembly's code
([doc 05 §7](05-binary-analysis.md#7-method-address-resolution)).

- **Mitigation:** match by string, always; the executable-section spot check catches it; a test
  fixture with deliberately shuffled module order.

### R6 — Obfuscated or encrypted metadata

Some games encrypt `global-metadata.dat` or mangle the registration structs.

- **Likelihood:** depends entirely on which games you target.
- **Mitigation:** the `--decrypt` hook ([doc 03 §5.2](03-architecture.md#52-metadata-pre-processing));
  `--code-registration`/`--metadata-registration` manual overrides; good diagnostics that say
  *which* check failed so you know what you're up against.
- **Explicitly not mitigated:** we don't attempt general deobfuscation. If a game you care about
  needs it, that's a bespoke afternoon with IDA, and the result goes in the `--decrypt` switch.

### R7 — Scope creep into a general IL2CPP tool

Every component here has an obvious "and we could also…". DummyDll output, IDA scripts, other
languages, other platforms, a GUI.

- **Mitigation:** [doc 00 non-goals](00-vision-scope.md#non-goals) are load-bearing. The narrow
  scope is why this can be finished.

### R8 — Generic types are only approximately right

Open generic types have no single layout; IL2CPP computes instantiation layouts at runtime. Our
`List\`1` is an approximation with `?*anyopaque` where `T` would be.

- **Mitigation:** emit concrete instantiations where IL2CPP compiled them
  ([doc 05 §7.2](05-binary-analysis.md#72-generic-method-instantiations)); mark open generics
  `LayoutStatus.Approximate`; document `il2cpp.fieldOffset()` as the runtime escape hatch.
- **Accept:** this is a real limitation shared by every tool in this space. Don't burn a milestone
  on it.

### R9 — Value-type offset convention is wrong (resolved by S-2)

One subtraction ([doc 06 §4](06-symbol-model.md#4-field-offset-adjustment)) affects every struct in
every game.

- **Mitigation:** [SPIKE S-2](06-symbol-model.md#4-field-offset-adjustment), resolved before M4.
- **Status after [S-2](spikes/S-2-valuetype-offsets.md) (2026-09-24): resolved — the risk did not
  materialise.** Value-type offsets and `instance_size` are in the boxed convention, exactly as doc
  06 §4 assumed, so the single `- 16` is right for structs too. Confirmed on Ethyrial's metadata
  (every concrete value type's first field at raw 16, save one explicit-layout type at 16 + 128),
  in libil2cpp's own source (it subtracts `sizeof(Il2CppObject)` to address unboxed struct fields),
  and against Il2CppInspectorRedux for all 90,220 fields. Measured from the binary only, not in a
  running process; `verify.zig` and `il2cpp.verifyOffsets` (R2) remain the runtime check.

---

## 2. Open questions

Decide these before the milestone in the right-hand column.

| # | Question | Leaning | Decide by |
|---|---|---|---|
| Q1 | Should `Fields` flatten inherited fields, or nest `base: Parent.Fields`? | Flatten (matches runtime layout; one struct per type) | M4 |
| Q2 | Should generated wrappers be `inline fn` or `fn`? | `inline` — no frame, RVA folds into the call. Revisit if it bloats code size or hurts debuggability | M4 |
| Q3 | Emit `?*T` (nullable) or `*T` for reference-typed fields? | `?*T` — managed references really are nullable, and forcing the unwrap catches real bugs | M4 |
| Q4 | Default `--preset`? What does `game` select? | **Decided and closed (M3, 2026-09-24).** `game` stays the default; it selects every non-framework image + `UnityEngine.CoreModule` explicitly, never `Assembly-CSharp*` (Ethyrial has no such image — see [S-1's M3 finding](spikes/S-1-sharding.md#finding-for-m3-the-game-preset-misses-this-games-code)). `minimal` is the same non-framework set without `CoreModule`. Framework classification and its per-entry justification: [doc 06 §6.2](06-symbol-model.md#62-framework-image-classification). Measured on Ethyrial (v39, 162 images): `all` 20,999 types, `game` 8,334 types (57 images), `minimal` **7,277 types** (56 images) — over I-8's original "< 5k" acceptance target, because that target assumed an `Assembly-CSharp`-only game. **Tech-lead decision: keep the framework-image definition as measured, do not add a curated middleware glob list.** Ethyrial's extra types are genuinely non-framework vendored middleware (Sentry + shims, MagicaClothV2, Newtonsoft.Json, UniTask, UnityGLTF, OSA, ZLinq, DOTween), not a classification bug, and S-1 already measured ~127 ms ZLS p95 at the 8k-type `game` preset — comfortably under budget, so a curated list would be maintenance with no performance case. `--images` remains the escape hatch for a user who wants to hand-exclude a specific vendored dependency. I-8's acceptance criterion is revised accordingly: see [doc 06 §8](06-symbol-model.md#8-work-breakdown). | M3 (I-8), closed |
| Q5 | Does the 25k-line `app.zig` barrel itself need splitting? | No. S-1 measured ZLS: splitting the barrel can't help, because the whole-barrel list is the cost, and shard count makes no difference | Resolved (S-1, 2026-09-24) |
| Q6 | Should `il2zig` ship pre-built schemas, or require `schema import` locally? | Ship them; `import` is the fallback for new versions | M6 |
| Q7 | Attribute decoding — worth it? | Only for doc comments. Cut if it fights back | M5 |
| Q8 | Proxy-DLL loading — build it? | No, unless the injector proves insufficient | M8 |
| Q9 | Should the tool also emit a `script.json` compatible with IDA scripts? | No — Il2CppDumper already does, and compatibility is a maintenance tax | — |

---

## 3. Spike log

Every spike gets `docs/spikes/S-N-<topic>.md` with: the question, exactly what was run, the raw
numbers, and the decision. Write them even when the answer is boring — the reason a default is
what it is tends to be the first thing forgotten.

| ID | Question | Doc | Status |
|---|---|---|---|
| S-1 | Zig/ZLS scalability at 150k declarations | [spike](spikes/S-1-sharding.md) | ☑ resolved — build: laziness holds, 12–14 s cold vs a 120 s budget. ZLS (2026-09-24): member completion < 1 ms; `app.` p95 ~127 ms at a default-preset barrel, 449–475 ms unfiltered, vs a 500 ms budget |
| S-2 | Value-type field offset convention | [spike](spikes/S-2-valuetype-offsets.md) | ☑ resolved — value-type offsets and `instance_size` include the 16-byte header; doc 06 §4's formula unchanged. Outlier explained (`PaddedHeadAndTail`, explicit layout). All 90,220 Ethyrial fields agree with Redux |
| S-3 | MSVC target → VS-debuggable PDBs | [spike](spikes/S-3-pdb-debugging.md) | ◐ PDB emission confirmed for `-gnu`; VS resolution needs a human. Deferred — blocks nothing |
| S-4 | `il2cpp_class_get_static_field_data` availability | [07 §11](07-zig-emitter.md#11-spikes) | ☐ open — M5 |
| S-5 | `align(1)` on `extern struct` fields | [spike](spikes/S-5-align1.md) | ☑ resolved — `align(1)` works; `packed struct` ruled out |
| S-6 | `build.zig` template against pinned Zig 0.16 | [spike](spikes/S-6-build-template.md) | ☑ resolved — template builds after 6 one-line fixes |

---

## 4. Things that will surprise you

Collected from how tools in this space usually fail. None are design risks exactly; all are
afternoon-costing gotchas worth knowing in advance.

1. **Calling IL2CPP from an unattached thread** crashes. Every time. It's the first thing to check
   when a hook "randomly" crashes.
2. **`MethodInfo*` = null on shared generic code** crashes, and the stack trace points somewhere
   useless inside the runtime.
3. **`LoadLibrary` on an already-loaded DLL doesn't reload it** — it bumps a refcount. Your "fix"
   didn't apply; restart the game.
4. **Thread-static fields have a sentinel offset**, not a real one. In the binary it is the sign
   bit: `0x80000000 | offsetInThreadStaticBlock` (`0xFFFFFFFF` on open generic definitions); the
   runtime turns it into `-1` in `FieldInfo.offset`. Treat any negative raw offset on a static as
   the sentinel, never as an offset (doc 06 §4.1).
5. **Method pointer arrays contain nulls** for abstract/interface/icall/stripped methods. Normal,
   not an error.
6. **`ImageBase` in the PE header is a preference.** ASLR moves the module. Always work in RVAs
   plus the runtime `GetModuleHandle` result.
7. **`GameAssembly.dll` may not be loaded yet** when an early-injected DLL runs. Poll for it.
8. **Unity strips code.** A method visible in the metadata may have no compiled body at all; the
   metadata is generated before the linker runs.
9. **Metadata version numbers are not ordinal** past v31. `104 > 39` numerically and chronologically,
   but `35 > 31` while `106.1` is a *minor* of 106. Never do arithmetic on them.
10. **`zig fmt` will reformat your generated output** if you don't emit it pre-formatted, producing
    an infinite diff loop against your golden tests.
