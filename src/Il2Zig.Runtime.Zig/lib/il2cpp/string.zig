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
    // il2cpp_string_new_len(const char*, uint32_t length) is length-delimited, not a C string —
    // see il2cpp-api-functions.h line 233 — so the byte pointer needs no NUL terminator and the
    // length argument is the byte count, not a code-point count.
    return api.string_new_len(utf8.ptr, @intCast(utf8.len)) orelse error.AllocationFailed;
}

/// UTF-16 → UTF-8, allocating. A lone/unpaired surrogate in the managed string (invalid UTF-16,
/// but IL2CPP strings can contain one) round-trips losslessly as WTF-8 rather than being lost or
/// turned into U+FFFD — the result is valid UTF-8 only when the input had no such surrogate.
pub fn toUtf8(alloc: Allocator, s: *Il2CppString) ![]u8 {
    return std.unicode.wtf16LeToWtf8Alloc(alloc, s.slice());
}

/// Compare a managed string against a UTF-8 literal without allocating.
pub fn eql(s: *Il2CppString, utf8: []const u8) bool {
    var units: []const u16 = s.slice();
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

var new_call_ptr: ?[*]const u8 = null;
var new_call_len: ?u32 = null;
var new_should_fail = false;
var new_result_storage: Il2CppString = undefined;

fn fakeStringNewLen(str: [*]const u8, length: u32) callconv(.c) ?*Il2CppString {
    new_call_ptr = str;
    new_call_len = length;
    if (new_should_fail) return null;
    return &new_result_storage;
}

test "new: passes the pointer and BYTE length through, not a code-point count" {
    const saved = api.string_new_len;
    defer api.string_new_len = saved;
    api.string_new_len = &fakeStringNewLen;
    new_call_ptr = null;
    new_call_len = null;
    new_should_fail = false;

    // 'é' is 1 code point but 2 UTF-8 bytes; "café" is 4 code points, 5 bytes. If `new` ever
    // passed a code-point count instead of a byte count, this would catch it immediately.
    const input = "caf\u{e9}";
    try testing.expectEqual(@as(usize, 5), input.len);

    const result = try new(input);
    try testing.expectEqual(&new_result_storage, result);
    try testing.expectEqual(@as(?[*]const u8, input.ptr), new_call_ptr);
    try testing.expectEqual(@as(?u32, 5), new_call_len);
}

test "new: propagates a null return as an error rather than a null pointer" {
    const saved = api.string_new_len;
    defer api.string_new_len = saved;
    api.string_new_len = &fakeStringNewLen;
    new_should_fail = true;

    try testing.expectError(error.AllocationFailed, new("hello"));
}
