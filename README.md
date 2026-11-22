# il2zig

Point it at a Unity IL2CPP binary + `global-metadata.dat`, get back a complete, buildable **Zig**
DLL-injection project where every game type, field and method is a real, typed, autocompleting
symbol.

```
il2zig generate --game "C:\Steam\steamapps\common\SomeGame" --out ./MyMod
```

```zig
const app = @import("app");
const PC = app.Game_PlayerController;

if (PC.get_Local()) |player| {
    player.fields.health = 100.0;
    PC.TakeDamage(player, 5.0);
}
```

**The design lives in [`docs/`](docs/README.md) and is ground truth.** Read
[`docs/README.md`](docs/README.md) first; it is the index and it states the four non-negotiables
every decision here is downstream of. Changing a design decision wants an
[ADR](docs/adr/), not a drive-by edit.

## Status

M0–M3 are done. M4 is partly done and is next. See
[`docs/12-roadmap.md`](docs/12-roadmap.md) for the milestones,
[`docs/verified-games.md`](docs/verified-games.md) for what has been checked against a real game,
and [`docs/spikes/`](docs/spikes/) for what has been measured.

| Milestone | State |
|---|---|
| M0 — foundations, fixture forge, spikes | Done |
| M1 — metadata reader (v39) | Done. Every row of the six bound tables matches Il2CppInspectorRedux on Ethyrial |
| M2 — binary discovery and method RVAs | Done. All 119,263 method code addresses match Il2CppInspectorRedux |
| M3 — symbol model | Done. `il2zig symbols` writes Ethyrial's whole model (20,999 types, 135,617 methods, 90,220 fields) in about 7 s. A 21-type spot check against Il2CppInspectorRedux found 0 mismatches over 382 fields and 1,097 method addresses |
| M4 — first working DLL | Emitter, `generate`, runtime library, templates, injector and compile gate are done. The live in-game test (T6) is not |

What runs today is `il2zig inspect --metadata <global-metadata.dat>` and `il2zig inspect --game
<dir>` (or `--binary`). Together they report inputs, schema, resolved index widths, table counts,
registration discovery and method resolution.

`il2zig symbols --game <dir> -o symbols.json` (or `--binary` with `--metadata`) builds the whole
symbol model and writes it as `symbols.json`, with the filter flags `--preset`, `--images`,
`--include`, `--exclude`, `--depth` and `--overload-naming` (doc 10 §2a). `diff` and `schema` still
report `IL2000 not implemented`.

### Generating a project

`il2zig generate --help` lists every flag. After `dotnet build il2zig.sln`:

```bash
./src/Il2Zig.Cli/bin/Debug/net9.0/Il2Zig.Cli.exe generate --game "C:\SteamLibrary\steamapps\common\SomeGame" --out ../MyMod
```

`--out` must be new, empty, or an existing generated project. The project depends on
[`zhook`](../zhook), looked up at `../zhook` relative to `--out` — put `--out` beside `zhook`, or
pass `--zhook <path>`. Then, in the project:

```bash
zig build
```

```bash
zig build inject
```

Regenerating is a bare `il2zig generate` inside the project directory; it re-reads `il2zig.toml`
and never touches `src/`.

## Layout

```
src/Il2Zig.Cli/          CLI entry point                      (doc 10)
src/Il2Zig.Core/         the pipeline: ingest → parse → resolve → model → emit  (doc 03)
src/Il2Zig.Runtime.Zig/  the hand-written Zig runtime support library, ships as lib/il2cpp/ (doc 09)
tests/Il2Zig.Fixtures/   the fixture forge — synthesises valid metadata + PEs   (doc 11 §2)
tests/Il2Zig.Tests.Unit/
schemas/                 one TOML per metadata version                          (doc 04, ADR-0002)
scripts/                 compile gate and pinned-Zig resolution                 (doc 11 §3)
spikes/                  scratch projects backing the docs/spikes/ write-ups
docs/                    the design
```

## Building

Requires the **.NET 9 SDK** and **Zig 0.16.0**.

```bash
dotnet build il2zig.sln
```

```bash
powershell -ExecutionPolicy Bypass -File ./test.ps1
```

`test.ps1` runs the unit/fixture/golden tiers. `-Gate` adds the compile gate over generated
projects — the single most valuable test in the project, and the one that catches a template that
no longer builds against the pinned Zig.

The runtime support library (doc 09) is a standalone Zig package and has its own test suite:

```bash
cd src/Il2Zig.Runtime.Zig
C:\zig-x86_64-windows-0.16.0\zig.exe build test
```

### Toolchain notes

- [ADR-0001](docs/adr/0001-generator-language.md) specifies .NET 10; only the .NET 9 SDK is
  installed on this machine and nothing in the design needs a .NET 10 feature, so
  `Directory.Build.props` targets `net9.0`. It is a one-line change when .NET 10 arrives.
- Zig is **pinned** (doc 08 §7). `scripts/zig.ps1` resolves it and refuses any other version; set
  `$env:IL2ZIG_ZIG` to override the search.
- The generated project depends on [`zhook`](../zhook) via a local path dependency — no network
  fetch. See [ADR-0006](docs/adr/0006-hooking-library.md).
