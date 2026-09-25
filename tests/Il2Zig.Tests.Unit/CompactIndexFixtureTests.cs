using Il2Zig.Core.Binary;
using Il2Zig.Core.Metadata;
using Il2Zig.Core.Resolve;
using Il2Zig.Core.Schema;
using Il2Zig.Fixtures;
using static Il2Zig.Fixtures.FixtureRefs;

namespace Il2Zig.Tests.Unit;

/// <summary>
/// xUnit collection definition tying <c>StructReaderTests</c>' timing-sensitive benchmark and
/// <c>CompactIndexFixtureTests</c>' CPU-heavy boundary fixtures together so they run sequentially
/// relative to each other, not concurrently — see the remarks on either class.
/// </summary>
/// <remarks>
/// <c>DisableParallelization</c> also runs this collection after every other test, alone. M3's
/// real-game tests (each builds Ethyrial's whole model) made the benchmark flaky again from outside
/// this collection: 57 ms against its 50 ms budget, and a pass on re-run.
/// </remarks>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class CompactIndexPerfGroup
{
    public const string Name = "compact-index-perf";
}

/// <summary>
/// ADR-0008 end-to-end acceptance: the fixture forge can actually produce a
/// <c>global-metadata.dat</c> at each compact-index width (1/2/4) for the kinds a fixture can
/// control, boundary counts included, and the real <see cref="MetadataReader"/> reads it back at
/// the width the forge intended — not just <see cref="CompactIndexResolverTests"/>'s isolated
/// <see cref="CompactIndexResolver"/> unit tests. Also covers ADR-0008's stage-3 confirmation
/// (<see cref="ImageResolver"/>, <c>IL2151</c>) via <see cref="FixtureBuilder.WithTypeIndexWidthOverride"/>.
/// </summary>
/// <remarks>
/// Shares <see cref="CompactIndexPerfGroup"/> with <c>StructReaderTests</c>' timing-sensitive
/// benchmark — see the remarks there. This class's large (up to 65,536-element) boundary fixtures
/// are CPU-heavy enough that xUnit's default cross-collection parallelism made that benchmark flaky
/// under load; serialising the two removes the contention.
/// </remarks>
[Collection(CompactIndexPerfGroup.Name)]
public class CompactIndexFixtureTests
{
    private static SchemaSet Schemas() => SchemaSet.LoadDirectory(TestPaths.SchemasDirectory).Unwrap();

    private static Fixture BuildWithTypeCount(int typeCount)
    {
        var builder = new FixtureBuilder(schema: "v39");
        builder.Image("Assembly-CSharp.dll", img =>
        {
            for (var i = 0; i < typeCount; i++)
            {
                img.Type("Game", $"T{i}", _ => { });
            }
        });

        return builder.Build();
    }

    // --- TypeDefinitionIndex width, driven by typeDefinitions.count. 255 -> 1 byte, 256 -> 2 bytes
    // (ADR-0008's own boundary, "<=", not "<"). ---

    [Theory]
    [InlineData(255, 1)]
    [InlineData(256, 2)]
    public void TypeDefinitionIndexWidth_AtCountBoundary_MatchesGetIndexSize(int typeCount, int expectedWidth)
    {
        var fx = BuildWithTypeCount(typeCount);
        var result = MetadataReader.Read(fx.GlobalMetadataBytes.AsMemory(), Schemas());

        Assert.True(result.Ok, string.Join("\n", result.Diagnostics));
        var file = result.Unwrap();
        Assert.Equal(typeCount, file.TypeDefinitions.Length);
        Assert.Equal(expectedWidth, file.GetIndexWidthBytes(SemanticKind.TypeDefinitionIndex));
    }

    // --- GenericContainerIndex width, driven by an explicit genericContainers count (this DSL
    // never models real generic containers — see WithGenericContainerCount's remarks). Boundary
    // counts are free here (no real record content is written), so all four ADR-0008 boundaries
    // are covered directly. ---

    [Theory]
    [InlineData(0, 1)]
    [InlineData(255, 1)]
    [InlineData(256, 2)]
    [InlineData(65535, 2)]
    [InlineData(65536, 4)]
    public void GenericContainerIndexWidth_AtEveryBoundary_MatchesGetIndexSize(int genericContainerCount, int expectedWidth)
    {
        var fx = new FixtureBuilder(schema: "v39")
            .WithGenericContainerCount(genericContainerCount)
            .Image("Assembly-CSharp.dll", img => img.Type("Game", "Empty", _ => { }))
            .Build();

        var result = MetadataReader.Read(fx.GlobalMetadataBytes.AsMemory(), Schemas());

        Assert.True(result.Ok, string.Join("\n", result.Diagnostics));
        var file = result.Unwrap();
        Assert.Equal(expectedWidth, file.GetIndexWidthBytes(SemanticKind.GenericContainerIndex));
    }

    // --- ParameterIndex width, driven by parameters.count. Covers all four ADR-0008 boundaries,
    // including 65535/65536 — per the task brief's own escape hatch ("if fixtures with 65,536
    // elements are too slow/large, use a real table where the count is cheap, e.g. parameters"),
    // this is exactly that cheap table: one method with N trivial same-typed parameters. ---

    [Theory]
    [InlineData(255, 1)]
    [InlineData(256, 2)]
    public void ParameterIndexWidth_AtSmallBoundary_MatchesGetIndexSize(int paramCount, int expectedWidth)
    {
        var fx = BuildWithParamCount(paramCount);
        var result = MetadataReader.Read(fx.GlobalMetadataBytes.AsMemory(), Schemas());

        Assert.True(result.Ok, string.Join("\n", result.Diagnostics));
        var file = result.Unwrap();
        Assert.Equal(paramCount, file.Parameters.Length);
        Assert.Equal(expectedWidth, file.GetIndexWidthBytes(SemanticKind.ParameterIndex));
    }

    [Theory]
    [InlineData(65535, 2)]
    [InlineData(65536, 4)]
    public void ParameterIndexWidth_AtLargeBoundary_MatchesGetIndexSize(int paramCount, int expectedWidth)
    {
        var fx = BuildWithParamCount(paramCount);
        var result = MetadataReader.Read(fx.GlobalMetadataBytes.AsMemory(), Schemas());

        Assert.True(result.Ok, string.Join("\n", result.Diagnostics));
        var file = result.Unwrap();
        Assert.Equal(paramCount, file.Parameters.Length);
        Assert.Equal(expectedWidth, file.GetIndexWidthBytes(SemanticKind.ParameterIndex));
    }

    /// <summary>
    /// Spreads <paramref name="paramCount"/> parameters across as many methods as needed, at most
    /// 60,000 per method — <c>Il2CppMethodDefinition.parameterCount</c> is a fixed (non-compact)
    /// <c>u16</c>, so a single method cannot itself carry more than 65,535 parameters. Splitting
    /// keeps every individual method's count well inside that fixed field while still driving the
    /// <c>parameters</c> table's total count (what <c>ParameterIndex</c>'s width is sized from,
    /// ADR-0008) up to the requested boundary.
    /// </summary>
    private static Fixture BuildWithParamCount(int paramCount)
    {
        const int maxPerMethod = 60_000;
        var builder = new FixtureBuilder(schema: "v39");
        builder.Image("Assembly-CSharp.dll", img => img.Type("Game", "Params", t =>
        {
            var remaining = paramCount;
            var methodIndex = 0;
            while (remaining > 0)
            {
                var thisMethod = Math.Min(maxPerMethod, remaining);
                t.Method($"Many{methodIndex}", Prim.Void, rva: 0x1000 + methodIndex, m =>
                {
                    for (var i = 0; i < thisMethod; i++)
                    {
                        m.Param($"p{i}", Prim.Single);
                    }
                });
                remaining -= thisMethod;
                methodIndex++;
            }
        }));

        return builder.Build();
    }

    // --- Stage 3 (ImageResolver, ADR-0008): GetIndexSize(metadataRegistration.typesCount), a
    // binary-side count, must equal the metadata's infer_from-resolved TypeIndex width. ---

    private static Fixture BuildDoc11Example(FixtureBuilder builder) => builder
        .Image("Assembly-CSharp.dll", img => img
            .Type("Game", "PlayerController", t => t
                .Extends("UnityEngine", "MonoBehaviour")
                .Field("health", Prim.Single, offset: 0x18)
                .Field("target", Ref("UnityEngine", "Transform"), offset: 0x20)
                .Method("TakeDamage", Prim.Void, rva: 0x1000, p => p.Param("amount", Prim.Single))
                .StaticMethod("get_Local", Ref("Game", "PlayerController"), rva: 0x1100)))
        .Build();

    [Fact]
    public void Stage3_TypesCountWidthMatchesMetadata_Passes()
    {
        var fx = BuildDoc11Example(new FixtureBuilder(schema: "v39", exportRegistrationSymbols: true));

        var schemas = Schemas();
        var metadata = MetadataReader.Read(fx.GlobalMetadataBytes.AsMemory(), schemas).Unwrap();
        using var image = PeImage.Load(WriteTempBinary(fx)).Unwrap();

        var result = ImageResolver.Resolve(metadata, image);

        Assert.True(result.Ok, string.Join("\n", result.Diagnostics.Select(d => d.ToString())));
    }

    [Fact]
    public void Stage3_TypesCountWidthDisagreesWithMetadata_ReportsIL2151()
    {
        // Force the metadata side to resolve TypeIndex at width 1, while the real type-reference
        // registry (and therefore the binary's typesCount, planted by T-2's PE writer unaffected by
        // this override) has ~5 entries too — wait, ~5 entries would ALSO imply width 1 and
        // wouldn't disagree. Force width 1 but arrange more than 255 real type references so the
        // binary's true typesCount implies width 2, creating a genuine mismatch.
        var builder = new FixtureBuilder(schema: "v39", exportRegistrationSymbols: true)
            .WithTypeIndexWidthOverride(1);
        builder.Image("Assembly-CSharp.dll", img =>
        {
            img.Type("Game", "Root", t =>
            {
                // Force > 255 distinct type references (each field gets its own type) so the real
                // typesCount implies GetIndexSize width 2, disagreeing with the forced width 1.
                for (var i = 0; i < 260; i++)
                {
                    t.Field($"f{i}", Ref("Game", $"Other{i}"), offset: i * 8);
                }
            });
        });
        var fx = builder.Build();

        var schemas = Schemas();
        var metadata = MetadataReader.Read(fx.GlobalMetadataBytes.AsMemory(), schemas).Unwrap();
        Assert.Equal(1, metadata.GetIndexWidthBytes(SemanticKind.TypeIndex));

        using var image = PeImage.Load(WriteTempBinary(fx)).Unwrap();

        var result = ImageResolver.Resolve(metadata, image);

        Assert.False(result.Ok);
        Assert.Contains(result.Diagnostics, d => d.Code == Il2Zig.Core.Binary.DiagnosticCodes.TypeIndexWidthMismatch);
    }

    private static string WriteTempBinary(Fixture fx)
    {
        var dir = Path.Combine(Path.GetTempPath(), "il2zig-test-" + Guid.NewGuid().ToString("N"));
        fx.WriteTo(dir);
        return Path.Combine(dir, "GameAssembly.dll");
    }
}
