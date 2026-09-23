using System.Buffers.Binary;
using System.Text;
using Il2Zig.Fixtures;
using static Il2Zig.Fixtures.FixtureRefs;

namespace Il2Zig.Tests.Unit;

/// <summary>
/// Byte-level assertions against known-good facts about a v39 <c>global-metadata.dat</c>, plus
/// proof that <see cref="FixtureVerifier"/> actually trips on corruption rather than rubber-
/// stamping whatever the writer produces (doc 11 §2's requirement, and the seed of T-3).
/// </summary>
public class FixtureVerifierTests
{
    // Independently re-typed header knowledge (same facts FixtureVerifier itself uses, re-derived
    // here rather than referenced, so a test bug can't hide a verifier bug and vice versa) — see
    // ADR-0007 / docs/appendix/metadata-version-matrix.md §v39.
    private const int HeaderEntrySize = 12;
    private const int FixedHeaderSize = 8;
    private const int SectionCount = 31;
    private const int HeaderSize = FixedHeaderSize + (SectionCount * HeaderEntrySize); // 380
    private const int TypeDefinitionsSectionIndex = 19;

    // ADR-0008: struct sizes are per-file now, not fixed. BuildDoc11Example() below declares 2
    // typeDefinitions, 0 genericContainers, 1 parameter and ~5 distinct type references — every
    // one of those counts is <= 255, so every compact index kind (TypeIndex, TypeDefinitionIndex,
    // GenericContainerIndex, ParameterIndex) resolves to width 1 for THIS fixture specifically
    // (re-derived by hand here, independently of both MetadataWriter and FixtureVerifier, the same
    // way every other constant in this file is). typeDefinitionSize = 8 (name+namespace) +
    // 3×TypeIndex(1) + GenericContainerIndex(1) + flags(4) + 8×i32 starts(32) + 8×u16 counts(16) +
    // bitfield+token(8) = 72.
    private const int TypeDefinitionRecordSize = 72;

    // method_count is the first of the 8 u16 *_count fields, right after the 8 i32 *Start fields:
    // 8 (name+namespace) + 3×TypeIndex(1) + GenericContainerIndex(1) + flags(4) + 32 (starts) = 48.
    private const int TypeDef_MethodCountOffset = 0x30;

    private static Fixture BuildDoc11Example() => new FixtureBuilder(schema: "v39")
        .Image("Assembly-CSharp.dll", img => img
            .Type("Game", "PlayerController", t => t
                .Extends("UnityEngine", "MonoBehaviour")
                .Field("health", Prim.Single, offset: 0x18)
                .Field("target", Ref("UnityEngine", "Transform"), offset: 0x20)
                .Method("TakeDamage", Prim.Void, rva: 0x1000, p => p.Param("amount", Prim.Single))
                .StaticMethod("get_Local", Ref("Game", "PlayerController"), rva: 0x1100)))
        .Build();

    [Fact]
    public void Sanity_IsAtOffsetZero()
    {
        var fx = BuildDoc11Example();
        var bytes = fx.GlobalMetadataBytes.AsSpan();
        Assert.Equal(0xFAB11BAFu, BinaryPrimitives.ReadUInt32LittleEndian(bytes[..4]));
    }

    [Fact]
    public void Version_39_IsAtOffsetFour()
    {
        var fx = BuildDoc11Example();
        var bytes = fx.GlobalMetadataBytes.AsSpan();
        Assert.Equal(39, BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(4, 4)));
    }

    [Fact]
    public void EveryHeaderEntry_OffsetPlusSize_FitsInFile()
    {
        var fx = BuildDoc11Example();
        var bytes = fx.GlobalMetadataBytes.AsSpan();
        for (var i = 0; i < SectionCount; i++)
        {
            var b = FixedHeaderSize + (i * HeaderEntrySize);
            var offset = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(b, 4));
            var size = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(b + 4, 4));
            Assert.True(offset >= 0 && (long)offset + size <= bytes.Length,
                $"section {i}: offset={offset} size={size} fileLength={bytes.Length}");
        }
    }

    [Fact]
    public void NoTwoSections_Overlap()
    {
        var fx = BuildDoc11Example();
        var bytes = fx.GlobalMetadataBytes.AsSpan();
        var ranges = new List<(int Offset, int Size)>();
        for (var i = 0; i < SectionCount; i++)
        {
            var b = FixedHeaderSize + (i * HeaderEntrySize);
            var offset = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(b, 4));
            var size = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(b + 4, 4));
            if (size > 0)
            {
                ranges.Add((offset, size));
            }
        }

        ranges.Sort((a, b) => a.Offset.CompareTo(b.Offset));
        for (var i = 1; i < ranges.Count; i++)
        {
            Assert.True(ranges[i].Offset >= ranges[i - 1].Offset + ranges[i - 1].Size,
                $"overlap: {ranges[i - 1]} vs {ranges[i]}");
        }
    }

    [Fact]
    public void FirstTableOffset_EqualsHeaderSize()
    {
        // doc 11's fixture forge lays every table immediately after the header (no gap) — the same
        // fact ADR-0007 used to confirm the real v39 file's header length.
        var fx = BuildDoc11Example();
        var firstOffset = BinaryPrimitives.ReadInt32LittleEndian(fx.GlobalMetadataBytes.AsSpan(FixedHeaderSize, 4));
        Assert.Equal(HeaderSize, firstOffset);
    }

    [Theory]
    [InlineData(TypeDefinitionsSectionIndex, TypeDefinitionRecordSize)]
    [InlineData(5, 24)] // methods: 4(name) + TDW(1) + TIW(1) + 4(returnParamToken) + PIW(1) + GCW(1) + 4(token) + 8(flags/iflags/slot/paramCount) = 24
    [InlineData(11, 9)] // fields: 4(name) + TIW(1) + 4(token) = 9
    [InlineData(10, 9)] // parameters: 4(name) + 4(token) + TIW(1) = 9
    [InlineData(20, 34)] // images: 4(name)+4(asm)+TDW(1)+4(typeCount)+TDW(1)+4(exportedCount)+4(entry)+4(token)+4(caStart)+4(caCount) = 34
    [InlineData(21, 68)] // assemblies: no compact fields, unaffected by ADR-0008
    public void TableSize_IsMultipleOfStructSize(int sectionIndex, int structSize)
    {
        var fx = BuildDoc11Example();
        var bytes = fx.GlobalMetadataBytes.AsSpan();
        var b = FixedHeaderSize + (sectionIndex * HeaderEntrySize);
        var size = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(b + 4, 4));
        Assert.Equal(0, size % structSize);
    }

    [Fact]
    public void Strings_RoundTrip_WrittenIdentifiersAreReadable()
    {
        var fx = BuildDoc11Example();
        var bytes = fx.GlobalMetadataBytes.AsSpan();
        var b = FixedHeaderSize + (2 * HeaderEntrySize); // strings section index 2
        var offset = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(b, 4));
        var size = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(b + 4, 4));
        var blob = Encoding.UTF8.GetString(bytes.Slice(offset, size));
        var identifiers = blob.Split('\0', StringSplitOptions.RemoveEmptyEntries);

        Assert.Contains("PlayerController", identifiers);
        Assert.Contains("Game", identifiers);
        Assert.Contains("health", identifiers);
        Assert.Contains("target", identifiers);
        Assert.Contains("TakeDamage", identifiers);
        Assert.Contains("get_Local", identifiers);
        Assert.Contains("amount", identifiers);
        Assert.Contains("MonoBehaviour", identifiers);
        Assert.Contains("UnityEngine", identifiers);
    }

    [Fact]
    public void FixtureVerifier_Verify_PassesOnAValidFixture()
    {
        var fx = BuildDoc11Example();
        var diagnostics = FixtureVerifier.Verify(fx.GlobalMetadataBytes.AsSpan());
        Assert.False(diagnostics.HasErrors);
    }

    [Fact]
    public void FixtureVerifier_CatchesCorruption_FlippedMethodCountTripsIL2012()
    {
        var fx = BuildDoc11Example();
        var corrupted = fx.GlobalMetadataBytes.ToArray();

        var b = FixedHeaderSize + (TypeDefinitionsSectionIndex * HeaderEntrySize);
        var typeDefOffset = BinaryPrimitives.ReadInt32LittleEndian(corrupted.AsSpan(b, 4));

        // typeDefinitions[0].method_count lives at +0x3A within the first 82-byte record.
        // PlayerController is typeDefinitions[0] (the only declared type); bump its method_count
        // by one so Σ typeDef.method_count no longer equals methods.Count.
        var countFieldOffset = typeDefOffset + TypeDef_MethodCountOffset;
        var original = BinaryPrimitives.ReadUInt16LittleEndian(corrupted.AsSpan(countFieldOffset, 2));
        BinaryPrimitives.WriteUInt16LittleEndian(corrupted.AsSpan(countFieldOffset, 2), (ushort)(original + 1));

        var diagnostics = FixtureVerifier.Verify(corrupted);

        Assert.True(diagnostics.HasErrors);
        Assert.Contains(diagnostics, d => d.Code == "IL2012");
    }

    [Fact]
    public void FixtureVerifier_CatchesCorruption_BadSanityTripsIL2001()
    {
        var fx = BuildDoc11Example();
        var corrupted = fx.GlobalMetadataBytes.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(corrupted.AsSpan(0, 4), 0xDEADBEEF);

        var diagnostics = FixtureVerifier.Verify(corrupted);

        Assert.True(diagnostics.HasErrors);
        Assert.Contains(diagnostics, d => d.Code == "IL2001");
    }

    [Fact]
    public void FixtureVerifier_CatchesCorruption_TruncatedTableSizeTripsIL2010()
    {
        var fx = BuildDoc11Example();
        var corrupted = fx.GlobalMetadataBytes.ToArray();

        // Corrupt the methods section's declared size so it's no longer a multiple of 32.
        var b = FixedHeaderSize + (5 * HeaderEntrySize); // methods section index 5
        var size = BinaryPrimitives.ReadInt32LittleEndian(corrupted.AsSpan(b + 4, 4));
        BinaryPrimitives.WriteInt32LittleEndian(corrupted.AsSpan(b + 4, 4), size - 1);

        var diagnostics = FixtureVerifier.Verify(corrupted);

        Assert.True(diagnostics.HasErrors);
        Assert.Contains(diagnostics, d => d.Code == "IL2010");
    }
}
