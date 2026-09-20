//! Your code. il2zig never overwrites this file.
//!
//! Adapted from doc 08 §5 for the S-6 spike: `Game.PlayerController` → the stub `Spike.Example`
//! type from `gen/types/t0000.zig`. This is never actually run against a game in this spike —
//! `zig build` only needs it to compile.

const std = @import("std");
const il2cpp = @import("il2cpp");
const app = @import("app");
const log = il2cpp.log;

// Types are flat: `Namespace_Type`. Alias the ones you use.
const Ex = app.Spike_Example;

pub fn run() !void {
    log.info("MyMod loaded. GameAssembly.dll at 0x{X}", .{il2cpp.base});

    // ---- Example 1: call a static method and read a field -------------------
    if (Ex.GetLocal()) |instance| {
        log.info("health = {d}", .{instance.fields.health});
        instance.fields.health = 100.0;
    }

    // ---- Example 2: hook an instance method ---------------------------------
    _ = try Ex.M.TakeDamage.hook(&onTakeDamage);
    log.info("hooked Spike.Example.TakeDamage", .{});
}

fn onTakeDamage(self: *Ex, amount: f32, method: ?*const il2cpp.MethodInfo) callconv(.c) void {
    log.info("TakeDamage({d}) — blocked", .{amount});
    // Call through to the original with the damage zeroed out.
    Ex.M.TakeDamage.original()(self, 0.0, method);
}
