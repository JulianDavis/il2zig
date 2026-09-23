//! R-7 — `Il2CppString` helpers (doc 09 §7).
//!
//! `eql` matters more than it looks: comparing a game string against a literal is one of the most
//! common operations inside a hook, and the obvious `toUtf8` + `mem.eql` allocates on every call
//! in a function that may run every frame. This does the UTF-16-vs-UTF-8 comparison directly.

const std = @import("std");
const Allocator = std.mem.Allocator;
const api = @import("api.zig");
const types = @import("types.zig");
const Il2CppString = types.Il2CppString;

/// `il2cpp_string_new_len` — allocates a managed string from UTF-8 bytes.
pub fn new(utf8: []const u8) !*Il2CppString {
    // il2cpp_string_new_len takes a UTF-8 byte pointer + byte length, not a code-point count —
    // see il2cpp-api-functions.h line 233. A null pointer is fine for a zero-length string, so an
    // empty slice still needs a valid (if unused) pointer; `utf8.ptr` on an empty slice is valid
    // for that purpose in Zig.
    const ptr: [*:0]const u8 = @ptrCast(utf8.ptr); // the C string need not be NUL-terminated
    // NOTE: il2cpp_string_new_len does not require NUL termination since length is explicit; the
    // cast above is only to match the exported signature's parameter type.
    return api.string_new_len(ptr, @intCast(utf8.len)) orelse error.AllocationFailed;
}

/// UTF-16 → UTF-8, allocating.
pub fn toUtf8(alloc: Allocator, s: *Il2CppString) ![]u8 {
    var s_mut = s;
    return std.unicode.wtf16LeToWtf8Alloc(alloc, s_mut.slice());
}

/// Compare a managed string against a UTF-8 literal without allocating.
pub fn eql(s: *Il2CppString, utf8: []const u8) bool {
    var s_mut = s;
    var units: []const u16 = s_mut.slice();
    var view = std.unicode.Wtf8View.initUnchecked(utf8).iterator();

    while (true) {
        const cp = nextUtf16Codepoint(&units) orelse {
            // Managed string exhausted — equal only if the UTF-8 side is exhausted too.
            return view.nextCodepoint() == null;
        };
        const other_cp = view.nextCodepoint() orelse return false;
        if (cp != other_cp) return false;
    }
}

/// A code point value no valid Unicode text can ever produce (max valid is 0x10FFFF) — used to
/// signal "the managed string contains an invalid/unpaired surrogate here". Using an
/// out-of-range sentinel, rather than decoding to U+FFFD, means an invalid surrogate can never
/// spuriously compare equal to a UTF-8 literal that happens to *contain* a real U+FFFD.
const invalid_sentinel: u21 = 0x110000;

/// Decodes one UTF-16 code unit (or surrogate pair) from the front of `units` and advances `units`
/// past it. Returns `null` at end of input; returns `invalid_sentinel` for an unpaired surrogate.
fn nextUtf16Codepoint(units: *[]const u16) ?u21 {
    if (units.len == 0) return null;
    const first = units.*[0];
    if (first < 0xD800 or first > 0xDFFF) {
        units.* = units.*[1..];
        return first;
    }
    // Surrogate range.
    if (first >= 0xDC00) {
        // Unpaired low surrogate.
        units.* = units.*[1..];
        return invalid_sentinel;
    }
    // High surrogate: need a following low surrogate to form a valid pair.
    if (units.len < 2 or units.*[1] < 0xDC00 or units.*[1] > 0xDFFF) {
        units.* = units.*[1..];
        return invalid_sentinel;
    }
    const high = first;
    const low = units.*[1];
    units.* = units.*[2..];
    const cp: u21 = 0x10000 + (@as(u21, high - 0xD800) << 10) + (low - 0xDC00);
    return cp;
}

// ---------------------------------------------------------------------------- tests

const testing = std.testing;

/// Builds a fake `Il2CppString` in a caller-owned buffer: `[header][i32 length][u16 chars...]`.
fn fakeString(buf: []align(8) u8, utf16: []const u16) *Il2CppString {
    const s: *Il2CppString = @ptrCast(buf.ptr);
    s.klass = undefined;
    s.monitor = null;
    s.length = @intCast(utf16.len);
    const chars = s.chars();
    @memcpy(chars[0..utf16.len], utf16);
    return s;
}

test "eql: ASCII match and mismatch" {
    var buf: [64]u8 align(8) = undefined;
    const units = [_]u16{ 'h', 'e', 'l', 'l', 'o' };
    const s = fakeString(&buf, &units);

    try testing.expect(eql(s, "hello"));
    try testing.expect(!eql(s, "hell"));
    try testing.expect(!eql(s, "helloo"));
    try testing.expect(!eql(s, "world"));
}

test "eql: length mismatch is false, not a crash" {
    var buf: [64]u8 align(8) = undefined;
    const units = [_]u16{ 'a', 'b' };
    const s = fakeString(&buf, &units);
    try testing.expect(!eql(s, ""));
    try testing.expect(!eql(s, "a"));
    try testing.expect(!eql(s, "abc"));
}

test "eql: non-ASCII / non-BMP characters via surrogate pairs" {
    var buf: [64]u8 align(8) = undefined;
    // "caf\u{e9}\u{1F600}" — 'é' (U+00E9, BMP) + grinning face emoji (U+1F600, needs a surrogate pair).
    const units = [_]u16{ 'c', 'a', 'f', 0x00E9, 0xD83D, 0xDE00 };
    const s = fakeString(&buf, &units);
    try testing.expect(eql(s, "caf\u{e9}\u{1F600}"));
    try testing.expect(!eql(s, "caf\u{e9}"));
}

test "eql: unpaired surrogate never matches a valid UTF-8 string" {
    var buf: [64]u8 align(8) = undefined;
    const units = [_]u16{ 'x', 0xD800, 'y' }; // unpaired high surrogate in the middle
    const s = fakeString(&buf, &units);
    try testing.expect(!eql(s, "xy"));
    try testing.expect(!eql(s, "x\u{FFFD}y"));
}

test "toUtf8: round-trips a Unicode string including a non-BMP character" {
    var buf: [64]u8 align(8) = undefined;
    const units = [_]u16{ 'z', 0x00E9, 0xD83D, 0xDE00 };
    const s = fakeString(&buf, &units);

    const utf8 = try toUtf8(testing.allocator, s);
    defer testing.allocator.free(utf8);
    try testing.expectEqualStrings("z\u{e9}\u{1F600}", utf8);
}
