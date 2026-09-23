# Appendix — Zig cheat sheet for emitter work

The ~20 Zig facts this project depends on. Written for someone competent in C#/C++ who hasn't
written much Zig.

**Pinned version: Zig 0.16.x** (0.16.0 released 2026-04-13). Zig makes breaking changes at every
minor release — if something below doesn't compile, check the release notes before working around
it, and update this file.

Items marked ⚠ are **assumptions to verify in [M0](../12-roadmap.md#m0--foundations--spikes)**, not
established facts.

---

## Layout & ABI

**1. `extern struct` is the only layout you may rely on.**
Plain `struct` has no defined layout — Zig may reorder fields. Every generated game type must be
`extern struct` (C ABI layout) or `opaque`.

```zig
pub const Vec3 = extern struct { x: f32, y: f32, z: f32 };
```

**2. `packed struct` is not "C packed".**
It's a bit-level construct backed by an integer. Not what you want for game types. Use `extern
struct` with explicit padding fields.

**3. `@offsetOf` / `@sizeOf` / `@alignOf` work at comptime.**
This is what `verify.zig` ([doc 07 §7](../07-zig-emitter.md#7-layout-verification)) is built on.

```zig
try std.testing.expectEqual(@as(usize, 0x10), @offsetOf(T, "fields"));
```

**4. ⚠ Field-level `align(1)` defeats natural alignment.**

```zig
pub const Weird = extern struct { a: u8, b: u64 align(1) };   // b at offset 1
```

Needed for `[StructLayout(Pack=1)]` types. **Verify (S-5).**

**5. `bool` is 1 byte in an `extern struct`.** Matches C# `bool` in IL2CPP. `char` → `u16`.

## Functions & calling conventions

**6. `callconv(.c)` is the platform C ABI** — Win64 here. This is what makes struct returns and
by-value struct parameters correct automatically, and why generated bindings must always use it.

**7. `callconv(.winapi)` is the Win32 convention.** On x64 it's the same as `.c`; use it for
Windows API declarations and for `DllMain` so intent is obvious.

> Zig 0.14 replaced the old enum (`.C`, `.Stdcall`) with a tagged union. `.c` and `.winapi` are
> the current spellings; `.C`/`.Stdcall` are deprecated aliases.

**8. Function pointer types are `*const fn (Args) callconv(.c) Ret`.**
Note `*const fn`, not `fn` — a bare `fn` type is a function *body* type, not a pointer.

```zig
const F = *const fn (*Player, f32, ?*const MethodInfo) callconv(.c) void;
const f: F = @ptrFromInt(base + 0x1234);
f(player, 5.0, null);
```

**9. `extern "kernel32" fn Foo(...) callconv(.winapi) T;`** declares an imported symbol.
`export fn` makes one visible. `@ptrFromInt` / `@intFromPtr` convert.

**10. `inline fn` really inlines.** Generated call wrappers use it so the RVA folds into the call
site with no wrapper frame.

## DLLs

**11. Zig's start code dispatches to `pub fn DllMain` in the root source file.**

```zig
pub fn DllMain(h: windows.HINSTANCE, reason: windows.DWORD, _: windows.LPVOID)
    callconv(.winapi) windows.BOOL {
    return .TRUE;
}
```

`std.start`'s `_DllMainCRTStartup` checks `@hasDecl(root, "DllMain")` and forwards, so you never
declare the entry point yourself. Two details that bite, both **verified by compiling** against
0.16:

- **`LPVOID` is not optional** here (`= *anyopaque`). Writing `?windows.LPVOID` doesn't match.
- **`BOOL` is `Bool(c_int)`, an enum** — return `.TRUE` / `.FALSE`. `windows.TRUE` does not exist
  in 0.16.

**11a. `build.zig.zon` has two traps, both verified by compiling.**

- **`fingerprint` is derived from `name`** — you cannot invent one. Zig rejects a wrong value and
  prints the correct one to paste in.
- **A `.path` dependency must be relative to the build root.** An absolute path is a hard error
  (`expected path relative to build root; found absolute path`).

**12. Build a DLL with `linkage = .dynamic`.**

```zig
const dll = b.addLibrary(.{
    .name = "MyMod",
    .linkage = .dynamic,
    .root_module = b.createModule(.{
        .root_source_file = b.path("src/main.zig"),
        .target = target,
        .optimize = optimize,
    }),
});
```

`addSharedLibrary` was replaced by `addLibrary` + `.linkage`. ⚠ **Verify the exact signature
against the pinned release (S-6)** — this is the single highest-risk line in the templates.

**13. `-windows-gnu` vs `-windows-msvc`.** `gnu` is self-contained (bundled mingw libc) but emits
DWARF; `msvc` needs the MSVC toolchain but emits a PDB. ⚠ Whether Visual Studio resolves Zig source
lines from that PDB is **S-3**.

## Modules & imports

**14. A file is a struct.** `@import("foo.zig")` gives you its top-level namespace.
`pub const X = @import("bar.zig").X;` is how the generated barrel re-exports a type from a shard.

**15. `usingnamespace` no longer exists.** Don't reach for it; it was removed. Re-exports are
plain `pub const` declarations.

**16. Named modules come from `build.zig`.**

```zig
root.addImport("il2cpp", il2cpp_mod);   // then: @import("il2cpp") in source
```

A module's globals are instantiated once per module graph — which is why `il2cpp.base` lives in
the shared `il2cpp` module rather than in `gen/`.

**17. ⚠ Analysis is lazy.** Zig only semantically analyses declarations that are actually
referenced, so unused generated functions should cost parse time but not analysis time. **How far
that extends to unreferenced `@import`s is S-1**, and the whole sharding strategy depends on the
answer. Do not assume it.

## Identifiers & strings

**18. `@"arbitrary string"` is a valid identifier**, and ZLS completes it. This is what lets us
emit original C# names verbatim ([ADR-0004](../adr/0004-zig-binding-shape.md)):

```zig
pub const @"Game_<>c__DisplayClass12_0" = ...;   // mangled type name, escaped
pub inline fn @"<TakeDamage>b__3"(...) void {}   // member name, verbatim
app.Game_PlayerController                        // ordinary identifier, no escape needed
```

String escapes apply inside: a literal `"` or `\` in a name needs `\"` / `\\`.

**19. `///` doc comments attach to the following declaration; `//!` is a module doc comment.**
ZLS shows both on hover. These are the product
([doc 07 §8](../07-zig-emitter.md#8-doc-comment-format)).

## Comptime

**20. A function returning `type` is a generic type constructor** — but it is memoised by the
values the returned struct **captures**, not by the arguments you passed.

> ⚠️ **A comptime parameter the body never references does not affect type identity.**
> Verified by compiling:
> ```zig
> fn Unused(comptime key: anytype, comptime T: type) type {
>     _ = key;                       // key is NOT captured
>     return struct { pub var slot: ?T = null; };
> }
> Unused("a", u32) == Unused("b", u32)   // => true! ONE shared `slot`.
> ```
> Reference the key in the body (`pub const k = key;`) and they become distinct types with
> distinct globals. This is load-bearing for `il2cpp.Method(rva, Fn)` and `zhook.StaticHook` —
> get it wrong and every hook shares one trampoline.

```zig
pub fn Method(comptime rva: u32, comptime Fn: type) type {
    return struct {
        var trampoline: ?*const Fn = null;   // distinct global per instantiation
        pub fn hook(detour: *const Fn) !*const Fn { ... }
    };
}
```

This is what gives every hooked method its own trampoline storage with no registry
([doc 09 §5](../09-runtime-library.md#5-hookzig--method-and-nocode)). Identical arguments return
the *same* type — so two methods sharing an RVA and signature share a trampoline, which is correct
but worth knowing.

**21. `@compileError` inside a function that's never called is never triggered.** That's how
`NoCode(reason)` turns "hooking a method with no body" into a readable compile error only if you
actually try it.

## C interop

**22. `@cImport` is deprecated in 0.16.** Use `b.addTranslateC` in the build script, or — for a
small API like MinHook's — hand-write the `extern` declarations. zhook hand-writes all 11 of them
in `src/minhook.zig` ([ADR-0006](../adr/0006-hooking-library.md)).

**23. Build C sources into a module directly:**

```zig
mod.link_libc = true;
mod.addIncludePath(b.path("vendor/minhook/include"));
mod.addCSourceFiles(.{ .root = b.path("vendor/minhook/src"),
                       .files = &.{"hook.c", "buffer.c", "trampoline.c", "hde/hde32.c", "hde/hde64.c"},
                       .flags = &.{"-std=c99"} });
```

## Tooling

**24. `zig fmt` is canonical.** Emit already-formatted output and gate on `zig fmt --check`
([doc 07 §9](../07-zig-emitter.md#9-determinism--formatting)), or you'll fight an infinite diff
loop with your golden tests.

**25. ZLS is the language server.** It is the entire IntelliSense story
([ADR-0003](../adr/0003-no-msbuild-project-files.md)). Its behaviour on very large generated trees
is **S-1** and is the biggest open risk in the project.

## Gotchas that cost an afternoon

- `?*T` (optional pointer) and `*T` are different types. Generated reference-typed fields are
  `?*T`; you must unwrap with `if (x) |v|` or `orelse`.
- `@ptrCast` between differently-aligned pointers needs `@alignCast` too.
- Integer conversions are explicit: `@intCast`, `@truncate`, `@intFromEnum`. No implicit narrowing,
  ever.
- `std.mem.zeroes(T)` / `= undefined` for constructing `extern struct`s — there's no
  zero-initialisation by default.
- Array literal `[_]u8{0} ** 4` produces `[4]u8`. Used for generated padding fields.
- `std.os.windows` was reworked in 0.16 to call NtDll directly. If a helper you expect is missing,
  declare the `extern "kernel32"` prototype yourself rather than hunting for it. Confirmed missing
  this way: `GetModuleHandleW`, `GetProcAddress`, `AllocConsole`, `WriteConsoleA`, `CreateFileW`,
  `WriteFile`, `FlushFileBuffers`, `GetLocalTime`, `AcquireSRWLockExclusive`/
  `ReleaseSRWLockExclusive` (grepped `lib/std/os/windows/kernel32.zig` for each — zero matches).
- `std.fs.File` moved to `std.Io.File`, which threads an `Io` interface value through every read/
  write call. `std.Thread.Mutex` no longer exists as a plain type either — its replacement,
  `std.Io.Mutex`, needs the same `Io` value. Both are overkill for something as small as "open a
  file next to the DLL and append lines to it under a lock" — reach for hand-written Win32 externs
  (`CreateFileW`/`WriteFile`, `AcquireSRWLockExclusive`/`ReleaseSRWLockExclusive`) instead, the way
  `log.zig`/`sync.zig` in `src/Il2Zig.Runtime.Zig/` do.
- `std.time` lost its clock functions entirely in 0.16 — no `milliTimestamp`, `nanoTimestamp`, or
  `Timer` (grepped `lib/std/time.zig`: only unit-conversion constants remain). Get a timestamp from
  `GetLocalTime`/`GetTickCount64` (Win32 externs) instead.
- `std.io.fixedBufferStream` no longer exists (folded into the `std.Io` rework along with
  `std.fs.File`). To format one line into a fixed buffer, `std.fmt.bufPrint` still works directly
  and comptime-concatenating a header format string onto a caller-supplied one composes fine.
- `std.unicode.wtf8ToWtf16Le` (and `utf8ToUtf16Le`) do **not** bounds-check the destination buffer
  themselves — passing a source longer than the destination can hold overruns it (crashed with
  `index out of bounds` deep inside `utf8ToUtf16LeImpl` when this was found). Check
  `source.len < dest.len` yourself before calling, not after.
