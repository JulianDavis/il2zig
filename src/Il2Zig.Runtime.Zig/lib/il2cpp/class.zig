//! R-6 — class/image resolution (doc 09 §6).
//!
//! `classFromName` caches images (`il2cpp_domain_get` → `il2cpp_domain_get_assemblies` →
//! `il2cpp_assembly_get_image`) in a small map keyed by image name, because the generated
//! `klassOf()` functions call it once per type and image lookup is the slow part.

const std = @import("std");
const api = @import("api.zig");
const types = @import("types.zig");
const Il2CppClass = types.Il2CppClass;
const Il2CppImage = types.Il2CppImage;
const MethodInfo = types.MethodInfo;

var image_cache = std.StringHashMapUnmanaged(*Il2CppImage){};
var image_cache_alloc: std.mem.Allocator = std.heap.page_allocator;

/// Reset the image cache. Exposed for tests, which install fake `api.*` implementations and must
/// not see a previous test's cached image.
pub fn resetCache() void {
    image_cache.deinit(image_cache_alloc);
    image_cache = .{};
}

fn findImage(image_name: []const u8) ?*Il2CppImage {
    if (image_cache.get(image_name)) |img| return img;

    const domain = api.domain_get() orelse return null;
    var count: usize = 0;
    const assemblies = api.domain_get_assemblies(domain, &count) orelse return null;

    var result: ?*Il2CppImage = null;
    var i: usize = 0;
    while (i < count) : (i += 1) {
        const assembly = assemblies[i] orelse continue;
        const image = api.assembly_get_image(assembly) orelse continue;
        const name_ptr = api.image_get_name(image) orelse continue;
        const name = std.mem.span(name_ptr);

        // Cache every image seen along the way, not just the one asked for — the next lookup for
        // a different image in the same domain is then free. Keep enumerating even after finding
        // the match, so a later lookup of any other image in this domain is also a cache hit.
        if (!image_cache.contains(name)) {
            const owned = image_cache_alloc.dupe(u8, name) catch continue;
            image_cache.put(image_cache_alloc, owned, image) catch {};
        }
        if (std.mem.eql(u8, name, image_name)) result = image;
    }
    return result;
}

/// Resolve `namespace.name` in `image_name`, caching the image lookup.
pub fn classFromName(image_name: []const u8, namespace: []const u8, name: []const u8) ?*Il2CppClass {
    const image = findImage(image_name) orelse return null;

    var ns_buf: [512]u8 = undefined;
    var n_buf: [512]u8 = undefined;
    const ns_z = std.fmt.bufPrintZ(&ns_buf, "{s}", .{namespace}) catch return null;
    const n_z = std.fmt.bufPrintZ(&n_buf, "{s}", .{name}) catch return null;
    return api.class_from_name(image, ns_z.ptr, n_z.ptr);
}

/// Walk `il2cpp_class_get_nested_types` on `outer` looking for a nested type named `name`.
pub fn nestedClass(outer: *Il2CppClass, name: []const u8) ?*Il2CppClass {
    var iter: ?*anyopaque = null;
    while (api.class_get_nested_types(outer, &iter)) |nested| {
        const nested_name_ptr = api.class_get_name(nested) orelse continue;
        if (std.mem.eql(u8, std.mem.span(nested_name_ptr), name)) return nested;
    }
    return null;
}

pub fn methodFromName(k: *Il2CppClass, name: []const u8, argc: i32) ?*const MethodInfo {
    var buf: [512]u8 = undefined;
    const name_z = std.fmt.bufPrintZ(&buf, "{s}", .{name}) catch return null;
    return api.class_get_method_from_name(k, name_z.ptr, @intCast(argc));
}

fn fieldInfo(k: *Il2CppClass, field: []const u8) ?*types.FieldInfo {
    var buf: [512]u8 = undefined;
    const field_z = std.fmt.bufPrintZ(&buf, "{s}", .{field}) catch return null;
    return api.class_get_field_from_name(k, field_z.ptr);
}

pub fn staticFieldGet(k: *Il2CppClass, field: []const u8, out: *anyopaque) void {
    const fi = fieldInfo(k, field) orelse return;
    api.field_static_get_value(fi, out);
}

pub fn staticFieldSet(k: *Il2CppClass, field: []const u8, value: *const anyopaque) void {
    const fi = fieldInfo(k, field) orelse return;
    api.field_static_set_value(fi, @constCast(value));
}

/// Runtime truth for a field's offset, for cross-checking a generated offset (doc 09 §6 /
/// `verifyOffsets`, R-9, out of scope here).
pub fn fieldOffset(k: *Il2CppClass, field: []const u8) ?u32 {
    const fi = fieldInfo(k, field) orelse return null;
    return @intCast(api.field_get_offset(fi));
}

// ---------------------------------------------------------------------------- tests

const testing = std.testing;

// Opaque types are never dereferenced by class.zig — only compared/passed by pointer — so fake
// "instances" are just distinct addresses, not real storage.
const fake_domain: *types.Il2CppDomain = @ptrFromInt(0x10001);
var fake_assemblies_storage: [4]?*types.Il2CppAssembly = undefined;
const fake_assembly_a: *types.Il2CppAssembly = @ptrFromInt(0x10002);
const fake_assembly_b: *types.Il2CppAssembly = @ptrFromInt(0x10003);
const fake_image_a: *types.Il2CppImage = @ptrFromInt(0x10004);
const fake_image_b: *types.Il2CppImage = @ptrFromInt(0x10005);
var domain_get_calls: usize = 0;

fn fakeDomainGet() callconv(.c) ?*types.Il2CppDomain {
    domain_get_calls += 1;
    return fake_domain;
}
fn fakeDomainGetAssemblies(domain: ?*types.Il2CppDomain, size: *usize) callconv(.c) ?[*]?*types.Il2CppAssembly {
    _ = domain;
    fake_assemblies_storage[0] = fake_assembly_a;
    fake_assemblies_storage[1] = fake_assembly_b;
    size.* = 2;
    return fake_assemblies_storage[0..2].ptr;
}
fn fakeAssemblyGetImage(assembly: ?*types.Il2CppAssembly) callconv(.c) ?*types.Il2CppImage {
    if (assembly == fake_assembly_a) return fake_image_a;
    if (assembly == fake_assembly_b) return fake_image_b;
    return null;
}
fn fakeImageGetName(image: ?*types.Il2CppImage) callconv(.c) ?[*:0]const u8 {
    if (image == fake_image_a) return "Assembly-CSharp.dll";
    if (image == fake_image_b) return "mscorlib.dll";
    return null;
}

const fake_class_target: *types.Il2CppClass = @ptrFromInt(0x10006);
var class_from_name_calls: usize = 0;
var last_image_seen: ?*types.Il2CppImage = null;

fn fakeClassFromName(
    image: ?*types.Il2CppImage,
    namespace: [*:0]const u8,
    name: [*:0]const u8,
) callconv(.c) ?*types.Il2CppClass {
    class_from_name_calls += 1;
    last_image_seen = image;
    if (std.mem.eql(u8, std.mem.span(namespace), "Game") and std.mem.eql(u8, std.mem.span(name), "Player")) {
        return fake_class_target;
    }
    return null;
}

const SavedApi = struct {
    domain_get: @TypeOf(api.domain_get),
    domain_get_assemblies: @TypeOf(api.domain_get_assemblies),
    assembly_get_image: @TypeOf(api.assembly_get_image),
    image_get_name: @TypeOf(api.image_get_name),
    class_from_name: @TypeOf(api.class_from_name),
};

fn installFakes() SavedApi {
    const saved: SavedApi = .{
        .domain_get = api.domain_get,
        .domain_get_assemblies = api.domain_get_assemblies,
        .assembly_get_image = api.assembly_get_image,
        .image_get_name = api.image_get_name,
        .class_from_name = api.class_from_name,
    };
    api.domain_get = &fakeDomainGet;
    api.domain_get_assemblies = &fakeDomainGetAssemblies;
    api.assembly_get_image = &fakeAssemblyGetImage;
    api.image_get_name = &fakeImageGetName;
    api.class_from_name = &fakeClassFromName;
    domain_get_calls = 0;
    class_from_name_calls = 0;
    resetCache();
    return saved;
}

fn restore(saved: anytype) void {
    api.domain_get = saved.domain_get;
    api.domain_get_assemblies = saved.domain_get_assemblies;
    api.assembly_get_image = saved.assembly_get_image;
    api.image_get_name = saved.image_get_name;
    api.class_from_name = saved.class_from_name;
    resetCache();
}

test "classFromName resolves and the image cache avoids re-enumerating the domain" {
    const saved = installFakes();
    defer restore(saved);

    const found = classFromName("Assembly-CSharp.dll", "Game", "Player");
    try testing.expectEqual(@as(?*types.Il2CppClass, fake_class_target), found);
    try testing.expectEqual(@as(?*types.Il2CppImage, fake_image_a), last_image_seen);
    try testing.expectEqual(@as(usize, 1), domain_get_calls); // enumerated once (cache miss)

    // Second lookup of the SAME image must be a cache hit: domain_get is not called again.
    _ = classFromName("Assembly-CSharp.dll", "Game", "Player");
    try testing.expectEqual(@as(usize, 1), domain_get_calls);

    // A DIFFERENT already-seen image (mscorlib, discovered as a side effect of the first
    // enumeration) is also a cache hit.
    _ = classFromName("mscorlib.dll", "System", "Object");
    try testing.expectEqual(@as(usize, 1), domain_get_calls);
}

test "classFromName returns null for an unknown image without crashing" {
    const saved = installFakes();
    defer restore(saved);
    try testing.expectEqual(@as(?*types.Il2CppClass, null), classFromName("DoesNotExist.dll", "Game", "Player"));
}

const fake_outer: *types.Il2CppClass = @ptrFromInt(0x20001);
const fake_nested_a: *types.Il2CppClass = @ptrFromInt(0x20002);
const fake_nested_b: *types.Il2CppClass = @ptrFromInt(0x20003);

fn fakeNestedTypes(outer: ?*types.Il2CppClass, iter: *?*anyopaque) callconv(.c) ?*types.Il2CppClass {
    _ = outer;
    // `iter` stores 1 + how many nested types have been returned so far, distinguishing "not
    // started" (null) from "just returned the first entry" (which would otherwise also be null).
    const state: usize = if (iter.*) |p| @intFromPtr(p) else 0;
    iter.* = @ptrFromInt(state + 1);
    return switch (state) {
        0 => fake_nested_a,
        1 => fake_nested_b,
        else => null,
    };
}
fn fakeClassGetName(k: ?*types.Il2CppClass) callconv(.c) ?[*:0]const u8 {
    if (k == fake_nested_a) return "Inner";
    if (k == fake_nested_b) return "Other";
    return null;
}

test "nestedClass walks the nested-type iterator to find a match" {
    const saved_nested = api.class_get_nested_types;
    const saved_name = api.class_get_name;
    defer {
        api.class_get_nested_types = saved_nested;
        api.class_get_name = saved_name;
    }
    api.class_get_nested_types = &fakeNestedTypes;
    api.class_get_name = &fakeClassGetName;

    const found = nestedClass(fake_outer, "Other");
    try testing.expectEqual(@as(?*types.Il2CppClass, fake_nested_b), found);

    const missing = nestedClass(fake_outer, "NoSuchType");
    try testing.expectEqual(@as(?*types.Il2CppClass, null), missing);
}
