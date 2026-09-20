# ADR-0002 — Declarative metadata version schema

**Status:** accepted · **Date:** 2026-09-20

## Context

This project exists because Il2CppInspector stopped at metadata v27 while games moved to v39 and
beyond. Falling behind the same way would make the whole effort pointless. So the question isn't
"can we support v110" — it's "**what makes v111 a non-event**".

The established approach (Il2CppDumper, Il2CppInspector) is one C# class per metadata struct with
`[Version(Min=, Max=)]` attributes on fields, and a reflection-driven reader that skips
out-of-range fields. Supporting a new version means editing C# and shipping a release.

Two things make that worse now than it was in 2020:

1. **Version numbers stopped being ordinal.** Unity 6 uses 31, 35, 38, 39, 104, 105, 106, 106.1,
   107, 108, 110. `Min`/`Max` ranges over a non-monotonic sequence are a minefield: a `Max = 31`
   written to mean "before Unity 6" happens to be right, while a `Max = 39` written to mean the
   same thing is silently wrong for every 10x version.
2. **Minor versions aren't in the file.** 24.0 through 24.5 all write `24`. Inference is
   unavoidable and needs to be principled rather than a pile of special cases.

## Decision

**One TOML file per metadata version**, fully describing that version's layout, with **no version
predicates anywhere inside it**.

```toml
[meta]      version, unity versions, derived_from, source_note, verified_by
[features]  named boolean/enum predicates — the ONLY thing parsing code may branch on
[header]    the ordered list of header fields
[struct.*]  each structure's fields, in layout order, with explicit types
```

Plus two supporting mechanisms:

- **`il2zig schema import --unity <dir>`** derives a schema mechanically from Unity's own
  `libil2cpp` headers, which ship with every editor install
  ([doc 04 §8](../04-metadata-reader.md#8-il2zig-schema-import)).
- **Structural scoring** picks the minor version by testing candidate schemas against the file and
  scoring them, rather than guessing
  ([doc 04 §5](../04-metadata-reader.md#5-minor-version-inference)).

And one binding rule for all downstream code:

> Never write `if (version >= 27)`. Write `if (schema.Has(Feature.CodeGenModules))`.

## Rationale

- **No ranges means no range bugs.** Each file is a literal description of one version. The
  category of bug that the non-ordinal numbering creates simply cannot be expressed.
- **`diff schemas/v29.1.toml schemas/v31.toml` documents the change forever**, in a form that's
  reviewable and greppable, instead of being buried in a commit.
- **Adding a version is `cp` + edit + test.** Realistically an afternoon, most of it spent
  verifying against a fixture.
- **The importer makes it mostly automatic.** Install the Unity editor, point the importer at it,
  review the diff. That's the difference between "we'll get to it" and "done before lunch".
- **Feature predicates read better than version arithmetic** at the call site regardless of the
  version-numbering mess: `schema.Has(Feature.CodeGenModules)` says *why* the branch exists.

## Consequences

- **~20 files with substantial duplication.** Accepted deliberately. These are generated and
  diffed, not hand-maintained prose. If duplication ever genuinely hurts, add
  `inherits = "v110"` with field-level overrides — but **not before it hurts**, because inheritance
  reintroduces exactly the indirection this ADR removes.
- **The reader is data-driven**, so it must compile the schema into a fast `StructReader` once
  rather than interpreting TOML per record ([doc 04 §3](../04-metadata-reader.md#3-reader-implementation)).
- **A wrong schema must fail loudly.** The `size % structSize == 0` check and the cross-sum checks
  ([doc 04 §6](../04-metadata-reader.md#6-sanity-checks-hard-gates)) exist specifically to make
  schema errors immediate and unambiguous rather than subtly corrupting.
- Every schema needs a fixture. That's a real cost, and it's the cost that buys the guarantee.

## Alternatives considered

**Attributed C# classes (the Il2CppDumper approach).** Proven and familiar, and honestly fine up
to v31. Rejected because it makes new-version support a code-and-release event and because the
non-ordinal numbering makes ranges actively dangerous.

**Parse Unity's headers at runtime.** Elegant in theory: no schema files at all. Rejected because
it would require a Unity install to analyse any game, which is a terrible dependency for a tool
you want to point at an arbitrary binary.

**A binary/compiled schema format.** Faster to load. Rejected: the human-diffable text file *is*
the feature. Loading twenty small TOML files is not a measurable cost.
