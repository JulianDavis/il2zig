using System.Buffers.Binary;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Metadata;
using Il2Zig.Core.Schema;
using Il2Zig.Fixtures;
using static Il2Zig.Fixtures.FixtureRefs;

namespace Il2Zig.Tests.Unit;

/// <summary>
/// M-5 acceptance (doc 04 §9): "Every check has a fixture that trips it and one that passes."
/// <see cref="Passes_OnAnUncorruptedFixture"/> is the shared "passes" fixture every
/// <c>Trips_*</c> test below corrupts a copy of, exactly the pattern
/// <c>Il2Zig.Fixtures</c>'s own <c>FixtureVerifierTests</c> uses. Corruption happens by mutating
/// produced bytes in this file (never by changing the fixture forge — out of this task's scope).
/// </summary>
public class SanityCheckTests
{
    // Independently re-typed header/struct knowledge (doc 04 §2.1 / ADR-0007 / schemas/v39.toml),
    // re-derived here rather than referenced from Il2Zig.Core.Schema, matching the standard
    // Il2Zig.Fixtures.FixtureVerifier already sets: a test that imports the constant it is
    // checking verifies nothing.
    private const int FixedHeaderSize = 8;
    private const int HeaderEntrySize = 12;
    private const int SectionCount = 31;
    private const int StringsIndex = 2;
    private const int MethodsIndex = 5;
    private const int ParametersIndex = 10;
    private const int FieldsIndex = 11;
    private const int TypeDefinitionsIndex = 19;
    private const int ImagesIndex = 20;
    private const int AssembliesIndex = 21;

    // ADR-0008: struct sizes are per-file, not fixed. BuildDoc11Example() below declares 2
    // typeDefinitions, 0 genericContainers, 1 parameter and ~5 distinct type references — every one
    // of those counts is <= 255, so every compact index kind (TypeIndex, TypeDefinitionIndex,
    // GenericContainerIndex, ParameterIndex) resolves to width 1 for THIS fixture specifically
    // (hand-derived here, independently of MetadataWriter/StructReader, the same way every other
    // constant in this file already is).
    private const int TypeDefinitionSize = 72; // 8 (name+ns) + 3×TypeIndex(1) + GenericContainerIndex(1) + 4 (flags) + 32 (starts) + 16 (counts) + 8 (bitfield+token)
    private const int MethodDefinitionSize = 24; // 4 (name) + TypeDefinitionIndex(1) + TypeIndex(1) + 4 (returnParamToken) + ParameterIndex(1) + GenericContainerIndex(1) + 4 (token) + 8 (flags/iflags/slot/paramCount)

    // Offsets within one 72-byte Il2CppTypeDefinition record (this fixture's widths).
    private const int TypeDef_NameIndex = 0x00;
    private const int TypeDef_ByvalTypeIndex = 0x08;
    private const int TypeDef_MethodCount = 0x30; // 8 (name+ns) + 3×TypeIndex(1) + GenericContainerIndex(1) + 4 (flags) + 32 (starts) = 48
    private const int TypeDef_FieldCount = TypeDef_MethodCount + 2 + 2; // method_count, property_count, field_count — each u16
    private const int TypeDef_Token = TypeDefinitionSize - 4;

    // Offsets within one 24-byte Il2CppMethodDefinition record (this fixture's widths).
    private const int Method_ParameterCount = MethodDefinitionSize - 2;

    private static Fixture BuildDoc11Example() => new FixtureBuilder(schema: "v39")
        .Image("Assembly-CSharp.dll", img => img
            .Type("Game", "PlayerController", t => t
                .Extends("UnityEngine", "MonoBehaviour")
                .Field("health", Prim.Single, offset: 0x18)
                .Field("target", Ref("UnityEngine", "Transform"), offset: 0x20)
                .Method("TakeDamage", Prim.Void, rva: 0x1000, p => p.Param("amount", Prim.Single))
                .StaticMethod("get_Local", Ref("Game", "PlayerController"), rva: 0x1100)))
        .Build();

    private static (byte[] Bytes, SchemaSet Schemas) ValidFixture()
    {
        var fx = BuildDoc11Example();
        var bytes = fx.GlobalMetadataBytes.ToArray();
        var schemas = SchemaSet.LoadDirectory(TestPaths.SchemasDirectory).Unwrap();
        return (bytes, schemas);
    }

    private static int SectionOffset(int sectionIndex) => FixedHeaderSize + (sectionIndex * HeaderEntrySize);

    private static (int Offset, int Size, int Count) ReadSection(byte[] bytes, int sectionIndex)
    {
        var b = SectionOffset(sectionIndex);
        return (
            BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(b, 4)),
            BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(b + 4, 4)),
            BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(b + 8, 4)));
    }

    [Fact]
    public void Passes_OnAnUncorruptedFixture()
    {
        var (bytes, schemas) = ValidFixture();
        var result = MetadataReader.Read(bytes, schemas);
        Assert.True(result.Ok, string.Join("\n", result.Diagnostics));
        Assert.False(result.Diagnostics.HasErrors);
    }

    [Fact]
    public void Trips_IL2001_BadSanity()
    {
        var (bytes, schemas) = ValidFixture();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0, 4), 0xDEADBEEF);

        var result = MetadataReader.Read(bytes, schemas);

        Assert.False(result.Ok);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.SanityCheckFailed);
    }

    [Fact]
    public void Trips_IL2002_HeaderEntryOffsetPlusSizeExceedsFile()
    {
        var (bytes, schemas) = ValidFixture();
        var b = SectionOffset(TypeDefinitionsIndex);
        // Push the size so far past the file length that offset+size overflows it.
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(b + 4, 4), bytes.Length + 1_000_000);

        var result = MetadataReader.Read(bytes, schemas);

        Assert.False(result.Ok);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.OffsetOutOfRange);
    }

    [Fact]
    public void Trips_IL2003_SectionsOverlap()
    {
        var (bytes, schemas) = ValidFixture();
        var (typeDefOffset, _, _) = ReadSection(bytes, TypeDefinitionsIndex);
        var b = SectionOffset(ImagesIndex);
        // Move 'images' to start inside 'typeDefinitions' — an overlap that doesn't break any
        // other structural check (both sections still individually fit in the file).
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(b, 4), typeDefOffset + 4);

        var result = MetadataReader.Read(bytes, schemas);

        Assert.False(result.Ok);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.SectionsOverlap);
    }

    [Fact]
    public void Trips_IL2004_UnsupportedMetadataVersion()
    {
        var (bytes, schemas) = ValidFixture();
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4, 4), 9999);

        var result = MetadataReader.Read(bytes, schemas);

        Assert.False(result.Ok);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.UnsupportedVersion);
    }

    [Fact]
    public void Trips_IL2006_HeaderLengthMismatch()
    {
        var (bytes, schemas) = ValidFixture();
        // Shift every section's offset by +4 so the first one no longer equals the computed
        // header size, without breaking any individual offset+size bound (there is slack after
        // the last section in a freshly-built fixture only if we shrink something first — instead
        // just corrupt the FIRST section's offset alone, which is exactly ADR-0007's own check).
        var b = SectionOffset(0);
        var (offset, size, count) = ReadSection(bytes, 0);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(b, 4), offset + 4);
        _ = (size, count);

        var result = MetadataReader.Read(bytes, schemas);

        Assert.False(result.Ok);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.HeaderLengthMismatch);
    }

    [Fact]
    public void Trips_IL2010_TableSizeNotMultipleOfStructSize()
    {
        var (bytes, schemas) = ValidFixture();
        var b = SectionOffset(MethodsIndex);
        var (_, size, _) = ReadSection(bytes, MethodsIndex);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(b + 4, 4), size - 1);

        var result = MetadataReader.Read(bytes, schemas);

        Assert.False(result.Ok);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.TableSizeNotMultipleOfStructSize);
    }

    [Fact]
    public void Trips_IL2011_TableCountDoesNotMatchSizeOverStructSize()
    {
        var (bytes, schemas) = ValidFixture();
        var b = SectionOffset(MethodsIndex);
        var (_, _, count) = ReadSection(bytes, MethodsIndex);
        // Change only the header's declared count (ADR-0007's count field), keeping size a
        // multiple of the struct size so IL2010 does NOT also fire — isolates IL2011.
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(b + 8, 4), count + 1);

        var result = MetadataReader.Read(bytes, schemas);

        Assert.False(result.Ok);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.TableCountMismatch);
    }

    [Fact]
    public void Trips_IL2012_MethodCountCrossSumMismatch()
    {
        var (bytes, schemas) = ValidFixture();
        var (typeDefOffset, _, _) = ReadSection(bytes, TypeDefinitionsIndex);
        // PlayerController is typeDefinitions[0] (the only declared type) — bump its method_count.
        var countOffset = typeDefOffset + TypeDef_MethodCount;
        var original = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(countOffset, 2));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(countOffset, 2), (ushort)(original + 1));

        var result = MetadataReader.Read(bytes, schemas);

        Assert.False(result.Ok);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.MethodCountCrossSumMismatch);
    }

    [Fact]
    public void Trips_IL2013_FieldCountCrossSumMismatch()
    {
        var (bytes, schemas) = ValidFixture();
        var (typeDefOffset, _, _) = ReadSection(bytes, TypeDefinitionsIndex);
        var countOffset = typeDefOffset + TypeDef_FieldCount;
        var original = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(countOffset, 2));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(countOffset, 2), (ushort)(original + 1));

        var result = MetadataReader.Read(bytes, schemas);

        Assert.False(result.Ok);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.FieldCountCrossSumMismatch);
    }

    [Fact]
    public void Trips_IL2014_ParameterCountCrossSumMismatch()
    {
        var (bytes, schemas) = ValidFixture();
        var (methodsOffset, _, _) = ReadSection(bytes, MethodsIndex);
        // TakeDamage(float) is the only method with a parameter; find it by scanning for a
        // non-zero parameterCount and bump it.
        var (_, _, methodCount) = ReadSection(bytes, MethodsIndex);
        var patched = false;
        for (var i = 0; i < methodCount; i++)
        {
            var countOffset = methodsOffset + (i * MethodDefinitionSize) + Method_ParameterCount;
            var count = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(countOffset, 2));
            if (count > 0)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(countOffset, 2), (ushort)(count + 1));
                patched = true;
                break;
            }
        }

        Assert.True(patched, "expected at least one method with parameterCount > 0 in the fixture");

        var result = MetadataReader.Read(bytes, schemas);

        Assert.False(result.Ok);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.ParameterCountCrossSumMismatch);
    }

    [Fact]
    public void Trips_IL2015_TypeCountCrossSumMismatch()
    {
        var (bytes, schemas) = ValidFixture();
        var (imagesOffset, _, _) = ReadSection(bytes, ImagesIndex);
        // typeCount lives right after nameIndex(4)+assemblyIndex(4)+typeStart(TypeDefinitionIndex
        // width, 1 byte for this fixture — ADR-0008) = offset 9.
        var countOffset = imagesOffset + 9;
        var original = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(countOffset, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(countOffset, 4), original + 1);

        var result = MetadataReader.Read(bytes, schemas);

        Assert.False(result.Ok);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.TypeCountCrossSumMismatch);
    }

    [Fact]
    public void Trips_IL2016_StringIndexOutOfRange()
    {
        var (bytes, schemas) = ValidFixture();
        var (typeDefOffset, _, _) = ReadSection(bytes, TypeDefinitionsIndex);
        var (_, stringsSize, _) = ReadSection(bytes, StringsIndex);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(typeDefOffset + TypeDef_NameIndex, 4), stringsSize + 1000);

        var result = MetadataReader.Read(bytes, schemas);

        Assert.False(result.Ok);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.StringIndexOutOfRange);
    }

    [Fact]
    public void Trips_IL2017_TypeIndexNeitherSentinelNorNonNegative()
    {
        // ADR-0008: TypeIndex is read UNSIGNED with an all-ones sentinel (-1) — at ValidFixture()'s
        // usual 1-byte TypeIndex width, every possible byte value decodes to either -1 or a
        // non-negative int, so "neither sentinel nor non-negative" is unreachable by corrupting
        // bytes alone. Force TypeIndex to width 4 for this test specifically (a plain corrupted
        // i32, like the old fixed-width behaviour) so the "< -1" case is reachable again.
        var fx = new FixtureBuilder(schema: "v39").WithTypeIndexWidthOverride(4)
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "PlayerController", t => t
                    .Extends("UnityEngine", "MonoBehaviour")
                    .Field("health", Prim.Single, offset: 0x18)
                    .Field("target", Ref("UnityEngine", "Transform"), offset: 0x20)
                    .Method("TakeDamage", Prim.Void, rva: 0x1000, p => p.Param("amount", Prim.Single))
                    .StaticMethod("get_Local", Ref("Game", "PlayerController"), rva: 0x1100)))
            .Build();
        var bytes = fx.GlobalMetadataBytes.ToArray();
        var schemas = SchemaSet.LoadDirectory(TestPaths.SchemasDirectory).Unwrap();
        var (typeDefOffset, _, _) = ReadSection(bytes, TypeDefinitionsIndex);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(typeDefOffset + TypeDef_ByvalTypeIndex, 4), -42);

        var result = MetadataReader.Read(bytes, schemas);

        Assert.False(result.Ok);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.TypeIndexOutOfRange);
    }

    [Fact]
    public void Trips_IL2018_ImageAssemblyCountMismatch()
    {
        var (bytes, schemas) = ValidFixture();
        var b = SectionOffset(AssembliesIndex);
        var (_, size, count) = ReadSection(bytes, AssembliesIndex);
        // Halve the assemblies table (size and count together) so it no longer matches images.Count
        // — halving (not shrinking by one struct) keeps size a clean multiple of the struct size,
        // so IL2010/IL2011 don't also fire and this test isolates IL2018.
        Assert.True(count >= 2, "fixture must have at least 2 assemblies for this test to isolate IL2018");
        var newCount = count / 2;
        var newSize = size / 2;
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(b + 4, 4), newSize);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(b + 8, 4), newCount);

        var result = MetadataReader.Read(bytes, schemas);

        Assert.False(result.Ok);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.ImageAssemblyCountMismatch);
    }

    [Fact]
    public void Trips_IL2019_TokenRidZero()
    {
        var (bytes, schemas) = ValidFixture();
        var (typeDefOffset, _, _) = ReadSection(bytes, TypeDefinitionsIndex);
        var tokenOffset = typeDefOffset + TypeDef_Token;
        var token = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(tokenOffset, 4));
        var ridZeroToken = token & 0xFF00_0000u; // keep the table id, zero the rid.
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(tokenOffset, 4), ridZeroToken);

        var result = MetadataReader.Read(bytes, schemas);

        Assert.False(result.Ok);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.TokenRidInvalid);
    }
}
