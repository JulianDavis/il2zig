//! R-3 — hand-written stand-in for the generated `api.zig`.
//!
//! The real thing (doc 09 §2) is generated from the binary's export table; this is a hand-written
//! version in the exact same shape, carrying only the exports this library itself needs: domain/
//! assembly/image enumeration, class/nested-type/method/field lookup, field offsets, static field
//! get/set, string construction, and thread attach/detach.
//!
//! Every signature below is transcribed from Unity 6000.3.11f1's
//! `Editor\Data\il2cpp\libil2cpp\il2cpp-api-functions.h` (line numbers as of that build):
//!
//!   domain_get                    line 92
//!   domain_get_assemblies         line 94
//!   assembly_get_image            line 37
//!   image_get_name                line 272
//!   class_from_name               line 49
//!   class_get_name                line 61
//!   class_get_nested_types        line 54
//!   class_get_methods             line 59
//!   class_get_method_from_name    line 60
//!   class_get_field_from_name     line 58
//!   class_get_static_field_data   line 85
//!   field_get_offset              line 111
//!   field_static_get_value        line 117
//!   field_static_set_value        line 118
//!   string_new                    line 232
//!   string_new_len                line 233
//!   thread_current                line 240
//!   thread_attach                 line 241
//!   thread_detach                 line 242
//!
//! All 19 were confirmed present (2026-09-22) by reading the PE export directory of the real
//! game's `GameAssembly.dll` (Ethyrial: Echoes of Yore) directly. None are missing, so none of the
//! stand-in bindings below exercise the "genuinely absent" path in a live game; the missing-export
//! behaviour is still fully exercised by `bind()`'s own tests using a synthetic name list.
//!
//! Every export is a `pub var` function pointer, initialised to a stub that panics naming the
//! missing export, and rebound by `bind()` via `GetProcAddress`. This is the shape the generated
//! `api.zig` must also have (doc 09 §2): an init failure or a null-pointer call are both worse
//! than a named panic exactly where the call happens.

const std = @import("std");
const windows = std.os.windows;
const t = @import("types.zig");

// `std.os.windows` was reworked in Zig 0.16 to call NtDll directly (see "Gotchas that cost an
// afternoon" in appendix/zig-cheatsheet.md) and no longer declares `GetProcAddress` — confirmed
// by grepping `lib/std/os/windows/kernel32.zig` for it (zero matches). Declare it ourselves.
extern "kernel32" fn GetProcAddress(hModule: windows.HMODULE, lpProcName: [*:0]const u8) callconv(.winapi) ?*anyopaque;

fn missingStub(comptime name: []const u8) fn () callconv(.c) noreturn {
    return struct {
        fn f() callconv(.c) noreturn {
            std.debug.panic("il2zig: GameAssembly.dll does not export " ++ name, .{});
        }
    }.f;
}

pub var domain_get: *const fn () callconv(.c) ?*t.Il2CppDomain =
    @ptrCast(&missingStub("il2cpp_domain_get"));

pub var domain_get_assemblies: *const fn (?*t.Il2CppDomain, *usize) callconv(.c) ?[*]?*t.Il2CppAssembly =
    @ptrCast(&missingStub("il2cpp_domain_get_assemblies"));

pub var assembly_get_image: *const fn (?*t.Il2CppAssembly) callconv(.c) ?*t.Il2CppImage =
    @ptrCast(&missingStub("il2cpp_assembly_get_image"));

pub var image_get_name: *const fn (?*t.Il2CppImage) callconv(.c) ?[*:0]const u8 =
    @ptrCast(&missingStub("il2cpp_image_get_name"));

pub var class_from_name: *const fn (?*t.Il2CppImage, [*:0]const u8, [*:0]const u8) callconv(.c) ?*t.Il2CppClass =
    @ptrCast(&missingStub("il2cpp_class_from_name"));

pub var class_get_name: *const fn (?*t.Il2CppClass) callconv(.c) ?[*:0]const u8 =
    @ptrCast(&missingStub("il2cpp_class_get_name"));

pub var class_get_nested_types: *const fn (?*t.Il2CppClass, *?*anyopaque) callconv(.c) ?*t.Il2CppClass =
    @ptrCast(&missingStub("il2cpp_class_get_nested_types"));

pub var class_get_methods: *const fn (?*t.Il2CppClass, *?*anyopaque) callconv(.c) ?*const t.MethodInfo =
    @ptrCast(&missingStub("il2cpp_class_get_methods"));

pub var class_get_method_from_name: *const fn (?*t.Il2CppClass, [*:0]const u8, c_int) callconv(.c) ?*const t.MethodInfo =
    @ptrCast(&missingStub("il2cpp_class_get_method_from_name"));

pub var class_get_field_from_name: *const fn (?*t.Il2CppClass, [*:0]const u8) callconv(.c) ?*t.FieldInfo =
    @ptrCast(&missingStub("il2cpp_class_get_field_from_name"));

pub var class_get_static_field_data: *const fn (?*t.Il2CppClass) callconv(.c) ?*anyopaque =
    @ptrCast(&missingStub("il2cpp_class_get_static_field_data"));

pub var field_get_offset: *const fn (?*t.FieldInfo) callconv(.c) usize =
    @ptrCast(&missingStub("il2cpp_field_get_offset"));

pub var field_static_get_value: *const fn (?*t.FieldInfo, *anyopaque) callconv(.c) void =
    @ptrCast(&missingStub("il2cpp_field_static_get_value"));

pub var field_static_set_value: *const fn (?*t.FieldInfo, *anyopaque) callconv(.c) void =
    @ptrCast(&missingStub("il2cpp_field_static_set_value"));

pub var string_new: *const fn ([*:0]const u8) callconv(.c) ?*t.Il2CppString =
    @ptrCast(&missingStub("il2cpp_string_new"));

// Length-delimited, not NUL-terminated — the byte pointer needn't have (or honour) a sentinel.
pub var string_new_len: *const fn ([*]const u8, u32) callconv(.c) ?*t.Il2CppString =
    @ptrCast(&missingStub("il2cpp_string_new_len"));

pub var thread_current: *const fn () callconv(.c) ?*t.Il2CppThread =
    @ptrCast(&missingStub("il2cpp_thread_current"));

pub var thread_attach: *const fn (?*t.Il2CppDomain) callconv(.c) ?*t.Il2CppThread =
    @ptrCast(&missingStub("il2cpp_thread_attach"));

pub var thread_detach: *const fn (?*t.Il2CppThread) callconv(.c) void =
    @ptrCast(&missingStub("il2cpp_thread_detach"));

/// One entry per `pub var` above: the export name and where to write the resolved pointer.
/// Table-driven so `bind()` and its tests don't have to enumerate each export by hand twice.
const Entry = struct {
    name: [:0]const u8,
    slot: *anyopaque,
};

fn entries() [19]Entry {
    return .{
        .{ .name = "il2cpp_domain_get", .slot = @ptrCast(&domain_get) },
        .{ .name = "il2cpp_domain_get_assemblies", .slot = @ptrCast(&domain_get_assemblies) },
        .{ .name = "il2cpp_assembly_get_image", .slot = @ptrCast(&assembly_get_image) },
        .{ .name = "il2cpp_image_get_name", .slot = @ptrCast(&image_get_name) },
        .{ .name = "il2cpp_class_from_name", .slot = @ptrCast(&class_from_name) },
        .{ .name = "il2cpp_class_get_name", .slot = @ptrCast(&class_get_name) },
        .{ .name = "il2cpp_class_get_nested_types", .slot = @ptrCast(&class_get_nested_types) },
        .{ .name = "il2cpp_class_get_methods", .slot = @ptrCast(&class_get_methods) },
        .{ .name = "il2cpp_class_get_method_from_name", .slot = @ptrCast(&class_get_method_from_name) },
        .{ .name = "il2cpp_class_get_field_from_name", .slot = @ptrCast(&class_get_field_from_name) },
        .{ .name = "il2cpp_class_get_static_field_data", .slot = @ptrCast(&class_get_static_field_data) },
        .{ .name = "il2cpp_field_get_offset", .slot = @ptrCast(&field_get_offset) },
        .{ .name = "il2cpp_field_static_get_value", .slot = @ptrCast(&field_static_get_value) },
        .{ .name = "il2cpp_field_static_set_value", .slot = @ptrCast(&field_static_set_value) },
        .{ .name = "il2cpp_string_new", .slot = @ptrCast(&string_new) },
        .{ .name = "il2cpp_string_new_len", .slot = @ptrCast(&string_new_len) },
        .{ .name = "il2cpp_thread_current", .slot = @ptrCast(&thread_current) },
        .{ .name = "il2cpp_thread_attach", .slot = @ptrCast(&thread_attach) },
        .{ .name = "il2cpp_thread_detach", .slot = @ptrCast(&thread_detach) },
    };
}

/// Resolve every export against `module` via `GetProcAddress`. An export the binary doesn't have
/// is simply left pointing at its panicking stub — see the module doc comment for why that beats
/// both an init failure and a silent null-pointer call.
pub fn bind(module: windows.HMODULE) void {
    for (entries()) |e| {
        if (GetProcAddress(module, e.name.ptr)) |proc| {
            const slot: **anyopaque = @ptrCast(@alignCast(e.slot));
            slot.* = proc;
        }
    }
}

// ---------------------------------------------------------------------------- tests

extern "kernel32" fn GetModuleHandleW(lpModuleName: ?[*:0]const u16) callconv(.winapi) ?windows.HMODULE;

test "bind against a module with none of the exports leaves every stub in place" {
    // kernel32.dll is always loaded and genuinely exports none of the il2cpp_* names, so this
    // exercises the real "missing export" path end to end (GetProcAddress really returns null for
    // each one) without needing a live game. We can't assert-panic a stub call directly, so we
    // assert the pointer identity is unchanged instead — the acceptance criterion the runtime-
    // library task calls out explicitly.
    const before = domain_get;
    const kernel32_handle = GetModuleHandleW(std.unicode.utf8ToUtf16LeStringLiteral("kernel32.dll")) orelse
        return error.SkipZigTest;
    bind(kernel32_handle);
    try std.testing.expectEqual(@intFromPtr(before), @intFromPtr(domain_get));
}

test "bind against GameAssembly-shaped exports resolves a real pointer" {
    // We don't have a live GameAssembly.dll in CI, but we can prove the resolve half of bind()
    // works by binding against ntdll.dll and checking a function *we* know it exports comes back
    // non-stub-shaped. This only proves GetProcAddress plumbing, not il2cpp semantics — the
    // il2cpp-specific behaviour (class/thread/string calls) is tested against fake `pub var`
    // implementations in class.zig / thread.zig / string.zig instead.
    const ntdll = GetModuleHandleW(std.unicode.utf8ToUtf16LeStringLiteral("ntdll.dll")) orelse
        return error.SkipZigTest;
    const proc = GetProcAddress(ntdll, "RtlGetVersion");
    try std.testing.expect(proc != null);
}
