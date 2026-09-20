//! Minimal stand-in for the hand-written runtime support library (doc 09).
//!
//! Sized only to prove, for the S-6 spike, that: (a) this module actually imports and uses the
//! real `zhook` dependency (not just an unused import), and (b) `gen/app.zig`'s stub types and
//! `src/main.zig`/`src/mod.zig` have something real to call. It is not a claim about doc 09's
//! final shape.

const std = @import("std");
const zhook = @import("zhook");

/// Base address of GameAssembly.dll. Real code resolves this via `GetModuleHandleW`; the spike
/// just needs a `pub var` that `il2cpp.Method` can add an RVA to.
pub var base: usize = 0;

pub const MethodInfo = opaque {};
pub const Il2CppClass = opaque {};

pub const InitError = error{ModuleNotFound};

pub fn init(options: struct { module: []const u8, wait_ms: u32 = 0 }) InitError!void {
    _ = options;
    // Real implementation: GetModuleHandleW(options.module), poll up to wait_ms.
    base = 0x180000000;
}

pub const log = struct {
    pub fn open(options: struct { console: bool = false, file: ?[]const u8 = null }) void {
        _ = options;
    }
    pub fn close() void {}
    pub fn info(comptime fmt: []const u8, args: anytype) void {
        _ = fmt;
        _ = args;
    }
    pub fn err(comptime fmt: []const u8, args: anytype) void {
        _ = fmt;
        _ = args;
    }
};

pub const thread = struct {
    pub const Attachment = struct {
        pub fn detach(self: Attachment) void {
            _ = self;
        }
    };
    pub const AttachError = error{AttachFailed};
    pub fn attach() AttachError!Attachment {
        return .{};
    }
};

/// Stand-in for `il2cpp.Method(rva, Fn)` (doc 07 §5.3 / doc 09 §5): a comptime function
/// returning a distinct type per (rva, Fn) instantiation, so hook storage is per-method.
pub fn Method(comptime rva: u32, comptime Fn: type) type {
    return struct {
        pub const Signature = Fn;
        pub const Ptr = *const Fn;

        pub fn rvaOf() u32 {
            return rva;
        }

        pub fn ptr() Ptr {
            return @ptrFromInt(base + rva);
        }

        // Proves the zhook dependency resolves and its types compose with `il2cpp.Method` —
        // exactly the mechanism ADR-0006 / doc 07 §5.3 describes for `M.Foo.hook(detour)`.
        const HookT = zhook.StaticHook(rva, Fn);

        pub fn hook(detour: Ptr) !Ptr {
            return HookT.installAt(base + rva, detour);
        }

        pub fn original() Ptr {
            return HookT.original();
        }
    };
}

/// Stand-in for `il2cpp.NoCode` (doc 07 §5.3): methods with no code become a compile error on
/// `.hook()` rather than a jump to `base + 0`.
pub fn NoCode(comptime reason: []const u8) type {
    return struct {
        pub fn hook(detour: anytype) noreturn {
            _ = detour;
            @compileError("il2zig: cannot hook a method with no code: " ++ reason);
        }
    };
}
