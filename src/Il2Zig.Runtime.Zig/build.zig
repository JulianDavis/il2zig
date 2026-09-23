const std = @import("std");

// The runtime support library (doc 09) as a standalone Zig package. `zig build test` runs every
// `test` block reachable from `lib/il2cpp/il2cpp.zig` (which pulls in all its submodules) plus the
// compile-only consumer check in `test/consumer.zig`.

pub fn build(b: *std.Build) void {
    const target = b.standardTargetOptions(.{
        .default_target = .{
            .cpu_arch = .x86_64,
            .os_tag = .windows,
            .abi = .gnu,
        },
    });
    const optimize = b.standardOptimizeOption(.{ .preferred_optimize_mode = .ReleaseSafe });

    const zhook = b.dependency("zhook", .{ .target = target, .optimize = optimize });

    const il2cpp = b.addModule("il2cpp", .{
        .root_source_file = b.path("lib/il2cpp/il2cpp.zig"),
        .target = target,
        .optimize = optimize,
    });
    il2cpp.addImport("zhook", zhook.module("zhook"));

    // ------------------------------------------------------------------------- lib tests
    const lib_test = b.addTest(.{
        .root_module = b.createModule(.{
            .root_source_file = b.path("lib/il2cpp/il2cpp.zig"),
            .target = target,
            .optimize = optimize,
        }),
    });
    lib_test.root_module.addImport("zhook", zhook.module("zhook"));
    const run_lib_test = b.addRunArtifact(lib_test);

    // --------------------------------------------------------------- consumer compile check
    const consumer_test = b.addTest(.{
        .root_module = b.createModule(.{
            .root_source_file = b.path("test/consumer.zig"),
            .target = target,
            .optimize = optimize,
        }),
    });
    consumer_test.root_module.addImport("il2cpp", il2cpp);
    const run_consumer_test = b.addRunArtifact(consumer_test);

    const test_step = b.step("test", "Run the runtime library's tests");
    test_step.dependOn(&run_lib_test.step);
    test_step.dependOn(&run_consumer_test.step);
}
