# ADR-0004 — Shape of the generated Zig bindings

**Status:** accepted · **Date:** 2026-09-20

## Context

The whole value of this project is the editor experience: type `app.` and find the game. That
makes the *shape* of the generated API a product decision, not a stylistic one. The details are
specified in [doc 07](../07-zig-emitter.md); this ADR records the four choices that were genuinely
contested.

## Decisions

### 1. Flat type names; methods live inside their type

**No namespace tree.** A type's C# namespace is folded into a single flat identifier; everything
*about* that type stays nested inside it.

```zig
app.Game_PlayerController                    // Game.PlayerController
app.Game_Systems_InventoryManager            // Game.Systems.InventoryManager
app.UnityEngine_Transform                    // UnityEngine.Transform

const PC = app.Game_PlayerController;        // aliasable
PC.TakeDamage(player, 5.0);                  // completion list = this type's ~20 methods
player.fields.health = 100.0;
try PC.M.TakeDamage.hook(&detour);
```

Member names *inside* the type keep their original C# spelling verbatim, escaped with `@"…"` when
they aren't valid Zig identifiers (`@"<>c__DisplayClass12_0"`). Only the type's top-level
identifier is mangled, because only it has to be globally unique. Zig's `@"arbitrary string"` is a
first-class identifier that ZLS completes, so there is no transliteration scheme to learn — names
match what you see in dnSpy and in stack traces.

**Why flat types:** it deletes a large amount of emitter machinery — namespace-tree construction,
`_index.zig` files, per-namespace sharding heuristics, overflow directories — and it collapses
cross-file type references from `_r.@"UnityEngine.CoreModule".UnityEngine.Transform` to
`_r.UnityEngine_Transform`. Sharding becomes "sort by stable id, 200 per file". Completion still
works, because editors fuzzy-filter on prefix, and the name still tells you the declaring class.

**Why not fully flat** (`Game_PlayerController_TakeDamage` as a top-level declaration): it would
make `app.` a completion list of ~180,000 methods instead of ~25,000 types, and it would remove
the ability to alias a type (`const PC = app.Game_PlayerController;`) — you'd be aliasing
individual functions instead. Keeping methods inside the type costs the emitter almost nothing
(the type struct has to exist anyway for `Fields`/`Statics`/`M`) and buys a 7× smaller top-level
list plus per-type scoping. The grouping unit that matters is the **type**, not the namespace.

Collision handling for the flat namespace (dot/underscore ambiguity; the same full name in two
assemblies) is specified in [doc 07 §2.3](../07-zig-emitter.md#23-name-mangling-for-the-flat-namespace)
and [doc 06 §3.5](../06-symbol-model.md#35-collisions).

### 2. Calling and reflecting are separate namespaces

```zig
Type.Method(self, args)          // call it
Type.M.Method.rva                // address
Type.M.Method.hook(detour)       // hook it
Type.M.Method.original()         // typed trampoline
```

Calling is the overwhelmingly common operation and gets the short, flat path. Everything *about* a
method lives under `M`, which keeps the type's completion list to "fields and things I can call"
instead of interleaving four entries per method.

`il2cpp.Method(rva, Fn)` returns a distinct type per instantiation, so per-method trampoline
storage comes free ([doc 09 §5](../09-runtime-library.md#5-hookzig--method-and-nocode)) — no
registry, no ID scheme, no `std::map<void*, void*>` equivalent. This is the single biggest thing
Zig's comptime buys over the C++ approach.

### 3. Addresses inlined at the call site — no initialisation pass

```zig
pub inline fn TakeDamage(self: *PlayerController, amount: f32) void {
    const f: *const fn (*PlayerController, f32, ?*const il2cpp.MethodInfo) callconv(.c) void =
        @ptrFromInt(il2cpp.base + 0x01234560);
    return f(self, amount, null);
}
```

Il2CppInspector resolves ~150k function pointers at startup through `DO_APP_FUNC` macros. We don't
need to: the RVA is a compile-time constant and `il2cpp.base` is one global.

Consequences, all favourable: instant startup; no 150k-entry pointer table in the DLL; unused
methods cost nothing because Zig never analyses unreferenced functions; and the RVA is visible in
the source, which is exactly what you want when correlating with a disassembler.

### 4. `?*T` for reference types, and a required `MethodInfo*` where it matters

Reference-typed fields and returns are `?*T`, because managed references really are nullable and
forcing the unwrap catches real bugs at the point they're introduced.

Where `RequiresRealMethodInfo` is set — generic methods and methods on generic types, i.e. shared generic code —
the wrapper takes `method: *const MethodInfo` as a **required, non-optional** parameter
([doc 07 §5.4](../07-zig-emitter.md#54-when-methodinfo-must-be-real)). Passing null there
dereferences into the RGCTX and crashes somewhere unhelpful. Making it a compile error instead is
worth the ergonomic cost, and should not be softened later when it feels annoying.

## Consequences

- Generated source is verbose and occasionally ugly to read directly. That's fine — the doc comment
  above each declaration carries the pretty C# signature, and you read hover text, not the file.
- **BCL generic names get long**: `System_Collections_Generic_Dictionary_2_String_Game_Item_`.
  The honest cost of a flat namespace, paid mostly by types you rarely name explicitly; game types
  stay short, and `--preset game` keeps most of the BCL out of the tree.
- **`app.zig` is a ~25k-line barrel.** Parsing it is cheap, but whether ZLS completes it quickly is
  [S-1](../07-zig-emitter.md#11-spikes), and if it doesn't, the barrel itself may need splitting.
- Overloads get signature suffixes (`Add__Int32`) *only* when a name is ambiguous, and then **all**
  overloads get them — so a game update adding an overload shows up as a visible rename in the
  drift report rather than a silent meaning change
  ([doc 06 §3.3](../06-symbol-model.md#33-overloads)).

## Alternatives considered

**A nested namespace tree** (`app.@"Assembly-CSharp".Game.Systems.ItemStack`), mirroring C#. This
was the original design. Rejected in favour of flat types: it required namespace-tree emission,
`_index.zig` files, per-namespace overflow splitting, and awkward cross-file type expressions,
and its one real advantage — browsing a namespace you don't know the name of — doesn't survive
contact with 25,000 types, where you search rather than browse.

**Fully flat, methods at module scope** (`Game_PlayerController_TakeDamage`), as the C++ output
effectively does. Rejected — see decision 1: 180k-entry top-level completion and no type aliasing,
for near-zero additional emitter simplification.

**Both a raw pointer table and wrappers.** Doubles every completion list. Rejected — `M.*.ptr()`
covers the rare case.

**An init pass, matching Il2CppInspector.** Rejected — see decision 3. There is no upside.
