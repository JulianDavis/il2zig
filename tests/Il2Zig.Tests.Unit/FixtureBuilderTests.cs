using Il2Zig.Fixtures;
using static Il2Zig.Fixtures.FixtureRefs;

namespace Il2Zig.Tests.Unit;

public class FixtureBuilderTests
{
    /// <summary>Doc 11 §2's own example must build and verify.</summary>
    [Fact]
    public void Doc11Example_BuildsAndVerifies()
    {
        var fx = new FixtureBuilder(schema: "v39")
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "PlayerController", t => t
                    .Extends("UnityEngine", "MonoBehaviour")
                    .Field("health", Prim.Single, offset: 0x18)
                    .Field("target", Ref("UnityEngine", "Transform"), offset: 0x20)
                    .Method("TakeDamage", Prim.Void, rva: 0x1000, p => p.Param("amount", Prim.Single))
                    .StaticMethod("get_Local", Ref("Game", "PlayerController"), rva: 0x1100)))
            .Build();

        Assert.Equal("v39", fx.SchemaVersion);
        Assert.True(fx.GlobalMetadataBytes.Length > 0);
        Assert.Equal(2, fx.TotalMethodCount); // TakeDamage + get_Local
        Assert.Equal(2, fx.TotalFieldCount); // health + target
        // Assembly-CSharp.dll (declared) + one synthetic image for the external MonoBehaviour/Transform refs.
        Assert.Equal(2, fx.Images.Length);
        Assert.Equal("Assembly-CSharp.dll", fx.Images[0].Name);
        Assert.False(fx.Images[0].IsSyntheticExternal);
        Assert.True(fx.Images[1].IsSyntheticExternal);
        Assert.Equal(2, fx.Images[1].TypeCount); // MonoBehaviour + Transform stubs
    }

    [Fact]
    public void Doc11Example_WriteTo_WritesGlobalMetadataDat()
    {
        var fx = new FixtureBuilder(schema: "v39")
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "PlayerController", t => t
                    .Extends("UnityEngine", "MonoBehaviour")
                    .Field("health", Prim.Single, offset: 0x18)
                    .Field("target", Ref("UnityEngine", "Transform"), offset: 0x20)
                    .Method("TakeDamage", Prim.Void, rva: 0x1000, p => p.Param("amount", Prim.Single))
                    .StaticMethod("get_Local", Ref("Game", "PlayerController"), rva: 0x1100)))
            .Build();

        var dir = Path.Combine(Path.GetTempPath(), "il2zig-fixture-test-" + Guid.NewGuid());
        try
        {
            fx.WriteTo(dir);
            var path = Path.Combine(dir, "global-metadata.dat");
            Assert.True(File.Exists(path));
            var onDisk = File.ReadAllBytes(path);
            Assert.Equal([.. fx.GlobalMetadataBytes], onDisk);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public void EmptyFixture_NoImages_StillValid()
    {
        var fx = new FixtureBuilder(schema: "v39").Build();
        Assert.Equal(0, fx.TotalTypeCount);
        Assert.Equal(0, fx.TotalMethodCount);
        Assert.Equal(0, fx.TotalFieldCount);
        Assert.Empty(fx.Images);
    }

    [Fact]
    public void Build_IsDeterministic()
    {
        Fixture Build() => new FixtureBuilder(schema: "v39")
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "PlayerController", t => t
                    .Extends("UnityEngine", "MonoBehaviour")
                    .Field("health", Prim.Single, offset: 0x18)
                    .Method("TakeDamage", Prim.Void, rva: 0x1000, p => p.Param("amount", Prim.Single))))
            .Build();

        var a = Build();
        var b = Build();
        Assert.Equal([.. a.GlobalMetadataBytes], [.. b.GlobalMetadataBytes]);
    }

    [Fact]
    public void WrongSchema_Throws()
    {
        Assert.Throws<ArgumentException>(() => new FixtureBuilder(schema: "v31"));
    }

    [Fact]
    public void EmptyFixture_PassesFixtureVerifier()
    {
        var fx = new FixtureBuilder(schema: "v39").Build();
        var diagnostics = FixtureVerifier.Verify(fx.GlobalMetadataBytes.AsSpan());
        Assert.False(diagnostics.HasErrors);
    }

    /// <summary>Two declared types referencing each other (not just self-reference), across two
    /// images — exercises the type-reference registry's "declared, not external" path.</summary>
    [Fact]
    public void SiblingTypeReference_ResolvesToDeclaredType_NotExternalStub()
    {
        var fx = new FixtureBuilder(schema: "v39")
            .Image("Game.dll", img => img
                .Type("Game", "Weapon", t => t
                    .Field("owner", Ref("Game", "Player"), offset: 0x10))
                .Type("Game", "Player", t => t
                    .Method("GetWeapon", Ref("Game", "Weapon"), rva: 0x2000)))
            .Build();

        Assert.Equal(2, fx.TotalTypeCount);
        Assert.Empty(fx.Images.Where(i => i.IsSyntheticExternal));
        Assert.All(fx.Types, t => Assert.False(t.IsExternalStub));

        var diagnostics = FixtureVerifier.Verify(fx.GlobalMetadataBytes.AsSpan());
        Assert.False(diagnostics.HasErrors);
    }

    /// <summary>Multiple images, multiple types each, static and instance methods, several fields —
    /// broader coverage than doc 11 §2's single-type example.</summary>
    [Fact]
    public void MultiImageMultiTypeFixture_Verifies()
    {
        var fx = new FixtureBuilder(schema: "v39")
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "PlayerController", t => t
                    .Extends("UnityEngine", "MonoBehaviour")
                    .Field("health", Prim.Single, offset: 0x18)
                    .Field("name", Prim.String, offset: 0x20)
                    .Method("TakeDamage", Prim.Void, rva: 0x1000, p => p
                        .Param("amount", Prim.Single)
                        .Param("source", Ref("Game", "PlayerController")))
                    .StaticMethod("get_Local", Ref("Game", "PlayerController"), rva: 0x1100))
                .Type("Game", "Inventory", t => t
                    .Field("slotCount", Prim.Int32, offset: 0x10)
                    .Method("AddItem", Prim.Boolean, rva: 0x3000, p => p.Param("itemId", Prim.Int32))))
            .Image("Game.Core.dll", img => img
                .Type("Game.Core", "GameManager", t => t
                    .StaticMethod("get_Instance", Ref("Game.Core", "GameManager"), rva: 0x4000)
                    .Method("Tick", Prim.Void, rva: 0x4100, p => p.Param("deltaTime", Prim.Single))))
            .Build();

        Assert.Equal(4, fx.TotalTypeCount); // 3 declared + 1 external stub (UnityEngine.MonoBehaviour)
        Assert.Equal(5, fx.TotalMethodCount);
        Assert.Equal(3, fx.TotalFieldCount);

        var diagnostics = FixtureVerifier.Verify(fx.GlobalMetadataBytes.AsSpan());
        Assert.False(diagnostics.HasErrors);
    }
}
