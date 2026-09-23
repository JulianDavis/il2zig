//! R-1 — the structures whose layout is genuinely stable across IL2CPP versions.
//!
//! Doc 09 §4. `Il2CppClass` and friends stay `opaque`: their layout changes between IL2CPP
//! versions and reproducing it here would drag the whole version-schema problem into the
//! generated project, where there is no schema to resolve it with. Go through the API
//! (api.zig / class.zig) for anything about a class. Resist the temptation, even for `klass->name`.
//!
//! `Il2CppString` and the array layout, by contrast, have been stable since v16 and are worth
//! hard-coding, with the asserts below pinning the offsets this whole library depends on.

const std = @import("std");

/// The 16-byte object header every managed object starts with. Windows x64 only (ADR-0005): the
/// header size is a constant, not a computation.
pub const Il2CppObject = extern struct {
    klass: *Il2CppClass,
    monitor: ?*anyopaque,
};

/// Opaque: `Il2CppClass`'s layout differs across every IL2CPP version we support. Everything
/// about a class goes through `api.zig` / `class.zig`.
pub const Il2CppClass = opaque {};
pub const Il2CppDomain = opaque {};
pub const Il2CppImage = opaque {};
pub const Il2CppAssembly = opaque {};
pub const Il2CppThread = opaque {};
pub const MethodInfo = opaque {};
pub const FieldInfo = opaque {};
pub const Il2CppType = opaque {};

/// Stable since v16: object header, then an `i32` length, then UTF-16 chars inline.
pub const Il2CppString = extern struct {
    klass: *Il2CppClass,
    monitor: ?*anyopaque,
    length: i32, // +0x10
    // UTF-16 chars follow at +0x14

    /// Pointer to the first UTF-16 code unit.
    pub inline fn chars(self: *Il2CppString) [*]u16 {
        return @ptrFromInt(@intFromPtr(self) + 0x14);
    }

    /// The full UTF-16 (code-unit) slice.
    pub inline fn slice(self: *Il2CppString) []u16 {
        return self.chars()[0..@intCast(self.length)];
    }
};

/// A managed `T[]`. Stable since v16: object header, `bounds` (non-null only for multi-dimensional
/// arrays — we don't model those), `max_length`, then elements inline.
pub fn Array(comptime T: type) type {
    return extern struct {
        const Self = @This();

        klass: *Il2CppClass,
        monitor: ?*anyopaque,
        bounds: ?*anyopaque, // +0x10
        max_length: usize, // +0x18
        // elements follow at +0x20

        pub inline fn len(self: *const Self) usize {
            return self.max_length;
        }

        pub inline fn items(self: *Self) []T {
            const data: [*]T = @ptrFromInt(@intFromPtr(self) + @sizeOf(Self));
            return data[0..self.max_length];
        }

        pub inline fn at(self: *Self, i: usize) *T {
            std.debug.assert(i < self.max_length);
            return &self.items()[i];
        }
    };
}

// ---------------------------------------------------------------------------- layout asserts
//
// R-1 acceptance (doc 09 work breakdown): these are the three numbers the entire runtime library
// stands on. If any of these ever fails, IL2CPP changed its object layout and everything above
// needs to be revisited before touching anything else.

test "Il2CppObject is 16 bytes" {
    try std.testing.expectEqual(@as(usize, 16), @sizeOf(Il2CppObject));
}

test "Il2CppString chars start at +0x14" {
    // klass (8) + monitor (8) + length (4) = 0x14, with no padding before the chars.
    try std.testing.expectEqual(@as(usize, 0x10), @offsetOf(Il2CppString, "length"));
    const s: Il2CppString = undefined;
    var s_var = s;
    const base = @intFromPtr(&s_var);
    const chars_addr = @intFromPtr(s_var.chars());
    try std.testing.expectEqual(@as(usize, 0x14), chars_addr - base);
}

test "Array(T) element data starts at +0x20" {
    const A = Array(*anyopaque);
    try std.testing.expectEqual(@as(usize, 0x20), @sizeOf(A));
    var a: A = undefined;
    a.max_length = 0;
    const base = @intFromPtr(&a);
    const data_addr = @intFromPtr(a.items().ptr);
    try std.testing.expectEqual(@as(usize, 0x20), data_addr - base);
}
