using System.Buffers.Binary;
using Il2Zig.Fixtures;

namespace Il2Zig.Tests.Unit;

/// <summary>
/// Patches two fields the fixture forge (<c>tests/Il2Zig.Fixtures/</c>, out of this task's scope
/// — see the remarks below) writes with placeholder/incorrect values for <c>Il2CppImageDefinition</c>
/// and <c>Il2CppAssemblyDefinition</c>, so fixture-based tests can exercise the <i>real</i> v39
/// layout this task derived. This mutates a <b>copy</b> of a <see cref="Fixture"/>'s bytes in this
/// test file — the same "mutate the produced bytes in your own test file" pattern
/// <c>FixtureVerifierTests</c> already uses for corruption, just applied to fix known-wrong bytes
/// instead of deliberately break known-good ones.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this exists (flagged for the reviewer — a real cross-agent finding, not a workaround for
/// a bug in this milestone's own code):</b> the fixture forge's <c>MetadataWriter.WriteImages</c>
/// places <c>typeStart</c>/<c>typeCount</c> as the struct's <i>last</i> two fields (offsets
/// 0x1C/0x20, both <c>i32</c>) — a reasonable guess, but not what the real v39 file contains. A
/// systematic brute-force search over every plausible (start-offset, start-width, count-offset,
/// count-width) combination against Ethyrial's real <c>global-metadata.dat</c> found exactly one
/// clean, gap-free, zero-based partition across all 162 real images that sums to
/// <c>typeDefinitions.Count</c> (20,999) exactly: <c>typeStart</c> at offset 0x08 (<c>i16</c>),
/// <c>typeCount</c> at 0x0A (<c>u32</c>) — see <c>schemas/v39.toml</c>'s remarks on
/// <c>[struct.Il2CppImageDefinition]</c> for the full account, including the one still-uncertain
/// field pair (<c>customAttributeStart</c>/<c>customAttributeCount</c> at 0x1C/0x20). Similarly,
/// <c>MetadataWriter.WriteAssemblies</c> writes <c>0</c> at offset 0x08 (it didn't know what that
/// field was — see the "TODO(M1)" comment on <c>Il2CppAssemblyDefinitionRecord.Unknown10</c>); the
/// real file confirms it is <c>moduleToken</c>, always <c>0x00000001</c> (ECMA Module table, rid 1).
/// </para>
/// <para>
/// This task owns <c>schemas/v39.toml</c> and <c>Il2Zig.Core/Metadata/**</c>, not the fixture
/// forge, so the fix lives here rather than in <c>MetadataWriter.cs</c>. The mismatch itself — and
/// the recommendation to fix <c>MetadataWriter.WriteImages</c>/<c>WriteAssemblies</c> to match — is
/// called out explicitly in this milestone's final report.
/// </para>
/// </remarks>
internal static class V39FixturePatch
{
    private const int ImageRecordSize = 36;
    private const int AssemblyRecordSize = 68;

    /// <summary>Returns a patched copy of <paramref name="fixture"/>'s bytes with correct
    /// <c>images[*].typeStart</c>/<c>typeCount</c> and <c>assemblies[*].moduleToken</c>.</summary>
    public static byte[] Apply(Fixture fixture)
    {
        var bytes = fixture.GlobalMetadataBytes.ToArray();
        var (imagesOffset, imagesSize, _) = ReadSection(bytes, 20); // "images" — header index 20 (ADR-0007 / schemas/v39.toml).
        var (assembliesOffset, _, _) = ReadSection(bytes, 21); // "assemblies" — header index 21.

        var imageCount = imagesSize / ImageRecordSize;
        for (var i = 0; i < imageCount; i++)
        {
            var recordOffset = imagesOffset + (i * ImageRecordSize);
            var fixtureImage = fixture.Images[i];
            var span = bytes.AsSpan(recordOffset);
            BinaryPrimitives.WriteInt16LittleEndian(span[0x08..], (short)fixtureImage.TypeStart); // typeStart
            BinaryPrimitives.WriteUInt32LittleEndian(span[0x0A..], (uint)fixtureImage.TypeCount); // typeCount
            BinaryPrimitives.WriteInt16LittleEndian(span[0x0E..], -1); // exportedTypeStart: none in any fixture this forge builds
            BinaryPrimitives.WriteUInt32LittleEndian(span[0x10..], 0); // exportedTypeCount
        }

        for (var i = 0; i < fixture.Images.Length; i++)
        {
            var recordOffset = assembliesOffset + (i * AssemblyRecordSize);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(recordOffset + 0x08), 0x00000001); // moduleToken
        }

        return bytes;
    }

    private static (int Offset, int Size, int Count) ReadSection(byte[] bytes, int sectionIndex)
    {
        const int fixedHeaderSize = 8;
        const int entrySize = 12; // Il2CppSectionMetadata{offset,size,count} — ADR-0007.
        var b = fixedHeaderSize + (sectionIndex * entrySize);
        var offset = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(b, 4));
        var size = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(b + 4, 4));
        var count = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(b + 8, 4));
        return (offset, size, count);
    }
}
