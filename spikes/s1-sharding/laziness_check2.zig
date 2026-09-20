const std = @import("std");

// A struct whose METHOD BODY has a type error, never referenced, never called.
const C = struct {
    y: i32,
    fn bad(self: *C) void {
        self.y = "not an i32"; // type error, but never called
    }
};

const B = struct {
    y: i32,
};

pub fn main() void {
    var b: B = .{ .y = 1 };
    b.y += 1;
    std.debug.print("{d}\n", .{b.y});
}
