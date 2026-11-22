//! R-8 — `Method` and `NoCode`, the centrepiece of the hooking ergonomics (doc 09 §5).
//!
//! `Method` is a thin wrapper over `zhook.Hook(Fn)`: it adds only the IL2CPP-specific part (the
//! RVA-plus-module-base address) and the per-method storage that falls out of comptime memoisation
//! for free. Everything about instruction patching, trampolines and `MH_STATUS` mapping lives in
//! zhook itself (ADR-0006) — this file must not reimplement any of it.
//!
//! Deviation from doc 09's sketch: none. zhook's real `Hook(Fn)` API (`.empty`, `installAt`,
//! `originalOrNull`, `remove`) matches the doc's sketch exactly — checked directly against
//! `C:\Users\Julian\git\zhook\src\zhook.zig`.

const std = @import("std");
const zhook = @import("zhook");
const root = @import("il2cpp.zig");

pub fn Method(comptime rva_: u32, comptime Fn: type) type {
    return struct {
        // ⚠ LOAD-BEARING. Zig identifies a generic struct by the comptime values it *captures*,
        // not by the arguments passed to the function that returned it. A parameter the body
        // never references contributes nothing to the type's identity. Drop this line and
        // `Method(0x1000, Fn)` becomes the *same type* as `Method(0x2000, Fn)` — every method with
        // a matching signature would then share one trampoline, and hooking any of them would
        // corrupt all the others. Not hypothetical: this exact bug was found in zhook's own
        // `StaticHook` during development (ADR-0006; appendix/zig-cheatsheet.md's Comptime
        // section) and zhook carries a regression test for it. Do not "clean this up".
        pub const rva: u32 = rva_;
        pub const Signature = Fn;

        /// Marks an `M` entry for `verify.zig`'s force-analysis walk, which must not recurse into
        /// one: evaluating the entry already resolves `Fn`, and `hook`/`ptr` are this library's code.
        pub const __il2zig_method_entry = {};

        var state: zhook.Hook(Fn) = .empty;

        /// Address of the method in the loaded image. Calls the hook's detour if one is installed
        /// — this is the same address `hook()` patches, not a bypass.
        pub inline fn ptr() *const Fn {
            std.debug.assert(root.base != 0); // il2cpp.init() not called
            return @ptrFromInt(root.base + rva);
        }

        /// Install `detour`. Returns the typed trampoline for calling the original.
        pub fn hook(detour: *const Fn) !*const Fn {
            std.debug.assert(root.base != 0);
            return state.installAt(root.base + rva, detour);
        }

        /// The original, after `hook()`. Panics if not hooked.
        pub inline fn original() *const Fn {
            return state.originalOrNull() orelse std.debug.panic(
                "il2zig: original() before hook() (rva 0x{X})",
                .{rva},
            );
        }

        pub fn unhook() !void {
            return state.remove();
        }
    };
}

/// A method with no code (`Rva == null` in the IR — abstract, extern, or otherwise unresolvable).
/// `.hook()` on it is a compile error with a readable message rather than a jump to `base + 0`.
pub fn NoCode(comptime reason: []const u8) type {
    return struct {
        pub const rva: ?u32 = null;
        /// See `Method`'s `__il2zig_method_entry`. Walking into this would hit `ptr`'s `@compileError`.
        pub const __il2zig_method_entry = {};
        pub fn ptr() noreturn {
            @compileError("il2zig: no code — " ++ reason);
        }
        pub fn hook(_: anytype) noreturn {
            @compileError("il2zig: cannot hook — " ++ reason);
        }
    };
}

// ---------------------------------------------------------------------------- tests

const testing = std.testing;

const Sig = fn (c_int) callconv(.c) c_int;

test "distinct RVAs produce distinct hook storage" {
    // R-8 acceptance, verbatim from doc 09 §5: the identity test that pins the load-bearing
    // `rva` capture. If this ever fails, someone removed the `pub const rva: u32 = rva_;` line
    // above and every hooked method in a real game would silently share one trampoline.
    try testing.expect(Method(0x1000, Sig) != Method(0x2000, Sig));
    try testing.expect(Method(0x1000, Sig) == Method(0x1000, Sig));
}

noinline fn addOne(x: c_int) callconv(.c) c_int {
    return x + 1;
}

noinline fn addOneHundred(x: c_int) callconv(.c) c_int {
    return x + 100;
}

// Held in a `var` so the compiler must emit a real indirect call rather than folding the hooked
// function's body into the test — same technique zhook's own test suite uses.
var add_fn: *const Sig = &addOne;

test "Method(rva, Fn) hooks a real in-process function through root.base" {
    // R-8's live-game acceptance ("a hook fires in a live game") can't run here without a game,
    // but the mechanism itself — RVA + base, install, call, original(), unhook — is fully real
    // and fully testable in-process: `base` is a runtime `pub var`, so we set it to make
    // `base + rva` land exactly on `addOne`, exactly as `il2cpp.init()` would after resolving
    // GameAssembly.dll's real base.
    const rva: u32 = 0x1000;
    root.base = @intFromPtr(&addOne) - rva;
    defer root.base = 0;

    const M = Method(rva, Sig);
    try testing.expectEqual(&addOne, M.ptr());

    const original = try M.hook(&addOneHundred);
    try testing.expectEqual(@as(c_int, 101), add_fn(1)); // detour fires
    try testing.expectEqual(@as(c_int, 2), original(1)); // original still reachable
    try testing.expectEqual(@as(c_int, 2), M.original()(1));

    try M.unhook();
    try testing.expectEqual(@as(c_int, 2), add_fn(1)); // unhook restores
}

test "NoCode makes hook() a compile error only when actually called" {
    const T = NoCode("abstract method has no implementation");
    try testing.expect(@TypeOf(T.rva) == ?u32);
    try testing.expect(T.rva == null);
    // T.hook(...) is intentionally not called here — @compileError inside a function that's
    // never invoked is never triggered (appendix/zig-cheatsheet.md's Comptime section). Calling it would fail
    // this file's compilation, which is exactly the point in generated code.
}
