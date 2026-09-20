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

/// Zig's start code calls this from `_DllMainCRTStartup` when it is declared in the root file.
/// The signature must match `std.start` exactly: note `LPVOID` is NOT optional, and `BOOL` is an
/// enum in Zig 0.16.
///
/// CORRECTION from measurement (see S-6 write-up): doc 08 §4 says "you return `.TRUE` / `.FALSE`,
/// not `windows.TRUE`" — that is only half right. `windows.BOOL` is `enum(c_int) { FALSE = 0, _ }`
/// with `TRUE` as a `pub const`, not an enum field, so the bare `.TRUE` literal does NOT resolve
/// (compile error: "no field named 'TRUE'"); `.FALSE` does, because it IS a real field. Use the
/// qualified `windows.BOOL.TRUE` for the true case.
pub fn DllMain(hinst: windows.HINSTANCE, reason: windows.DWORD, _: windows.LPVOID) callconv(.winapi) windows.BOOL {
    if (reason == DLL_PROCESS_ATTACH) {
        _ = DisableThreadLibraryCalls(@ptrCast(hinst));
        // Do as little as possible under the loader lock: spawn and return.
        _ = CreateThread(null, 0, bootstrap, null, 0, null);
    }
    return windows.BOOL.TRUE;
}

fn bootstrap(_: ?*anyopaque) callconv(.winapi) windows.DWORD {
    il2cpp.log.open(.{ .console = true, .file = "MyMod.log" });
    defer il2cpp.log.close();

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
