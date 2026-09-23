//! Compile-only check that a module importing this library as `il2cpp` and using the doc 09 §1
//! surface builds cleanly — non-negotiable #1 (docs/README.md) is that generated projects compile
//! clean, and this is the piece of the generated project graph most likely to break that first.
//!
//! Mirrors doc 08 §5's `src/mod.zig` shape (minus needing a real game to run against).

const std = @import("std");
const il2cpp = @import("il2cpp");

const FakeSig = fn (?*anyopaque, f32, ?*const il2cpp.MethodInfo) callconv(.c) void;

comptime {
    // Root surface.
    _ = il2cpp.base;
    _ = il2cpp.InitOptions;
    _ = il2cpp.init;
    _ = il2cpp.waitForModule;
    _ = il2cpp.api;

    // types.zig
    _ = il2cpp.Il2CppObject;
    _ = il2cpp.Il2CppClass;
    _ = il2cpp.Il2CppString;
    _ = il2cpp.MethodInfo;
    const ArrOfString = il2cpp.Array(*il2cpp.Il2CppString);
    _ = ArrOfString;

    // hook.zig — the exact pattern a generated `M` namespace uses (doc 07 §5.3).
    const M = il2cpp.Method(0x1234, FakeSig);
    _ = M.rva;
    _ = M.Signature;
    _ = M.ptr;
    _ = M.hook;
    _ = M.original;
    _ = M.unhook;

    // string.zig
    _ = il2cpp.str.new;
    _ = il2cpp.str.toUtf8;
    _ = il2cpp.str.eql;

    // class.zig
    _ = il2cpp.classFromName;
    _ = il2cpp.nestedClass;
    _ = il2cpp.methodFromName;
    _ = il2cpp.staticFieldGet;
    _ = il2cpp.staticFieldSet;
    _ = il2cpp.fieldOffset;

    // thread.zig
    _ = il2cpp.thread.attach;
    _ = il2cpp.thread.Attachment;

    // log.zig
    _ = il2cpp.log.open;
    _ = il2cpp.log.close;
    _ = il2cpp.log.info;
    _ = il2cpp.log.warn;
    _ = il2cpp.log.err;
}

/// Same shape as doc 08 §5's `mod.zig` example: call a static method, hook an instance method.
/// Never called — this function existing and type-checking is the point.
fn exampleUsage() !void {
    const attachment = try il2cpp.thread.attach();
    defer attachment.detach();

    il2cpp.log.info("consumer compiled; base = 0x{X}", .{il2cpp.base});

    const s = try il2cpp.str.new("hello");
    if (il2cpp.str.eql(s, "hello")) {
        il2cpp.log.info("string round-trip ok", .{});
    }
}

test "consumer module compiles and links against il2cpp" {
    _ = exampleUsage;
    try std.testing.expect(true);
}
