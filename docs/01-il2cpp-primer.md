# 01 — IL2CPP Primer

Everything in this document is background. If you already know how `global-metadata.dat` relates
to `GameAssembly.dll`, skip to [doc 03](03-architecture.md).

---

## 1. What IL2CPP does

Unity's IL2CPP pipeline is:

```
C# source  →  Roslyn  →  .NET IL assemblies  →  il2cpp.exe  →  C++ source  →  native toolchain  →  binary
                                                     ↓
                                            global-metadata.dat
```

A normal .NET assembly carries its metadata (type names, field layouts, method signatures) inside
the PE file, and the CLR reads it at runtime. IL2CPP can't do that — the IL is gone. So `il2cpp.exe`
**splits** the program in two:

- **The binary** holds the compiled method bodies plus two "registration" structures that act as
  the bridge.
- **`global-metadata.dat`** holds everything the runtime would otherwise have read from the
  assemblies: names, type definitions, field definitions, method definitions, string literals,
  attribute data, tokens.

Neither half is useful alone. Our tool's whole job is to **re-join them** and hand you the result
as typed source code.

### Why this is good news for us

Because the runtime itself needs to do exactly what we want to do (find a type by name, know a
field's offset, find a method's code address), all of that information is present, complete, and
uncompressed. We are not guessing — we are reading the same tables `libil2cpp` reads.

---

## 2. The metadata file

### 2.1 Header

```
offset 0x00:  u32 sanity   = 0xFAB11BAF
offset 0x04:  i32 version  = 16 | 19 | 20 | 21 | 22 | 23 | 24 | 27 | 29 | 31 | 35 | 38 | 39 | 100+
offset 0x08:  <a long run of (offset:i32, size:i32) pairs — one per table>
```

The header is a flat array of `(offset, count-or-size)` pairs, one per table. **Its length and
field order change between versions** — this is the single biggest source of version sensitivity,
and the reason for [ADR-0002](adr/0002-declarative-version-schema.md).

The `version` field carries only the *major* number. Minor versions (24.1, 24.2, 24.3, 24.4, 24.5,
27.1, 27.2, 29.1, 106.1) are **not stored anywhere** — they must be inferred from structure sizes
and sanity checks. See [doc 04 §5](04-metadata-reader.md#5-minor-version-inference).

### 2.2 The tables that matter

| Table | Element | What we use it for |
|---|---|---|
| `stringLiteral` + `stringLiteralData` | `(length, dataIndex)` pairs → UTF-8 bytes | C# string literals; useful for identifying code |
| `string` | NUL-terminated UTF-8 blob | **Every identifier** — type names, namespaces, method names, param names |
| `typeDefinitions` | `Il2CppTypeDefinition` | The type graph: name, namespace, parent, interfaces, field/method ranges, flags |
| `methods` | `Il2CppMethodDefinition` | Name, declaring type, return type, param range, token, flags |
| `parameters` | `Il2CppParameterDefinition` | Parameter names and types |
| `fields` | `Il2CppFieldDefinition` | Field name, type, token |
| `fieldDefaultValues` | `Il2CppFieldDefaultValue` | Enum member values, `const` values |
| `images` | `Il2CppImageDefinition` | One per assembly: name, type range, token, **`customAttributeStart`** |
| `assemblies` | `Il2CppAssemblyDefinition` | Assembly name/version/culture |
| `genericContainers` / `genericParameters` | | Generic type/method parameters and constraints |
| `interfaceOffsets`, `vtableMethods` | | Interface dispatch; needed for virtual method resolution |
| `nestedTypes` | `i32` index list | Nested type relationships |
| `attributeData` / `attributeDataRange` (v29+) | blob | Custom attributes; pre-v29 used `attributesInfo` + `attributeTypes` |
| `metadataUsageLists` / `metadataUsagePairs` (v19–24.5 **only**) | | Maps binary data slots → metadata items. **Removed in v27+.** See §5.3 |

Everything is **index-based**: a `typeDefinition` names its fields as `fieldStart` +
`field_count` into the global `fields` table. There are no pointers in the metadata file.

### 2.3 Version drift, concretely

A representative sample of how the structs move (sourced from Il2CppDumper's `[Version]`
attributes, which we cross-check against Unity's own headers):

```
Il2CppTypeDefinition
  customAttributeIndex                     ≤ 24
  byrefTypeIndex                           ≤ 24.5
  rgctxStartIndex, rgctxCount              ≤ 24.1
  delegateWrapperFromManagedToNativeIndex  ≤ 22
  ccwFunctionIndex, guidIndex              21 … 22
  token                                    ≥ 19

Il2CppMethodDefinition
  methodIndex, invokerIndex, rgctx*        ≤ 24.1      ← method code lookup changed here
  customAttributeIndex                     ≤ 24
  returnParameterToken                     ≥ 31

Il2CppGlobalMetadataHeader
  rgctxEntries*                            ≤ 24.1
  metadataUsageLists/Pairs                 19 … 24.5   ← the big v27 break
  attributesInfo/attributeTypes            21 … 27.2
  attributeData/attributeDataRange         ≥ 29        ← attributes fully re-encoded
  windowsRuntimeStrings                    ≥ 27
```

The full table lives in [appendix/metadata-version-matrix.md](appendix/metadata-version-matrix.md).

---

## 3. The binary side

### 3.1 The two registration structs

Somewhere in the binary's data section sit two structures. `il2cpp_init` passes their addresses to
`il2cpp::vm::MetadataCache::Register`.

**`Il2CppCodeRegistration`** — where the *code* is:

```c
struct Il2CppCodeRegistration {
    // ≤ 24.1 only: one flat array of every method pointer in the app
    uint32_t              methodPointersCount;           // ≤24.1
    const Il2CppMethodPointer* methodPointers;           // ≤24.1

    uint32_t              reversePInvokeWrapperCount;    // ≥22
    const Il2CppMethodPointer* reversePInvokeWrappers;   // ≥22

    uint32_t              genericMethodPointersCount;
    const Il2CppMethodPointer* genericMethodPointers;
    const Il2CppMethodPointer* genericAdjustorThunks;    // 24.5, and ≥27.1

    uint32_t              invokerPointersCount;
    const InvokerMethod*  invokerPointers;

    uint32_t              unresolvedVirtualCallCount;    // ≥22
    Il2CppMethodPointer*  unresolvedVirtualCallPointers; // ≥22
    Il2CppMethodPointer*  unresolvedInstanceCallPointers;// ≥29.1
    Il2CppMethodPointer*  unresolvedStaticCallPointers;  // ≥29.1

    uint32_t              interopDataCount;              // ≥23
    Il2CppInteropData*    interopData;                   // ≥23

    uint32_t              windowsRuntimeFactoryCount;    // ≥24.3
    ...
    uint32_t              codeGenModulesCount;           // ≥24.2
    const Il2CppCodeGenModule** codeGenModules;          // ≥24.2   ← the modern path
};
```

**`Il2CppMetadataRegistration`** — where the *shapes* are:

```c
struct Il2CppMetadataRegistration {
    int32_t  genericClassesCount;        Il2CppGenericClass* const* genericClasses;
    int32_t  genericInstsCount;          const Il2CppGenericInst* const* genericInsts;
    int32_t  genericMethodTableCount;    const Il2CppGenericMethodFunctionsDefinitions* genericMethodTable;
    int32_t  typesCount;                 const Il2CppType* const* types;
    int32_t  methodSpecsCount;           const Il2CppMethodSpec* methodSpecs;
    int32_t  fieldOffsetsCount;          const int32_t** fieldOffsets;     // ← see §3.3
    int32_t  typeDefinitionsSizesCount;  const Il2CppTypeDefinitionSizes** typeDefinitionsSizes;
    size_t   metadataUsagesCount;        void** const* metadataUsages;     // ≥19, dead in ≥27
};
```

### 3.2 Finding a method's code — the v24.2 watershed

This is *the* thing to get right.

**Metadata ≤ 24.1:** `Il2CppMethodDefinition.methodIndex` indexes directly into
`CodeRegistration.methodPointers`. Simple.

**Metadata ≥ 24.2:** `methodPointers` is gone. Instead, `codeGenModules` is an array of
per-assembly modules:

```c
struct Il2CppCodeGenModule {
    const char* moduleName;                      // e.g. "Assembly-CSharp.dll"
    const uint32_t methodPointerCount;
    const Il2CppMethodPointer* methodPointers;
    uint32_t     adjustorThunkCount;             // 24.5, ≥27.1
    const Il2CppTokenAdjustorThunkPair* adjustorThunks;
    const int32_t* invokerIndices;
    ...
    Il2CppMethodPointer moduleInitializer;       // ≥27
    TypeDefinitionIndex* staticConstructorTypeIndices;      // ≥27
    const Il2CppMetadataRegistration* metadataRegistration; // ≥27
    const Il2CppCodeRegistration*     codeRegistration;     // ≥27
};
```

and the lookup becomes:

```
module = codeGenModules[ index of the assembly this method belongs to ]
ptr    = module.methodPointers[ (method.token & 0x00FFFFFF) - 1 ]
```

i.e. **keyed by metadata token, not by a global method index.** Modules are matched to images by
`moduleName` ↔ `Il2CppImageDefinition.nameIndex`.

> Note the self-referencing `metadataRegistration`/`codeRegistration` fields added in v27 — a
> `Il2CppCodeGenModule` points back at both registration structs. This is a useful second signal
> when validating a candidate `CodeRegistration` during discovery (doc 05).

### 3.3 Field offsets

`MetadataRegistration.fieldOffsets` is *either*

- an array of pointers, each pointing at a per-type `int32_t[]` of offsets (modern; the
  overwhelmingly common case on x64), **or**
- a flat `int32_t[]` indexed by a per-type start index (older builds).

You must **detect which at runtime** by probing whether the first entries look like valid pointers
into a data section. Il2CppDumper calls this `fieldOffsetsArePointers`. Getting it backwards
produces offsets that are plausible-looking garbage — which is the worst failure mode. See
[doc 05 §6](05-binary-analysis.md#6-field-offset-mode-detection).

**Crucially, field offsets include the object header.** On x64 that header is always 16 bytes:

```
offset 0x00  Il2CppClass*  klass       ┐ Il2CppObject header — 16 bytes, always
offset 0x08  void*         monitor     ┘
offset 0x10  <first field>
```

So a field the metadata reports at offset `0x10` is the *first* field, at `Fields` offset `0`.
Value types are stored in the table with the **same boxed convention**, which is why
Il2CppInspector emits both `Foo` (unboxed) and `Foo__Boxed` (header + fields). We do the same —
see [doc 07 §4](07-zig-emitter.md#4-types).

### 3.4 The calling convention

Every IL2CPP-compiled method is a plain C function with the platform's default C ABI:

| C# | Native signature |
|---|---|
| `void Foo.Bar(int x)` (instance) | `void Bar(Foo* __this, int32_t x, const MethodInfo* method)` |
| `static int Foo.Baz()` | `int32_t Baz(const MethodInfo* method)` |
| `void Vec3.Normalize()` (value type) | `void Normalize(Vector3* __this, const MethodInfo* method)` — `__this` points at the **unboxed** value |
| adjustor thunk for the above | `void thunk(Il2CppObject* boxed, const MethodInfo* method)` — unwraps and forwards |

Three rules that will bite you:

1. **The trailing `MethodInfo*` is always there.** Forget it and the callee reads garbage out of
   whichever register the Win64 ABI assigned that slot.
2. **You may pass `null` for `MethodInfo*` only for non-generic methods on non-generic types.**
   Shared generic code dereferences it to reach its RGCTX. Passing null there is an immediate
   crash. The generated bindings make this explicit — see [doc 07 §5.4](07-zig-emitter.md#54-when-methodinfo-must-be-real).
3. **Struct returns and by-value struct params follow the platform C ABI**, including hidden
   `sret` pointers for large returns. Zig's `callconv(.c)` + `extern struct` reproduces this
   correctly — which is precisely why we must never use a plain (non-`extern`) Zig struct for a
   game type.

---

## 4. The runtime API

`GameAssembly.dll` **exports** the `il2cpp_*` C API — roughly 250 functions
(`il2cpp_init`, `il2cpp_domain_get`, `il2cpp_thread_attach`, `il2cpp_class_from_name`,
`il2cpp_object_new`, `il2cpp_string_new`, `il2cpp_array_new`, `il2cpp_resolve_icall`,
`il2cpp_field_get_offset`, …). These are real, named exports — `GetProcAddress` finds them.

This matters for three reasons:

- It is the version-proof way to do anything dynamic (resolve a class, get a real `MethodInfo*`,
  create a string). Exports are far more stable across Unity versions than metadata layouts.
- It gives us a **fallback**: anything we can't compute statically, we can look up at runtime.
- The canonical list lives in Unity's own `il2cpp-api-functions.h` as a list of `DO_API(...)`
  macros, which makes it mechanically extractable (see [doc 04 §7](04-metadata-reader.md#7-api-surface-extraction)).

**Design consequence:** our generated bindings resolve *types* via the API
(`il2cpp_class_from_name`, cached) and *methods* via static RVAs. Best of both worlds: method
calls are a single indirect jump with no lookup cost; class pointers are correct on every version
with no metadata-usage-table archaeology.

---

## 5. Version landmarks you must internalise

### 5.1 v24.2 — `codeGenModules`
Method code lookup moved from a global array to per-assembly, token-keyed arrays. (§3.2)

### 5.2 v27 — the "modern" era
- `Il2CppGenericClass` stores a `type` pointer instead of a `typeDefinitionIndex`.
- `Il2CppCodeGenModule` gains back-pointers to both registration structs.
- Windows Runtime strings table added.
- The `Il2CppType` bitfield packing changes at **27.2** specifically (the `bits` layout moves).

### 5.3 v27 — metadata usages die
`metadataUsageLists` / `metadataUsagePairs` exist only in **19 … 24.5**.

Il2CppInspector's C++ output uses these tables to emit `Foo__TypeInfo` — a pointer *to the data
slot in the binary* that the runtime fills with the `Il2CppClass*`. That trick **does not work on
v27+**. Any design that depends on it is a dead end for modern games.

→ We resolve classes through the runtime API instead. This is a deliberate divergence from
Il2CppInspector and it is why our approach keeps working on Unity 6.

### 5.4 v29 — attributes re-encoded
`attributesInfo` + `attributeTypes` (an index-based scheme) is replaced by `attributeData` +
`attributeDataRange` (a blob-based scheme, decoded per-token). If we want attribute data — and we
do, for `[Obsolete]`, `[SerializeField]`, and enum-ish hints in doc comments — we need both
decoders. This is an M5 feature, not M1.

### 5.5 v29.1 — unresolved call pointers split
`unresolvedVirtualCallPointers` splits into virtual / instance / static. Relevant only to
`CodeRegistration` layout and therefore to discovery heuristics.

### 5.6 v31 — `returnParameterToken`
`Il2CppMethodDefinition` grows a field. Small change, but it shifts every subsequent field, so a
v31 file parsed as v29 yields total garbage. Good canary for our sanity checks.

### 5.7 v35 / v38 / v39 and the 10x series — Unity 6
Unity 6000.x moved fast and the numbering became non-contiguous (35, 38, 39, then 104, 105, 106,
106.1, 107, 108, 110). Treat "version number" as an **opaque key into a schema table**, never as
something to compare with `<` / `>` except where the schema says a feature range applies.

> ⚠️ **Implementation rule.** Do not write `if (version >= 27)` in parsing code. Write
> `if (schema.has(.code_gen_modules))`. Feature predicates come from the schema, not from
> arithmetic on the version number. The 10x series will break every naive comparison you write.

---

## 6. Where the authoritative truth lives

When you need to know a struct's exact layout for version *N*, in order of preference:

1. **Unity's own `libil2cpp` headers**, shipped with the editor:
   `<Unity>/Editor/Data/il2cpp/libil2cpp/`
   - `vm/GlobalMetadataFileInternals.h` — every metadata-file struct
   - `il2cpp-class-internals.h` — `Il2CppCodeRegistration`, `Il2CppMetadataRegistration`, `Il2CppCodeGenModule`
   - `il2cpp-blob.h` — `Il2CppTypeEnum`
   - `il2cpp-api-functions.h` — the exported API list
   - `il2cpp-metadata.h` — index typedefs and `kInvalidIndex` sentinels

   Install the matching editor version via Unity Hub (with the IL2CPP build module) and read the
   header. This is ground truth, straight from the vendor, and
   [`il2zig schema import`](04-metadata-reader.md#8-il2zig-schema-import) reads it mechanically.
   This is *the* mechanism that keeps the project current.

2. **[Il2CppDumper](https://github.com/Perfare/Il2CppDumper)** — `Il2Cpp/MetadataClass.cs` and
   `Il2Cpp/Il2CppClass.cs` carry `[Version(Min=, Max=)]` attributes for everything up to Unity
   2022.2. The most directly portable reference.

3. **[Il2CppInspectorRedux](https://github.com/LukeFZ/Il2CppInspectorRedux)** — the most current
   version knowledge (metadata 29 → 110). Where to look for anything Unity 6.

4. **A real binary.** Sanity checks against actual data beat any document. Cross-check whatever
   you derived from 1–3 against a fixture before committing a schema.
