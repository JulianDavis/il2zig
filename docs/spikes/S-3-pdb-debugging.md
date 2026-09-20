# S-3 — Does Visual Studio resolve Zig PDBs when attached to a game process?

**Status:** partially resolved — **the remaining half needs a human at a GUI debugger**
**Date:** 2026-09-20 · **Zig:** 0.16.0 · **VS:** 2022 (installed)

## Question

[Doc 08 §6](../08-generated-project.md#6-debugging) has to pick a default `-Dtarget` for the
generated project:

| target | trade-off |
|---|---|
| `x86_64-windows-gnu` (current default) | self-contained, bundled mingw libc, no VS needed |
| `x86_64-windows-msvc` | native MSVC libc, needs the MSVC toolchain + Windows SDK |

Doc 08 §6 already records a correction from measurement: Zig 0.16 emits a `.pdb` for **both**
targets, so the old "gnu gives you only DWARF" wisdom is out of date and `gnu` stays the default.

**What remains unverified is whether Visual Studio actually _resolves_ that PDB** to Zig source
lines and locals when attached to a running game process. Emitting a PDB and having a debugger
make use of it are different claims. The answer decides whether the `launch.json` in doc 08 §6 is
the primary debugging story or a footnote.

## What is established (measured)

Building the S-6 template project (`spikes/s6-buildzig/`) with pinned Zig 0.16.0 at the **default**
target and optimize settings produces, in `zig-out/bin/`:

```
MyMod.dll    2,451,968
MyMod.pdb    4,206,592
inject.exe   1,864,704
inject.pdb   2,863,104
```

So a PDB *is* emitted for `x86_64-windows-gnu`, at the size you would expect for real debug
information rather than a stub. This independently corroborates doc 08 §6's correction note.

That is the whole of what has been established. It says nothing about whether VS can use it.

## Why this is not automatable

Attaching Visual Studio to a live process, setting a breakpoint in Zig source, and inspecting
locals is a GUI interaction. There is no scriptable path that tests the thing we actually care
about — whether the *debugging experience* works — and a scripted approximation (e.g. parsing the
PDB with `llvm-pdbutil` or `dia2dump`) would answer a different, easier question and risks
producing a confident write-up for a claim never tested. Left undone deliberately.

## Procedure (~15 minutes, needs a human)

Run this against the real target game,
[Ethyrial: Echoes of Yore](../verified-games.md).

1. Build the spike project both ways:

   ```powershell
   cd C:\Users\Julian\git\il2zig\spikes\s6-buildzig
   C:\zig-x86_64-windows-0.16.0\zig.exe build -Doptimize=Debug --prefix zig-out\gnu
   C:\zig-x86_64-windows-0.16.0\zig.exe build -Doptimize=Debug -Dtarget=x86_64-windows-msvc --prefix zig-out\msvc
   ```

   If the `msvc` build fails for lack of the Windows SDK, that is itself a result — record it and
   test `gnu` alone.

2. Put a recognisable breakpoint target in `src/main.zig` — a function with a couple of locals and
   a loop, called from `DllMain`, is enough.

3. Launch Ethyrial. Inject the `gnu` DLL (`zig build inject`, or any injector).

4. In VS 2022: **Debug → Attach to Process → Ethyrial.exe**, code type **Native**.

5. Record, for each of `gnu` and `msvc`:

   | Check | Result |
   |---|---|
   | Does the module appear in **Debug → Windows → Modules** with "Symbols loaded"? | |
   | Does **Debug → Windows → Modules → Symbol Load Information** name the `.pdb`? | |
   | Does a breakpoint in `src/main.zig` bind (solid dot, not hollow)? | |
   | Does it hit, and does the source window land on the right line? | |
   | Are parameters and locals shown in **Locals**, with correct values? | |
   | Are Zig types (slices, optionals, error unions) legible or raw? | |
   | Is the call stack Zig frames, or just addresses? | |

   Note the failure mode where a breakpoint binds and hits but locals are wrong — that is worse
   than no symbols, and it is the specific thing to watch for at `-Doptimize=Debug`.

6. Record the numbers and decide.

## Decision

**Deferred.** `x86_64-windows-gnu` remains the default on the strength of the PDB emission
measurement above, which is the part that was actually in doubt when doc 08 §6 was written. No
change to the default is warranted on current evidence.

This spike is listed as M0 in [doc 13 §3](../13-risks-and-open-questions.md#3-spike-log), but it
blocks nothing: it decides documentation emphasis, not code. The generated project builds and runs
identically either way. **Do it opportunistically the first time you need to debug something in a
live game** — which will be during M4's T6 live test anyway, where you will already have a game,
an injected DLL and a reason to look at a breakpoint.

## Caveats

- The PDB size measurement was taken at the template's **default** optimize mode
  (`ReleaseSafe` via `preferred_optimize_mode`), not at `-Doptimize=Debug`. Debug builds should
  carry *more* information, not less, so this is a conservative data point — but it has not been
  checked at Debug.
- Nothing here was tested against a real injected DLL in a real game process. Attaching to a
  Unity game is a harsher test than attaching to a toy: the module is loaded late, at a rebased
  address, alongside `GameAssembly.dll` and Unity's own symbols.
- `msvc` has not been built at all on this machine; whether the MSVC toolchain and Windows SDK are
  even present is unverified.
