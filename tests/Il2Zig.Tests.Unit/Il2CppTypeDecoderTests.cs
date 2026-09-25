using Il2Zig.Core.Binary;
using Il2Zig.Core.Metadata;
using Il2Zig.Core.Resolve;
using Il2Zig.Core.Schema;
using Il2Zig.Fixtures;
using static Il2Zig.Fixtures.FixtureRefs;

namespace Il2Zig.Tests.Unit;

/// <summary>M-7: <see cref="Il2CppTypeDecoder"/> on synthetic (fixture-forge) data — see
/// <see cref="RealGameTypeDecoderTests"/> for the real-game acceptance checks the task brief
/// requires.</summary>
public class Il2CppTypeDecoderTests
{
    private static (MetadataFile Metadata, PeImage Image, ResolvedImage Resolved) LoadFixture(Fixture fixture)
    {
        var schemas = SchemaSet.LoadDirectory(TestPaths.SchemasDirectory).Unwrap();
        var metadata = MetadataReader.Read(fixture.GlobalMetadataBytes.AsSpan().ToArray(), schemas).Unwrap();

        var dir = Path.Combine(Path.GetTempPath(), "il2zig-typedecoder-" + Guid.NewGuid());
        fixture.WriteTo(dir);
        var image = PeImage.Load(Path.Combine(dir, "GameAssembly.dll")).Unwrap();
        var resolved = ImageResolver.Resolve(metadata, image).Unwrap();
        return (metadata, image, resolved);
    }

    private static Fixture BuildFixture() => new FixtureBuilder(schema: "v39")
        .Image("Assembly-CSharp.dll", img => img
            .Type("Game", "PlayerController", t => t
                .Extends("UnityEngine", "MonoBehaviour")
                .Field("health", Prim.Single, offset: 0x18)
                .Field("target", Ref("UnityEngine", "Transform"), offset: 0x20)
                .Method("TakeDamage", Prim.Void, rva: 0x1000, p => p.Param("amount", Prim.Single))
                .StaticMethod("get_Local", Ref("Game", "PlayerController"), rva: 0x1100)))
        .Build();

    [Fact]
    public void DecodeAll_Fixture_ZeroFailures()
    {
        var fx = BuildFixture();
        var (_, image, resolved) = LoadFixture(fx);
        try
        {
            var result = Il2CppTypeDecoder.DecodeAll(image, resolved.TypesVa, resolved.TypesCount, resolved.Schema);
            Assert.Empty(result.Failures);
            Assert.Equal(resolved.TypesCount, result.Types.Length);
            Assert.True(result.Types.Length > 0);
        }
        finally
        {
            image.Dispose();
        }
    }

    [Fact]
    public void DecodeAll_Fixture_PlayerControllerByvalTypeIndexRoundTrips()
    {
        var fx = BuildFixture();
        var (metadata, image, resolved) = LoadFixture(fx);
        try
        {
            var result = Il2CppTypeDecoder.DecodeAll(image, resolved.TypesVa, resolved.TypesCount, resolved.Schema);

            var typeDefIndex = metadata.TypeDefinitions.ToList().FindIndex(t => metadata.GetString(t.NameIndex) == "PlayerController");
            Assert.True(typeDefIndex >= 0);
            var t = metadata.TypeDefinitions[typeDefIndex];

            var decoded = result.Types[t.ByvalTypeIndex];
            Assert.True(decoded.Kind is Il2CppTypeEnum.Class or Il2CppTypeEnum.ValueType);
            var klass = Assert.IsType<Il2CppTypePayload.Klass>(decoded.Payload);
            Assert.Equal(typeDefIndex, klass.TypeDefinitionIndex);
        }
        finally
        {
            image.Dispose();
        }
    }

    [Fact]
    public void Decode_SingleValueTypeField_PayloadResolvesBackToItsOwnTypeDef()
    {
        // The "target" field's TypeRef (UnityEngine.Transform, an external stub) exercises decoding
        // a field's own Il2CppType* directly, not just a byvalTypeIndex round trip.
        var fx = BuildFixture();
        var (metadata, image, resolved) = LoadFixture(fx);
        try
        {
            var result = Il2CppTypeDecoder.DecodeAll(image, resolved.TypesVa, resolved.TypesCount, resolved.Schema);

            var field = metadata.Fields.Single(f => metadata.GetString(f.NameIndex) == "target");
            var decoded = result.Types[field.TypeIndex];
            var klass = Assert.IsType<Il2CppTypePayload.Klass>(decoded.Payload);

            var transformTypeDef = metadata.TypeDefinitions[klass.TypeDefinitionIndex];
            Assert.Equal("Transform", metadata.GetString(transformTypeDef.NameIndex));
        }
        finally
        {
            image.Dispose();
        }
    }

    [Fact]
    public void DecodeAll_UndecodableEntry_KeepsItsSlot_SoEveryOtherIndexStillMatchesItsOwnEntry()
    {
        // A TypeIndex is an index into DecodeAll's result. A failed entry that were dropped rather
        // than kept as a placeholder would shift every later entry down by one.
        var fx = BuildFixture();
        var k = fx.TypeRefs.Length / 2;
        Assert.True(k > 0 && k < fx.TypeRefs.Length - 1, "the patched entry should have entries on both sides");

        var dll = fx.GameAssemblyBytes.AsSpan().ToArray();
        var needle = BitConverter.GetBytes(fx.Binary.TypeVas[k]);
        var hits = Enumerable.Range(0, dll.Length - 7).Where(i => dll.AsSpan(i, 8).SequenceEqual(needle)).ToArray();
        var hit = Assert.Single(hits);
        BitConverter.GetBytes(fx.Binary.ImageBase + 0x4000_0000UL).CopyTo(dll, hit); // in no section

        var schemas = SchemaSet.LoadDirectory(TestPaths.SchemasDirectory).Unwrap();
        var metadata = MetadataReader.Read(fx.GlobalMetadataBytes.AsSpan().ToArray(), schemas).Unwrap();
        var dir = Path.Combine(Path.GetTempPath(), "il2zig-typedecoder-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "GameAssembly.dll"), dll);
        using var image = PeImage.Load(Path.Combine(dir, "GameAssembly.dll")).Unwrap();
        var resolved = ImageResolver.Resolve(metadata, image).Unwrap();

        var result = Il2CppTypeDecoder.DecodeAll(image, resolved.TypesVa, resolved.TypesCount, resolved.Schema);

        var failure = Assert.Single(result.Failures);
        Assert.Equal(k, failure.Index);
        Assert.Equal(resolved.TypesCount, result.Types.Length);
        var placeholder = Assert.IsType<Il2CppTypePayload.Undecodable>(result.Types[k].Payload);
        Assert.Equal(k, placeholder.Index);
        for (var j = 0; j < result.Types.Length; j++)
        {
            if (j != k)
            {
                Assert.Equal(fx.Binary.TypeVas[j], result.Types[j].Va);
            }
        }
    }
}
