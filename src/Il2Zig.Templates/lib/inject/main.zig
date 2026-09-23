//! `inject.exe` — the companion DLL injector (doc 08 §8). No dependencies.
//!
//! Usage:
//!   inject.exe --process SomeGame.exe MyMod.dll
//!   inject.exe --pid 12345 MyMod.dll
//!
//! 1. Find the PID: `CreateToolhelp32Snapshot` + `Process32{First,Next}W`, or take `--pid` as-is.
//! 2. `OpenProcess` with the four access rights `CreateRemoteThread` + `WriteProcessMemory` need.
//! 3. Refuse a 32-bit target outright (ADR-0005: Windows x64 only) — checked via `IsWow64Process`
//!    before touching the process any further.
//! 4. `VirtualAllocEx` a buffer in the target, `WriteProcessMemory` the DLL's **absolute** path as
//!    UTF-16 into it (a relative path would resolve against the target process's own working
//!    directory, not ours).
//! 5. `CreateRemoteThread` starting at `kernel32.dll!LoadLibraryW` — `kernel32.dll` loads at the
//!    same base address in every process on a given boot, so its exports are valid function
//!    pointers across the process boundary — with the remote buffer as the thread's argument.
//! 6. `WaitForSingleObject`, then read the thread's exit code: `LoadLibraryW`'s return value (an
//!    `HMODULE`, truncated to 32 bits by `GetExitCodeThread`) — non-zero means the DLL loaded.
//! 7. `VirtualFreeEx` the buffer.
//!
//! Every failure path below names the actual cause (process not found by name/pid, access denied
//! — typically means "run as administrator", architecture mismatch, `LoadLibraryW` returning 0 —
//! means the DLL loaded far enough to run but failed inside, check its log) rather than a bare
//! error code.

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
    extern "kernel32" fn GetLastError() callconv(.winapi) windows.DWORD;
    extern "kernel32" fn IsWow64Process(process: windows.HANDLE, wow64: *windows.BOOL) callconv(.winapi) windows.BOOL;
    extern "kernel32" fn GetCurrentProcess() callconv(.winapi) windows.HANDLE;
    extern "kernel32" fn GetFullPathNameW(
        lpFileName: [*:0]const u16,
        nBufferLength: windows.DWORD,
        lpBuffer: [*]u16,
        lpFilePart: ?*?[*:0]u16,
    ) callconv(.winapi) windows.DWORD;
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
const ERROR_ACCESS_DENIED: windows.DWORD = 5;

const InjectError = error{
    ProcessNotFound,
    AmbiguousProcessName,
    SnapshotFailed,
    OpenProcessAccessDenied,
    OpenProcessFailed,
    Wow64CheckFailed,
    TargetIs32Bit,
    VirtualAllocExFailed,
    WriteProcessMemoryFailed,
    Kernel32NotFound,
    LoadLibraryWNotFound,
    CreateRemoteThreadFailed,
    LoadLibraryWReturnedNull,
    PathTooLong,
    BadPid,
    UsageError,
};

/// Finds the PID for `exe_name`, refusing to guess when more than one process matches.
///
/// `--process` matches by executable NAME, and nothing stops two unrelated processes — a launcher
/// and the game it spawned, a crash handler, or a second instance the player forgot was running —
/// from sharing that name. Silently picking `Process32FirstW`'s first hit is exactly how you
/// inject into the wrong process without any indication anything went wrong: found for real during
/// this track's own e2e test, whose fixture host originally shared a name with an unrelated
/// process already running on the test machine (dotnet test's own VSTest worker) — the injector
/// reported success, and the intended target never got the DLL. Collecting every match and
/// refusing the ambiguous case is the fix; renaming the one fixture that collided that one time
/// would not be.
fn findPidByName(allocator: std.mem.Allocator, exe_name: []const u8) InjectError!windows.DWORD {
    const snapshot = kernel32.CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (@intFromPtr(snapshot) == @as(usize, @bitCast(@as(isize, -1)))) return error.SnapshotFailed;
    defer _ = kernel32.CloseHandle(snapshot);

    var matches: std.ArrayList(windows.DWORD) = .empty;
    defer matches.deinit(allocator);

    var entry: PROCESSENTRY32W = .{};
    entry.dwSize = @sizeOf(PROCESSENTRY32W);

    // `windows.BOOL` is `Bool(c_int)`, an enum where only `.FALSE` is a real field (`TRUE` is a
    // `pub const`, not a field — see appendix/zig-cheatsheet.md's DLLs section). `.toBool()` is
    // the safe way to test it everywhere below.
    if (kernel32.Process32FirstW(snapshot, &entry).toBool()) {
        while (true) {
            const len = std.mem.indexOfScalar(u16, &entry.szExeFile, 0) orelse entry.szExeFile.len;
            if (std.unicode.utf16LeToUtf8Alloc(allocator, entry.szExeFile[0..len])) |name_utf8| {
                defer allocator.free(name_utf8);
                if (std.ascii.eqlIgnoreCase(name_utf8, exe_name)) {
                    matches.append(allocator, entry.th32ProcessID) catch return error.ProcessNotFound;
                }
            } else |_| {
                // A process whose name doesn't decode as valid UTF-16 can't be `exe_name` either
                // way — skip it rather than failing the whole scan over one unrelated process.
            }
            if (!kernel32.Process32NextW(snapshot, &entry).toBool()) break;
        }
    }

    switch (matches.items.len) {
        0 => return error.ProcessNotFound,
        1 => return matches.items[0],
        else => {
            std.debug.print("ambiguous process name '{s}' — {d} running processes match:\n", .{ exe_name, matches.items.len });
            for (matches.items) |pid| std.debug.print("  pid {d}\n", .{pid});
            std.debug.print("use --pid <pid> to pick one.\n", .{});
            return error.AmbiguousProcessName;
        },
    }
}

/// ADR-0005: Windows x64 only. A 32-bit target process is a hard error, not a degraded mode —
/// `IsWow64Process` reports `true` when `process` is a 32-bit process running under WOW64 on a
/// 64-bit OS, which is exactly the case we must refuse.
fn assertNot32Bit(process: windows.HANDLE) InjectError!void {
    var is_wow64: windows.BOOL = .FALSE;
    if (!kernel32.IsWow64Process(process, &is_wow64).toBool()) return error.Wow64CheckFailed;
    if (is_wow64.toBool()) return error.TargetIs32Bit;
}

fn inject(allocator: std.mem.Allocator, process: windows.HANDLE, dll_path_abs_w: [:0]const u16) InjectError!void {
    const buf_size: windows.SIZE_T = (dll_path_abs_w.len + 1) * @sizeOf(u16);
    const remote_buf = kernel32.VirtualAllocEx(process, null, buf_size, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE) orelse
        return error.VirtualAllocExFailed;
    defer _ = kernel32.VirtualFreeEx(process, remote_buf, 0, MEM_RELEASE);

    if (!kernel32.WriteProcessMemory(process, remote_buf, dll_path_abs_w.ptr, buf_size, null).toBool())
        return error.WriteProcessMemoryFailed;

    // `kernel32.dll` is loaded at the same base address in every process (system-wide, per boot),
    // so an address resolved via `GetProcAddress` in *this* process is a valid function pointer to
    // hand to `CreateRemoteThread` in the *target* process.
    const k32 = kernel32.GetModuleHandleW(std.unicode.utf8ToUtf16LeStringLiteral("kernel32.dll")) orelse
        return error.Kernel32NotFound;
    const load_library = kernel32.GetProcAddress(k32, "LoadLibraryW") orelse return error.LoadLibraryWNotFound;

    const thread = kernel32.CreateRemoteThread(process, null, 0, @ptrCast(load_library), remote_buf, 0, null) orelse
        return error.CreateRemoteThreadFailed;
    defer _ = kernel32.CloseHandle(thread);

    _ = kernel32.WaitForSingleObject(thread, INFINITE);
    var exit_code: windows.DWORD = 0;
    _ = kernel32.GetExitCodeThread(thread, &exit_code);
    // `LoadLibraryW`'s return value is an `HMODULE`, truncated to 32 bits by `GetExitCodeThread` —
    // non-zero means it loaded. Zero means the DLL's `DllMain` returned `FALSE` or the load
    // otherwise failed inside the target process; check the mod's own log for why.
    if (exit_code == 0) return error.LoadLibraryWReturnedNull;
    _ = allocator;
}

/// Resolves `dll_path` to an absolute, NUL-terminated UTF-16 path. `WriteProcessMemory` writes
/// this into the *target* process's address space, and `LoadLibraryW` there resolves a relative
/// path against the target's own working directory — not ours — so a relative path silently loads
/// the wrong file (or nothing). Always send an absolute path.
///
/// Uses `GetFullPathNameW` directly rather than `std.fs`/`std.Io.Dir`: it does the exact
/// Win32-semantics path join+normalize we need (no filesystem access required — the file need not
/// exist yet), and 0.16 folded `std.fs`'s old synchronous helpers into the new `std.Io` interface,
/// which would otherwise drag an `Io` implementation into a "no dependencies" tool (appendix/
/// zig-cheatsheet.md: "declare the extern kernel32 prototype yourself rather than hunting for it").
fn absoluteDllPathW(allocator: std.mem.Allocator, dll_path: []const u8) InjectError![:0]const u16 {
    const dll_path_w = std.unicode.utf8ToUtf16LeAllocZ(allocator, dll_path) catch return error.PathTooLong;

    // First call with a generous fixed buffer — MAX_PATH-ish paths are the overwhelming case, and
    // a mod's DLL living under a >32K-char path is not a scenario worth supporting.
    var buf: [32768]u16 = undefined;
    const len = kernel32.GetFullPathNameW(dll_path_w, buf.len, &buf, null);
    if (len == 0 or len >= buf.len) return error.PathTooLong;

    const out = allocator.allocSentinel(u16, len, 0) catch return error.PathTooLong;
    @memcpy(out, buf[0..len]);
    return out;
}

pub fn main(init: std.process.Init) !void {
    const allocator = init.arena.allocator();

    // Zig 0.16 removed the free-standing `std.process.argsAlloc`; argv now comes from the
    // `std.process.Init` the runtime passes to `main` (S-6) — `init.minimal.args.toSlice(alloc)`.
    const args = init.minimal.args.toSlice(allocator) catch |e| {
        std.debug.print("could not read command-line arguments: {s}\n", .{@errorName(e)});
        return e;
    };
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
            switch (e) {
                // findPidByName already printed the detailed "N processes match" listing —
                // nothing to add here, and printing a second, different-sounding message over it
                // would be actively confusing.
                error.AmbiguousProcessName => {},
                error.ProcessNotFound => std.debug.print("process not found: '{s}' ({s})\n", .{ target, @errorName(e) }),
                else => std.debug.print("could not enumerate processes: '{s}' ({s})\n", .{ target, @errorName(e) }),
            }
            return e;
        }
    else if (std.mem.eql(u8, mode, "--pid"))
        std.fmt.parseInt(windows.DWORD, target, 10) catch {
            std.debug.print("'{s}' is not a valid process id\n", .{target});
            return error.BadPid;
        }
    else {
        std.debug.print("unknown mode '{s}', expected --process or --pid\n", .{mode});
        return error.UsageError;
    };

    const process = kernel32.OpenProcess(
        PROCESS_CREATE_THREAD | PROCESS_VM_OPERATION | PROCESS_VM_WRITE | PROCESS_VM_READ | PROCESS_QUERY_INFORMATION,
        .FALSE,
        pid,
    ) orelse {
        const last_error = kernel32.GetLastError();
        if (last_error == ERROR_ACCESS_DENIED) {
            std.debug.print(
                "access denied opening pid {d} — run inject.exe as administrator, or the target " ++
                    "is a protected process\n",
                .{pid},
            );
            return error.OpenProcessAccessDenied;
        }
        std.debug.print("could not open pid {d} (Win32 error {d})\n", .{ pid, last_error });
        return error.OpenProcessFailed;
    };
    defer _ = kernel32.CloseHandle(process);

    assertNot32Bit(process) catch |e| {
        switch (e) {
            error.TargetIs32Bit => std.debug.print(
                "pid {d} is a 32-bit process — il2zig only supports 64-bit games (ADR-0005)\n",
                .{pid},
            ),
            else => std.debug.print("could not determine target process architecture: {s}\n", .{@errorName(e)}),
        }
        return e;
    };

    const dll_path_abs_w = absoluteDllPathW(allocator, dll_path) catch |e| {
        std.debug.print("could not resolve an absolute path for '{s}': {s}\n", .{ dll_path, @errorName(e) });
        return e;
    };

    inject(allocator, process, dll_path_abs_w) catch |e| {
        std.debug.print("injection into pid {d} failed: {s}\n", .{ pid, @errorName(e) });
        return e;
    };
    std.debug.print("injected {s} into pid {d}\n", .{ dll_path, pid });
}
