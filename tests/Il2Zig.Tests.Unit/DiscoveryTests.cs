using Il2Zig.Core.Binary;
using Il2Zig.Core.Binary.Discovery;
using Il2Zig.Core.Metadata;
using Il2Zig.Core.Resolve;
using Il2Zig.Core.Schema;
using Il2Zig.Fixtures;

namespace Il2Zig.Tests.Unit;

/// <summary>
/// Fixture-based coverage for doc 05 §5 registration discovery, §5.4 validation, §6 field-offset
/// mode detection and §7 method/field resolution — B-3 through B-7's acceptance criteria that don't
/// need the real game (doc 12 roadmap, task brief's fixture list).
/// </summary>
public class DiscoveryTests
{
    private static (MetadataFile Metadata, PeImage Image, Fixture Fixture) LoadFixture(Fixture fixture)
    {
        var schemas = SchemaSet.LoadDirectory(TestPaths.SchemasDirectory).Unwrap();
        var metadata = MetadataReader.Read(fixture.GlobalMetadataBytes.AsSpan().ToArray(), schemas).Unwrap();

        var dir = Path.Combine(Path.GetTempPath(), "il2zig-discovery-" + Guid.NewGuid());
        fixture.WriteTo(dir);
        var image = PeImage.Load(Path.Combine(dir, "GameAssembly.dll")).Unwrap();
        return (metadata, image, fixture);
    }

    /// <summary>
    /// Deliberately larger than the bare minimum: with only a handful of types/fields, small
    /// counts like 3 collide easily with unrelated garbage bytes elsewhere in a small synthetic
    /// file (a coincidental 8-aligned position whose u32 happens to equal 3), which is a real
    /// weakness of doc 05 §5.2's count-based scan that a 400 MB real binary never exhibits in
    /// practice but a tiny fixture can. More, more distinctly-sized types/fields keeps the discovery
    /// tests exercising the real algorithm instead of accidentally validating a false-positive
    /// candidate.
    /// </summary>
    private static Fixture BuildStandardFixture(Il2Zig.Fixtures.FieldOffsetMode fieldOffsetMode = Il2Zig.Fixtures.FieldOffsetMode.Pointers, bool exportRegistrationSymbols = false) =>
        new FixtureBuilder("v39", fieldOffsetMode, exportRegistrationSymbols)
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "PlayerController", t => t
                    .Field("health", Prim.Single, offset: 0x10)
                    .Field("mana", Prim.Single, offset: 0x14)
                    .Field("name", Prim.String, offset: 0x18)
                    .Field("level", Prim.Int32, offset: 0x20)
                    .Method("TakeDamage", Prim.Void, rva: 0x1000, m => m.Param("amount", Prim.Single))
                    .Method("Heal", Prim.Void, rva: 0x1010)
                    .Method("LevelUp", Prim.Void, rva: 0x1020))
                .Type("Game", "Inventory", t => t
                    .Field("slotCount", Prim.Int32, offset: 0x10)
                    .Field("gold", Prim.Int32, offset: 0x14)
                    .Method("AddItem", Prim.Boolean, rva: 0x1030)
                    .Method("RemoveItem", Prim.Boolean, rva: 0x1040))
                .Type("Game", "QuestLog", t => t
                    .Field("activeCount", Prim.Int32, offset: 0x10)
                    .Method("StartQuest", Prim.Void, rva: 0x1050)
                    .Method("CompleteQuest", Prim.Void, rva: 0x1060)))
            .Image("Game.Data.dll", img => img
                .Type("Game.Data", "ItemDatabase", t => t
                    .Field("itemCount", Prim.Int32, offset: 0x10)
                    .Method("Lookup", Prim.Int32, rva: 0x2000)
                    .Method("Reload", Prim.Void, rva: 0x2010))
                .Type("Game.Data", "SpellTable", t => t
                    .Field("spellCount", Prim.Int32, offset: 0x10)
                    .Method("Cast", Prim.Boolean, rva: 0x2020)))
            .Build();

    [Fact]
    public void DataScan_FindsRegistration_OnStandardFixture()
    {
        var (metadata, image, _) = LoadFixture(BuildStandardFixture());
        using (image)
        {
            var result = ImageResolver.Resolve(metadata, image);
            Assert.True(result.Ok, string.Join("\n", result.Diagnostics.Select(d => d.ToString())));
            var resolved = result.Unwrap();
            Assert.Equal(Confidence.High, resolved.DiscoveryConfidence);
            Assert.Equal("data-scan", resolved.DiscoveryStrategy);
        }
    }

    [Fact]
    public void ExportsStrategy_FindsRegistration_WhenExported()
    {
        var (metadata, image, _) = LoadFixture(BuildStandardFixture(exportRegistrationSymbols: true));
        using (image)
        {
            Assert.Contains("g_CodeRegistration", image.Exports.Keys);
            Assert.Contains("g_MetadataRegistration", image.Exports.Keys);

            var result = ImageResolver.Resolve(metadata, image);
            Assert.True(result.Ok, string.Join("\n", result.Diagnostics.Select(d => d.ToString())));
            var resolved = result.Unwrap();
            Assert.Equal(Confidence.Certain, resolved.DiscoveryConfidence);
            Assert.Equal("exports", resolved.DiscoveryStrategy);
            Assert.Equal(image.Exports["g_CodeRegistration"], resolved.CodeRegistrationVa);
            Assert.Equal(image.Exports["g_MetadataRegistration"], resolved.MetadataRegistrationVa);
        }
    }

    [Fact]
    public void MethodResolution_MatchesFixtureGroundTruth_DespiteShuffledModuleOrder()
    {
        // PeWriter now always writes codeGenModules in the reverse of images order (see its
        // remarks) specifically so this test exercises doc 05 §7.1's "module matching is by
        // string, not index" requirement for real, not just in principle.
        var fixture = BuildStandardFixture();
        var (metadata, image, fx) = LoadFixture(fixture);
        using (image)
        {
            var resolved = ImageResolver.Resolve(metadata, image).Unwrap();

            for (var i = 0; i < fx.Methods.Length; i++)
            {
                var expectedVa = fx.Binary.MethodVas[i];
                var actualVa = resolved.GetMethodVa(i);
                Assert.Equal(expectedVa, actualVa);
            }
        }
    }

    [Fact]
    public void FieldOffsetMode_PointersFixture_DetectedAsPointers()
    {
        var (metadata, image, _) = LoadFixture(BuildStandardFixture(Il2Zig.Fixtures.FieldOffsetMode.Pointers));
        using (image)
        {
            var resolved = ImageResolver.Resolve(metadata, image).Unwrap();
            Assert.Equal(Il2Zig.Core.Resolve.FieldOffsetMode.Pointers, resolved.FieldOffsetMode);
        }
    }

    [Fact]
    public void FieldOffsetMode_ValuesFixture_DetectedAsValues()
    {
        var (metadata, image, _) = LoadFixture(BuildStandardFixture(Il2Zig.Fixtures.FieldOffsetMode.Values));
        using (image)
        {
            var resolved = ImageResolver.Resolve(metadata, image).Unwrap();
            Assert.Equal(Il2Zig.Core.Resolve.FieldOffsetMode.Values, resolved.FieldOffsetMode);
        }
    }

    [Fact]
    public void FieldOffset_MatchesFixtureGroundTruth_PointersMode()
    {
        var fixture = BuildStandardFixture(Il2Zig.Fixtures.FieldOffsetMode.Pointers);
        var (metadata, image, fx) = LoadFixture(fixture);
        using (image)
        {
            var resolved = ImageResolver.Resolve(metadata, image).Unwrap();

            foreach (var type in fx.Types)
            {
                for (var f = 0; f < type.FieldCount; f++)
                {
                    var fixtureField = fx.Fields[type.FieldStart + f];
                    var resolvedOffset = resolved.GetFieldOffset(type.TypeDefinitionIndex, f);
                    Assert.Equal(fixtureField.Offset, resolvedOffset);
                }
            }
        }
    }

    [Fact]
    public void FieldOffset_MatchesFixtureGroundTruth_ValuesMode()
    {
        var fixture = BuildStandardFixture(Il2Zig.Fixtures.FieldOffsetMode.Values);
        var (metadata, image, fx) = LoadFixture(fixture);
        using (image)
        {
            var resolved = ImageResolver.Resolve(metadata, image).Unwrap();

            foreach (var type in fx.Types)
            {
                for (var f = 0; f < type.FieldCount; f++)
                {
                    var fixtureField = fx.Fields[type.FieldStart + f];
                    var resolvedOffset = resolved.GetFieldOffset(type.TypeDefinitionIndex, f);
                    Assert.Equal(fixtureField.Offset, resolvedOffset);
                }
            }
        }
    }

    [Fact]
    public void Validation_RejectsDeliberatelyWrongCandidate()
    {
        var (metadata, image, _) = LoadFixture(BuildStandardFixture());
        using (image)
        {
            // A candidate pair that is definitely wrong: swap the two VAs (Metadata for Code and
            // vice versa) — the struct shapes are different sizes/fields, so validation's checks
            // must reject this rather than silently accepting nonsense (doc 03 §4.3).
            var real = ImageResolver.Resolve(metadata, image).Unwrap();
            var wrongCandidates = new RegistrationCandidates(
                real.MetadataRegistrationVa, real.CodeRegistrationVa, Confidence.UserAsserted, "test-injected-wrong");

            var typeImageIndex = TypeImageIndex.Build(metadata);
            var cr = StructReader.Bind(metadata.Schema.GetStruct("Il2CppCodeRegistration"));
            var cgm = StructReader.Bind(metadata.Schema.GetStruct("Il2CppCodeGenModule"));
            var bag = new Il2Zig.Core.Diagnostics.DiagnosticBag();
            var codeGenModuleIndex = CodeGenModuleIndex.Build(image, cr, cgm, wrongCandidates.CodeRegistrationVa);

            var validation = RegistrationValidator.Validate(
                image, metadata, wrongCandidates, Il2Zig.Core.Resolve.FieldOffsetMode.Pointers,
                typeImageIndex, codeGenModuleIndex, bag);

            Assert.False(validation.Passed);
            Assert.Contains(bag, d => d.Severity == Il2Zig.Core.Diagnostics.Severity.Error);
        }
    }

    [Fact]
    public void NoRegistrationPresent_FailsWithIL2140()
    {
        // A fixture with zero images (hence zero codeGenModules and a trivially structurally-valid
        // but pointless CodeRegistration) still has a real MetadataRegistration/CodeRegistration
        // pair planted by the forge, so this isn't a true "nothing there" case. Simulate a total
        // absence instead by pointing discovery at a PE with no planted registration data at all —
        // achieved here by feeding metadata for a fixture with many images against a *different*
        // fixture's binary, so codeGenModulesCount never matches.
        var fixtureA = BuildStandardFixture();
        var fixtureBBuilder = new FixtureBuilder("v39")
            .Image("Solo.dll", img => img.Type("Solo", "OnlyType", t => t.Method("DoNothing", Prim.Void, rva: 0x1000)));
        var fixtureB = fixtureBBuilder.Build();

        var schemas = SchemaSet.LoadDirectory(TestPaths.SchemasDirectory).Unwrap();
        var metadataA = MetadataReader.Read(fixtureA.GlobalMetadataBytes.AsSpan().ToArray(), schemas).Unwrap();

        var dir = Path.Combine(Path.GetTempPath(), "il2zig-mismatch-" + Guid.NewGuid());
        fixtureB.WriteTo(dir);
        using var imageB = PeImage.Load(Path.Combine(dir, "GameAssembly.dll")).Unwrap();

        var result = ImageResolver.Resolve(metadataA, imageB);
        Assert.False(result.Ok);
        Assert.Contains(result.Diagnostics, d => d.Code == "IL2140");
    }
}
