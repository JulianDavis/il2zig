# 10 — CLI, Config & Regeneration

**Owns:** `Il2Zig.Cli/`, `Il2Zig.Core/Emit/Report/`

---

## 1. Commands

```
il2zig generate   [inputs] [filters] [output]    generate or regenerate a project
il2zig inspect    [inputs]                       identify, validate, report — write nothing
il2zig symbols    [inputs] [filters] -o x.json   emit symbols.json only (§2a)
il2zig diff       a.json b.json                  drift report between two symbol models
il2zig schema import --unity <dir>               derive a version schema from a Unity install
il2zig schema list                               known schemas + what verified them
```

`generate` is the one you'll use. `inspect` is what you run first when something is wrong, and it
must be fast (no emit) and verbose.

## 2. `generate`

```
il2zig generate --game "C:\Steam\steamapps\common\SomeGame" --out ./MyMod
il2zig generate --binary GameAssembly.dll --metadata global-metadata.dat --out ./MyMod
```

### Inputs
| Flag | Meaning |
|---|---|
| `--game <dir>` | Game install directory; finds the binary and metadata ([doc 05 §2](05-binary-analysis.md#2-ingest)) |
| `--binary <file>` | `GameAssembly.dll` |
| `--metadata <file>` | `global-metadata.dat` |
| `--decrypt <profile>` | Metadata pre-processing profile ([doc 03 §5.2](03-architecture.md#52-metadata-pre-processing)) |

### Version & discovery overrides
| Flag | Meaning |
|---|---|
| `--force-version <v>` | Skip inference, use this schema (`24.3`, `29.1`, `106.1`) |
| `--code-registration <va>` | Skip discovery for `Il2CppCodeRegistration` |
| `--metadata-registration <va>` | Ditto |
| `--field-offset-mode pointers\|values` | Override the §6 heuristic |
| `--allow-low-confidence` | Write output even when validation is unhappy |

These five persist to `il2zig.toml`'s `[override]` table (C-1) — doc 10 §3's sample doesn't show
one because none of them are set in that example; every field is `null`/absent when unused.

### Filters ([doc 06 §6](06-symbol-model.md#6-filtering))
| Flag | Meaning |
|---|---|
| `--preset game\|all\|minimal` | Default `game` — see [doc 06 §6.1](06-symbol-model.md#61-presets-and-q4s-decision) for exactly what each one selects |
| `--images <glob,...>` | Assemblies to include; unset uses the preset's own image rule |
| `--include <glob,...>` / `--exclude <glob,...>` | Type-level filters |
| `--depth none\|signatures\|transitive` | What happens to referenced-but-excluded types |

### Output
| Flag | Meaning |
|---|---|
| `--out <dir>` | Project directory (created if absent) |
| `--name <ident>` | DLL name; default from the game exe |
| `--process <exe>` | Target process for `zig build inject`; default from the game exe |
| `--max-decls-per-file <n>` | Default 400 |
| `--overload-naming auto\|always` | Default `auto` |
| `--no-hooks` | Skip the zhook dependency and the `M.*.hook` machinery |
| `--zhook <path>` | Where the zhook package lives; default `../zhook` relative to `--out` |
| `--keep-lib` | Don't overwrite `lib/` |
| `--dry-run` | Report what would be written; write nothing |

All of these are persisted to `il2zig.toml` on first generation, so subsequent runs are just
`il2zig generate` in the project directory.

**`--preset` supplies `include`/`exclude`/`depth`** (decided M3). Each preset's values are in
[doc 06 §6.1](06-symbol-model.md#61-presets-and-q4s-decision), e.g. `all` means `depth transitive` and
no excludes. An explicit `--include`/`--exclude`/`--depth` wins, whatever order the flags are in.
`--images` replaces only the preset's image rule. `--preset custom` is legal only with `--images`
(`IL2243` otherwise).

## 2a. `symbols`

```
il2zig symbols --game "C:\Steam\steamapps\common\SomeGame" -o symbols.json
il2zig symbols --binary GameAssembly.dll --metadata global-metadata.dat --preset all -o all.json
```

Runs ingest → metadata → resolve → model → naming (over the unfiltered model) → filter, and
writes `symbols.json` (lossless, `SymbolsJson`). Written in M3. What the doc left open, decided
then:

- **Flags.** It accepts the §2 inputs, the version/discovery overrides, the filters,
  `--overload-naming` (it changes the names in the JSON), and `-o <file>` / `--out <file>` for the
  output **file**. The project-only output flags (`--name`, `--process`, `--max-decls-per-file`,
  `--no-hooks`, `--zhook`, `--keep-lib`, `--dry-run`) are rejected with `IL2261`. `symbols` does
  not read or write `il2zig.toml`.
- **Overrides that do nothing yet are refused, not ignored.** `--decrypt`, `--force-version`,
  `--code-registration` and `--metadata-registration` are refused with `IL2000` (exit 1), because
  nothing downstream implements them. `--field-offset-mode` is passed to discovery.
  `--allow-low-confidence` is accepted, but discovery either validates a candidate or fails, so it
  has nothing to let through yet.
- **Inputs.** It needs `-o` and both files: `--game`, or `--binary` together with `--metadata`
  (`IL2263`). `--binary` together with `--metadata` is used as given. `--game` with only one of
  them overrides that one: `--metadata` is paired with the directory's `GameAssembly.dll`, and
  `--binary` with the metadata the scan finds.
- **Output.** The JSON's `diagnostics` holds every diagnostic of the run (metadata, resolve,
  build, naming), not only the model builder's. The file is written to a temp file beside the
  target and renamed over it, so a failed run leaves no partial file and keeps a previous one
  (`IL2300`, exit 6).
- **Console.** Diagnostics at `Warning` and above go to stderr in §6's format. `Info` is counted
  but not printed (doc 03 §4.1, and there is no `-v` yet). A summary goes to stdout: inputs with
  hashes, registration, model counts, `LayoutStatus` counts, per-`Emission` type counts, output
  path and size, and elapsed time.
- **Exit codes** are §5's. Any stage-3 failure is 5, as it is for `inspect`, including `IL2150`
  (ambiguous field-offset mode) and `IL2151` (TypeIndex width mismatch).

## 2b. `generate` — what C-4 decided (M4)

- **Same pipeline as `symbols`** (stages 1-4 are shared code), then the Zig emitter, the
  template scaffold, `il2zig.toml` and `README.md`. The same five overrides are refused with
  `IL2000`, and so is `--no-hooks` (the runtime library doesn't honour it yet).
- **Config merge.** With an `il2zig.toml` in `--out`, a toml value is kept unless its flag is
  given on the command line. Input and zhook paths are stored absolute: CLI paths are resolved
  against the working directory, relative paths in a hand-edited toml against the project.
  `--force` is never persisted.
- **Defaults.** `--name`/`--process` come from the `<Name>_Data` folder when `--game` is used;
  the name is made a legal Zig identifier (`Some Game` → `Some_Game`). Without `--game`, both
  must be given.
- **Regenerate command.** Every generated file's header and the README say `il2zig generate`
  (from the project directory), whatever the first run's flags were. The toml holds the flags, and
  a constant header keeps `gen/**/*.zig` byte-identical across runs (§7.3). For the same reason
  `generate` writes `symbols.json`'s provenance with that constant command and no timestamp
  (`GeneratedAtUtc` is null). The run time goes in `README.md`, which is outside `gen/`.
  `il2zig symbols` still records its real command line and time.
- **Idempotence (C-7).** With unchanged inputs, all of `gen/**` is byte-identical across runs, and
  so is the whole project except `README.md`. A flagged first run and a flagless rerun match too.
  `symbols.prev.json` first appears on the second run. `GenerateCommandTests` pins this on a fixture;
  `IdempotenceTests` (integration, `test.ps1 -Gate`) checks it over Ethyrial. The "empty report"
  half of the §8 acceptance waits for C-5's `regen-report.md` (M7).
- **Write order** (§7.4). The scaffold renders into a temp directory and `gen/` into `gen.tmp/`.
  Nothing in `--out` is touched until both are complete. Then the scaffold is copied under doc 08
  §1.1's ownership rules, `gen/` is swapped via `gen.old/`, and the toml and README are written.
  An IO failure anywhere is `IL2300`, exit 6. A leftover `gen.old/` with no `gen/` (a crash
  between the two moves) is moved back before the next run starts.
- **Ownership.** `src/**` and `.vscode/**` are written only if absent. `build.zig`,
  `build.zig.zon`, `.gitignore` and `.gitattributes` also get a `.new` sibling when the template
  differs (`IL2301`, Info). `lib/**` is replaced unless `--keep-lib`. The previous
  `gen/symbols.json` becomes `gen/symbols.prev.json` (`IL2302`, Info). A non-empty `--out` with
  no toml is refused with `IL2264` (exit 1) unless `--force`.
- **`src/mod.zig`** is filled once, on first generation, from the first game-image type (by
  stable id) that offers both a static self-returning accessor with a readable field and a
  hookable instance method. If none does, the first type offering either is used. The detour
  forwards to `original()`, so the example is safe to inject unchanged.

## 3. `il2zig.toml`

```toml
# Written by il2zig. Edit freely — it is the source of truth for regeneration.
[project]
name       = "MyMod"
process    = "SomeGame.exe"
zig        = "0.16.0"
fingerprint = "0x9e3f1a2b4c5d6e7f"

[input]
game     = 'C:\Steam\steamapps\common\SomeGame'
binary   = 'GameAssembly.dll'
metadata = 'SomeGame_Data/il2cpp_data/Metadata/global-metadata.dat'

[select]
preset  = "game"
# images is unset: "game" derives its image list from doc 06 §6.1/§6.2 (every non-framework
# image + UnityEngine.CoreModule) rather than a fixed name like Assembly-CSharp*, which most
# asmdef-split projects (e.g. Ethyrial) don't have. Set images explicitly to override the preset.
include = ["*"]
exclude = ["*<>c*", "*__DisplayClass*"]
depth   = "signatures"

[emit]
max_decls_per_file = 400
overload_naming    = "auto"
hooks              = true

# Recorded for provenance; not inputs.
[last-run]
tool_version     = "0.4.1"
generated        = "2026-09-20T09:14:02Z"
metadata_version = "31"
schema           = "v31"
binary_sha256    = "9f2a1c…"
metadata_sha256  = "c410ab…"
discovery        = "data-scan"
confidence       = "high"
```

## 4. `inspect`

The diagnostic command. Writes nothing; prints everything.

```
$ il2zig inspect --game "C:\...\SomeGame"

INPUTS
  binary    GameAssembly.dll            412.3 MB  PE32+ x64  imageBase 0x180000000
  metadata  global-metadata.dat          84.1 MB  sanity OK  version 31

SCHEMA
  selected  v31            (score 245; next best v29.1 scored 60)
  source    unity-header — Unity 2022.3.33f1
  features  codeGenModules metadataUsages=no attributeDataBlob returnParameterToken

TABLES
  typeDefinitions     24,617      methods    183,921      fields    141,802
  images                  71      strings     4.2 MB      literals   88,430
  cross-sum checks    PASS (IL2012–IL2015)

REGISTRATION
  strategy            data-scan
  codeRegistration        0x1810B8A20   codeGenModulesCount=71 == images ✓  self-ref ✓
  metadataRegistration    0x1810B4160   typeDefinitionsSizesCount=24617 ✓
  fieldOffsets            pointers
  method spot-check       64/64 in executable sections (100%)
  confidence              HIGH

METHODS
  with code           171,617
  no code              12,304   (abstract 8,120 · interface 3,004 · icall 977 · stripped 203)
  adjustor thunks       4,882
  generic instances    21,044

WARNINGS
  IL2020  1,204 non-UTF8 identifiers (obfuscated names) — will be emitted as @"…" escapes
```

Every number here is one someone will ask for in a bug report. Print them all.

## 5. Exit codes

| Code | Meaning |
|---|---|
| 0 | Success |
| 1 | Usage error |
| 2 | Input not found / unreadable / not a PE32+ x64 image |
| 3 | Success, but with `Degraded` diagnostics (output written) |
| 4 | Metadata parse failure (sanity, version, table checks) |
| 5 | Registration discovery failure |
| 6 | Emit failure (disk, template) |

## 6. Diagnostics

Format:

```
warning IL2020: 1,204 identifiers are not valid UTF-8
  --> global-metadata.dat: string blob
  These are almost certainly obfuscated names. They will be emitted as @"…" escapes with
  the raw bytes in a doc comment. Use --exclude to drop the types entirely.
```

Code ranges, fixed:

| Range | Area |
|---|---|
| `IL2001`–`IL2099` | Metadata reading ([doc 04 §6](04-metadata-reader.md#6-sanity-checks-hard-gates)) |
| `IL2100`–`IL2199` | Binary / discovery ([doc 05](05-binary-analysis.md)) |
| `IL2200`–`IL2299` | Symbol model / naming |
| `IL2300`–`IL2399` | Emit |
| `IL2400`–`IL2499` | Regeneration / drift |

There is no range for the CLI itself. `IL2000` (a command or flag this build cannot honour yet, or
an unknown command) sits just below the metadata range and lives in `Il2Zig.Cli/CliDiagnosticCodes.cs`.
Argument errors use the config codes in the symbol-model block: `IL2243`/`IL2244` for a bad
preset or depth, and `IL2261`–`IL2263` for an unknown flag, a bad value, or a missing argument.

`inspect` still prints `Diagnostic.ToString()` (`IL2020 message [context]`) rather than the
format above; `symbols` uses the format above.

Rules: every code appears in exactly one place in the source; every code has a test that triggers
it; every `Error` and `Degraded` code has a **suggestion line** telling you what to do next. A
diagnostic without an actionable suggestion is an unfinished diagnostic.

## 7. Regeneration

The workflow that makes this tool worth keeping. The game updates; you re-run `il2zig generate`
in the project directory; you get told exactly what changed.

### 7.1 What happens

1. Load the previous `gen/symbols.json` (if present) as `before`.
2. Run the full pipeline → `after`.
3. Write `gen/**` and `lib/**`. **Never touch `src/**`.**
4. Diff `before` vs `after` by stable id ([doc 06 §7](06-symbol-model.md#7-stable-ids)).
5. Write `regen-report.md`.
6. Print a summary and exit 3 if anything the user's code depends on disappeared.

### 7.2 `regen-report.md`

```markdown
# Regeneration report — 2026-09-20 09:14 UTC

GameAssembly.dll  9f2a1c… → 3b77de…
global-metadata.dat v31 → v31    (no schema change)

## Summary
  types    24,617 → 24,690   (+81 −8)
  methods 183,921 → 184,402  (+602 −121)
  moved   171,402 methods changed RVA (expected — the binary was rebuilt)

## ⚠ Referenced by your code and REMOVED (3)
  Game.PlayerController.TakeDamage(float)          src/mod.zig:41, src/mod.zig:52
  Game.Inventory.AddItem(Item, int)                src/combat.zig:88
  Game.UI.HudController.SetHealthBar(float)        src/hud.zig:12

## ⚠ Referenced by your code and SIGNATURE CHANGED (1)
  Game.PlayerController.Heal
    before: public void Heal(float amount)
    after:  public void Heal(float amount, bool overheal)

## ⚠ Field offsets moved on types your code uses (2)
  Game.PlayerController.health   0x08 → 0x0c
  Game.PlayerController.target   0x10 → 0x18

## Added (602 methods, 81 types) — collapsed, see symbols.json
## Removed elsewhere (118 methods, 8 types) — collapsed
```

**The "referenced by your code" sections are the whole point.** Produce them by grepping `src/**`
for the generated identifiers: for each removed/changed symbol, search for its emitted Zig name
(and its escaped `@"…"` form) as a whole word. A regex scan over a few thousand lines of user code
is instant and does not require parsing Zig.

It will have false positives (a comment mentioning the name) and false negatives (a name reached
through an alias). Both are fine: this is a *lead generator*, not a compiler. Say so in the report
header so nobody trusts it more than it deserves. The compiler is the actual backstop — a removed
method is a build error.

### 7.3 Ordering guarantee

Regeneration must be **idempotent**: running it twice with unchanged inputs produces byte-identical
`gen/**` and an empty report. Test this explicitly — it's the cheapest possible detection of
nondeterminism in the emitter ([doc 07 §9](07-zig-emitter.md#9-determinism--formatting)).

### 7.4 Safety

- Refuse to write into a non-empty directory that has no `il2zig.toml`, unless `--force`. This
  prevents the "generated into my source tree and blew away `gen/`" accident exactly once, which
  is all it takes.
- Write to `gen.tmp/`, then swap. A crash mid-emit must not leave a half-written tree that
  compiles into nonsense.
- Back up the previous `gen/symbols.json` to `gen/symbols.prev.json` so `il2zig diff` works even
  if regeneration is run twice.

## 8. Work breakdown

| Task | Size | Acceptance |
|---|---|---|
| C-1 Arg parsing + `il2zig.toml` round-trip | S | Every flag persists and reloads |
| C-2 Diagnostics infrastructure + codes | M | Every code has a triggering test |
| C-3 `inspect` report | M | Output matches §4 on a real game |
| C-4 `generate` orchestration + tmp-swap | M | Crash mid-emit leaves the old tree intact |
| C-5 Model differ → `regen-report.md` | M | Crafted before/after pair produces the expected sections |
| C-6 `src/**` reference scan | S | Finds usages in a hand-written `mod.zig`; documented as best-effort |
| C-7 Idempotence test | S | Two runs byte-identical, empty report |
