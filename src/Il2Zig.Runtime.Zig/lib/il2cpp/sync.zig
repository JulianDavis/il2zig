//! A single shared lock type, used by both `log.zig` (guarding console/file writes) and
//! `class.zig` (guarding the image cache) — doc 09 §9 is explicit that hooks run on many game
//! threads concurrently, so both of those need real mutual exclusion, not just single-threaded
//! test coverage.
//!
//! Wraps Win32's SRWLOCK rather than a spinlock: a spinlock burns CPU on whichever game thread is
//! waiting while the lock holder is off doing a syscall (a `WriteFile`, say), which is exactly
//! the situation both callers are in. SRWLOCK is a single pointer-sized word, `SRWLOCK_INIT` is all-zero (so a
//! zero-initialised `Lock` is already a valid unlocked lock — no separate init call needed), and
//! it parks a blocked thread instead of spinning it.
//!
//! Not in `std.os.windows` in 0.16 (see "Gotchas that cost an afternoon" in
//! appendix/zig-cheatsheet.md) — hand-written externs, same as elsewhere in this library.

const windows = @import("std").os.windows;

const SRWLOCK = extern struct {
    ptr: ?*anyopaque = null,
};

extern "kernel32" fn AcquireSRWLockExclusive(SRWLock: *SRWLOCK) callconv(.winapi) void;
extern "kernel32" fn ReleaseSRWLockExclusive(SRWLock: *SRWLOCK) callconv(.winapi) void;

pub const Lock = struct {
    srw: SRWLOCK = .{},

    pub fn lock(self: *Lock) void {
        AcquireSRWLockExclusive(&self.srw);
    }

    pub fn unlock(self: *Lock) void {
        ReleaseSRWLockExclusive(&self.srw);
    }
};

const testing = @import("std").testing;

test "Lock: zero-initialised value is usable directly, lock/unlock round-trips" {
    var l: Lock = .{};
    l.lock();
    l.unlock();
    l.lock();
    l.unlock();
}

test "Lock: actually excludes two threads from a critical section" {
    var l: Lock = .{};
    var counter: usize = 0;
    var in_critical_section = false;
    var saw_overlap = false;

    const Worker = struct {
        fn run(lock_: *Lock, counter_: *usize, in_cs: *bool, overlap: *bool) void {
            var i: usize = 0;
            while (i < 2000) : (i += 1) {
                lock_.lock();
                if (in_cs.*) overlap.* = true;
                in_cs.* = true;
                counter_.* += 1;
                in_cs.* = false;
                lock_.unlock();
            }
        }
    };

    var threads: [4]@import("std").Thread = undefined;
    for (0..4) |i| threads[i] = try @import("std").Thread.spawn(.{}, Worker.run, .{ &l, &counter, &in_critical_section, &saw_overlap });
    for (threads) |th| th.join();

    try testing.expectEqual(@as(usize, 8000), counter);
    try testing.expect(!saw_overlap);
}
