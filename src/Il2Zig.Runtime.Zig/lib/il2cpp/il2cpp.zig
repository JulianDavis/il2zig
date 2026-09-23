//! R-2 — root module: `base`, `init`, `waitForModule`, and the public re-exports (doc 09 §1, §3).
//!
//! This is what a generated project imports as `@import("il2cpp")`. Everything else in this
//! library is implementation detail reachable through here.

const std = @import("std");
const windows = std.os.windows;

pub const types = @import("types.zig");
pub const api = @import("api.zig");
pub const hook = @import("hook.zig");
pub const class = @import("class.zig");
pub const str = @import("string.zig");
pub const thread = @import("thread.zig");
pub const log = @import("log.zig");

// ---------------------------------------------------------------------------- surface (doc 09 §1)

pub const Il2CppObject = types.Il2CppObject;
pub const Il2CppClass = types.Il2CppClass;
pub const Il2CppDomain = types.Il2CppDomain;
pub const Il2CppImage = types.Il2CppImage;
pub const Il2CppAssembly = types.Il2CppAssembly;
pub const Il2CppThread = types.Il2CppThread;
pub const Il2CppString = types.Il2CppString;
pub const MethodInfo = types.MethodInfo;
pub const FieldInfo = types.FieldInfo;
pub const Array = types.Array;

pub const Method = hook.Method;
pub const NoCode = hook.NoCode;

pub const classFromName = class.classFromName;
pub const nestedClass = class.nestedClass;
pub const methodFromName = class.methodFromName;
pub const staticFieldGet = class.staticFieldGet;
pub const staticFieldSet = class.staticFieldSet;
pub const fieldOffset = class.fieldOffset;

// ---------------------------------------------------------------------------- base + init

/// `GameAssembly.dll`'s base address. The single global the whole generated tree reads (doc 07
/// §5.2) — it lives here, not in `gen/`, so `src/` and `gen/` observe the same instance.
pub var base: usize = 0;

pub const InitOptions = struct {
    module: []const u8 = "GameAssembly.dll",
    /// Games load the module a moment after our DLL if we're injected/proxied at process start —
    /// see `waitForModule`. 60s is generous; most games resolve in well under 1s.
    wait_ms: u32 = 60_000,
};

pub const InitError = error{ModuleNotFound};

/// Resolve `GameAssembly.dll`'s base address and bind the `api.*` exports against it.
///
/// Must tolerate being injected (or loaded as a proxy DLL) **before** `GameAssembly.dll` exists —
/// `waitForModule` polls rather than doing a single `GetModuleHandleW` for exactly this reason.
/// Skipping the poll is the standard "works when injected late, crashes at startup" bug.
pub fn init(opts: InitOptions) InitError!void {
    const h = try waitForModule(opts.module, opts.wait_ms);
    base = @intFromPtr(h);
    api.bind(h);
}

// `std.os.windows` was reworked in 0.16 to call NtDll directly and no longer declares
// `GetModuleHandleW` (see "Gotchas that cost an afternoon" in appendix/zig-cheatsheet.md —
// confirmed by grepping `lib/std/os/windows/kernel32.zig`, zero matches). Declare it ourselves.
extern "kernel32" fn GetModuleHandleW(lpModuleName: ?[*:0]const u16) callconv(.winapi) ?windows.HMODULE;
extern "kernel32" fn Sleep(dwMilliseconds: windows.DWORD) callconv(.winapi) void;

/// Poll `GetModuleHandleW` every 50ms until `module` is loaded or `wait_ms` elapses.
///
/// A module name up to 259 UTF-16 code units (MAX_PATH - 1) converts on the stack; longer names
/// are `error.ModuleNotFound` immediately rather than silently truncating.
pub fn waitForModule(module: []const u8, wait_ms: u32) InitError!windows.HMODULE {
    var buf: [260]u16 = undefined;
    // `wtf8ToWtf16Le` trusts the destination buffer is big enough and does not bound-check itself
    // (confirmed by a crash — `index out of bounds` deep inside `utf8ToUtf16LeImpl` — before this
    // guard was added), so reject an overlong name before calling it rather than after. UTF-16
    // code units never outnumber the source UTF-8 bytes, so `module.len >= buf.len` is a safe,
    // conservative bound.
    if (module.len >= buf.len) return error.ModuleNotFound;
    const len = std.unicode.wtf8ToWtf16Le(&buf, module) catch return error.ModuleNotFound;
    buf[len] = 0;
    const name: [*:0]const u16 = buf[0..len :0];

    const poll_interval_ms = 50;
    var waited: u32 = 0;
    while (true) {
        if (GetModuleHandleW(name)) |h| return h;
        if (waited >= wait_ms) return error.ModuleNotFound;
        const step = @min(poll_interval_ms, wait_ms - waited);
        Sleep(step);
        waited += step;
    }
}

// ---------------------------------------------------------------------------- tests

const testing = std.testing;

test "waitForModule succeeds immediately for an already-loaded module" {
    // kernel32.dll is loaded in every Windows process, including this test runner.
    const h = try waitForModule("kernel32.dll", 1_000);
    try testing.expect(@intFromPtr(h) != 0);
}

extern "kernel32" fn GetTickCount64() callconv(.winapi) u64;

test "waitForModule times out cleanly for a module that will never load" {
    // `std.time.Timer` no longer exists in 0.16 (grepped `lib/std/time.zig`: only unit-conversion
    // constants remain) — `GetTickCount64` gives us the same measurement directly.
    const start = GetTickCount64();
    const result = waitForModule("this-dll-does-not-exist-il2zig-test.dll", 150);
    const elapsed_ms = GetTickCount64() - start;
    try testing.expectError(error.ModuleNotFound, result);
    // Should have actually waited close to wait_ms, not returned instantly.
    try testing.expect(elapsed_ms >= 100);
}

test "waitForModule rejects an overlong module name instead of truncating" {
    const long_name = "x" ** 300 ++ ".dll";
    try testing.expectError(error.ModuleNotFound, waitForModule(long_name, 10));
}

test "init resolves base and binds api against an already-loaded module" {
    base = 0;
    try init(.{ .module = "kernel32.dll", .wait_ms = 1_000 });
    try testing.expect(base != 0);
}

test {
    // Pull in every submodule's tests when running `zig build test` from this file.
    testing.refAllDecls(@This());
    _ = types;
    _ = api;
    _ = hook;
    _ = class;
    _ = str;
    _ = thread;
    _ = log;
}
