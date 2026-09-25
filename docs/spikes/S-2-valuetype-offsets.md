# S-2 — Does a value type's raw field offset include the 16-byte object header?

**Status:** resolved   **Date:** 2026-09-24   **Game:** Ethyrial: Echoes of Yore (v39)

## Question

Doc 06 §4 assumes value-type instance field offsets, as reported by the binary's
`Il2CppMetadataRegistration.fieldOffsets`, use the same "boxed" convention as reference types: the
raw offset already accounts for the 16-byte `Il2CppObject{ klass, monitor }` header, so the
unboxed/`Fields`-struct-relative offset is `raw - 16`. Two sub-questions:

1. Is every value-type instance field's raw offset `>= 16`, i.e. does the metadata never report a
   value type's own fields as starting at byte 0?
2. Does `Il2CppTypeDefinitionSizes.instance_size` for a value type also include that 16-byte header
   (the *boxed* size), or is it the bare unboxed size?

Doc 06 §4 says yes to both, citing Il2CppInspector's `T`/`T__Boxed` convention as prior art but
flagging it as unconfirmed. This decides one subtraction that affects every struct in every game.

## Method

Read directly, with no synthesized data: `ResolvedImage.GetFieldOffset`/`GetTypeSize` (raw,
unadjusted values — neither method subtracts anything) and `Il2CppTypeDecoder.Decode` (for a
field's `TypeIndex` → its `Il2CppType`, giving the field's `Kind`, the `ValueType` bit used to
classify a `TypeDefinition` as struct/enum via its own `byvalTypeIndex`, and `Attrs` for
static/literal filtering) over Ethyrial's real `GameAssembly.dll` + `global-metadata.dat`, both on
`m3` as merged (`ResolvedImage`, `MetadataFile`, `Il2CppTypeDecoder` — no code written for this
spike). The throwaway measurement program lived at
`%TEMP%\...\scratchpad\s2\Program.cs` (not committed; this file is the permanent record per doc 13
§3's spike-log convention).

1. For every `TypeDefinition` whose `byvalTypeIndex` decodes with `ValueType == true` and has
   ≥ 1 non-static/non-literal field: the minimum instance-field raw offset, histogrammed.
2. For the same set, where every field's size is known (primitives, and 8-byte-on-x64 reference/
   pointer/array/byref kinds — ADR-0005): `instance_size` vs. the raw offset + size of the
   last-ending field ("computed end").
3. Four well-known structs (`UnityEngine.Vector3`, `Quaternion`, `Color`, `System.Guid`), plus the
   first `KeyValuePair` and the first struct-containing-a-struct found, dumped field-by-field with
   their raw offsets.
4. Redux cross-check: `Il2CppInspector.CLI` (`C:\Users\Julian\git\Il2CppInspectorRedux\...\publish\
   Il2CppInspector.exe -i GameAssembly.dll -m global-metadata.dat --select-outputs -c types.cs
   -e none`) against the same two files, producing a 428,569-line C# dump. Redux shows a
   **standalone struct's own fields relative to the struct itself** (0-based — it has no object
   header in isolation) but **a class's fields as absolute offsets from the object's own start**
   (header included, since that is what real object memory looks like) — two different, equally
   legitimate reference points, neither of which is "the" answer to this spike's question on its
   own; what matters is whether they're consistent with raw-minus-16 for structs.
5. One class holding a struct-typed field (`Item_Data.Rarity : Rarities`), to confirm the field's
   own offset (a class-field offset, never in question) points at the *unboxed* start of the
   embedded struct, not a second, redundant header.

## Results

### 1. Minimum instance-field offset histogram

5,717 value types have ≥ 1 instance field.

| minimum offset | count | explanation |
|---:|---:|---|
| 16 | 5,343 (93.5%) | matches the boxed-header hypothesis exactly |
| 0 | 373 (6.5%) | **open generic type definitions** (see below) |
| 144 | 1 | `System.Collections.Concurrent.PaddedHeadAndTail` — explicit layout, first field at `[FieldOffset(128)]` (see below) |

All 373 "offset 0" cases inspected are open generic definitions with no concrete instantiation of
their own — `Set\`1`, `ArraySegment\`1`, `Memory\`1`, `ReadOnlySpan\`1`, `Span\`1`, `ValueTuple\`1`
through `` ValueTuple`5``, `ByReference\`1`, `Enumerator`, and similar BCL ref-struct/generic types.
These have no real field layout — a generic parameter (`Il2CppTypeEnum.Var`) has no fixed size —
and the metadata reports placeholder offset 0 for such fields rather than a real number. This is
not a counter-example to the header convention; it is IL2CPP simply having nothing to report.
(Re-checked in the second pass: all 373 have a generic container **and** `instance_size` 0. Across
all 1,383 generic type definitions, reference types included, no instance field has a non-zero
offset and every static offset is 0 too.)

**The 144 outlier is `System.Collections.Concurrent.PaddedHeadAndTail`** (mscorlib, type
definition 4364, flags `0x100110` = `ExplicitLayout | Sealed | BeforeFieldInit`). Its two fields
are `Head` at raw 144 and `Tail` at raw 272, and `instance_size` is 400. In the BCL source it is
`[StructLayout(LayoutKind.Explicit, Size = 3 * PaddingHelpers.CACHE_LINE_SIZE)]` with
`[FieldOffset(1 * CACHE_LINE_SIZE)] Head` and `[FieldOffset(2 * CACHE_LINE_SIZE)] Tail`, and
`CACHE_LINE_SIZE` is 128. So: 144 = 16 + 128, 272 = 16 + 256, 400 = 16 + 384. It is the header
convention again, applied to an explicit layout that pads each field onto its own cache line.

### 2. `instance_size` vs. computed end

Restricted to value types where every field's size is statically known (primitives + 8-byte
reference-ish kinds):

| | count |
|---|---:|
| exact match | 3,286 |
| `instance_size` larger (natural alignment padding, e.g. a struct ending in a `double` after a
  4-byte field) | 510 |
| `instance_size` **smaller** than computed (a real violation, if any existed) | **0** among concrete types |
| (of the "mismatch" bucket) `instance_size == 0` — the same open-generic-definition types as
  above, both offset and size are placeholder zeros | 184 |
| skipped: a field's own size isn't statically known (nested struct, generic parameter) | 1,737 |

Excluding the open-generic placeholders (184 of the 694 "mismatches"), every remaining discrepancy
(510) has `instance_size` *larger* than the computed end, consistent with ordinary trailing/
interior alignment padding this measurement's naive "sum of field sizes" doesn't model. **Zero**
concrete value types have `instance_size` smaller than their own last field's raw end — which is
the actual failure mode that would falsify the boxed-header hypothesis (an `instance_size` that
doesn't even account for the header would come out ~16 bytes short across the board; it doesn't).

### 3. Named structs, raw offsets (unadjusted)

```
UnityEngine.Vector3 (instance_size=28): x@16  y@20  z@24
UnityEngine.Quaternion (instance_size=32): x@16  y@20  z@24  w@28
UnityEngine.Color (instance_size=32): r@16  g@20  b@24  a@28
System.Guid (instance_size=32): _a@16(I4)  _b@20(I2)  _c@22(I2)  _d..#k@24..31(U1 x8)
System.Collections.Generic.KeyValuePair`2 (open generic; instance_size=0, key/value@0)
```

Subtracting 16 from every instance-field offset above gives the textbook unboxed layout:
`Vector3{x:0,y:4,z:8}` (size 12), `Quaternion{x:0,y:4,z:8,w:12}` (size 16),
`Color{r:0,g:4,b:8,a:12}` (size 16), `Guid{_a:0(4),_b:4(2),_c:6(2),_d..k:8..15(8×1)}` (size 16) —
**exactly** the standard .NET field layout for each of these types, and exactly what Redux's own
standalone-struct dump shows for `UnityEngine.Vector3` (`x` at `0x00`, `y` at `0x04`, `z` at
`0x08`).

### 4. A class holding a struct field

`Item_Data` (class) `.Rarity : Rarities` (an enum) — raw offset **76**. Redux's dump of
`Item_Data` shows the same field at `// 0x4C` (76 decimal) — Redux prints a class's field offsets
as absolute-from-object-start (header included), which is the natural way to read a class layout
and needs no adjustment on its own; il2zig's plan (doc 06 §4) is to shift *both* class and struct
offsets down by 16 uniformly so the emitted `Fields` struct always starts at a conceptual 0 with
the header modelled separately — a representation choice, not something this number alone
confirms or denies. What it does confirm: the field is not double-boxed or otherwise anomalous —
76 is a perfectly ordinary class-field offset, 16 (header) + 60 (previous fields), and the
`Rarities` value embedded there needs no additional header of its own, matching "the unboxed view
is exactly `Fields`" from doc 06 §4's original text.

### 5. A struct containing a struct field

`<GetItemByLookUp>d__6` (a compiler-generated async state-machine struct) `.<>u__1 : TaskAwaiter` —
raw offset 64, outer `instance_size`=72, inner (`TaskAwaiter`) `instance_size`=24. `64 - 16 = 48`
unboxed, consistent with the same struct convention applied recursively — the nested struct's
*own* offset (as a field of the outer struct) follows the identical raw-minus-16 rule as every
other instance field, struct or primitive.

## Decision

**Doc 06 §4's stated convention is confirmed, with no changes needed to the formula:**

```
for a reference type (class):  fieldsStructOffset = metadataOffset - HEADER
for a value type (struct/enum): fieldsStructOffset = metadataOffset - HEADER
for a static field:             fieldsStructOffset = metadataOffset          (no adjustment)
```

Value-type instance field offsets, as reported by the binary, use the identical boxed/header-
inclusive convention as reference-type fields, and `instance_size` for a value type is the boxed
size (header + unboxed fields + padding). The one subtraction doc 06 §4 assumed is correct as
written. The first write-up was cut off before it touched the other docs; the follow-up that
finished this spike removed doc 06 §4's `[SPIKE S-2]` callout (replacing it with this result) and
marked doc 13's R9 and S-2 row resolved.

**Implementation note (now done: `Model/Layout/FieldLayoutCalculator`, I-3):** open generic type
definitions (any type with a generic container — their `instance_size` is 0) are not run through
this arithmetic at all. Their instance and static offsets are placeholder zeros, so every one comes
out `null`, and the type is `LayoutStatus.Approximate`. The size oracle returns "unknown" for a
generic parameter and for a generic instance of a struct.

## Second pass (2026-09-24): re-verification

The first pass's key numbers were re-measured independently, with a fresh program, against the
same two files:

- **Histogram:** identical — 5,717 value types with an instance field; 5,343 at 16, 373 at 0, 1 at
  144. Now committed as a regression test (`RealGameLayoutTests.S2_ValueTypeOffsetsIncludeTheHeader`).
- **Named structs and §4/§5's examples:** identical raw offsets for `Vector3`, `Quaternion`,
  `Color`, `Guid`, `Item_Data.Rarity` (76) and `<GetItemByLookUp>d__6.<>u__1` (64, outer size 72).
  They are rows of `tests/Il2Zig.Tests.Unit/RealGame/ethyrial-field-layout.tsv`.
- **`instance_size` vs. computed end, recursively.** §2's table was not reproduced line for line.
  It is superseded by the layout calculator, which sizes nested structs recursively
  (`instance_size - 16`, `Class::GetValueSize`) and enums by their underlying type instead of
  skipping them. Of the 2,385 value types with instance fields that come out `Exact`, the last
  field ends exactly at `instance_size` in 1,819 and short of it (padding) in 566. **None** ends
  past it, and across the whole game no instance field of any type trips the
  `offset + size <= instance_size` guard.
- **libil2cpp itself (6000.3.11f1).** The runtime reads these same numbers and subtracts the
  header wherever it touches an unboxed struct. `Class::GetValueSize` returns
  `instance_size - sizeof(Il2CppObject)`. `LayoutFieldsLocked` sets a value type's `stack_slot_size`
  to `instance_size - sizeof(Il2CppObject)`. `il2cpp-mono-api.cpp` addresses a field of an unboxed
  value type as `vtype + field->offset - sizeof(Il2CppObject)`. `Class.cpp`'s GC bitmap code notes
  that a "nested field offset includes padding for boxed structure". This closes most of the
  runtime-memory caveat below, though still without running a process.
- **Il2CppInspectorRedux, every field.** With Redux's reference point applied (a struct's
  instance fields `raw - 16`, a class's absolute, statics raw), all 90,220 field offsets and 20,999
  instance sizes agree with il2zig's.

## Caveats

- This spike measured **raw metadata offsets only**, never actual runtime memory (no process was
  launched, no `il2cpp_field_get_value`/pointer dereference was performed). The second pass's
  libil2cpp source reading shows the runtime applies the same convention, but that was not
  observed in a running game. `verify.zig`/`il2cpp.verifyOffsets` (doc 13 R2) are the runtime check.
- Padding behaviour itself (*why* a given struct needs exactly N bytes of trailing padding) was
  not modelled or verified against x64 natural alignment rules — only that `instance_size` is
  never smaller than the computed end, which is what this spike needed to know.
