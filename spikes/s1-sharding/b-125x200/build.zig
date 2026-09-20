const std = @import("std");

pub fn build(b: *std.Build) void {
    const target = b.standardTargetOptions(.{ .default_target = .{
        .cpu_arch = .x86_64,
        .os_tag = .windows,
        .abi = .gnu,
    } });
    const optimize = b.standardOptimizeOption(.{});

    const il2cpp = b.createModule(.{
        .root_source_file = b.path("lib/il2cpp/il2cpp.zig"),
        .target = target,
        .optimize = optimize,
    });

    const app = b.createModule(.{
        .root_source_file = b.path("gen/app.zig"),
        .target = target,
        .optimize = optimize,
    });
    app.addImport("il2cpp", il2cpp);

    const root = b.createModule(.{
        .root_source_file = b.path("src/main.zig"),
        .target = target,
        .optimize = optimize,
    });
    root.addImport("il2cpp", il2cpp);
    root.addImport("app", app);

    const exe = b.addExecutable(.{
        .name = "s1probe",
        .root_module = root,
    });
    b.installArtifact(exe);
}