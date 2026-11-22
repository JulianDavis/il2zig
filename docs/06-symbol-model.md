# 06 — Symbol Model (the IR)

**Owns:** `Il2Zig.Core/Model/`
**Consumes:** `ResolvedImage`
**Produces:** `SymbolModel` — the single source of truth for every output

The IR is a **language-neutral** description of the app. It contains no Zig, no metadata version,
and no file paths. Everything the emitter needs must be in here; if the emitter needs to ask the
metadata a question, that's a bug in this layer.

---

## 1. Shape

```csharp
sealed record SymbolModel(
    Provenance Provenance,
    ImmutableArray<ImageSymbol>  Images,
    ImmutableArray<TypeSymbol>   Types,
    ImmutableArray<MethodSymbol> Methods,
    ImmutableArray<FieldSymbol>  Fields,
    ImmutableArray<GenericInstanceSymbol> GenericInstances,
    ImmutableArray<Diagnostic>   Diagnostics);

sealed record Provenance(
    string  ToolVersion,
    string  BinarySha256, string BinaryFileName, ulong ImageBase,
    string  MetadataSha256, string MetadataVersion, string SchemaId,
    string  DiscoveryStrategy, Confidence Confidence,
    DateTimeOffset? GeneratedAtUtc,   // null from `generate` (doc 10 §2b, C-7)
    string  CommandLine);
```

`Provenance` is written into `symbols.json`, into the generated `README.md`, and as a comment
header in every generated `.zig` file. When someone files a bug with a generated file attached,
you can reproduce it exactly.

> **The records in [`src/Il2Zig.Core/Model/`](../src/Il2Zig.Core/Model/) are authoritative** (M3,
> 2026-09-24). The sketches in this section were written before them. Where the two differ, the
> records win, for these reasons:
>
> - **Naming output has a home.** `TypeSymbol.FlatName`, `MethodSymbol.EmitName` and
>   `FieldSymbol.EmitName` are `null` until the naming pass fills them in. The sketches had nowhere
>   to put `Add__Int32` or `Fields_`.
> - **Filtering output has a home.** `TypeSymbol.Emit` is `None | LayoutOnly | Full`. That covers
>   §6's "`Emit = false`" and `depth = "signatures"`'s layout-only types. Filtering never rewrites a
>   `TypeRef`. A `Definition` that points at a `None` type stays a `Definition`, and the emitter
>   degrades it. `TypeRef.Opaque` is reserved for types the model could not resolve.
> - **`BaseType` and `Interfaces` are `TypeRef`s**, not `TypeId`s, because
>   `class Foo : List<int>` has a generic instance as its base.
> - **`MethodKind` is the method's role** (`Ordinary`, `Constructor`, `StaticConstructor`,
>   `Getter`, `Setter`, `EventAccessor`, `Operator`). Static, virtual and abstract are orthogonal to
>   role, since a getter can be any of them. They stay in `Attributes`. Icall stays in
>   `ImplAttributes`.
> - **Constants are typed** (`ConstantValue`), not `object?`, so `symbols.json` round-trips.
> - **`FieldStorage.Const` and `Literal` are one value, `Literal`.** ECMA-335 has no distinction.
>   `Offset` is `int?` and is null for literal and thread-static fields.
> - **`ParamModifier.Params` is not representable yet.** It needs custom-attribute decoding (M5).
> - **`TypeKind.Array` is gone.** Arrays are `TypeRef`s, never type definitions.

### 1.1 Types

```csharp
sealed record TypeSymbol(
    TypeId       Id,
    ImageId      Image,
    string       Namespace,          // "Game.Systems"   (original, unmangled)
    string       Name,               // "PlayerController" or "List`1"
    string       FullName,           // "Game.Systems.PlayerController"
    string       FlatName,           // "Game_Systems_Inventory_ItemStack" — the emitted identifier
    TypeId?      DeclaringType,      // nested types
    TypeId?      BaseType,
    ImmutableArray<TypeId> Interfaces,
    TypeKind     Kind,               // Class | Struct | Enum | Interface | Delegate | Array
    TypeFlags    Flags,              // Abstract, Sealed, Static, Generic, GenericInstance, Nested*
    int          InstanceSize,       // from Il2CppTypeDefinitionSizes
    int          StaticSize,
    ImmutableArray<FieldId>  Fields,
    ImmutableArray<MethodId> Methods,
    ImmutableArray<GenericParam> GenericParameters,
    EnumInfo?    Enum,               // underlying type + members, when Kind == Enum
    uint         Token,
    LayoutStatus Layout);            // Exact | Approximate | Unknown

enum LayoutStatus { Exact, Approximate, Unknown }
```

`LayoutStatus` drives a critical emitter decision (doc 07 §4.4):

`Layout` is the verdict on the type's **own** declared instance fields (decided M3, coordinator
review): are their offsets and sizes all known and consistent with `InstanceSize`? Instance offsets
are absolute from the object's start, so a type's own offsets are exact whatever its base is, and
the base's status does not propagate — not even from a generic-instance base (`class Foo :
Bar<int>`), whose own size is unknown but whose region simply ends where `Foo`'s first field starts.
A **flattened** `Fields` struct (doc 13 Q1's leaning) needs every type on the base chain to be
`Exact`; composing that along the chain is the emitter's job (M4), which can also pad an unknown
inherited region up to the first own field / the base's `InstanceSize`.

- **`Exact`** — all own field offsets and sizes known and consistent with `InstanceSize`. Emit a
  real `extern struct` with padding. A by-value field whose struct type is itself not `Exact` still
  has an exact size, so it does not demote its container (doc 07 §4.4 says how it is rendered).
- **`Approximate`** — an open generic type, or a type with fields whose types are unknown-size
  (generic parameters, generic struct instances). Emit fields we're sure of and stop at the first
  uncertainty, with an explicit `_unknown_tail: [N]u8`.
- **`Unknown`** — emit `opaque {}`. Never guess. (A guard failed — §4.1.)

### 1.2 Fields

```csharp
sealed record FieldSymbol(
    FieldId  Id,
    TypeId   DeclaringType,
    string   Name,
    TypeRef  Type,
    int      Offset,            // ALREADY header-adjusted; relative to the Fields struct
    FieldStorage Storage,       // Instance | Static | ThreadStatic | Const | Literal
    object?  ConstantValue,     // for Const/Literal (enum members, const fields)
    FieldAttributes Attributes,
    uint     Token);
```

**`Offset` is header-adjusted in this layer, once.** The metadata reports offsets that include the
object header; the emitter must never do that subtraction itself. See §4.

### 1.3 Methods

```csharp
sealed record MethodSymbol(
    MethodId Id,
    TypeId   DeclaringType,
    string   Name,                 // ".ctor", "get_Health", "Update"
    TypeRef  ReturnType,
    ImmutableArray<ParamSymbol> Parameters,   // does NOT include `this` or `MethodInfo*`
    MethodKind Kind,               // Instance | Static | Virtual | Abstract | Constructor
                                   // | StaticConstructor | Getter | Setter | Operator | Icall
    uint?    Rva,                  // null = no code
    uint?    AdjustorThunkRva,
    bool     RequiresRealMethodInfo,   // §5 — the crash-prevention flag
    ImmutableArray<GenericParam> GenericParameters,
    MethodAttributes Attributes,
    uint     Token,
    int      VTableSlot);

sealed record ParamSymbol(string Name, TypeRef Type, ParamModifier Modifier, object? DefaultValue);
// ParamModifier: None | Ref | Out | In | Params
```

### 1.4 Type references

A `TypeRef` is how one symbol points at another type — including types we chose not to emit.

```csharp
abstract record TypeRef {
    record Primitive(PrimitiveKind Kind)        : TypeRef;   // void,bool,char,i8..u64,f32,f64,nint
    record Definition(TypeId Id)                : TypeRef;   // a type in our model
    record Pointer(TypeRef Pointee)             : TypeRef;   // T*
    record ByRef(TypeRef Referent)              : TypeRef;   // ref/out T
    record SzArray(TypeRef Element)             : TypeRef;   // T[]
    record MdArray(TypeRef Element, int Rank)   : TypeRef;   // T[,]
    record GenericInstance(TypeId Open, ImmutableArray<TypeRef> Args) : TypeRef;  // List<int>
    record GenericParameter(int Index, bool IsMethodParam, string Name) : TypeRef; // T, TResult
    record Opaque(string OriginalName, string Reason) : TypeRef;  // degraded — see doc 03 §4.2
}
```

`Opaque` carries the reason so the emitter can write a useful doc comment:
`/// (opaque: type excluded by filter) original: System.Reflection.MethodBase`.

## 2. Building the model

1. **Index everything.** Build `imageOfType[]`, `methodsOfType[]`, `fieldsOfType[]`,
   `nestedTypesOf[]` as arrays in one pass. Never search.
2. **Resolve type references** — walk `Il2CppType` records, recursively, with a memo. Cycles are
   normal (`class A { A next; }`); memoise by `Il2CppType*` VA.
3. **Adjust field offsets** (§4).
4. **Classify method kinds** from `MethodAttributes` + name conventions (`get_`/`set_` paired with
   the property table; `.ctor`/`.cctor`; `op_Addition` etc.).
5. **Compute `RequiresRealMethodInfo`** (§5).
6. **Apply filters** (§6).
7. **Assign names** (§3) — after filtering, so excluded symbols never influence collision
   resolution.
8. **Assign stable ids** (§7).

> **As built (M3, `SymbolModelBuilder`).** Steps 1, 2, 4, 5 and 8 run in the builder, plus two
> passes this list doesn't name. Constants and parameter defaults are decoded once, up front
> (`DefaultValueDecoder.DecodeAll`, typed by each row's own type — an enum member's is the enum's
> underlying primitive). Step 3 runs **last**, after stable ids: `FieldLayoutCalculator` sizes a
> by-value field from the other type's `TypeSymbol`, so every type has to exist first. It fills in
> `FieldSymbol.Offset`, the `ThreadStatic` storage class, and `TypeSymbol.Layout`. Naming and
> filtering (steps 7 and 6) are separate passes over the built model. Cost on Ethyrial (Debug):
> ~40 ms for the constants and ~0.25 s for the layout, out of ~2.9 s.

> **Type kind comes from the bitfield, and an enum's `parentIndex` is not its base type** (found
> in M3). `Il2CppTypeDefinition.bitfield` bit 0 is value type and bit 1 is enum (libil2cpp's
> `kBitIsValueType`/`kBitIsEnum`, `GlobalMetadata.cpp`). For an enum, `parentIndex` names the
> **underlying** type (`I4` for most). libil2cpp reads it as the element class and substitutes
> `System.Enum` as the runtime parent. The model does the same: `Kind = Enum`,
> `BaseType = System.Enum`, `Enum.UnderlyingType` from `parentIndex`.

Order matters: 6 before 7 keeps names stable when a user adjusts an unrelated filter... **no** —
re-read that. Filtering *before* naming means names depend on the filter set, so two different
filters give different names for the same method. That is the wrong trade.

> **Decision:** assign names over the **unfiltered** set, then filter. Names then depend only on
> the game binary, so `--select` changes don't rename anything, and two users with different
> filters can share code snippets. Step 6 and 7 swap: **7 before 6.** The cost is naming work for
> symbols we discard, which is measured in milliseconds.

## 3. Naming

The rules that decide whether tab-completion feels good.

### 3.1 Identifier sanitisation

C# identifiers that are illegal in Zig: `<Module>`, `<>c__DisplayClass0_0`, `List\`1`,
`.ctor`, `Method$Something`, names starting with digits, and Zig keywords (`fn`, `var`, `const`,
`type`, `error`, `align`, `test`, `struct`, `union`, `enum`, `opaque`, `pub`, `try`, `catch`, …).

Zig has a clean escape: `@"any string"`. It is a first-class identifier and **ZLS completes it**.
So the rule is:

```
if (isValidZigIdentifier(name) && !isZigKeyword(name))   emit  name
else                                                      emit  @"name"
```

That's it. No transliteration, no `_lt_Module_gt_`. The emitted name is **always the original C#
name**, byte for byte. Benefits:

- Names match what you see in dnSpy/Il2CppDumper output — no mental translation.
- No mangling scheme to learn, document, or version.
- Searching the generated source for a name from a stack trace just works.

Costs, and the answers:

- *`@"..."` is ugly to type.* True, but you rarely type it — you complete it. And it only appears
  for names that were already ugly.
- *Backtick in `List\`1`.* `@"List\`1"` — Zig string escapes apply inside `@"..."`; a backtick
  needs no escape. Names containing `"` or `\` (possible with obfuscators) do need `\"` / `\\`.
  Handle this in one `EscapeZigIdentifier` function with a unit test over a nasty-name corpus.
- *Non-ASCII and control characters.* Obfuscators emit these. `@"..."` handles printable Unicode.
  For control characters (< 0x20) and invalid UTF-8, fall back to `@"u_XXXX_…"` with a doc comment
  giving the raw bytes in hex, and record a `Warning`.

### 3.2 Namespaces are folded into the type name

There is **no namespace tree**. A type's namespace is folded into a single flat identifier
([ADR-0004](adr/0004-zig-binding-shape.md), [doc 07 §2.3](07-zig-emitter.md#23-name-mangling-for-the-flat-namespace)):

```
Game.Systems.Inventory.ItemStack   →   app.Game_Systems_Inventory_ItemStack
```

The model therefore assigns each `TypeSymbol` a `FlatName` alongside its `Namespace`/`Name`, and
it is `FlatName` that must be globally unique. Members *inside* the type keep their original C#
names untouched.

The image (assembly) is **not** part of the flat name by default — it appears only when two
assemblies declare the same full type name, which the collision resolver handles (§3.5).

### 3.3 Overloads

C# allows `Add(int)`, `Add(string)`, `Add(int,int)`. Zig does not overload.

**Rule:**
- **Exactly one method with that name on the type** → emit the bare name.
- **Two or more** → emit *all* of them with a signature suffix; do **not** emit a bare one.

Signature suffix = `__` + parameter types joined by `_`, using a short type name:

```
Add(System.Int32)                  → Add__Int32
Add(System.String)                 → Add__String
Add(System.Int32, System.Int32)    → Add__Int32_Int32
Add()                              → Add__
Add(Game.Item[])                   → Add__Item_arr
Add(ref System.Int32)              → Add__ref_Int32
Add(System.Collections.Generic.List<Game.Item>) → Add__List_1_Item_
```

Short type name = the type's `Name` with `` `N `` → `_N`, generic args in `_…_`, `[]` → `_arr`,
`*` → `_ptr`, `ref`/`out` → prefix. Namespaces are dropped; if two parameter types have the same
short name, disambiguate by prepending namespace segments from the right until unique.

**Conversion operators also encode their return type** (decided M3, 2026-09-25). `op_Implicit`
and `op_Explicit` are the one case where C# allows overloads that differ only by return type
(`implicit operator int(Fixed f)` and `implicit operator long(Fixed f)`), so a parameter-only
suffix makes them identical. The §3.5 resolver then numbers them by stable-id order. On Ethyrial
that was 69 methods with `_`, `_2`, `_3` suffixes, none of which say which conversion is which. For
these two names only, the suffix is the parameters as above, then `_to_` and the return type's
short name:

```
op_Implicit(System.Single) : System.Int32     → op_Implicit__Single_to_Int32
op_Implicit(System.Single) : System.Int64     → op_Implicit__Single_to_Int64
op_Explicit(A.Foo) : B.Foo                    → op_Explicit__A_Foo_to_B_Foo
```

The return type uses the same short-name rules as a parameter, and joins the parameters' group
for the namespace disambiguation (the last row: `Foo`/`Foo` would otherwise be identical). The
all-or-none rule is unchanged: a type's only `op_Implicit` stays bare under `auto`, and under
`--overload-naming=always` it becomes `op_Implicit__Single_to_Int32`. Two conversions with
identical parameter *and* return types (possible in IL, not in C#) still fall through to §3.5.
Measured on Ethyrial: `_`/`_N` suffix renames went from 134 to 65, and no method keeps a `_N`
suffix (it was 52). The other operators (`op_Addition`, …) keep the parameter-only suffix.

Why "all or none": if a game update adds an overload, the previously-bare `Add` would silently
become `Add__Int32`, breaking user code with a confusing error. With this rule the change is
*visible* in the drift report as `Add` removed / `Add__Int32` + `Add__String` added — which is
exactly what happened. Predictability beats brevity.

`--overload-naming=always` forces the suffix even for unique names (better for automated
consumers and for stability across updates); `auto` is the default.

### 3.4 Constructors

`.ctor` → `_ctor`, `.cctor` → `_cctor`. Overload rules apply. `@".ctor"` would also be legal but
`_ctor` reads better and collides with nothing (C# forbids a member named `_ctor`... it doesn't,
actually — so run it through the collision check in §3.5 like everything else).

### 3.5 Collisions

Two scopes, same resolver.

**Member scope** — a method named `Fields`, `M`, `klass` or `_ctor` clashes with our own generated
members (doc 07 §4.2).

**Reserved member names on an emitted type:** `Fields`, `Statics`, `Boxed`, `M`, `Self`, `klass`,
`monitor`, `fields`, `klassOf`, `statics`, `image_name`, `cs_namespace`, `cs_name`,
`cs_full_name`, `token`, `instance_size`, `__il2zig`.

**Flat type scope** — because namespaces are folded into the identifier
([doc 07 §2.3](07-zig-emitter.md#23-name-mangling-for-the-flat-namespace)), two distinct types can
mangle to the same `FlatName`:
- dot/underscore ambiguity: `Game.Player_Controller` vs `Game_Player.Controller`;
- the same full name in two assemblies (real, e.g. a type in both `mscorlib` and `System`) — here
  the assembly sorted first keeps the short name and the rest are prefixed with the sanitised
  image name.

Collision resolution, applied in this order until unique:
1. (Flat scope only) Prefix the sanitised image name.
2. Append `_` (`Fields` → `Fields_`).
3. Append `_2`, `_3`, … , ordered by stable id so the result is deterministic.

Every renamed symbol gets a doc comment noting the original and an entry in `symbols.map`. Emit an
`Info` diagnostic listing the count, and a `Warning` if it exceeds 0.1% of symbols (which would
suggest a systematic problem).

Conversely, we could prefix *our* members with `__il2zig_` to avoid all collisions. Rejected:
`Foo.Fields` and `Foo.M.Update` are the ergonomics of this whole project, and paying for them with
a handful of renames on hostile names is the right trade.

### 3.6 Generic types

`System.Collections.Generic.List\`1` → `System_Collections_Generic_List_1` (the `` `N `` arity
marker becomes `_N`), with a doc comment showing `List<T>`.
Provide a short alias too? **No** — one name per symbol, or completion lists double. The
generic-instance names (§1, `GenericInstanceSymbol`) are separate symbols with their own flat
names: `System_Collections_Generic_List_1_Int32_`,
`System_Collections_Generic_Dictionary_2_String_Game_Item_`.

These get long. That is the honest cost of a flat namespace, and it is paid almost entirely by
BCL generics you rarely name explicitly — game types like `Game_PlayerController` stay short.
`--preset game` keeps most of them out of the tree entirely.

## 4. Field offset adjustment

Done exactly once, here: `Model/Layout/FieldLayoutCalculator`.

```
HEADER = 16                                 // Il2CppObject{ klass, monitor } — x64, always

for a reference type (class):
    fieldsStructOffset = metadataOffset - HEADER          // must be >= 0

for a value type (struct/enum):
    // IL2CPP reports value-type field offsets using the same boxed convention
    fieldsStructOffset = metadataOffset - HEADER
    // the unboxed view is exactly `Fields`; the boxed view is header + Fields

for a static field:
    fieldsStructOffset = metadataOffset                   // offsets into the static storage block;
                                                          // NO header adjustment

literal, thread-static, and any field of an open generic type definition:
    Offset = null                                         // no storage / not by offset / placeholder
```

**Confirmed ([S-2](spikes/S-2-valuetype-offsets.md), 2026-09-24).** On Ethyrial, 5,343 of 5,717
value types with instance fields report their first field at raw offset 16; the other 374 are the
373 open generic definitions (placeholder offsets and `instance_size` 0) and
`System.Collections.Concurrent.PaddedHeadAndTail`, whose `[FieldOffset(128)]` puts it at 16 + 128.
A value type's `instance_size` is its boxed size, and libil2cpp itself subtracts
`sizeof(Il2CppObject)` both to get a struct's embedded size (`Class::GetValueSize`) and to address a
field of an unboxed struct (`il2cpp-mono-api.cpp`, `RuntimeFieldInfo.cpp`). All 90,220 fields agree
with Il2CppInspectorRedux under this rule.

### 4.1 Guards

Any failure → `LayoutStatus.Unknown`, the offending field's `Offset` null, and a `Degraded`
diagnostic (`IL2220`–`IL2227`, one per code per run) — except overlapping fields, which are a
`Warning` (`IL2222`): explicit layout is an expected, known-unsupported feature, and `Degraded`
(exit code 3) must keep meaning "something went wrong":
- `metadataOffset >= HEADER` for instance fields — of classes **and** value types (both are in the
  boxed convention, so a smaller value is negative once adjusted)
- `metadataOffset + sizeof(fieldType) <= InstanceSize` (and a field of unknown size must at least
  start inside it)
- an instance field must start at or after its base type's `InstanceSize`, when the base is a
  laid-out definition (MSVC never reuses a base class's tail padding; Ethyrial: 36,911 fields, no
  violation). A generic-instance base has no fixed size, so there is nothing to check.
- no overlaps within a type after sorting (overlaps mean `[FieldOffset]` explicit layout — legal,
  but we must emit a `union`-ish representation or degrade; degrade for now and revisit in M8, doc 12).
  Each overlapping field keeps its own, correct, offset. Explicit layout *without* overlaps
  (padding gaps only, like `PaddedHeadAndTail`) is `Exact`.
- a usable size record and an offset for every instance field; no inheritance cycle; a resolvable
  base type.

A static whose offset lies outside `static_fields_size` loses its offset (`IL2225`); statics don't
affect `LayoutStatus`, which describes the instance `Fields` struct.

**Thread statics.** The binary does **not** use `-1` as the sentinel. A thread-static field's
`fieldOffsets` entry is `0x80000000 | offsetInThreadStaticBlock` (libil2cpp's
`THREAD_LOCAL_STATIC_MASK`); `MetadataCache::GetFieldOffsetFromIndexLocked` tests `offset < 0`,
records the low 31 bits privately and stores `THREAD_STATIC_FIELD_OFFSET` (-1) in the runtime
`FieldInfo` — so `-1` is what you see *at runtime*, and in the binary only on open generic
definitions. Ethyrial has 34 thread statics: `0x80000000`/`…08`/`…10`/`…18`, plus four `0xFFFFFFFF`
on generic definitions. So: a **static** field with a negative raw offset → `ThreadStatic`, offset
null. **This one has bitten every tool in this space** (Il2CppInspectorRedux reads the offsets as
`uint` and never flags them). Thread-static fields must be accessed via `il2cpp_field_get_value`,
never by offset.

### 4.2 Sizes, and how status propagates

Field sizes follow libil2cpp's `FieldLayout::GetTypeSizeAndAlignment` (`Model/Layout/FieldSizes`,
public so the emitter can reuse it): primitives by kind; references, pointers, arrays and byrefs 8;
an enum its underlying primitive (also as a generic instance, for an enum nested in a generic type);
a by-value struct `InstanceSize - 16`. Unknown — and so `Approximate` — for a generic parameter, a
generic instance of a struct (`Nullable<int>`, `KeyValuePair<K,V>`: its size depends on its
arguments), an open generic struct, or anything opaque.

`TypeSymbol.Layout` is the worst of the type's own fields' verdicts (§1.1). Only an unknown field
**size** demotes to `Approximate`; a by-value struct whose own layout is not `Exact` has an exact
size, so its container is unaffected, and the base type's status never propagates.

Ethyrial (all 20,999 types): 18,819 `Exact`; 2,148 `Approximate` — 1,383 open generic
definitions and 765 types with a field of unknown size (almost all generic struct instances such as
`Nullable<T>`); 32 `Unknown`, every one an explicit-layout union such as `UnityEngine.Color32`.
(Before the coordinator's M3 decisions, with nested-struct and base-chain propagation, it was
17,433 / 3,534 / 32.)

## 5. `RequiresRealMethodInfo`

The trailing `MethodInfo*` may be `null` only when the method's code cannot need it. It **can**
need it when the compiled body is *shared* generic code that reaches its RGCTX through it.

Set `RequiresRealMethodInfo = true` when any of:
- the method has generic parameters (`GenericParameters.Length > 0`);
- the declaring type is generic (open or instantiated);
- the method is an interface/virtual call target resolved through `unresolvedVirtualCallPointers`
  (not implemented yet — it needs data M4 does not decode).

**Correction (M4): no RVA-sharing criterion.** An earlier draft also flagged every method whose
RVA is shared with another method definition, on the theory that a shared address means shared
generic code. It doesn't. A generic definition never has an RVA of its own: its shared code is
reached through `genericMethodPointers`, not the per-module `methodPointers` that RVAs come from.
So a definition-level shared RVA only ever means the linker folded byte-identical non-generic
bodies together (identical COMDAT folding). Folding doesn't change what the code reads, and a
non-generic body doesn't reach an RGCTX through `MethodInfo*`, so sharing an address is no reason to
require a real one. Evidence on Ethyrial (6000.3, v39):

- 0 of the generic methods or methods on generic types have an RVA.
- The 4,340 shared-RVA groups (33,905 methods) are all non-generic. Flagging them raised the
  count of wrappers that require a real `MethodInfo*` from 12,275 to 46,180, all false positives.
- A disassembly sample of 100 groups (the 25 largest and 75 at random, capstone) found no body that
  reads its `MethodInfo*` argument register directly. The bodies are not all trivial: 1,385 groups
  contain a call and 1,023 are 20+ instructions long. A few forward the argument register unchanged
  into a tail call or call, the same as any non-generic IL2CPP method would.

A narrower version, "flag only groups whose every member is generic," can never flag anything the
generic criterion hasn't already flagged, so it isn't kept either.

The emitter uses this flag to decide whether the generated wrapper takes `MethodInfo*` as a
**required** parameter (with a doc comment explaining why) or defaults it to `null`
(doc 07 §5.4). Getting this right converts a class of mysterious crashes into a compile error.

## 6. Filtering

Default filters exist because emitting all of `mscorlib` + every `UnityEngine.*Module` for every
project is the difference between a 20-second and a 4-minute build.

```toml
# il2zig.toml
[select]
preset  = "game"            # game (default) | all | minimal — see below
include = ["Game.*", "UnityEngine.Vector*", "UnityEngine.GameObject", "UnityEngine.Transform"]
exclude = ["*<>c*", "*__DisplayClass*"]
depth   = "signatures"      # none | signatures | transitive
```

`--images` overrides the preset's image selection with an explicit glob list (`["Assembly-CSharp*",
"UnityEngine.CoreModule"]` if your project happens to be a single-file `Assembly-CSharp.dll` build —
most aren't, see below); leave it unset to use the preset.

`depth` controls **what happens to types referenced by included symbols but not themselves
included**:

| `depth` | Behaviour |
|---|---|
| `none` | Referenced-but-excluded types become `TypeRef.Opaque` → `*anyopaque` in signatures |
| `signatures` *(default)* | Such types are emitted as **name + layout only** (no methods). You can read their fields; you can't call them. Cheap and usually enough. |
| `transitive` | Pull in the full closure. Correct, slow, huge. |

### 6.1 Presets, and Q4's decision

**Decided M3, 2026-09-24** (doc 13 Q4). `Assembly-CSharp*` cannot be the rule: it names a Unity
default that a project using assembly definitions (asmdefs) never produces. Ethyrial has no
`Assembly-CSharp.dll` at all — its own code lives in `Game.dll` (2,789 types), `RPGLibrary.dll`
(568), `AdministrationTools.dll`, and a long tail of small game-specific and vendored-but-bundled
assemblies (S-1's M3 finding). Asmdef-split projects are common, not a quirk of one game, so the
rule has to be independent of any particular assembly name.

- **`--preset game`** *(default)* — every image that is **not** a recognised framework image
  (§6.2), **plus `UnityEngine.CoreModule`** explicitly (every game references `GameObject` /
  `Transform` / `MonoBehaviour` from it, and without it a generated mod can't even declare a
  `MonoBehaviour` subclass signature — `CoreModule` itself otherwise matches the `UnityEngine.*`
  framework glob). `depth = "signatures"`. Default excludes (`*<>c*`, `*__DisplayClass*`; not
  `*.<>c*` — a compiler-generated closure is always nested, and doc 06's `FullName` joins a
  nested type with `+`, not `.`, so a leading `*.` pattern would exclude nothing real — fixed
  after coordinator review, M3).
- **`--preset minimal`** — the same non-framework images, **without** the `CoreModule` carve-out.
  `depth = "none"`. Same default excludes.
- **`--preset all`** — every image. `depth = "transitive"`. No excludes — the complete,
  unfiltered dump.

`--images <glob,...>` overrides a preset's image selection with an explicit list, for the (now
known to be uncommon) case where a project really is a single `Assembly-CSharp.dll` build, or for
picking out a specific subset of images by hand.

### 6.2 Framework-image classification

The glob list that decides whether an image is "framework" (BCL/Unity-runtime, never game code)
for `game`/`minimal`'s "every non-framework image" rule (implemented in
`Model/Select/SelectOptions.cs`, `FrameworkImages`), matched against the image name with its
extension stripped:

`mscorlib`, `netstandard`, `System`, `System.*`, `Mono.*`, `Microsoft.*`, `Unity.*`, `UnityEngine`,
`UnityEngine.*`.

Justification per entry: `mscorlib`/`netstandard` are the BCL image names IL2CPP ships verbatim;
`System`/`System.*` is the rest of the BCL; `Mono.*` is Mono runtime support IL2CPP's base class
library bundles; `Microsoft.*` covers BCL-adjacent Microsoft assemblies (`Microsoft.CSharp`,
dependency-injection/logging packages some games reference) that are never a game's own code;
`Unity.*` is Unity's package-manager naming convention for engine/runtime packages
(`Unity.TextMeshPro`, `Unity.Burst`, `Unity.Mathematics`, …) — framework in the same sense as
`UnityEngine.*`, just spelled differently; `UnityEngine`/`UnityEngine.*` is the engine runtime and
its per-module assemblies.

**Measured on Ethyrial** (v39, 162 images, 20,999 types total):

| Preset | Images | Types |
|---|---:|---:|
| `all` | 162 | 20,999 |
| `game` | 57 | 8,334 |
| `minimal` | 56 | 7,277 |

I-8's stated acceptance criterion was "`minimal` on a real game yields < 5k types". **That does
not hold on Ethyrial: `minimal` yields 7,277.** The framework-image classification above is not
bent to hit the target — the shortfall is real and its cause is visible in the per-image table
(doc 12/this report): Ethyrial bundles a large amount of third-party, non-Unity, non-BCL
middleware directly as top-level images rather than folding it into `Game.dll` — `Sentry.dll` and
nine `Sentry.System.*`/`Sentry.Microsoft.*` shims (Sentry's own vendored BCL polyfills, ~1,100
types together), `MagicaClothV2.dll` (361), `Newtonsoft.Json.dll` (308), `UniTask.dll` (291),
`UnityGLTFScripts.dll`/`GLTFSerialization.dll`/`UnityGLTF.*` (~440), `OSA.*` (three images, ~465),
`ZLinq.dll` (225), `DOTween.dll`/`DOTweenPro.dll` (215). None of these are `System.*`, `Mono.*`,
`Unity.*` or `UnityEngine.*` by name, so none match the framework glob, and none of them are code
this particular game's author wrote — they are exactly the kind of dependency a `minimal` preset
exists to let you exclude by hand with `--images`, but the automatic rule can't distinguish "a
third-party library the game vendors" from "a game-specific asmdef" by name alone. Revisit if this
turns out to generalise beyond one game — see doc 13 Q4's follow-up note.

**Decision (doc 13 Q4, recorded by the tech lead, 2026-09-24): keep the definition as measured.**
The "< 5k types" acceptance target was written assuming an `Assembly-CSharp`-only game; Ethyrial's
extra ~2,300 types are genuinely non-framework, vendored third-party middleware, not a
classification bug. S-1 measured ~127 ms ZLS p95 at the 8k-type `game` preset, comfortably under
budget, so there is no performance case for a curated middleware glob list — only a maintenance
cost with no payoff. I-8's acceptance (§8) is revised to: **`minimal` selects no framework image
and strictly fewer types than `game`** (Ethyrial: 7,277 vs 8,334), not a fixed absolute number.

### 6.3 By-value fields override `depth` — layout closure

**Non-negotiable #1** (generated project must compile clean, zero edits) and **R2** ("wrong is
worse than missing", [doc 13](13-risks-and-open-questions.md#r2--silently-wrong-field-offsets))
both bind here, and neither the `none`/`signatures`/`transitive` table above nor §6.1's presets are
enough on their own to satisfy them: a field whose type is a `struct` or `enum` is embedded **by
value** inside its declaring type's own memory — it is not a reference or a pointer, so the
declaring type's layout is not just incomplete without the field type's layout, it is *impossible*
to compute. Two concrete failures follow if this is left to depth/preset filtering alone:

- **`depth = "signatures"`:** the one-hop rule above only scans a `Full` type's direct references.
  A `LayoutOnly` type's *own* by-value struct fields are never scanned, so a chain
  `Game.A` (Full) → field `B b` (struct, pulled in as `LayoutOnly`) → field `C c` (struct) leaves
  `C` at `None`, and `B` — despite being `LayoutOnly` — can't actually be laid out.
- **`depth = "none"`:** a `Full` type with a by-value struct field from an excluded image leaves
  that struct at `None` by design (that's what `none` means for referenced types) — but this time
  the type doing the referencing is `Full`, and it can't be emitted correctly either.

**The rule, applied after the depth-based pass above, at every depth including `none`, and
overriding `none`'s "leave referenced types at `None`" behaviour specifically for this case:**
starting from every type whose `Emit` is already `Full` or `LayoutOnly`, walk its **instance**
fields whose type is by-value —

- a `TypeRef.Definition` whose target's `Kind` is `Struct` or `Enum`, or
- a `TypeRef.GenericInstance` whose *open* type is a `Struct` (the open definition is marked; the
  type **arguments are not walked further** — a generic instance's layout is approximate regardless,
  doc 06 §1.1, so there is nothing exact left to propagate through them) —

and mark each such target **at least `LayoutOnly`** (never downgrade an existing `Full`), repeating
transitively over the newly-marked types' own instance fields until a fixed point. `Pointer`,
`ByRef`, `SzArray`/`MdArray` and any reference-typed (`Class`/`Interface`/`Delegate`) field type
break the chain — they hold an address, not the bytes, so they need no layout and must not pull
their target in. Static, thread-static and literal fields also break it: they're accessed through
storage, never embedded in the containing instance.

This can only ever *add* `LayoutOnly` marks a depth/preset choice would otherwise have withheld —
it never removes one a user asked for, and it never promotes anything to `Full` (a by-value
struct's own methods are still governed by the ordinary depth rules). It is implemented as
`FilterPass.ApplyByValueLayoutClosure` (`Model/Select/FilterPass.cs`).

Whatever is excluded, **the IR still contains it** — filtering marks symbols with
`Emit = false` rather than deleting them, so `symbols.json` stays complete for researchers and
the drift report can diff the whole app regardless of filter changes.

## 7. Stable ids

Needed for: the drift report, `symbols.json` diffs, and user-maintained "pin this method" files.

```
ImageId  = sha256("I|" + image.Name)[0..8]
TypeId   = sha256("T|" + image.Name + "|" + type.FullName)[0..8]
MethodId = sha256("M|" + TypeId + "|" + method.Name + "|" + genericArity
                       + "|" + typeName(returnType)
                       + "|" + string.Join(",", parameters.Select(p => typeName(p.Type))))[0..8]
FieldId  = sha256("F|" + TypeId + "|" + field.Name)[0..8]
```

As implemented (`Model/Build/StableIdInputs.cs`, `StableIdAssigner.cs`,
`CanonicalTypeRefName.cs`; these are the contract, and changing any of them changes ids):

- The hash input is UTF-8; the id is the first 8 bytes of the SHA-256 as lowercase hex.
- `TypeId` inside a method/field input is the declaring type's final id string. A type with no
  owning image uses `<unowned>` as its image name.
- `genericArity` is the method's own generic parameter count, in decimal (`0` for a non-generic
  method). Without it, `void Foo()` and `void Foo<T>()` hash the same string. Ethyrial has six such
  pairs.
- `typeName(t)` is `CanonicalTypeRefName.Format`:
  - Definition: the type's `FullName` (`Game.Outer+Inner`, ``System.Collections.Generic.List`1``).
  - Primitive: the BCL full name (`System.Int32`, `System.Void`, `System.IntPtr`).
  - `T[]`: `typeName(T) + "[]"`. Rank-n array: `typeName(T) + "[" + (n−1 commas) + "]"`.
  - Pointer: `typeName(T) + "*"`. ByRef: `typeName(T) + "&"`, so `ref`, `out` and `in` all render
    the same, as C# cannot overload on them.
  - Generic instance: `FullName(open) + "<" + args joined by "," + ">"`, with no spaces
    (``System.Collections.Generic.List`1<System.Int32>``). The open type's **full** name, so
    ``M(A.List`1<int>)`` and ``M(B.List`1<int>)`` differ.
  - Generic parameter: positional, never by name: `!n` for a type parameter and `!!n` for a
    method parameter.
  - Opaque: its `OriginalName`.
- **Duplicate inputs among distinct symbols.** The formulas are unique for anything a C# compiler
  emits, but IL is not. Obfuscators emit two fields with one name, and two methods can differ only
  in a `modreq`/`modopt` that IL2CPP's metadata does not keep. Within each kind (images, types,
  fields, methods), in metadata order, the first symbol with a given input keeps it. The k-th
  (k ≥ 2) gets `"|#" + k` appended, and k is bumped again if that string is already some other
  symbol's input. Such ids are only as stable as declaration order, so this raises `IL2203`
  (Warning). Ethyrial has none.

Deliberately **derived from names and signatures, not from indices, tokens or RVAs** — those all
change between game builds, which is exactly when we need the ids to be stable. A method that
keeps its signature keeps its id across updates even if its token and address move; that is what
makes "moved" distinguishable from "removed + added" in the drift report. The `|#k` suffix is the
one exception, and it only applies where names and signatures cannot tell symbols apart.

Collision probability at 8 bytes over 200k symbols is ~10⁻⁹. Detect collisions anyway: ids are
assigned in two batches (images + types, then fields + methods). Within a batch, every input
whose first 8 bytes collide with another input's is extended to 12 bytes, and `IL2201` (Info) is
reported once per colliding group. Ethyrial has none.

## 8. Work breakdown

| Task | Size | Depends on | Acceptance |
|---|---|---|---|
| I-1 IR record types + `symbols.json` writer/reader | M | — | Round-trips losslessly; schema versioned |
| I-2 Indices + type-reference resolution | M | doc 05 | Resolves every `Il2CppType` in a fixture with no `Opaque` fallbacks |
| I-3 Field offset adjustment + guards | M | I-2, **S-2** | Offsets match a known-good dump for 500 sampled fields (met on Ethyrial, M3: 508 sampled fields in `tests/Il2Zig.Tests.Unit/RealGame/ethyrial-field-layout.tsv`, and all 90,220 fields in a one-off full comparison, agree with Il2CppInspectorRedux) |
| I-4 Method kind classification | S | I-2 | Getters/setters/ctors/operators classified correctly on a fixture |
| I-5 `RequiresRealMethodInfo` | S | I-4 | Generic methods and methods on generic types are flagged in a fixture; shared-RVA non-generic methods are not |
| I-6 Naming: sanitisation + escaping | M | — | Nasty-name corpus (100 hand-picked obfuscated names) round-trips through `zig fmt` |
| I-7 Naming: overloads + collisions | M | I-6 | Deterministic across two runs; drift test shows no spurious renames |
| I-8 Filtering + presets + `depth` | M | I-2 | `minimal` selects no framework image and strictly fewer types than `game`; Ethyrial: 7,277 vs 8,334 (revised M3, §6.1's decision — the original "< 5k types" target assumed an `Assembly-CSharp`-only game) |
| I-9 Stable ids | S | I-6 | Ids identical across two builds of the sample game where signatures are unchanged |
| I-10 Model differ (for drift reports) | M | I-9 | Added/removed/moved/changed classified correctly on a crafted pair |
