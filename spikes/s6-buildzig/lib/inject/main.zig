//! Minimal DLL injector, modelled on doc 08 §8.
//!
//! Scope for the S-6 spike: prove `addExecutable` + `addRunArtifact` + `addFileArg` wire up and
//! that `zig build inject` builds and runs this executable. It intentionally does NOT get
//! exercised against a real running game in this spike — `SomeGame.exe` will not be found, and
//! that is treated as success (the injector reports the failure cleanly and exits non-zero,
//! rather than hanging or crashing).
//!
//! Usage:
//!   inject.exe --process SomeGame.exe MyMod.dll
//!   inject.exe --pid 12345 MyMod.dll

const std = @import("std");
const windows = std.os.windows;

const kernel32 = struct {
    extern "kernel32" fn CreateToolhelp32Snapshot(flags: windows.DWORD, process_id: windows.DWORD) callconv(.winapi) windows.HANDLE;
    extern "kernel32" fn Process32FirstW(snapshot: windows.HANDLE, entry: *PROCESSENTRY32W) callconv(.winapi) windows.BOOL;
    extern "kernel32" fn Process32NextW(snapshot: windows.HANDLE, entry: *PROCESSENTRY32W) callconv(.winapi) windows.BOOL;
    extern "kernel32" fn CloseHandle(h: windows.HANDLE) callconv(.winapi) windows.BOOL;
    extern "kernel32" fn OpenProcess(access: windows.DWORD, inherit: windows.BOOL, pid: windows.DWORD) callconv(.winapi) ?windows.HANDLE;
    extern "kernel32" fn VirtualAllocEx(process: windows.HANDLE, addr: ?*anyopaque, size: windows.SIZE_T, alloc_type: windows.DWORD, protect: windows.DWORD) callconv(.winapi) ?*anyopaque;
    extern "kernel32" fn VirtualFreeEx(process: windows.HANDLE, addr: *anyopaque, size: windows.SIZE_T, free_type: windows.DWORD) callconv(.winapi) windows.BOOL;
    extern "kernel32" fn WriteProcessMemory(process: windows.HANDLE, addr: *anyopaque, buf: *const anyopaque, size: windows.SIZE_T, written: ?*windows.SIZE_T) callconv(.winapi) windows.BOOL;
    extern "kernel32" fn CreateRemoteThread(process: windows.HANDLE, attrs: ?*anyopaque, stack_size: windows.SIZE_T, start: *const anyopaque, param: ?*anyopaque, flags: windows.DWORD, tid: ?*windows.DWORD) callconv(.winapi) ?windows.HANDLE;
    extern "kernel32" fn WaitForSingleObject(h: windows.HANDLE, ms: windows.DWORD) callconv(.winapi) windows.DWORD;
    extern "kernel32" fn GetExitCodeThread(h: windows.HANDLE, code: *windows.DWORD) callconv(.winapi) windows.BOOL;
    extern "kernel32" fn GetModuleHandleW(name: ?[*:0]const u16) callconv(.winapi) ?windows.HMODULE;
    extern "kernel32" fn GetProcAddress(module: windows.HMODULE, name: [*:0]const u8) callconv(.winapi) ?windows.FARPROC;
};

const PROCESSENTRY32W = extern struct {
    dwSize: windows.DWORD = @sizeOf(PROCESSENTRY32W),
    cntUsage: windows.DWORD = 0,
    th32ProcessID: windows.DWORD = 0,
    th32DefaultHeapID: windows.ULONG_PTR = 0,
    th32ModuleID: windows.DWORD = 0,
    cntThreads: windows.DWORD = 0,
    th32ParentProcessID: windows.DWORD = 0,
    pcPriClassBase: windows.LONG = 0,
    dwFlags: windows.DWORD = 0,
    szExeFile: [260]u16 = undefined,
};

const TH32CS_SNAPPROCESS: windows.DWORD = 0x00000002;
const PROCESS_CREATE_THREAD: windows.DWORD = 0x0002;
const PROCESS_QUERY_INFORMATION: windows.DWORD = 0x0400;
const PROCESS_VM_OPERATION: windows.DWORD = 0x0008;
const PROCESS_VM_WRITE: windows.DWORD = 0x0020;
const PROCESS_VM_READ: windows.DWORD = 0x0010;
const MEM_COMMIT: windows.DWORD = 0x1000;
const MEM_RESERVE: windows.DWORD = 0x2000;
const MEM_RELEASE: windows.DWORD = 0x8000;
const PAGE_READWRITE: windows.DWORD = 0x04;
const INFINITE: windows.DWORD = 0xFFFFFFFF;

fn findPidByName(allocator: std.mem.Allocator, exe_name: []const u8) !windows.DWORD {
    const snapshot = kernel32.CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (@intFromPtr(snapshot) == @as(usize, @bitCast(@as(isize, -1)))) return error.SnapshotFailed;
    defer _ = kernel32.CloseHandle(snapshot);

    var entry: PROCESSENTRY32W = .{};
    entry.dwSize = @sizeOf(PROCESSENTRY32W);

    // NOTE: `.TRUE` is NOT a valid enum literal for `windows.BOOL` — see S-6 write-up. `TRUE` is
    // a `pub const` on `Bool(Backing)`, not an enum field, and Zig's `.foo` literal syntax only
    // matches actual field names. `.FALSE` works (it IS a field); everywhere else use `.toBool()`.
    if (!kernel32.Process32FirstW(snapshot, &entry).toBool()) return error.ProcessNotFound;
    while (true) {
        const len = std.mem.indexOfScalar(u16, &entry.szExeFile, 0) orelse entry.szExeFile.len;
        const name_utf8 = try std.unicode.utf16LeToUtf8Alloc(allocator, entry.szExeFile[0..len]);
        defer allocator.free(name_utf8);
        if (std.ascii.eqlIgnoreCase(name_utf8, exe_name)) return entry.th32ProcessID;
        if (!kernel32.Process32NextW(snapshot, &entry).toBool()) break;
    }
    return error.ProcessNotFound;
}

fn inject(pid: windows.DWORD, dll_path: []const u8) !void {
    const allocator = std.heap.page_allocator;
    const path_w = try std.unicode.utf8ToUtf16LeAllocZ(allocator, dll_path);
    defer allocator.free(path_w);

    const process = kernel32.OpenProcess(
        PROCESS_CREATE_THREAD | PROCESS_VM_OPERATION | PROCESS_VM_WRITE | PROCESS_VM_READ | PROCESS_QUERY_INFORMATION,
        .FALSE,
        pid,
    ) orelse return error.OpenProcessFailed;
    defer _ = kernel32.CloseHandle(process);

    const buf_size: windows.SIZE_T = (path_w.len + 1) * @sizeOf(u16);
    const remote_buf = kernel32.VirtualAllocEx(process, null, buf_size, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE) orelse
        return error.VirtualAllocExFailed;
    defer _ = kernel32.VirtualFreeEx(process, remote_buf, 0, MEM_RELEASE);

    if (!kernel32.WriteProcessMemory(process, remote_buf, path_w.ptr, buf_size, null).toBool())
        return error.WriteProcessMemoryFailed;

    const k32 = kernel32.GetModuleHandleW(std.unicode.utf8ToUtf16LeStringLiteral("kernel32.dll")) orelse
        return error.Kernel32NotFound;
    const load_library = kernel32.GetProcAddress(k32, "LoadLibraryW") orelse return error.LoadLibraryWNotFound;

    const thread = kernel32.CreateRemoteThread(process, null, 0, @ptrCast(load_library), remote_buf, 0, null) orelse
        return error.CreateRemoteThreadFailed;
    defer _ = kernel32.CloseHandle(thread);

    _ = kernel32.WaitForSingleObject(thread, INFINITE);
    var exit_code: windows.DWORD = 0;
    _ = kernel32.GetExitCodeThread(thread, &exit_code);
    if (exit_code == 0) return error.LoadLibraryWReturnedNull;
}

// Zig 0.16 changed how a program receives argv: there is no free-standing
// `std.process.argsAlloc` anymore. The root `main` now optionally takes a
// `std.process.Init` (or the lighter `Init.Minimal`) as its first parameter,
// and `init.minimal.args.toSlice(allocator)` gives you argv. This was NOT
// anticipated by doc 08 §8's "no dependencies" sketch and is a real,
// measured Zig-0.16 API break, not a std.Build API break — see S-6 write-up.
pub fn main(init: std.process.Init) !void {
    const allocator = init.arena.allocator();

    const args = try init.minimal.args.toSlice(allocator);
    if (args.len < 4) {
        std.debug.print(
            "usage: inject.exe --process <exe-name> <dll-path>\n" ++
                "       inject.exe --pid <pid> <dll-path>\n",
            .{},
        );
        return error.UsageError;
    }

    const mode = args[1];
    const target = args[2];
    const dll_path = args[3];

    const pid: windows.DWORD = if (std.mem.eql(u8, mode, "--process"))
        findPidByName(allocator, target) catch |e| {
            std.debug.print("process not found: '{s}' ({s})\n", .{ target, @errorName(e) });
            return e;
        }
    else if (std.mem.eql(u8, mode, "--pid"))
        std.fmt.parseInt(windows.DWORD, target, 10) catch return error.BadPid
    else {
        std.debug.print("unknown mode '{s}', expected --process or --pid\n", .{mode});
        return error.UsageError;
    };

    inject(pid, dll_path) catch |e| {
        std.debug.print("injection failed: {s}\n", .{@errorName(e)});
        return e;
    };
    std.debug.print("injected {s} into pid {d}\n", .{ dll_path, pid });
}
