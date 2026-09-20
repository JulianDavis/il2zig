namespace Il2Zig.Fixtures.Layout;

// Binary-side structures (doc 04 §4: "live in the same schema file... because discovery needs
// their sizes"). Unlike Layout/MetadataStructs.cs, these do NOT version with the metadata — they
// are fixed C ABI layouts that only depend on pointer size, and ADR-0005 fixes that at 8 forever
// (Windows x64 only). So instead of being re-derived from a real file, they are re-typed directly
// from Unity's own headers for the exact editor build this task's target game shipped with
// (6000.3.11f1), per the task brief's instruction to prefer those over recalling a layout from
// another version:
//   C:\Program Files\Unity\Hub\Editor\6000.3.11f1\Editor\Data\il2cpp\libil2cpp\il2cpp-class-internals.h
//   C:\Program Files\Unity\Hub\Editor\6000.3.11f1\Editor\Data\il2cpp\libil2cpp\il2cpp-runtime-metadata.h
//
// Byte offsets below are hand-computed from those C struct declarations under the standard
// Microsoft x64 struct layout rules (every field aligned to its own size; struct alignment = the
// largest member alignment, 8 for anything holding a pointer). None of these are read back by a
// verifier the way MetadataStructs.cs's are — PeWriter.cs writes every field with
// System.Buffers.Binary.BinaryPrimitives at the explicit offset documented here, and there is no
// independent binary-side "FixtureVerifier" in this task (B-1/PeImageTests reads a fixture back
// through the real PeImage parser instead, which is the independent second opinion for this half
// of the forge — see PeWriterTests.cs).

/// <summary>
/// <c>Il2CppCodeRegistration</c>, x64. Source: <c>il2cpp-class-internals.h</c>, lines ~606-625.
/// This fixture forge only populates <see cref="CodeGenModulesCountOffset"/>/
/// <see cref="CodeGenModulesOffset"/> (the two fields doc 05 §5.2's discovery scan actually reads);
/// every other field is written as zero, which is a legitimately empty value for an unused pointer
/// array — real fields like <c>genericMethodPointers</c> are only exercised by M5+ generic-instance
/// work, out of scope here.
/// </summary>
/// <remarks>
/// Field layout (offset: field, C type):
/// <list type="bullet">
/// <item>0x00: reversePInvokeWrapperCount, u32 (+4 padding to 8-align the next pointer)</item>
/// <item>0x08: reversePInvokeWrappers, ptr</item>
/// <item>0x10: genericMethodPointersCount, u32 (+4 padding)</item>
/// <item>0x18: genericMethodPointers, ptr</item>
/// <item>0x20: genericAdjustorThunks, ptr</item>
/// <item>0x28: invokerPointersCount, u32 (+4 padding)</item>
/// <item>0x30: invokerPointers, ptr</item>
/// <item>0x38: unresolvedIndirectCallCount, u32 (+4 padding)</item>
/// <item>0x40: unresolvedVirtualCallPointers, ptr</item>
/// <item>0x48: unresolvedInstanceCallPointers, ptr</item>
/// <item>0x50: unresolvedStaticCallPointers, ptr</item>
/// <item>0x58: interopDataCount, u32 (+4 padding)</item>
/// <item>0x60: interopData, ptr</item>
/// <item>0x68: windowsRuntimeFactoryCount, u32 (+4 padding)</item>
/// <item>0x70: windowsRuntimeFactoryTable, ptr</item>
/// <item>0x78: codeGenModulesCount, u32 (+4 padding)</item>
/// <item>0x80: codeGenModules, ptr</item>
/// </list>
/// Total: 0x88 = 136 bytes.
/// </remarks>
internal static class Il2CppCodeRegistrationRecord
{
    public const int CodeGenModulesCountOffset = 0x78;
    public const int CodeGenModulesOffset = 0x80;
    public const int Size = 0x88;
}

/// <summary>
/// <c>Il2CppMetadataRegistration</c>, x64. Source: <c>il2cpp-class-internals.h</c>, lines ~627-647.
/// This fixture forge populates <c>types</c>/<c>typesCount</c> (closing the seam
/// <see cref="Il2Zig.Fixtures.TypeRefEntry"/>'s remarks describe), both
/// <c>fieldOffsets</c> representations (<see cref="Il2Zig.Fixtures.FieldOffsetMode"/>), and
/// <c>typeDefinitionsSizes</c>; generic-instance fields (<c>genericClasses</c>, <c>genericInsts</c>,
/// <c>genericMethodTable</c>, <c>methodSpecs</c>, <c>metadataUsages</c>) are M5+ and written zero.
/// </summary>
/// <remarks>
/// Field layout (offset: field, C type):
/// <list type="bullet">
/// <item>0x00: genericClassesCount, i32 (+4 padding)</item>
/// <item>0x08: genericClasses, ptr</item>
/// <item>0x10: genericInstsCount, i32 (+4 padding)</item>
/// <item>0x18: genericInsts, ptr</item>
/// <item>0x20: genericMethodTableCount, i32 (+4 padding)</item>
/// <item>0x28: genericMethodTable, ptr</item>
/// <item>0x30: typesCount, i32 (+4 padding)</item>
/// <item>0x38: types, ptr — <c>const Il2CppType* const *</c>, i.e. array-of-pointers, not an inline array</item>
/// <item>0x40: methodSpecsCount, i32 (+4 padding)</item>
/// <item>0x48: methodSpecs, ptr</item>
/// <item>0x50: fieldOffsetsCount, i32 (FieldIndex typedef; +4 padding)</item>
/// <item>0x58: fieldOffsets, ptr — <c>const int32_t**</c> in Pointers mode; the same slot holds a
/// flat <c>int32_t*</c> in Values mode (doc 05 §6) — same field, different pointee shape</item>
/// <item>0x60: typeDefinitionsSizesCount, i32 (TypeDefinitionIndex typedef; +4 padding)</item>
/// <item>0x68: typeDefinitionsSizes, ptr</item>
/// <item>0x70: metadataUsagesCount, <b>size_t (8 bytes on x64, not u32)</b> — already 8-aligned, no padding before it</item>
/// <item>0x78: metadataUsages, ptr</item>
/// </list>
/// Total: 0x80 = 128 bytes.
/// </remarks>
internal static class Il2CppMetadataRegistrationRecord
{
    public const int TypesCountOffset = 0x30;
    public const int TypesOffset = 0x38;
    public const int FieldOffsetsCountOffset = 0x50;
    public const int FieldOffsetsOffset = 0x58;
    public const int TypeDefinitionsSizesCountOffset = 0x60;
    public const int TypeDefinitionsSizesOffset = 0x68;
    public const int Size = 0x80;
}

/// <summary>
/// <c>Il2CppCodeGenModule</c>, x64. Source: <c>il2cpp-class-internals.h</c>, lines ~585-604. This
/// forge populates <c>moduleName</c>, <c>methodPointerCount</c>/<c>methodPointers</c>, and (v27+,
/// always present at v39) the <c>metadataRegistration</c>/<c>codeRegistaration</c> [sic — Unity's
/// own header spells it without the second 'r'] back-pointers doc 05 §5.2 calls "a perfect
/// self-consistency check". Thunk/rgctx/debugger fields are zero (out of scope: adjustor thunks are
/// B-9, rgctx is generics, debugger metadata is never read by this project).
/// </summary>
/// <remarks>
/// Field layout (offset: field, C type):
/// <list type="bullet">
/// <item>0x00: moduleName, ptr (<c>const char*</c>)</item>
/// <item>0x08: methodPointerCount, u32 (+4 padding)</item>
/// <item>0x10: methodPointers, ptr</item>
/// <item>0x18: adjustorThunkCount, u32 (+4 padding)</item>
/// <item>0x20: adjustorThunks, ptr</item>
/// <item>0x28: invokerIndices, ptr</item>
/// <item>0x30: reversePInvokeWrapperCount, u32 (+4 padding)</item>
/// <item>0x38: reversePInvokeWrapperIndices, ptr</item>
/// <item>0x40: rgctxRangesCount, u32 (+4 padding)</item>
/// <item>0x48: rgctxRanges, ptr</item>
/// <item>0x50: rgctxsCount, u32 (+4 padding)</item>
/// <item>0x58: rgctxs, ptr</item>
/// <item>0x60: debuggerMetadata, ptr</item>
/// <item>0x68: moduleInitializer, ptr</item>
/// <item>0x70: staticConstructorTypeIndices, ptr</item>
/// <item>0x78: metadataRegistration, ptr</item>
/// <item>0x80: codeRegistaration, ptr</item>
/// </list>
/// Total: 0x88 = 136 bytes.
/// </remarks>
internal static class Il2CppCodeGenModuleRecord
{
    public const int ModuleNameOffset = 0x00;
    public const int MethodPointerCountOffset = 0x08;
    public const int MethodPointersOffset = 0x10;
    public const int MetadataRegistrationOffset = 0x78;
    public const int CodeRegistrationOffset = 0x80;
    public const int Size = 0x88;
}

/// <summary>
/// <c>Il2CppType</c>, x64. Source: <c>il2cpp-runtime-metadata.h</c>, lines ~56-76 — doc 04 §4.1's
/// "one special case". The 8-byte <c>data</c> union's only member this forge ever populates is
/// <c>__klassIndex</c> (a <c>TypeDefinitionIndex</c>, for <see cref="Il2Zig.Fixtures.TypeRefKind.Defined"/>/
/// <see cref="Il2Zig.Fixtures.TypeRefKind.External"/> entries) — written into the low 4 bytes, high
/// 4 bytes zero, since the union's other members (generic_class, array, ...) don't apply to
/// anything the fluent DSL can express. <see cref="Il2Zig.Fixtures.TypeRefKind.Primitive"/> entries
/// leave the whole union zero (the "dummy" arm).
/// </summary>
/// <remarks>
/// The bitfield packs <c>attrs:16, type:8, num_mods:5, byref:1, pinned:1, valuetype:1</c> into one
/// u32 (doc 04 §4.1 documents the v27.2+ packing this forge uses — the only one that applies to
/// v39). This forge always writes <c>attrs=0, num_mods=0, byref=0, pinned=0</c> (none of the fluent
/// DSL's surface produces a modified/by-ref/pinned type) and sets <c>valuetype</c> from whether the
/// referenced type behaves like a value type (see PeWriter.cs).
/// </remarks>
internal static class Il2CppTypeRecord
{
    public const int DataOffset = 0x00;
    public const int BitfieldOffset = 0x08;
    public const int Size = 0x10;

    public const int BitfieldTypeShift = 16;
    public const int BitfieldValueTypeShift = 31;
}

/// <summary>
/// <c>Il2CppTypeDefinitionSizes</c>, x64. Source: <c>il2cpp-class-internals.h</c>, lines ~478-484 —
/// four plain <c>u32</c>/<c>i32</c> fields, no padding needed (already 4-byte aligned throughout,
/// 16 bytes total). This forge derives a self-consistent (not authoritative) <c>instance_size</c>
/// per type from the fields it was given (see PeWriter.cs) so doc 05 §5.4 check 5's
/// "field offset &lt; instance_size" has something true to compare against.
/// </summary>
internal static class Il2CppTypeDefinitionSizesRecord
{
    public const int InstanceSizeOffset = 0x00;
    public const int NativeSizeOffset = 0x04;
    public const int StaticFieldsSizeOffset = 0x08;
    public const int ThreadStaticFieldsSizeOffset = 0x0C;
    public const int Size = 0x10;
}
