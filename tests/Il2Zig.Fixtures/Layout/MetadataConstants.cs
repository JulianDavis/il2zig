namespace Il2Zig.Fixtures.Layout;

/// <summary>
/// The v39 file-level constants and header shape, used only by <c>MetadataWriter</c>.
/// FixtureVerifier does not reference this class — see the note at the top of FixtureVerifier.cs
/// for why.
/// </summary>
/// <remarks>
/// v39 target chosen over v31 because we have a real, unencrypted v39 game
/// (<c>Ethyrial Echoes of Yore</c>, Unity 6000.3.11f1) to validate against and no v31 game — see
/// the coordinator's retarget note. Doc 04 §2.1's header shape ("(offset, size) pairs") and its
/// v31 struct listings do <b>not</b> describe v39; docs/04 and docs/12's choice of v31 are known
/// wrong for this task per that note and are being corrected separately via an ADR. Every constant
/// below that isn't cited to doc 04 was derived directly from that real file using the
/// cross-sum/oracle method described in this file's remarks and recorded in the scratchpad
/// (`derive_*.py`, `dump_header*.py`) — not ported from any v31-era source.
/// </remarks>
internal static class MetadataConstants
{
    /// <summary>Doc 04 §3 step 1 / §6 IL2001 — unchanged across versions. Confidence: HIGH.</summary>
    public const uint Sanity = 0xFAB11BAF;

    /// <summary>The only metadata version this task targets, per the coordinator's retarget.</summary>
    public const int Version = 39;

    /// <summary>
    /// Doc 04 §2.3: the sentinel for "no value" on any semantic index type. Confirmed directly in
    /// the real v39 file (e.g. every non-nested type's <c>declaringTypeIndex</c> reads -1).
    /// Confidence: HIGH.
    /// </summary>
    public const int InvalidIndex = -1;

    /// <summary>
    /// The v39 header's table list, in order. Confidence: HIGH — re-derived directly from the real
    /// game file, not copied from doc 04 (which lists the wrong shape for this version): read as
    /// <c>Il2CppSectionMetadata{offset,size,count}</c> triples, all 31 entries are back-to-back
    /// 4-byte-aligned with the header ending exactly where the file's own
    /// <c>stringLiterals.offset</c> says it does (380), and the high-water mark of the last entry
    /// (<c>exportedTypeDefinitions</c>) lands exactly on end-of-file (17,513,736 bytes, 0 slack).
    /// That is about as strong a confirmation as a black-box derivation can get. Unlike the Unity
    /// 6000.6-era header (which the coordinator's probe scripts were seeded with), v39 has no
    /// <c>typeInlineArrays</c> entry — including it breaks contiguity for every table after
    /// <c>typeDefinitions</c>.
    /// </summary>
    public static readonly string[] TableOrder =
    [
        "stringLiterals", "stringLiteralData", "strings",
        "events", "properties", "methods",
        "parameterDefaultValues", "fieldDefaultValues", "fieldAndParameterDefaultValueData",
        "fieldMarshaledSizes", "parameters", "fields",
        "genericParameters", "genericParameterConstraints", "genericContainers",
        "nestedTypes", "interfaces", "vtableMethods", "interfaceOffsets",
        "typeDefinitions", "images", "assemblies",
        "fieldRefs", "referencedAssemblies",
        "attributeData", "attributeDataRanges",
        "unresolvedIndirectCallParameterTypes", "unresolvedIndirectCallParameterRanges",
        "windowsRuntimeTypeNames", "windowsRuntimeStrings",
        "exportedTypeDefinitions",
    ];

    /// <summary>sanity(u32) + version(i32) = 8 bytes before the (offset,size,count) triples begin.</summary>
    public const int FixedHeaderSize = 8;

    /// <summary>
    /// v39 header entries are <c>Il2CppSectionMetadata{int32 offset; int32 size; int32 count;}</c>
    /// — 12 bytes, not the (offset,size) pair doc 04 §2.1 describes. Confirmed: with a 2-word
    /// stride, 0 of 38 candidate entries were contiguous; with a 3-word stride, all 31 real entries
    /// are contiguous and the last one's high-water mark exactly equals file length.
    /// </summary>
    public const int HeaderEntrySize = 12;

    /// <summary>8 + 31 × 12 = 380 bytes. Confirmed against the real file's own first table offset.</summary>
    public static readonly int HeaderSize = FixedHeaderSize + TableOrder.Length * HeaderEntrySize;

    // ECMA-335 §II.22 metadata table ids — stable, standard, versionless. Confirmed empirically
    // against the real v39 file: every sampled token's top byte matches the table holding that
    // record (TypeDef tokens are 0x02xxxxxx with rid incrementing from 1, MethodDef tokens are
    // 0x06xxxxxx, Field 0x04xxxxxx, Param 0x08xxxxxx, Assembly 0x20xxxxxx). Confidence: HIGH.
    public const uint TypeDefTableId = 0x02;
    public const uint FieldTableId = 0x04;
    public const uint MethodDefTableId = 0x06;
    public const uint ParamTableId = 0x08;
    public const uint AssemblyTableId = 0x20;
    public const uint EventTableId = 0x14;
    public const uint PropertyTableId = 0x17;

    /// <summary>
    /// ECMA-335 §II.22.30 (Module table, id 0x00). Confirmed empirically: every sampled image's
    /// token field reads exactly <c>0x00000001</c> in the real v39 file (one module per assembly,
    /// rid always 1). Confidence: HIGH — no longer a guess.
    /// </summary>
    public const uint ImageToken = 0x00000001;

    public static uint MakeToken(uint tableId, int rid) => (tableId << 24) | (uint)rid;
}
