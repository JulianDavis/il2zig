//! S-5 spike — regression pass.
//!
//! Encodes the numbers observed via `dump.zig`'s `@compileLog` output as `std.testing.expectEqual`
//! assertions, so this is a runnable, green/red check rather than a one-off log dump. Run with:
//!   zig test src/verify.zig -target x86_64-windows-gnu

const std = @import("std");
const testing = std.testing;

const Baseline_U64 = extern struct {
    a: u8,
    b: u64,
};

const Aligned1_U64 = extern struct {
    a: u8,
    b: u64 align(1),
};

const Aligned1_F64 = extern struct {
    a: u8,
    b: f64 align(1),
};

const Aligned1_Ptr = extern struct {
    a: u8,
    b: *anyopaque align(1),
};

const Inner = extern struct {
    x: u64,
    y: u64,
};
const Aligned1_Nested = extern struct {
    a: u8,
    b: Inner align(1),
};

const Aligned1_Array = extern struct {
    a: u8,
    b: [4]u64 align(1),
};

const ManualPad_NaturallyAligned = extern struct {
    a: u8,
    _pad: [7]u8 = [_]u8{0} ** 7,
    b: u64,
};

const Packed_Mixed = packed struct {
    a: u8,
    b: u64,
    c: bool,
    d: usize,
};

test "baseline: extern struct pads u64 to its natural 8-byte alignment" {
    try testing.expectEqual(@as(usize, 8), @offsetOf(Baseline_U64, "b"));
    try testing.expectEqual(@as(usize, 8), @alignOf(Baseline_U64));
    try testing.expectEqual(@as(usize, 16), @sizeOf(Baseline_U64));
}

test "align(1) defeats natural alignment for u64" {
    try testing.expectEqual(@as(usize, 1), @offsetOf(Aligned1_U64, "b"));
    try testing.expectEqual(@as(usize, 1), @alignOf(Aligned1_U64));
    try testing.expectEqual(@as(usize, 9), @sizeOf(Aligned1_U64));
}

test "align(1) defeats natural alignment for f64" {
    try testing.expectEqual(@as(usize, 1), @offsetOf(Aligned1_F64, "b"));
    try testing.expectEqual(@as(usize, 1), @alignOf(Aligned1_F64));
    try testing.expectEqual(@as(usize, 9), @sizeOf(Aligned1_F64));
}

test "align(1) defeats natural alignment for a pointer" {
    try testing.expectEqual(@as(usize, 1), @offsetOf(Aligned1_Ptr, "b"));
    try testing.expectEqual(@as(usize, 1), @alignOf(Aligned1_Ptr));
    try testing.expectEqual(@as(usize, 9), @sizeOf(Aligned1_Ptr));
}

test "align(1) defeats natural alignment for a nested extern struct" {
    try testing.expectEqual(@as(usize, 1), @offsetOf(Aligned1_Nested, "b"));
    try testing.expectEqual(@as(usize, 1), @alignOf(Aligned1_Nested));
    try testing.expectEqual(@as(usize, 17), @sizeOf(Aligned1_Nested));
    // Inner's own relative layout is unaffected by the outer field's align(1) — it still
    // describes offsets *within* Inner, not within the outer struct.
    try testing.expectEqual(@as(usize, 0), @offsetOf(Inner, "x"));
    try testing.expectEqual(@as(usize, 8), @offsetOf(Inner, "y"));
}

test "align(1) defeats natural alignment for an array" {
    try testing.expectEqual(@as(usize, 1), @offsetOf(Aligned1_Array, "b"));
    try testing.expectEqual(@as(usize, 1), @alignOf(Aligned1_Array));
    try testing.expectEqual(@as(usize, 33), @sizeOf(Aligned1_Array));
}

test "manual [N]u8 padding alone is sufficient when the target offset is already naturally aligned" {
    try testing.expectEqual(@as(usize, 8), @offsetOf(ManualPad_NaturallyAligned, "b"));
    try testing.expectEqual(@as(usize, 8), @alignOf(ManualPad_NaturallyAligned));
    try testing.expectEqual(@as(usize, 16), @sizeOf(ManualPad_NaturallyAligned));
}

test "packed struct bit-packs densely — bool takes exactly 1 bit, not 1 byte" {
    try testing.expectEqual(@as(usize, 0), @bitOffsetOf(Packed_Mixed, "a"));
    try testing.expectEqual(@as(usize, 8), @bitOffsetOf(Packed_Mixed, "b"));
    try testing.expectEqual(@as(usize, 72), @bitOffsetOf(Packed_Mixed, "c")); // byte-aligned (72/8=9)
    try testing.expectEqual(@as(usize, 73), @bitOffsetOf(Packed_Mixed, "d")); // NOT byte-aligned

    // DANGER, observed: @offsetOf on a packed struct does not require or verify byte alignment —
    // it silently floor-divides the bit offset by 8. Here `d` actually starts mid-byte (bit 73),
    // but @offsetOf(..., "d") silently reports byte 9 anyway, which is where `d` STARTS OVERLAPPING
    // the tail of `c`'s byte, not a real byte-aligned field start. A `verify.zig`-style @offsetOf
    // assertion (doc 07 §7) would not catch a wrong assumption here — it would confirm a byte
    // offset that all field reads. Do not use @offsetOf as if it validated packed-struct alignment.
    try testing.expectEqual(@as(usize, 9), @offsetOf(Packed_Mixed, "d"));
}
