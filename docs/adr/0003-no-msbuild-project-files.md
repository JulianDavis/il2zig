# ADR-0003 — No MSBuild project files

**Status:** accepted · **Date:** 2026-09-20

## Context

Il2CppInspector generates a full Visual Studio solution: `Il2CppDLL.sln`, `Il2CppDLL.vcxproj`,
`.vcxproj.filters`, precompiled-header plumbing, and a pinned toolset version. It works, and it is
also the most brittle part of the output — retargeting it, scripting it, or opening it in a
different VS version is a chore, and the XML is unreadable when it goes wrong.

The stated requirement for this project is a **plain directory source tree and source files, no
complex project files**.

## Decision

The generated project contains **`build.zig` and `build.zig.zon`, and nothing else build-related**.
No `.sln`, no `.vcxproj`, no `CMakeLists.txt`, no `Makefile`.

Editor integration is a small, optional `.vscode/` directory
([doc 08 §6](../08-generated-project.md#6-debugging)), written only if absent.

## Rationale

1. **`build.zig` is already the complete build description.** It is real, readable, debuggable
   code — `std.debug.print` works in it — rather than declarative XML that fails opaquely.
2. **Zig has no Visual Studio integration anyway.** The IntelliSense this project is built to
   deliver comes from **ZLS**, which works in VS Code, Neovim, Helix, Sublime and anything else
   speaking LSP. A `.vcxproj` would buy nothing for the primary workflow.
3. **Scriptability.** `zig build`, `zig build inject`, `zig build verify` work identically from a
   terminal, a task runner, or a hotkey. No `vswhere`, no `msbuild` path hunting, no Developer
   Command Prompt.
4. **Cross-toolchain by default.** `zig build -Dtarget=x86_64-windows-gnu` needs nothing but Zig;
   `-Dtarget=x86_64-windows-msvc` picks up the MSVC toolchain when you want PDBs. One flag, two
   worlds, no project regeneration.
5. **Diffability.** A generated `build.zig` that changes between regenerations produces a diff a
   human can read.

## Consequences

- **Visual Studio is not the primary editor.** VS is still used for *debugging* (attach with the
  native debugger — see [SPIKE S-3](../08-generated-project.md#6-debugging)), but editing and
  completion happen in a ZLS-capable editor. The generated `README.md` must say this plainly in
  its first section so nobody spends an hour looking for the `.sln`.
- **We take on the `build.zig` compatibility burden.** Zig's build API moves between releases, so
  the template must be compile-gated against the pinned version on every commit
  ([R4](../13-risks-and-open-questions.md#r4--zig-breaks-the-templates)).
- Users wanting an MSBuild wrapper can write one; we won't generate it.

## Alternatives considered

**Generate both `build.zig` and a `.vcxproj` that shells out to `zig build`.** Rejected: the
`.vcxproj` would provide no IntelliSense for Zig, so it'd be a build-button shim — and one more
file to keep in sync with the real build.

**Generate a `CMakeLists.txt`.** Rejected for the same reason plus an extra tool dependency.

**No build file at all, just a documented `zig build-lib` command line.** Tempting for minimalism,
rejected because the project has three modules, vendored C sources, a companion executable and a
test step. That's a build script, and pretending otherwise just moves it into a README.
