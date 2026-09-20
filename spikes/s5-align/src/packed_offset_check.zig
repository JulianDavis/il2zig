const Packed_Mixed = packed struct {
    a: u8,
    b: u64,
    c: bool,
    d: usize,
};
comptime {
    @compileLog("offsetOf(d)", @offsetOf(Packed_Mixed, "d"), "bitOffsetOf(d)", @bitOffsetOf(Packed_Mixed, "d"));
}
pub fn main() void {}
