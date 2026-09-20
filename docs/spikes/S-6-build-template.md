# S-6 — Does the `build.zig` template compile against pinned Zig?

**Status:** resolved   **Date:** 2026-09-20   **Zig:** 0.16.0

## Question

Doc 08 §2 ships a `build.zig` template and flags it `[SPIKE S-6]`: every `std.Build` API call
(`addLibrary`, `createModule`, `addTest`, `addRunArtifact`, `dependency`, …) has moved between Zig
releases, and a shipped template that doesn't compile is the most damaging bug this project can
have. Does the template, taken verbatim, compile clean against the pinned Zig 0.16.0? If not,
exactly what has to change?

## Method

Built `spikes/s6-buildzig/` as a faithful minimal instance of the generated project tree:
`build.zig`, `build.zig.zon`, `src/main.zig`, `src/mod.zig` (needed by `main.zig`, not explicitly
listed in doc 08 but required for it to compile), `lib/il2cpp/il2cpp.zig`, `gen/app.zig` +
`gen/types/t0000.zig` + `gen/types/t0001.zig` (two stub types, one per shard, to exercise the
cross-shard `_r.` reference pattern from doc 07 §2.2), `gen/verify.zig`, `lib/inject/main.zig`.

`build.zig`, `build.zig.zon`, and `src/main.zig` were taken **verbatim** from doc 08 §2–§4 and
fixed only as far as needed to compile. The `zhook` dependency is the real package at
`C:\Users\Julian\git\zhook` via a relative `.path` dependency, exactly as the template specifies.
Stub sources (the il2cpp shim, the two `gen/types/*.zig` files, `verify.zig`, the injector, and
`src/mod.zig`) were hand-written, sized to prove each module wires up and each build step runs —
not to match doc 07's real emitter output.

Commands run, in order, from `spikes/s6-buildzig/`:

```powershell
& "C:\zig-x86_64-windows-0.16.0\zig.exe" build
& "C:\zig-x86_64-windows-0.16.0\zig.exe" build verify
& "C:\zig-x86_64-windows-0.16.0\zig.exe" build inject
& "C:\zig-x86_64-windows-0.16.0\zig.exe" fmt --check .
Remove-Item -Recurse -Force .zig-cache, zig-out   # cold-build control
& "C:\zig-x86_64-windows-0.16.0\zig.exe" build --summary all
& "C:\zig-x86_64-windows-0.16.0\zig.exe" build verify --summary all
& "C:\zig-x86_64-windows-0.16.0\zig.exe" build --release=safe --summary all
```

Iterated on real compiler errors only — no API guessing. Cross-checked every disputed signature
against `C:\zig-x86_64-windows-0.16.0\lib\std\Build.zig` and `std\Build\Module.zig` directly.

## Results

**The template does not compile verbatim.** Six real, measured issues, all now fixed in
`spikes/s6-buildzig/`:

| # | File | What doc 08 has | What Zig 0.16.0 actually requires | How found |
|---|---|---|---|---|
| 1 | `build.zig.zon` | `.fingerprint = 0x9e3f1a2b4c5d6e7f` (an invented placeholder) | The specific value Zig computes for `.name = .MyMod`: `0xa08e4849d124dcce`. Doc 08 §3 anticipated this ("an invented fingerprint is a hard error… the generator … runs `zig build` once and reads the suggestion") — confirmed exactly as described. | `zig build` prints the correct value directly in the error |
| 2 | `build.zig` (formatting) | `b.standardTargetOptions(.{ .default_target = .{ ... } });` on 4 lines with the closing `} });` collapsed | `zig fmt` reformats this to put the nested `.default_target = .{` struct literal on its own line/indent level. The doc's hand-formatting is **not** `zig fmt`-clean. | `zig fmt --check .` failed on `build.zig` before reformatting |
| 3 | `build.zig` (formatting) | `run_inject.addArg("SomeGame.exe");              // filled in by the generator` (multi-space-aligned trailing comment) | `zig fmt` collapses the gutter-aligned comment to a single space | same `zig fmt --check` run |
| 4 | `src/main.zig` | Comment claims: *"`BOOL` is an enum in Zig 0.16 — you return `.TRUE` / `.FALSE`, not `windows.TRUE`."* Code: `return .TRUE;` | **`.TRUE` does not compile.** `windows.BOOL = Bool(c_int)` is `enum(Backing) { FALSE = 0, _ }` with `TRUE` declared as a `pub const` (`pub const TRUE: @This() = @enumFromInt(1);`), **not an enum field**. Zig's `.foo` enum-literal syntax only matches actual field names, so `.TRUE` fails with "no field named 'TRUE' in enum". `.FALSE` **does** work (it's a real field). Fix: `return windows.BOOL.TRUE;` (qualified decl access) or `.fromBool(true)`. | Real compile error: `error: no field named 'TRUE' in enum 'os.windows.Bool(c_int)'` |
| 5 | `lib/inject/main.zig` (not templated in doc 08, but doc 08 §8 sketches its shape) | Doc's sketch implies ordinary argv handling (`argsAlloc`-style) | **`std.process.argsAlloc` no longer exists.** Zig 0.16 replaced it with a `std.process.Init` (or the lighter `Init.Minimal`) passed as `main`'s first parameter; argv comes from `init.minimal.args.toSlice(allocator)`. This is a genuine Zig 0.16 stdlib break (part of the new `std.Io` interface rework — `std.fs.File` itself moved to `std.Io.File`), not a `std.Build` API break, but it blocks any template file that parses CLI args, which the injector must. | Real compile error: `root source file struct 'process' has no member named 'argsAlloc'` |
| 6 | (process-level, not code) | Doc 08 §2 implies `-Doptimize=ReleaseSafe`-style CLI usage (`standardOptimizeOption(.{ .preferred_optimize_mode = .ReleaseSafe })`) | **The CLI flag changed.** `zig build -h` no longer lists `-Doptimize=[mode]` as a project option at all (only `-Drelease=[bool]` from `standardOptimizeOption` is registered as project-specific under the hood, oddly not even surfaced as `-Doptimize` in help); the way to select a release mode from the command line in 0.16 is the **general** `--release=safe` \| `fast` \| `small` flag, separate from the per-project `-D` options. `-Doptimize=ReleaseSafe` is rejected outright: `error: invalid option: -Doptimize`. The generated `README.md`'s quick-start commands need to say `zig build --release=safe`, not `-Doptimize=ReleaseSafe`. | `zig build -Doptimize=ReleaseSafe` → `error: invalid option: -Doptimize`; `zig build -h` shows only `--release=[mode]` |

Everything else in the template — `b.dependency("zhook", ...)`, `zhook.module("zhook")`,
`b.createModule`, `il2cpp.addImport`, `b.addLibrary(.{ .linkage = .dynamic, ... })`,
`b.installArtifact`, `b.addExecutable`, `run_inject.addArg` / `.addFileArg` /
`.step.dependOn(b.getInstallStep())`, `b.addTest`, `b.addRunArtifact`, `dll.getEmittedBin()` — is
**verbatim-correct** against Zig 0.16.0's actual `Build.zig` signatures (cross-checked directly
against `std/Build.zig` lines 787–948 and `std/Build/Module.zig`).

After the six fixes:

| Command | Result |
|---|---|
| `zig build` (cold, `.zig-cache` + `zig-out` deleted) | **5/5 steps succeeded, zero output (zero warnings).** `MaxRSS` 223–235 MB per compile step. |
| `zig build verify` (cold) | **3/3 steps succeeded; 2/2 tests passed** (167–198 ms). Both hand-predicted `@offsetOf`/`@sizeOf` values for the stub types were correct on the first try — see the two `gen/types/*.zig` stub types and `gen/verify.zig`. |
| `zig build --release=safe` (cold) | 5/5 succeeded, `ReleaseSafe` mode confirmed in the build summary, zero warnings. |
| `zig build inject` | Builds both artifacts cleanly (5/7 steps succeed); the **run** step then genuinely executes the injector against `--process SomeGame.exe`, which — correctly, per the injector's own error handling — reports `process not found: 'SomeGame.exe' (ProcessNotFound)` and exits 1, since no such process exists in this environment. This is exactly "builds; does not actually inject into anything," as instructed. |
| `zig fmt --check .` | Clean, after fixing issues #2/#3 above. |

## Decision

**Ship the template, but not verbatim.** Fold these into `Il2Zig.Templates/build.zig` and
`src/main.zig`:

1. Compute the real fingerprint for the chosen package name at generation time (doc 08 §3 already
   anticipates this mechanism — S-6 just confirms it's the only viable approach; a fixed
   placeholder is a guaranteed hard error).
2. Run the shipped template through `zig fmt` once and check in the formatted version, not a
   hand-formatted approximation — see doc 11 §3's `zig fmt --check` gate, which would have caught
   both formatting deltas immediately.
3. Fix doc 08 §4's `DllMain` comment and code: replace `return .TRUE;` with
   `return windows.BOOL.TRUE;`. The claim "`BOOL` is an enum in 0.16 — you return `.TRUE` /
   `.FALSE`" needs a correction: only `.FALSE` is a real enum field; `TRUE` is a `pub const` and
   needs qualification.
4. Rewrite `lib/inject/main.zig`'s argument handling around `std.process.Init` /
   `Init.Minimal.args.toSlice()`, not `std.process.argsAlloc`. This affects the injector template
   specifically (doc 08 §8) and is worth a one-line callout in doc 08 §7 (Zig version policy)
   since it's a stdlib break, not a `std.Build` break — future Zig bumps could break this exact
   pattern again.
5. Fix the generated `README.md`'s quick-start section (doc 08 §10.2) to say
   `zig build --release=safe`, not `-Doptimize=ReleaseSafe`.
6. Add `zig build`, `zig build verify`, `zig fmt --check`, and (with a mocked/absent target
   process) `zig build inject` to the compile gate (doc 11 §3) exactly as already planned — S-6
   would have been caught automatically by that gate from day one.

No design-level change is needed elsewhere in doc 08. The template's overall shape (module graph,
step wiring, `.path` zhook dependency) is sound; every issue found was a syntax/API-surface
mismatch with a one-line fix, not a structural problem.

## Caveats

- Only `-target x86_64-windows-gnu` was exercised (the doc's default). `-msvc` was not built or
  tested — that's S-3's territory (explicitly skipped, needs a human at a debugger) and out of
  scope here.
- The stub `gen/` content (2 types, 2 methods each) is not representative of a real 25k-type/
  150k-method tree — that scale question is S-1's, not S-6's. S-6 only establishes that the
  **build graph shape** compiles; it says nothing about compile time or memory at scale.
- `lib/inject/main.zig`'s WinAPI surface (`CreateToolhelp32Snapshot`, `OpenProcess`,
  `VirtualAllocEx`, etc.) was hand-written with raw `extern "kernel32"` declarations, since none of
  those APIs exist in `std.os.windows` in 0.16 (confirmed via `grep` over
  `lib/std/os/windows.zig` — zero matches). This compiles and runs correctly against a
  non-existent process (the "safe" negative case), but the actual `LoadLibraryW`-succeeds path
  (injecting into a real running game) was **not exercised** — doing so was explicitly out of
  scope ("do not actually inject into anything").
- The `windows.BOOL.TRUE` vs `.TRUE` finding was confirmed by the compiler's exact error message,
  not inferred from documentation — but doc 08's own comment about *why* (`enum` semantics) was
  otherwise accurate; only the literal-syntax claim was wrong.
- `zig build --release=safe` was smoke-tested for a successful compile; it was not verified that
  `ReleaseSafe`-specific behavior (e.g., safety checks in the emitted binary) is otherwise correct
  — that's implicit in Zig's own test suite, not something this spike re-verifies.
