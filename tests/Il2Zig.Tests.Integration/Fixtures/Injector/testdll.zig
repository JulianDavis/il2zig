//! Test fixture for InjectorEndToEndTests — NOT part of the generated project template.
//!
//! Mirrors the real `src/main.zig` template's DllMain shape (doc 08 §4): do nothing but spawn a
//! worker thread under the loader lock, and let the worker do the actual work. The worker writes
//! a marker file whose path comes from the `IL2ZIG_TEST_MARKER` environment variable — set by the
//! test before spawning the host process, so it's inherited by the host and, transitively, by
//! this DLL once injected into it.

const std = @import("std");
const windows = std.os.windows;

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
extern "kernel32" fn GetEnvironmentVariableW(name: [*:0]const u16, buf: [*]u16, size: windows.DWORD) callconv(.winapi) windows.DWORD;
extern "kernel32" fn CreateFileW(
    lpFileName: [*:0]const u16,
    dwDesiredAccess: windows.DWORD,
    dwShareMode: windows.DWORD,
    lpSecurityAttributes: ?*anyopaque,
    dwCreationDisposition: windows.DWORD,
    dwFlagsAndAttributes: windows.DWORD,
    hTemplateFile: ?*anyopaque,
) callconv(.winapi) *anyopaque;
extern "kernel32" fn WriteFile(
    hFile: *anyopaque,
    lpBuffer: [*]const u8,
    nNumberOfBytesToWrite: windows.DWORD,
    lpNumberOfBytesWritten: ?*windows.DWORD,
    lpOverlapped: ?*anyopaque,
) callconv(.winapi) windows.BOOL;
extern "kernel32" fn CloseHandle(h: *anyopaque) callconv(.winapi) windows.BOOL;
extern "kernel32" fn GetCurrentProcessId() callconv(.winapi) windows.DWORD;

const INVALID_HANDLE_VALUE: *anyopaque = @ptrFromInt(std.math.maxInt(usize));

pub fn DllMain(hinst: windows.HINSTANCE, reason: windows.DWORD, _: windows.LPVOID) callconv(.winapi) windows.BOOL {
    if (reason == DLL_PROCESS_ATTACH) {
        _ = DisableThreadLibraryCalls(@ptrCast(hinst));
        _ = CreateThread(null, 0, writeMarker, null, 0, null);
    }
    return windows.BOOL.TRUE;
}

fn writeMarker(_: ?*anyopaque) callconv(.winapi) windows.DWORD {
    var name_buf: [32]u16 = undefined;
    const name = std.unicode.utf8ToUtf16LeStringLiteral("IL2ZIG_TEST_MARKER");
    @memcpy(name_buf[0..name.len], name);
    name_buf[name.len] = 0;

    var path_buf: [512]u16 = undefined;
    const len = GetEnvironmentVariableW(name_buf[0..name.len :0], &path_buf, path_buf.len);
    if (len == 0 or len >= path_buf.len) return 1; // env var not set — nothing to do

    const h = CreateFileW(path_buf[0..len :0], 0x40000000, 1, null, 2, 0x80, null);
    if (h == INVALID_HANDLE_VALUE) return 1;
    defer _ = CloseHandle(h);

    var buf: [64]u8 = undefined;
    const line = std.fmt.bufPrint(&buf, "injected pid {d}\n", .{GetCurrentProcessId()}) catch "injected\n";
    var written: windows.DWORD = 0;
    _ = WriteFile(h, line.ptr, @intCast(line.len), &written, null);
    return 0;
}
