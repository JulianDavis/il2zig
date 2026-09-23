# il2cpp-dll — design documentation

**Working name of the tool:** `il2zig`
**One-line pitch:** point it at a Unity IL2CPP binary + `global-metadata.dat`, get back a complete, buildable **Zig** DLL-injection project where every game type, field and method is a real, typed, autocompleting symbol.

This directory is the ground-truth design for the project. It is written to be implemented by
engineers who have *not* done IL2CPP reverse engineering before. Where something is genuinely
unknown, it is marked **[SPIKE]** with a concrete experiment and an acceptance criterion instead of
being hand-waved.

---

## How to read this

**If you are new to the project, read in this order:**

| # | Document | What it answers |
|---|---|---|
| 00 | [Vision & scope](00-vision-scope.md) | What we're building, what we're deliberately *not* building, and how we know we succeeded |
| 01 | [IL2CPP primer](01-il2cpp-primer.md) | How IL2CPP actually works; the vocabulary the rest of the docs assume |
| 02 | [Prior art](02-prior-art.md) | What exists, what to port from, where to look things up |
| 03 | [Architecture](03-architecture.md) | The pipeline, the module boundaries, the error model |

**Component specifications (implementable units of work):**

| # | Document | Owner area |
|---|---|---|
| 04 | [Metadata reader](04-metadata-reader.md) | `global-metadata.dat` parsing + the declarative version schema |
| 05 | [Binary analysis](05-binary-analysis.md) | PE loading, registration discovery, address maps |
| 06 | [Symbol model](06-symbol-model.md) | The language-neutral IR, name mangling, filtering |
| 07 | [Zig emitter](07-zig-emitter.md) | How the IR becomes Zig source |
| 08 | [Generated project](08-generated-project.md) | The exact output tree, with sample file contents |
| 09 | [Runtime library](09-runtime-library.md) | The hand-written Zig support library shipped into the output |
| 10 | [CLI & config](10-cli-and-config.md) | Command surface, diagnostics, regeneration & drift reporting |
| 11 | [Testing](11-testing.md) | Fixture forge, golden tests, compile gate, sample games |

**Execution:**

| # | Document | |
|---|---|---|
| 12 | [Roadmap](12-roadmap.md) | Milestones M0–M8, sized tasks, acceptance criteria, what can run in parallel |
| 13 | [Risks & open questions](13-risks-and-open-questions.md) | What could sink this, and the spikes that de-risk it |

**Decision records** — read these when you disagree with something:

- [ADR-0001 — Generator implementation language](adr/0001-generator-language.md)
- [ADR-0002 — Declarative metadata version schema](adr/0002-declarative-version-schema.md)
- [ADR-0003 — No MSBuild project files](adr/0003-no-msbuild-project-files.md)
- [ADR-0004 — Shape of the generated Zig bindings](adr/0004-zig-binding-shape.md)
- [ADR-0005 — Windows x64 only](adr/0005-windows-x64-only.md)
- [ADR-0006 — Hooking library](adr/0006-hooking-library.md)
- [ADR-0007 — The schema describes the header entry shape](adr/0007-header-entry-shape.md)
- [ADR-0008 — Compact index widths are per file](adr/0008-compact-index-widths.md)

**Appendices:**

- [Verified games](verified-games.md) — what the tool has been pointed at, and what held
- [Metadata version matrix](appendix/metadata-version-matrix.md) — the version → Unity → structural-change table
- [Zig cheat sheet](appendix/zig-cheatsheet.md) — the ~20 Zig facts you need to work on the emitter

---

## Glossary

Terms used throughout, defined once here.

| Term | Meaning |
|---|---|
| **IL2CPP** | Unity's ahead-of-time pipeline: C# → IL → C++ → native code. The managed metadata that the CLR would normally carry is split out into a side file. |
| **`global-metadata.dat`** | The side file. A flat, versioned, index-based blob containing every type, method, field, string and token in the app. |
| **Metadata version** | An integer (sometimes with a minor, e.g. `24.3`) in the metadata header that determines the on-disk struct layouts. Ranges from 16 to 110+. |
| **The binary** | `GameAssembly.dll` — the PE32+ image holding the compiled method bodies and the two registration structures. (Other platforms have equivalents; we only handle this one.) |
| **`Il2CppCodeRegistration`** | A struct in the binary's data section holding pointers to method code, invoker thunks, and (24.2+) per-assembly code-gen modules. |
| **`Il2CppMetadataRegistration`** | A sibling struct holding type references, generic instantiations, field offsets and type sizes. |
| **VA / RVA** | Virtual Address (as the image expects to be loaded) / Relative Virtual Address (offset from image base). The generated project works in RVAs and adds the runtime base. |
| **Token** | A 4-byte metadata token, `(table << 24) | rid`. IL2CPP uses `(token & 0x00FFFFFF) - 1` as an index into per-module pointer arrays. |
| **`MethodInfo*`** | The trailing hidden argument every IL2CPP-compiled method takes. |
| **Adjustor thunk** | A wrapper around a value-type instance method that takes a *boxed* `this` and forwards to the unboxed entry point. |
| **RGCTX** | Runtime Generic Context — per-instantiation data that shared generic code looks up through its `MethodInfo*`. |
| **The IR** | Our in-memory, language-neutral symbol model (doc 06). Everything downstream of it is a pure function of it. |
| **The emitter** | The component that turns the IR into Zig source (doc 07). |
| **ZLS** | Zig Language Server — the thing that actually provides the tab-completion this project exists to deliver. |

---

## Target platform

**Windows x86-64 only**, host and target. The tool runs on a Windows x64 PC and analyses
`GameAssembly.dll` from Windows x64 game builds. No ARM, no Linux, no Android/iOS, no 32-bit.

This is a real simplification, not a deferral: pointer size is always 8, the object header is
always 16 bytes, there is no Thumb bit, no ELF relocations, no fat binaries, no big-endian, and
one calling convention. Code that reintroduces architecture branching should be rejected.
See [ADR-0005](adr/0005-windows-x64-only.md).

## Non-negotiables

Four rules that every design decision in here is downstream of. If a change violates one of
these, it needs an ADR, not a pull request.

1. **The generated project must compile clean, out of the box, with zero manual edits.** A
   skeleton that needs fixing up before it builds has failed at its only job.
2. **`user/`-owned files are sacred.** Regeneration after a game update must never clobber code
   a human wrote. See [doc 10](10-cli-and-config.md#7-regeneration).
3. **Adding support for a new IL2CPP version should be a data change, not a code change.** This is
   the entire reason the project exists; see [ADR-0002](adr/0002-declarative-version-schema.md).
4. **Windows x64 is the only target.** Don't generalise "just in case".
