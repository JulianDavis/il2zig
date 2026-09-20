# 02 — Prior Art

## 1. The landscape

| Project | Language | Status | What it's for | How we use it |
|---|---|---|---|---|
| [Il2CppInspector](https://github.com/djkaty/Il2CppInspector) (djkaty) | C# | Stalled (~Unity 2021.1 / v27) | Everything: C# stubs, DummyDll, IDA/Ghidra scripts, **C++ DLL-injection projects** | **The feature we're reimplementing.** Its generated output is the UX benchmark. |
| [Il2CppInspectorRedux](https://github.com/LukeFZ/Il2CppInspectorRedux) | C# | Active — metadata 29 … 110 | Fork of the above with modern version support, better obfuscation heuristics, Binary Ninja output | **The best reference for new-version facts.** When Unity ships v112, check here first. |
| [Il2CppDumper](https://github.com/Perfare/Il2CppDumper) | C# | Maintained, Unity 5.3 → 2022.2 | DummyDll, `script.json`, `il2cpp.h`, IDA/Ghidra/BinaryNinja scripts | **The most directly portable code.** Its version-attributed struct definitions, registration-search heuristics, and container loaders are battle-tested against thousands of games. Start here for stages 2–3. |
| [Cpp2IL](https://github.com/SamboyCoding/Cpp2IL) / LibCpp2IL | C# | Active | Reconstructs actual IL, not just stubs; `LibCpp2IL` is a reusable metadata/binary library | Second opinion when two sources disagree on a layout. Good design reference for the library/CLI split. |
| [BepInEx](https://github.com/BepInEx/BepInEx) + Il2CppInterop | C# | Active | Managed-plugin loading into IL2CPP games | Different problem (managed mods, not native DLLs). Worth linking from the generated README so users can tell the approaches apart. |
| [MelonLoader](https://github.com/LavaGang/MelonLoader) | C# | Active | Same space as BepInEx | Same. |
| [MinHook](https://github.com/TsudaKageyu/minhook) | C | Stable | x86/x64 trampoline hooking | Vendored into the generated project. See [ADR-0006](adr/0006-hooking-library.md). |

## 2. Where to look things up

A practical index for when you're stuck on a specific problem.

| Problem | Go read |
|---|---|
| "What fields does `Il2CppTypeDefinition` have in v24.3?" | Il2CppDumper `Il2CppDumper/Il2Cpp/MetadataClass.cs` — `[Version(Min=,Max=)]` attributes |
| "What about v39 / v106?" | Il2CppInspectorRedux, then verify against a Unity install ([doc 01 §6](01-il2cpp-primer.md#6-where-the-authoritative-truth-lives)) |
| "How do I find `CodeRegistration` in a stripped binary?" | Il2CppDumper `Il2Cpp/Il2Cpp.cs` — `Search` / `PlusSearch` / `SymbolSearch` |
| "How do I read a packed `libil2cpp.so`?" | Il2CppDumper `Il2Cpp/Elf.cs` — especially the relocation handling |
| "What should the generated C++ have looked like?" | Il2CppInspector's `appdata/` output, and [katyscode's tutorial](https://katyscode.wordpress.com/2020/11/27/il2cppinspector-tutorial-how-to-create-use-and-debug-il2cpp-dll-injection-projects/) |
| "Which Unity version maps to which metadata version?" | [appendix/metadata-version-matrix.md](appendix/metadata-version-matrix.md), sourced from Redux's table |
| "Is this obfuscated or am I holding it wrong?" | [katyscode on obfuscated metadata](https://katyscode.wordpress.com/2021/02/23/il2cpp-finding-obfuscated-global-metadata/) |

The single highest-value reference is **Unity's own `libil2cpp` headers**, which ship with every
editor install that has the IL2CPP build module:

```
<Unity>/Editor/Data/il2cpp/libil2cpp/
  vm/GlobalMetadataFileInternals.h   ← every metadata-file struct, exactly
  il2cpp-class-internals.h           ← Il2CppCodeRegistration, Il2CppMetadataRegistration, Il2CppCodeGenModule
  il2cpp-blob.h                      ← Il2CppTypeEnum
  il2cpp-metadata.h                  ← index typedefs, kInvalidIndex
  il2cpp-api-functions.h             ← the exported API list, as DO_API(...) macros
```

This is vendor ground truth, and `il2zig schema import` reads it mechanically
([doc 04 §8](04-metadata-reader.md#8-il2zig-schema-import)). Install the editor version you need
through Unity Hub and point the importer at it. **This is the mechanism that keeps us current** —
everything else in this project is downstream of being able to onboard a new metadata version in
an afternoon.

## 3. Why build this at all

A fair question, given Il2CppInspectorRedux exists and is actively maintained.

| Gap | Redux | Us |
|---|---|---|
| Output language | C++ only | **Zig** |
| Project files | `.vcxproj` + `.sln`, VS-2019+ | **`build.zig` + a plain source tree** |
| Class resolution on v27+ | Inherits the metadata-usage design; `__TypeInfo` slots don't exist post-27 | Runtime-API resolution, version-independent |
| Update workflow | Regenerate, diff by hand | **Drift report** ([doc 10](10-cli-and-config.md#7-regeneration)) |
| Version onboarding | Hand-written C# per version | **Schema file, auto-derivable from a Unity install** ([ADR-0002](adr/0002-declarative-version-schema.md)) |
| Scope | Everything (decompilers, disassembler scripts, C# stubs, plugins) | Just the injection project, done really well |

The honest summary: **Redux is the better general-purpose IL2CPP tool and will remain so. We are
not competing with it.** We are building the one workflow it treats as a side feature, in a
different language, with a much narrower and sharper scope. The right advice to users is "use
Redux or Il2CppDumper for analysis, use us for building the DLL" — and our generated `README.md`
should say exactly that.

## 4. What Il2CppInspector's output looked like

Worth internalising, because it is the thing we are replacing. Its C++ DLL-injection project is:

```
Il2CppDLL.sln
Il2CppDLL.vcxproj
  appdata/                       ← regenerated each time
    il2cpp-types.h               struct per C# type, with a `fields` sub-struct and __Boxed variants
    il2cpp-types-ptr.h           Foo__TypeInfo pointers (via metadata-usage slots — dead post-v27)
    il2cpp-functions.h           DO_APP_FUNC(...) for every method
    il2cpp-api-functions.h       the il2cpp_* runtime API
    il2cpp-api-functions-ptr.h
  framework/                     ← regenerated each time
    dllmain.cpp                  DLL injection stub; spawns a thread, calls Run()
    il2cpp-init.cpp/.h           init_il2cpp(): resolves every DO_APP_FUNC against the module base
    helpers.cpp/.h               il2cppi_new_string(), il2cppi_log_write(), ...
    pch-il2cpp.cpp/.h
  user/                          ← NEVER overwritten
    main.cpp/.h                  stub Run()
```

Usage looked like:

```cpp
Vector3__ctor(myVector3, 1.0f, 2.0f, 3.0f, NULL);
il2cppi_log_write(to_string(myVector3->fields.y));
```

Three things we keep: the `appdata` / `framework` / `user` ownership split, the `fields` sub-struct
convention, and the "method is a plain function with `this` first and `MethodInfo*` last" mapping.

Three things we change:
1. **No init pass.** `DO_APP_FUNC` requires resolving ~150k pointers at startup. We compute
   `base + rva` at the call site instead ([doc 07 §5.2](07-zig-emitter.md#52-no-init-pass)).
2. **No metadata-usage `__TypeInfo` slots.** Those tables were removed in metadata v27; we resolve
   classes through the runtime API ([doc 01 §5.3](01-il2cpp-primer.md#53-v27--metadata-usages-die)).
3. **No project files.** [ADR-0003](adr/0003-no-msbuild-project-files.md).
