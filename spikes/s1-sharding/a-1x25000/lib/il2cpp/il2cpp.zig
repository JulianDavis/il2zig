//! Minimal stand-in for the runtime support library (doc 09), for the S-1 spike only.
//! No zhook dependency -- S-1 measures decl-count / laziness / ZLS behaviour, not hooking.

pub var base: usize = 0x180000000;

pub const MethodInfo = opaque {};
pub const Il2CppClass = opaque {};

pub fn Method(comptime rva: u32, comptime Fn: type) type {
    return struct {
        pub const Signature = Fn;
        pub fn ptr() *const Fn {
            return @ptrFromInt(base + rva);
        }
    };
}