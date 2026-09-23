//! Your code. il2zig never overwrites this file.
//!
//! il2zig fills the two examples below with real symbols from your game when it can find a good
//! candidate type (one with both an instance field and a non-trivial instance method) — see
//! doc 08 §5. This scaffold has no generated types yet, so both examples ship commented out; run
//! `il2zig generate` to fill `gen/` and uncomment them (or write your own against `app.*`).

const std = @import("std");
const il2cpp = @import("il2cpp");
const app = @import("app");
const log = il2cpp.log;

pub fn run() !void {
    log.info("MyMod loaded. GameAssembly.dll at 0x{X}", .{il2cpp.base});

    // ---- Example 1: call a static method and read a field -------------------
    // const PC = app.Game_PlayerController;
    // if (PC.get_Local()) |player| {
    //     log.info("health = {d}", .{player.fields.health});
    //     player.fields.health = 100.0;
    // }

    // ---- Example 2: hook an instance method ---------------------------------
    // _ = try PC.M.TakeDamage.hook(&onTakeDamage);
    // log.info("hooked PlayerController.TakeDamage", .{});

    _ = app;
}

// fn onTakeDamage(self: *app.Game_PlayerController, amount: f32, method: ?*const il2cpp.MethodInfo) callconv(.c) void {
//     log.info("TakeDamage({d}) — blocked", .{amount});
//     // Call through to the original with the damage zeroed out.
//     app.Game_PlayerController.M.TakeDamage.original()(self, 0.0, method);
// }
