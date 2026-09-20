const std = @import("std");

const A = struct {
    x: DoesNotExist,
};

const B = struct {
    y: i32,
};

pub fn main() void {
    var b: B = .{ .y = 1 };
    b.y += 1;
    std.debug.print("{d}\n", .{b.y});
}
