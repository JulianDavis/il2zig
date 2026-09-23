//! Test fixture for InjectorEndToEndTests — NOT part of the generated project template.
//!
//! A minimal, otherwise-inert process for the injector e2e test to inject into: it just sleeps
//! until killed by the test (with a generous failsafe exit so a forgotten `Process.Kill()` in a
//! failed test run doesn't leave it around forever).

const std = @import("std");
const windows = std.os.windows;

extern "kernel32" fn Sleep(dwMilliseconds: windows.DWORD) callconv(.winapi) void;

pub fn main() void {
    const failsafe_ms: windows.DWORD = 5 * 60 * 1000; // 5 minutes
    const step_ms: windows.DWORD = 500;
    var waited: windows.DWORD = 0;
    while (waited < failsafe_ms) : (waited += step_ms) {
        Sleep(step_ms);
    }
}
