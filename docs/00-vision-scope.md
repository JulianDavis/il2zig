# 00 — Vision & Scope

> **Context:** this is a private, single-user project. It runs on one Windows x86-64 PC, against
> Windows x86-64 game builds, for the author's own use. It is never distributed. Nothing in these
> docs should be designed for hypothetical third-party users, packaging, or release engineering.
> When in doubt, pick the simpler thing that works on this machine.

## The problem

Writing a native mod/tool for a Unity IL2CPP game today looks like this:

1. Run Il2CppDumper to get `DummyDll/` and `script.json`, open the dummies in dnSpy, read
   signatures by eye.
2. Hand-write a C++ header declaring the handful of structs you care about, hand-counting
   padding bytes to hit the right field offsets.
3. Hand-write `typedef`s for each method pointer, hand-copying RVAs out of the dump.
4. Get one offset wrong, crash, and spend an evening finding it.
5. The game updates. Every offset moves. Go to step 1.

Il2CppInspector's **DLL injection workflow** solved steps 2–4 beautifully — it emits a complete
C++ project where every game type is a struct and every game method is a callable function — but:

- it is **stalled** at Unity 2021.1 / metadata v27, while shipping games are on metadata **39–110**;
- the output is **C++** wrapped in `.vcxproj`/`.sln` files that are a pain to retarget or script;
- it does nothing about step 5 — regeneration tells you nothing about what moved.

The maintained fork ([Il2CppInspectorRedux](https://github.com/LukeFZ/Il2CppInspectorRedux)) fixes
version support but is still C++-only and still silent about drift.

## The product

A single CLI binary:

```
il2zig generate --binary GameAssembly.dll --metadata global-metadata.dat --out ./MyMod
```

…produces `./MyMod`: a ready-to-build **Zig** DLL project in which

```zig
const app = @import("app");
const PC = app.Game_PlayerController;   // flat type names: Namespace_Type

// full tab-completion, hover docs showing the original C# signature
if (PC.get_Local()) |player| {
    player.fields.health = 100.0;
    PC.TakeDamage(player, 5.0);
}
```

just works, and

```zig
_ = try PC.M.TakeDamage.hook(&myTakeDamage);

fn myTakeDamage(self: *PC, amount: f32, mi: ?*const MethodInfo) callconv(.c) void {
    log.info("blocked {d} damage", .{amount});
    PC.M.TakeDamage.original()(self, 0.0, mi);   // `original` is typed, not a void*
}
```

hooks it.

`zig build` → `MyMod.dll`. Inject it, or build it as a proxy DLL and let the game load it.

## Goals

**G1 — Zero-to-working in one command.** Given a binary and a metadata file, the output directory
builds with `zig build` and produces a loadable DLL with no hand edits.

**G2 — Symbols you can discover by typing.** The point of this project is the editor experience.
Namespaces nest, types complete, methods show parameter names and the original C# signature on
hover. If ZLS is slow or completion is wrong, that is a P1 bug, not a polish item.

**G3 — Current and future IL2CPP versions.** Support metadata 24 → 110, and make adding v111 a
matter of dropping in a schema file ([ADR-0002](adr/0002-declarative-version-schema.md)) —
auto-derived from a local Unity install.

**G4 — Survive game updates.** Regeneration preserves your code and emits a **drift report**:
methods added/removed/renamed, field offsets that moved, signatures that changed. This is the
feature that turns a one-off toy into something you keep using.

**G5 — Zig, properly.** Not "C with Zig syntax". `extern struct` for ABI layout, comptime for the
binding machinery, typed function pointers for hooks, `@embedFile` for bulk data, `build.zig` as
the only build file.

## Non-goals

Explicitly out of scope. Say "no" to these.

| Non-goal | Why |
|---|---|
| **Any platform but Windows x64** | [ADR-0005](adr/0005-windows-x64-only.md). No ARM, Linux, Android, iOS, Switch, WebGL, or 32-bit. |
| **A .NET decompiler / `DummyDll` output** | Il2CppDumper already does this well; keep using it alongside. |
| **IDA / Ghidra / Binary Ninja scripts** | Il2CppInspectorRedux is better at this than we will be. |
| **A GUI** | CLI + a config file. |
| **Packaging, installers, release CI, versioned downloads** | Private project. `dotnet publish` to a folder on the PATH is the whole distribution story. |
| **Recompiling C# back into the game** | Wildly out of scope. |
| **Automatic decryption of obfuscated `global-metadata.dat`** | A per-game arms race. There's a hook where a decrypt function can be dropped in ([doc 03 §5.2](03-architecture.md#52-metadata-pre-processing)); no general solution is attempted. |
| **C++ output** | Zig-only keeps the emitter small and honest. |
| **`.vcxproj` / `.sln` generation** | [ADR-0003](adr/0003-no-msbuild-project-files.md). |

## Success criteria

Concrete and testable. These are the 1.0 bar.

| ID | Criterion | How it is measured |
|---|---|---|
| S1 | Generated project builds clean | For every fixture, `zig build --release=safe` exits 0 with no warnings. (Not `-Doptimize=ReleaseSafe` — the template passes `.preferred_optimize_mode`, which makes Zig 0.16 register `-Drelease` instead of `-Doptimize`, and `-Doptimize=…` is then rejected outright. Measured: [S-6](spikes/S-6-build-template.md).) |
| S2 | Layout correctness | `zig build -Dverify-layout=true` runs `@offsetOf` assertions for every emitted type against the metadata-derived offsets; 0 failures |
| S3 | Version coverage | Metadata 24, 24.1–24.5, 27, 27.1, 27.2, 29, 29.1, 31, 35, 38, 39 and the 10x series all parse and emit; each has a fixture |
| S4 | It actually works in a real game | Inject into a real Unity x64 game: call a method, read a field, install a hook, see the log line. This is the only criterion that really matters. |
| S5 | Codegen throughput | A 150k-method / 25k-type app generates in **< 60 s** and the result `zig build`s in **< 120 s** |
| S6 | Editor responsiveness | ZLS completion at p95 **< 500 ms** inside a generated project of the size in S5, with default filters |
| S7 | Drift report accuracy | On two builds of the same game, the report's added/removed/moved sets exactly match a ground-truth diff of the two `symbols.json` files |
| S8 | Unknown-version behaviour | Given an unrecognised metadata version, `il2zig inspect` reports the closest known schema, the specific fields that fail sanity checks, and exits non-zero — it never silently emits garbage |

## What "done" looks like

> I drag `GameAssembly.dll` and `global-metadata.dat` onto `il2zig.exe`. I get a folder. I open it
> in VS Code, hit F5, and I'm looking at a compiled DLL and a `mod.zig` with a `run()` function.
> I type `app.` and the whole game is there.

Everything in these documents is in service of that paragraph.
