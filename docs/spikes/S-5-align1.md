# S-5 — Does `align(1)` on an `extern struct` field defeat natural alignment?

**Status:** resolved   **Date:** 2026-09-20   **Zig:** 0.16.0

## Question

Doc 07 §4.5 wants explicit-layout types emitted with byte-exact offsets, using `align(1)` on a
field when the metadata offset isn't naturally aligned for the field's type. Concretely:

- Does `align(1)` on an `extern struct` field actually place it at an unaligned offset?
- Does it work for pointers, `u64`, `f64`, nested `extern struct`s, and arrays?
- What happens to the *containing* struct's `@sizeOf` and `@alignOf`?
- Is explicit trailing/interior `[N]u8` padding sufficient on its own (no `align(1)` needed) for
  the common case where IL2CPP offsets are already naturally aligned?
- Does `packed struct` behave differently, and is it a viable fallback?

## Method

`spikes/s5-align/src/dump.zig` defines eight `extern struct` (and one `packed struct`) cases and
dumps every `@sizeOf` / `@alignOf` / `@offsetOf` / `@bitOffsetOf` value via `@compileLog`, so the
numbers below are the compiler's own output, not hand-derived predictions. `@compileLog` always
turns into a compile error that prints everything logged across the compilation — that's expected,
not a failure.

```powershell
& "C:\zig-x86_64-windows-0.16.0\zig.exe" build-exe src\dump.zig -target x86_64-windows-gnu -femit-bin=dump.exe
```

The observed numbers were then re-encoded as `std.testing.expectEqual` regression assertions in
`spikes/s5-align/src/verify.zig` and run for real (not `@compileLog`) to confirm they're stable and
that the whole file is a green, runnable check:

```powershell
& "C:\zig-x86_64-windows-0.16.0\zig.exe" test src\verify.zig -target x86_64-windows-gnu
```

A follow-up probe (`packed_offset_check.zig`) specifically checked `@offsetOf` (not
`@bitOffsetOf`) on a non-byte-aligned packed-struct field, since that's directly relevant to
whether `packed struct` could reuse the same `verify.zig` mechanism (doc 07 §7) as `extern struct`.

## Results

All 8 `verify.zig` tests pass. Observed values:

| Case | Shape | `@offsetOf`/`@bitOffsetOf`(field) | `@alignOf`(container) | `@sizeOf`(container) |
|---|---|---|---|---|
| Baseline (no `align(1)`) | `extern struct { a: u8, b: u64 }` | `b` at **8** (7 bytes inserted padding) | 8 | 16 |
| `align(1)` on `u64` | `extern struct { a: u8, b: u64 align(1) }` | `b` at **1** | **1** | **9** |
| `align(1)` on `f64` | `extern struct { a: u8, b: f64 align(1) }` | `b` at **1** | 1 | 9 |
| `align(1)` on a pointer | `extern struct { a: u8, b: *anyopaque align(1) }` | `b` at **1** | 1 | 9 |
| `align(1)` on nested `extern struct` | `extern struct { a: u8, b: Inner align(1) }`, `Inner = extern struct { x: u64, y: u64 }` | `b` at **1**; `Inner.x` at 0, `Inner.y` at 8 (Inner's own relative layout, unaffected) | 1 | 17 |
| `align(1)` on an array | `extern struct { a: u8, b: [4]u64 align(1) }` | `b` at **1** | 1 | 33 |
| Manual `[N]u8` padding, no `align(1)` | `extern struct { a: u8, _pad: [7]u8, b: u64 }` | `b` at **8** (the target offset the padding was built for) | 8 | 16 |
| `packed struct`, mixed fields | `packed struct { a: u8, b: u64, c: bool, d: usize }` | `a`@bit 0, `b`@bit 8, `c`@bit **72** (byte-aligned: 72/8=9), `d`@bit **73** (NOT byte-aligned) | 16 | 32 |

Answers to each sub-question:

1. **Yes — `align(1)` reliably defeats natural alignment**, confirmed for `u64`, `f64`, a raw
   pointer, a nested `extern struct`, and a `[4]u64` array. In every case the annotated field moved
   from its natural offset straight to byte offset 1 (immediately after the preceding `u8`), with
   zero padding inserted.
2. **The containing struct's own `@alignOf` drops to 1** whenever any field carries `align(1)`
   (at least when that's the field driving the maximum in these single-oversized-field cases), and
   **`@sizeOf` shrinks accordingly** — no trailing padding is added either. `Aligned1_U64` is 9
   bytes, not the 16 a natural `{u8, u64}` pair would be.
3. **Nested `extern struct` fields propagate correctly**: `align(1)` on the *outer* field moves
   where the nested struct *starts* (offset 1), but the nested struct's own internal field offsets
   (`Inner.x` at 0, `Inner.y` at 8, queried via `@offsetOf(Inner, ...)`) are unchanged — they're
   relative to `Inner`'s own start, which is the correct, expected behavior for doc 07 §4.3's
   "flatten inherited fields" model composed with `align(1)`.
4. **Manual `[N]u8` padding alone is sufficient**, with no `align(1)` needed, exactly when the
   padded-to offset already satisfies the field's natural alignment (the overwhelmingly common
   case — IL2CPP lays out most fields at their natural alignment too). `align(1)` is only needed
   for the minority case where the real offset is **not** a multiple of the field's natural
   alignment.
5. **`packed struct` is a poor fallback, for two independent, compiler-verified reasons:**
   - **It cannot hold pointer fields directly.** `d: *anyopaque` inside a `packed struct` is a hard
     compile error: `"pointers cannot be directly bitpacked" / "consider using 'usize' and
     '@intFromPtr'"`. Since real IL2CPP field structs are full of reference-type (`?*T`) fields,
     this alone is close to disqualifying — using `usize` instead means losing the `?*T` field
     typing doc 07 §4.5's field table requires.
   - **It bit-packs densely, not byte-densely**: a `bool` field occupies exactly **1 bit**, not 1
     byte, so a field following a `bool` (or any non-multiple-of-8-bits run) lands at a
     non-byte-aligned bit offset (`d` at bit 73 above) — impossible to express as IL2CPP's
     byte-based struct layout without manual bit-padding fields after every sub-byte type.
   - **Danger, separately observed:** `@offsetOf` on a `packed struct` field does **not** require
     or validate byte alignment. For the case above, `@offsetOf(Packed_Mixed, "d")` silently
     returns **9** (`floor(73 / 8)`) — a plausible-looking byte offset for a field that actually
     starts 1 bit into byte 9. A `verify.zig`-style `@offsetOf` assertion (doc 07 §7) would happily
     "confirm" this wrong-looking-right number. This is exactly the "plausible-looking wrong
     offsets" failure mode doc 11 §1 calls the project's most dangerous one — `packed struct` field
     offsets must never be checked with `@offsetOf`; `@bitOffsetOf` must be used instead, and even
     then the whole mechanism doesn't match IL2CPP's byte-based layout model.

## Decision

**`align(1)` is the correct, and only necessary, mechanism for doc 07 §4.5.** Recommendation for
that section:

- Keep the existing rule as written: emit explicit `[N]u8` padding for every gap, and add
  `align(1)` only on the specific field whose metadata offset isn't a multiple of its own natural
  alignment. This spike confirms both halves of that rule work exactly as assumed — no change
  needed to the emission algorithm itself.
- **Do not pursue `packed struct` as a fallback** for any field-layout case, ever. Two independent,
  observed reasons: it cannot represent pointer fields without losing `?*T` typing, and its bit-
  packing model doesn't correspond to IL2CPP's byte-based layout once a `bool` (or any type whose
  bit-width isn't a multiple of 8 — none of the current field encoding table entries, but worth
  guarding against in the future) precedes another field. Doc 07 §4.5 doesn't currently mention
  `packed struct` as a considered alternative; no change needed there either, but if anyone
  proposes it later, point them at this spike.
- No update needed to doc 07 §4.5's overlapping-fields handling (`extern union` deferred to M7) —
  out of scope for this spike, unaffected by these findings.

## Caveats

- All fields tested were **preceded by exactly one `u8`**, i.e., testing "does `align(1)` move a
  field to offset 1." This is the pattern that matters for doc 07 §4.5 (an explicit-layout field
  following a smaller one), but deeper offsets (e.g., forcing a field to offset 3 or 7) and
  **multiple** `align(1)` fields in the same struct were not separately tested — no reason to
  expect different behavior given the mechanism observed, but not empirically confirmed.
- Runtime correctness of unaligned reads/writes through an `align(1)` pointer field (e.g., does
  `outer.b.write(...)` on an `align(1) *anyopaque` actually perform a correct unaligned memory
  access on x86-64, rather than an aligned instruction that would fault or truncate) was **not
  tested** — only the compile-time layout facts (`@offsetOf`/`@sizeOf`/`@alignOf`) were measured.
  x86-64 permits unaligned loads/stores in general and Zig is expected to lower these correctly,
  but no runtime read/write test was run to confirm it for this spike.
- The nested-`extern struct`-inside-`align(1)`-field case was checked only for offsets, not for
  whether accessing a *deeply* nested field (e.g., `outer.b.y` where `y` itself is a pointer) still
  produces a correctly-tracked (unaligned) access chain at the type-system level — inferred safe
  from Zig's known alignment-propagation design, but not directly measured here.
- `packed struct`'s exact size/alignment rounding algorithm (`@sizeOf` came out as 32 bytes,
  `@alignOf` as 16, for a struct whose fields sum to 137 bits) was observed but not explained by a
  documented rule — irrelevant to the recommendation (packed struct is rejected regardless), so not
  investigated further.
