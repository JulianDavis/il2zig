//! S-1 spike entry point. References exactly 2 types out of 25000.
const std = @import("std");
const app = @import("app");

pub fn main() void {
    var a: app.Type_00001 = undefined;
    var b: app.Type_12500 = undefined;
    a.fields.value = 1;
    b.fields.value = 2;
    std.debug.print("{d} {d}\n", .{ a.fields.value, b.fields.value });
}
// incremental-rebuild probe 1789893604713363000
