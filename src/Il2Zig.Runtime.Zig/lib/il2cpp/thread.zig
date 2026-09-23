//! R-5 — thread attach/detach (doc 09 §8).
//!
//! **This is the single most important correctness detail in the runtime library.** Calling into
//! IL2CPP from a thread that has never attached to the domain is a crash. But detaching a thread
//! the *game* already owns — which happens whenever a hook's detour runs, since hooks fire on
//! whatever game thread called the hooked method — is a spectacular, hard-to-diagnose crash of a
//! different kind. `Attachment.owned` exists to keep those two failure modes from ever mixing:
//! we only ever detach a thread *we* attached, never one IL2CPP already knew about.

const std = @import("std");
const api = @import("api.zig");
const types = @import("types.zig");

pub const Attachment = struct {
    thread: ?*types.Il2CppThread,
    owned: bool,

    pub fn detach(self: Attachment) void {
        if (self.owned) if (self.thread) |th| api.thread_detach(th);
    }
};

pub const AttachError = error{ NoDomain, AttachFailed };

/// Attach the calling thread to the IL2CPP domain, or discover it is already attached.
///
/// If `il2cpp_thread_current()` already returns non-null, this thread was attached by someone
/// else (typically IL2CPP itself, for a thread it created to run managed code) — `owned` is
/// `false` and `detach()` becomes a no-op. Only a thread *we* newly attach here is ours to tear
/// down.
pub fn attach() AttachError!Attachment {
    if (api.thread_current()) |cur| return .{ .thread = cur, .owned = false };
    const domain = api.domain_get() orelse return error.NoDomain;
    const th = api.thread_attach(domain) orelse return error.AttachFailed;
    return .{ .thread = th, .owned = true };
}

// ---------------------------------------------------------------------------- tests

const testing = std.testing;

var fake_current: ?*types.Il2CppThread = null;
var fake_domain: ?*types.Il2CppDomain = null;
var fake_attach_result: ?*types.Il2CppThread = null;
var detach_called_on: ?*types.Il2CppThread = null;

fn fakeThreadCurrent() callconv(.c) ?*types.Il2CppThread {
    return fake_current;
}
fn fakeDomainGet() callconv(.c) ?*types.Il2CppDomain {
    return fake_domain;
}
fn fakeThreadAttach(domain: ?*types.Il2CppDomain) callconv(.c) ?*types.Il2CppThread {
    _ = domain;
    return fake_attach_result;
}
fn fakeThreadDetach(th: ?*types.Il2CppThread) callconv(.c) void {
    detach_called_on = th;
}

const SavedApi = struct {
    thread_current: @TypeOf(api.thread_current),
    domain_get: @TypeOf(api.domain_get),
    thread_attach: @TypeOf(api.thread_attach),
    thread_detach: @TypeOf(api.thread_detach),
};

fn installFakes() SavedApi {
    const saved: SavedApi = .{
        .thread_current = api.thread_current,
        .domain_get = api.domain_get,
        .thread_attach = api.thread_attach,
        .thread_detach = api.thread_detach,
    };
    api.thread_current = &fakeThreadCurrent;
    api.domain_get = &fakeDomainGet;
    api.thread_attach = &fakeThreadAttach;
    api.thread_detach = &fakeThreadDetach;
    return saved;
}

fn restore(saved: anytype) void {
    api.thread_current = saved.thread_current;
    api.domain_get = saved.domain_get;
    api.thread_attach = saved.thread_attach;
    api.thread_detach = saved.thread_detach;
}

test "already-attached thread is discovered, not re-attached, and detach() is a no-op" {
    const saved = installFakes();
    defer restore(saved);

    // Opaque types are never dereferenced here — a distinct fake address is all identity checks
    // need, so there's no real `Il2CppThread`/`Il2CppDomain` storage to allocate.
    const already: *types.Il2CppThread = @ptrFromInt(0x1001);
    fake_current = already;
    detach_called_on = null;

    const a = try attach();
    try testing.expectEqual(@as(?*types.Il2CppThread, already), a.thread);
    try testing.expect(!a.owned);

    a.detach();
    try testing.expectEqual(@as(?*types.Il2CppThread, null), detach_called_on);
}

test "a fresh attach IS detached" {
    const saved = installFakes();
    defer restore(saved);

    const domain: *types.Il2CppDomain = @ptrFromInt(0x2001);
    const attached: *types.Il2CppThread = @ptrFromInt(0x2002);
    fake_current = null;
    fake_domain = domain;
    fake_attach_result = attached;
    detach_called_on = null;

    const a = try attach();
    try testing.expectEqual(@as(?*types.Il2CppThread, attached), a.thread);
    try testing.expect(a.owned);

    a.detach();
    try testing.expectEqual(@as(?*types.Il2CppThread, attached), detach_called_on);
}

test "attach fails cleanly with no domain" {
    const saved = installFakes();
    defer restore(saved);

    fake_current = null;
    fake_domain = null;

    try testing.expectError(error.NoDomain, attach());
}

test "attach fails cleanly when thread_attach itself fails" {
    const saved = installFakes();
    defer restore(saved);

    const domain: *types.Il2CppDomain = @ptrFromInt(0x3001);
    fake_current = null;
    fake_domain = domain;
    fake_attach_result = null;

    try testing.expectError(error.AttachFailed, attach());
}
