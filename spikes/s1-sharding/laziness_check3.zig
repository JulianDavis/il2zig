const std = @import("std");

const A = struct {
    y: i32,
    // A nested pub const decl (not a field) referencing a broken comptime expression.
    // Never referenced as A.Bad anywhere.
    pub const Bad = ThisDoesNotExistEither;
};

const B = struct {
    y: i32,
};

pub fn main() void {
    var b: B = .{ .y = 1 };
    b.y += 1;
    std.debug.print("{d}\n", .{b.y});
}
