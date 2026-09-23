//! R-4 — console + file logging (doc 09 §9).
//!
//! Unity games are typically built without a console, so `AllocConsole` is how you see anything
//! at all. File output opens next to the DLL and is written **unbuffered**: every line reaches the
//! OS via `WriteFile` before the call returns, so a line is never lost to a game crash — it just
//! isn't fsync'd to disk (see `write` below for why `FlushFileBuffers` is not in this path). Every
//! line carries a timestamp and thread id, and writes are serialised, because hooks run on many
//! threads concurrently (doc 09 §9).
//!
//! Deviation from doc 09's sketch: none of `std.fs.File`, `std.Thread.Mutex`, or
//! `std.time.milliTimestamp` are used, and that's deliberate rather than an oversight — Zig 0.16
//! reworked all three away from what doc 09 implicitly assumed (details in "Gotchas that cost an
//! afternoon", appendix/zig-cheatsheet.md). So this file talks to Win32 directly (`CreateFileW`/
//! `WriteFile`, `GetLocalTime`, `AllocConsole` + `WriteConsoleA`) and locks writes with
//! `sync.Lock` (a Win32 SRWLOCK) instead of `std.Thread.Mutex` — the same lock type `class.zig`
//! uses to guard its image cache, since both are shared state hooks touch from arbitrary threads.

const std = @import("std");
const windows = std.os.windows;
const sync = @import("sync.zig");

pub const Level = enum(u8) {
    info = 0,
    warn = 1,
    err = 2,

    fn label(self: Level) []const u8 {
        return switch (self) {
            .info => "INFO",
            .warn => "WARN",
            .err => "ERR ",
        };
    }
};

pub const Options = struct {
    console: bool = true,
    file: ?[]const u8 = null,
    level: Level = .info,
};

// ---------------------------------------------------------------------------- Win32 surface
// None of these are in `std.os.windows` in 0.16 (see module doc comment) — hand-written, matching
// the WinAPI docs exactly.

const HANDLE = *anyopaque;
const INVALID_HANDLE_VALUE: HANDLE = @ptrFromInt(std.math.maxInt(usize));
const STD_OUTPUT_HANDLE: windows.DWORD = @bitCast(@as(i32, -11));

const GENERIC_WRITE: windows.DWORD = 0x40000000;
const FILE_SHARE_READ: windows.DWORD = 0x00000001;
const CREATE_ALWAYS: windows.DWORD = 2;
const FILE_ATTRIBUTE_NORMAL: windows.DWORD = 0x80;

const SYSTEMTIME = extern struct {
    wYear: u16,
    wMonth: u16,
    wDayOfWeek: u16,
    wDay: u16,
    wHour: u16,
    wMinute: u16,
    wSecond: u16,
    wMilliseconds: u16,
};

extern "kernel32" fn AllocConsole() callconv(.winapi) windows.BOOL;
extern "kernel32" fn SetConsoleOutputCP(wCodePageID: windows.UINT) callconv(.winapi) windows.BOOL;
extern "kernel32" fn GetStdHandle(nStdHandle: windows.DWORD) callconv(.winapi) ?HANDLE;
extern "kernel32" fn WriteConsoleA(
    hConsoleOutput: HANDLE,
    lpBuffer: [*]const u8,
    nNumberOfCharsToWrite: windows.DWORD,
    lpNumberOfCharsWritten: ?*windows.DWORD,
    lpReserved: ?*anyopaque,
) callconv(.winapi) windows.BOOL;
extern "kernel32" fn CreateFileW(
    lpFileName: [*:0]const u16,
    dwDesiredAccess: windows.DWORD,
    dwShareMode: windows.DWORD,
    lpSecurityAttributes: ?*anyopaque,
    dwCreationDisposition: windows.DWORD,
    dwFlagsAndAttributes: windows.DWORD,
    hTemplateFile: ?HANDLE,
) callconv(.winapi) HANDLE;
extern "kernel32" fn WriteFile(
    hFile: HANDLE,
    lpBuffer: [*]const u8,
    nNumberOfBytesToWrite: windows.DWORD,
    lpNumberOfBytesWritten: ?*windows.DWORD,
    lpOverlapped: ?*anyopaque,
) callconv(.winapi) windows.BOOL;
extern "kernel32" fn FlushFileBuffers(hFile: HANDLE) callconv(.winapi) windows.BOOL;
extern "kernel32" fn CloseHandle(hObject: HANDLE) callconv(.winapi) windows.BOOL;
extern "kernel32" fn GetLocalTime(lpSystemTime: *SYSTEMTIME) callconv(.winapi) void;

var write_lock: sync.Lock = .{};

var console_handle: ?HANDLE = null;
var file_handle: ?HANDLE = null;
var min_level: Level = .info;

/// `AllocConsole()` + `GetStdHandle` when `opts.console`; opens `opts.file` (created fresh,
/// truncating any previous run's log) next to the DLL when set. Safe to call once at startup.
pub fn open(opts: Options) void {
    min_level = opts.level;

    if (opts.console) {
        _ = AllocConsole();
        // Without this, WriteConsoleA renders any non-ASCII byte (e.g. UTF-8 from a game string
        // via str.toUtf8) using the console's default OEM code page, which is mojibake for
        // anything outside 7-bit ASCII. 65001 is CP_UTF8.
        _ = SetConsoleOutputCP(65001);
        console_handle = GetStdHandle(STD_OUTPUT_HANDLE);
    }

    if (opts.file) |path| {
        var buf: [260]u16 = undefined;
        // `wtf8ToWtf16Le` does not bound-check itself (see il2cpp.zig's `waitForModule` for the
        // crash that found this) — reject an overlong path before calling it.
        if (path.len >= buf.len) return;
        const len = std.unicode.wtf8ToWtf16Le(&buf, path) catch return;
        buf[len] = 0;
        const h = CreateFileW(
            buf[0..len :0],
            GENERIC_WRITE,
            FILE_SHARE_READ,
            null,
            CREATE_ALWAYS,
            FILE_ATTRIBUTE_NORMAL,
            null,
        );
        if (h != INVALID_HANDLE_VALUE) file_handle = h;
    }
}

pub fn close() void {
    write_lock.lock();
    defer write_lock.unlock();
    if (file_handle) |h| {
        _ = FlushFileBuffers(h);
        _ = CloseHandle(h);
        file_handle = null;
    }
    console_handle = null;
}

pub fn info(comptime fmt: []const u8, args: anytype) void {
    write(.info, fmt, args);
}
pub fn warn(comptime fmt: []const u8, args: anytype) void {
    write(.warn, fmt, args);
}
pub fn err(comptime fmt: []const u8, args: anytype) void {
    write(.err, fmt, args);
}

fn write(level: Level, comptime fmt: []const u8, args: anytype) void {
    if (@intFromEnum(level) < @intFromEnum(min_level)) return;
    if (console_handle == null and file_handle == null) return;

    var t: SYSTEMTIME = undefined;
    GetLocalTime(&t);
    const tid = std.Thread.getCurrentId();

    // `std.io.fixedBufferStream` no longer exists in 0.16 (std.io was folded into std.Io, which
    // threads an `Io` value through every writer). Simpler to comptime-concatenate the timestamp
    // header's format string onto the caller's and format the whole line in one `bufPrint` call.
    var buf: [4096]u8 = undefined;
    const line = std.fmt.bufPrint(
        &buf,
        "[{d:0>2}:{d:0>2}:{d:0>2}.{d:0>3}] [tid {d}] [{s}] " ++ fmt ++ "\n",
        .{ t.wHour, t.wMinute, t.wSecond, t.wMilliseconds, tid, level.label() } ++ args,
    ) catch line: {
        // A line that overflows the 4096-byte buffer must never vanish silently — that's the
        // worst failure mode a log can have. Overwrite the tail with a visible marker instead of
        // dropping the line, so a reader can tell truncation happened rather than trusting a
        // shortened value.
        const marker = " …[truncated]\n";
        const prefix_len = buf.len - marker.len;
        @memcpy(buf[prefix_len..][0..marker.len], marker);
        break :line buf[0..];
    };

    write_lock.lock();
    defer write_lock.unlock();

    if (console_handle) |h| {
        var written: windows.DWORD = 0;
        _ = WriteConsoleA(h, line.ptr, @intCast(line.len), &written, null);
    }
    if (file_handle) |h| {
        // No `FlushFileBuffers` here — `WriteFile` with no user-space buffering already hands
        // this line to the OS before returning, which is what survives a game crash. Forcing an
        // fsync on every line would add a millisecond-scale disk-sync syscall inside this lock,
        // on a game thread, potentially every frame; `FlushFileBuffers` in `close()` is enough to
        // guarantee the data is durable on a clean shutdown.
        var written: windows.DWORD = 0;
        _ = WriteFile(h, line.ptr, @intCast(line.len), &written, null);
    }
}

// ---------------------------------------------------------------------------- tests
//
// These use raw Win32 calls to write/read the temp files rather than `std.Io.Dir` /
// `testing.tmpDir` — consistent with the rest of this file avoiding the `Io`-interface rework
// (module doc comment), and it sidesteps needing a `std.Io` implementation inside a test.

const testing = std.testing;

extern "kernel32" fn GetTempPathW(nBufferLength: windows.DWORD, lpBuffer: [*]u16) callconv(.winapi) windows.DWORD;
extern "kernel32" fn DeleteFileW(lpFileName: [*:0]const u16) callconv(.winapi) windows.BOOL;
extern "kernel32" fn ReadFile(
    hFile: HANDLE,
    lpBuffer: [*]u8,
    nNumberOfBytesToRead: windows.DWORD,
    lpNumberOfBytesRead: ?*windows.DWORD,
    lpOverlapped: ?*anyopaque,
) callconv(.winapi) windows.BOOL;

/// Builds `<system temp dir>\<name>` as UTF-8, for use as a `log.Options.file` path.
fn tempFilePath(buf: []u8, name: []const u8) []const u8 {
    var wbuf: [260]u16 = undefined;
    const wlen = GetTempPathW(wbuf.len, &wbuf);
    var utf8_dir: [520]u8 = undefined;
    const dir_len = std.unicode.wtf16LeToWtf8(&utf8_dir, wbuf[0..wlen]);
    return std.fmt.bufPrint(buf, "{s}{s}", .{ utf8_dir[0..dir_len], name }) catch unreachable;
}

/// Reads a whole file back via raw `CreateFileW`/`ReadFile` — mirrors how `log.zig` itself writes.
fn readWholeFile(alloc: std.mem.Allocator, path: []const u8) ![]u8 {
    var wbuf: [260]u16 = undefined;
    const wlen = try std.unicode.wtf8ToWtf16Le(&wbuf, path);
    wbuf[wlen] = 0;
    const h = CreateFileW(wbuf[0..wlen :0], 0x80000000, FILE_SHARE_READ, null, 3, FILE_ATTRIBUTE_NORMAL, null);
    if (h == INVALID_HANDLE_VALUE) return error.FileNotFound;
    defer _ = CloseHandle(h);

    var out = try alloc.alloc(u8, 1 << 20);
    var total: windows.DWORD = 0;
    var read: windows.DWORD = 0;
    // `windows.BOOL` is `Bool(c_int)`, an enum where only `.FALSE` is a real field (`TRUE` is a
    // `pub const` — see the DLLs section of appendix/zig-cheatsheet.md) — compare against
    // `.FALSE`, not `0`.
    while (ReadFile(h, out[total..].ptr, @intCast(out.len - total), &read, null) != .FALSE and read > 0) {
        total += read;
        if (total == out.len) break;
    }
    return alloc.realloc(out, total);
}

test "3 threads logging concurrently produce intact, non-interleaved lines" {
    var path_buf: [520]u8 = undefined;
    const full_path = tempFilePath(&path_buf, "il2zig_log_test.log");
    var wpath: [260]u16 = undefined;
    const wlen = try std.unicode.wtf8ToWtf16Le(&wpath, full_path);
    wpath[wlen] = 0;
    defer _ = DeleteFileW(wpath[0..wlen :0]);

    open(.{ .console = false, .file = full_path });
    defer close();

    const Worker = struct {
        fn run(id: usize) void {
            var i: usize = 0;
            while (i < 50) : (i += 1) {
                info("worker {d} line {d} payload-------------------------", .{ id, i });
            }
        }
    };

    var threads: [3]std.Thread = undefined;
    for (0..3) |i| threads[i] = try std.Thread.spawn(.{}, Worker.run, .{i});
    for (threads) |th| th.join();

    close(); // flush + close so the file is readable back

    const contents = try readWholeFile(testing.allocator, full_path);
    defer testing.allocator.free(contents);

    var lines = std.mem.splitScalar(u8, contents, '\n');
    var count: usize = 0;
    while (lines.next()) |line| {
        if (line.len == 0) continue;
        count += 1;
        // Every real line must contain a complete "worker N line M payload----" tail — if two
        // threads' writes interleaved mid-line, this substring would be corrupted/split.
        try testing.expect(std.mem.indexOf(u8, line, "payload-------------------------") != null);
        try testing.expect(std.mem.indexOf(u8, line, "worker ") != null);
    }
    try testing.expectEqual(@as(usize, 150), count);
}

test "level filtering drops lines below the configured level" {
    var path_buf: [520]u8 = undefined;
    const full_path = tempFilePath(&path_buf, "il2zig_log_level_test.log");
    var wpath: [260]u16 = undefined;
    const wlen = try std.unicode.wtf8ToWtf16Le(&wpath, full_path);
    wpath[wlen] = 0;
    defer _ = DeleteFileW(wpath[0..wlen :0]);

    open(.{ .console = false, .file = full_path, .level = .warn });
    info("should not appear", .{});
    warn("should appear", .{});
    close();

    const contents = try readWholeFile(testing.allocator, full_path);
    defer testing.allocator.free(contents);
    try testing.expect(std.mem.indexOf(u8, contents, "should not appear") == null);
    try testing.expect(std.mem.indexOf(u8, contents, "should appear") != null);
}

test "a line too long for the buffer is truncated visibly, not dropped" {
    var path_buf: [520]u8 = undefined;
    const full_path = tempFilePath(&path_buf, "il2zig_log_truncate_test.log");
    var wpath: [260]u16 = undefined;
    const wlen = try std.unicode.wtf8ToWtf16Le(&wpath, full_path);
    wpath[wlen] = 0;
    defer _ = DeleteFileW(wpath[0..wlen :0]);

    open(.{ .console = false, .file = full_path });

    // Comfortably over the 4096-byte line buffer.
    const long_payload = "x" ** 5000;
    info("payload: {s}", .{long_payload});
    close();

    const contents = try readWholeFile(testing.allocator, full_path);
    defer testing.allocator.free(contents);
    try testing.expect(std.mem.indexOf(u8, contents, "[truncated]") != null);
    // Never silently vanished: something from the line's start is still present.
    try testing.expect(std.mem.indexOf(u8, contents, "payload: xxx") != null);
}
