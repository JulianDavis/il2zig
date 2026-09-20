//! S-5 spike — measurement pass.
//!
//! Every case below is dumped via `@compileLog`, not guessed via `@compileError` assertions,
//! so the observed numbers in this file are never backwards-rationalised: this file is compiled
//! once, the compiler prints what it actually computed, and `verify.zig` then encodes those
//! observed numbers as regression assertions.
//!
//! Compiling this file is EXPECTED to fail — `@compileLog` always turns into a compile error
//! that prints everything logged across the whole compilation. That is the point.

const std = @import("std");

// ---------------------------------------------------------------------- 1. baseline: no align(1)
// A u8 then a u64, natural C layout. Zig should insert 7 bytes of padding so `b` lands at a
// multiple of 8 (its natural alignment), exactly like a C compiler would.
const Baseline_U64 = extern struct {
    a: u8,
    b: u64,
};

// ---------------------------------------------------------------------- 2. align(1) on u64
// Same shape, but `b` is annotated `align(1)`. Question: does this actually place `b` at
// offset 1 (right after `a`, no padding), defeating u64's natural 8-byte alignment?
const Aligned1_U64 = extern struct {
    a: u8,
    b: u64 align(1),
};

// ---------------------------------------------------------------------- 3. align(1) on f64
const Aligned1_F64 = extern struct {
    a: u8,
    b: f64 align(1),
};

// ---------------------------------------------------------------------- 4. align(1) on a pointer
const Aligned1_Ptr = extern struct {
    a: u8,
    b: *anyopaque align(1),
};

// ------------------------------------------------------------- 5. align(1) on a nested extern struct
const Inner = extern struct {
    x: u64,
    y: u64,
};
const Aligned1_Nested = extern struct {
    a: u8,
    b: Inner align(1),
};

// ---------------------------------------------------------------------- 6. align(1) on an array
const Aligned1_Array = extern struct {
    a: u8,
    b: [4]u64 align(1),
};

// --------------------------------------------------------- 7. explicit [N]u8 padding, no align(1)
// If IL2CPP's real offset for a field already satisfies the field's *natural* alignment (which is
// the overwhelmingly common case for real games — the runtime lays fields out at their natural
// alignment too, most of the time), is manual `[N]u8` padding sufficient on its own, with no
// align(1) needed at all?
const ManualPad_NaturallyAligned = extern struct {
    a: u8,
    _pad: [7]u8 = [_]u8{0} ** 7,
    b: u64, // offset 8 — a multiple of 8, so this should need no align(1)
};

// ----------------------------------------------------- 8. packed struct, as a fallback candidate
// NOTE (observed on first compile): packed structs cannot contain `*anyopaque` directly —
// "pointers cannot be directly bitpacked" / "consider using 'usize' and '@intFromPtr'". Since
// IL2CPP field structs are full of reference-type pointers, this alone is close to disqualifying
// for the general case; using `usize` in the emitted struct would mean losing `?*T` field typing
// entirely, which doc 07 §4.5 requires. Using `usize` here only to complete the measurement.
const Packed_Mixed = packed struct {
    a: u8,
    b: u64,
    c: bool,
    d: usize, // stand-in for a pointer — see note above
};

comptime {
    @compileLog("Baseline_U64", "sizeOf", @sizeOf(Baseline_U64), "alignOf", @alignOf(Baseline_U64), "offsetOf(b)", @offsetOf(Baseline_U64, "b"));

    @compileLog("Aligned1_U64", "sizeOf", @sizeOf(Aligned1_U64), "alignOf", @alignOf(Aligned1_U64), "offsetOf(b)", @offsetOf(Aligned1_U64, "b"));

    @compileLog("Aligned1_F64", "sizeOf", @sizeOf(Aligned1_F64), "alignOf", @alignOf(Aligned1_F64), "offsetOf(b)", @offsetOf(Aligned1_F64, "b"));

    @compileLog("Aligned1_Ptr", "sizeOf", @sizeOf(Aligned1_Ptr), "alignOf", @alignOf(Aligned1_Ptr), "offsetOf(b)", @offsetOf(Aligned1_Ptr, "b"));

    @compileLog("Aligned1_Nested", "sizeOf", @sizeOf(Aligned1_Nested), "alignOf", @alignOf(Aligned1_Nested), "offsetOf(b)", @offsetOf(Aligned1_Nested, "b"), "offsetOf(b.x) via Inner", @offsetOf(Inner, "x"), "offsetOf(b.y) via Inner", @offsetOf(Inner, "y"));

    @compileLog("Aligned1_Array", "sizeOf", @sizeOf(Aligned1_Array), "alignOf", @alignOf(Aligned1_Array), "offsetOf(b)", @offsetOf(Aligned1_Array, "b"));

    @compileLog("ManualPad_NaturallyAligned", "sizeOf", @sizeOf(ManualPad_NaturallyAligned), "alignOf", @alignOf(ManualPad_NaturallyAligned), "offsetOf(b)", @offsetOf(ManualPad_NaturallyAligned, "b"));

    @compileLog("Packed_Mixed", "sizeOf", @sizeOf(Packed_Mixed), "alignOf", @alignOf(Packed_Mixed), "bitOffsetOf(a)", @bitOffsetOf(Packed_Mixed, "a"), "bitOffsetOf(b)", @bitOffsetOf(Packed_Mixed, "b"), "bitOffsetOf(c)", @bitOffsetOf(Packed_Mixed, "c"), "bitOffsetOf(d)", @bitOffsetOf(Packed_Mixed, "d"));
}

pub fn main() void {}
