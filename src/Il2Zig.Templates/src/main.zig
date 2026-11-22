//! DLL entry point. il2zig generated this once; it is yours now.

const std = @import("std");
const windows = std.os.windows;
const il2cpp = @import("il2cpp");
const mod = @import("mod.zig");

const DLL_PROCESS_ATTACH: windows.DWORD = 1;

extern "kernel32" fn DisableThreadLibraryCalls(h: windows.HMODULE) callconv(.winapi) windows.BOOL;
extern "kernel32" fn CreateThread(
    attrs: ?*anyopaque,
    stack_size: usize,
    start: *const fn (?*anyopaque) callconv(.winapi) windows.DWORD,
    param: ?*anyopaque,
    flags: windows.DWORD,
    tid: ?*windows.DWORD,
) callconv(.winapi) ?windows.HANDLE;

/// Zig's default panic handler writes to stderr, which a game doesn't have, and exits with code 3:
/// a panic in a detour (or a UBSan check in C code) makes the game vanish with no trace. This one
/// logs the message first. UBSan panics from C come through here as well.
pub const panic = std.debug.FullPanic(logPanic);

fn logPanic(msg: []const u8, first_trace_addr: ?usize) noreturn {
    il2cpp.log.err("PANIC: {s} (at 0x{X})", .{ msg, first_trace_addr orelse @returnAddress() });
    std.debug.defaultPanic(msg, first_trace_addr);
}

/// Zig's start code calls this from `_DllMainCRTStartup` when it is declared in the root file.
/// The signature must match `std.start` exactly: note `LPVOID` is NOT optional, and `BOOL` is an
/// enum in Zig 0.16 — you return `windows.BOOL.TRUE` / `.FALSE`. `TRUE` is a `pub const`, not an
/// enum field, so the bare `.TRUE` literal does not resolve; only `.FALSE` does, because it is a
/// real field. (Corrected from an earlier draft of doc 08 §4 by S-6, which found this by
/// compiling: `error: no field named 'TRUE' in enum 'os.windows.Bool(c_int)'`.)
pub fn DllMain(hinst: windows.HINSTANCE, reason: windows.DWORD, _: windows.LPVOID) callconv(.winapi) windows.BOOL {
    if (reason == DLL_PROCESS_ATTACH) {
        _ = DisableThreadLibraryCalls(@ptrCast(hinst));
        // Do as little as possible under the loader lock: spawn and return.
        _ = CreateThread(null, 0, bootstrap, null, 0, null);
    }
    return windows.BOOL.TRUE;
}

fn bootstrap(_: ?*anyopaque) callconv(.winapi) windows.DWORD {
    // Never closed: hooks keep logging on game threads long after this thread returns. The log
    // is unbuffered, so nothing is lost when the process exits and Windows closes the handle.
    il2cpp.log.open(.{ .console = true, .file = "MyMod.log" });

    il2cpp.init(.{ .module = "GameAssembly.dll", .wait_ms = 60_000 }) catch |e| {
        il2cpp.log.err("il2cpp.init failed: {s}", .{@errorName(e)});
        return 1;
    };

    // Every thread that touches IL2CPP must be attached to the domain.
    const attachment = il2cpp.thread.attach() catch |e| {
        il2cpp.log.err("thread attach failed: {s}", .{@errorName(e)});
        return 1;
    };
    defer attachment.detach();

    mod.run() catch |e| il2cpp.log.err("mod.run failed: {s}", .{@errorName(e)});
    return 0;
}
