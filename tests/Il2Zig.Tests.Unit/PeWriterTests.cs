using Il2Zig.Core.Binary;
using Il2Zig.Fixtures;
using static Il2Zig.Fixtures.FixtureRefs;

namespace Il2Zig.Tests.Unit;

/// <summary>
/// Round-trip tests: build a fixture with the forge, write it to disk, read it back with the real
/// <see cref="PeImage"/> parser, and assert what T-2 planted is what B-1 finds.
/// </summary>
/// <remarks>
/// This proves the writer and reader agree, but — as the task brief puts it — "a writer and a
/// reader built by the same person can be consistently wrong together and prove nothing". That's
/// exactly why <see cref="PeImageTests"/>'s real-<c>GameAssembly.dll</c> tests matter: they are the
/// independent check that <see cref="PeImage"/> itself is right, not just internally consistent
/// with this forge.
/// </remarks>
public class PeWriterTests
{
    private static Fixture BuildDoc11Example(FieldOffsetMode mode = FieldOffsetMode.Pointers) =>
        new FixtureBuilder(schema: "v39", mode)
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "PlayerController", t => t
                    .Extends("UnityEngine", "MonoBehaviour")
                    .Field("health", Prim.Single, offset: 0x18)
                    .Field("target", Ref("UnityEngine", "Transform"), offset: 0x20)
                    .Method("TakeDamage", Prim.Void, rva: 0x1000, p => p.Param("amount", Prim.Single))
                    .StaticMethod("get_Local", Ref("Game", "PlayerController"), rva: 0x1100)))
            .Build();

    private static string WriteToTempDir(Fixture fx)
    {
        var dir = Path.Combine(Path.GetTempPath(), "il2zig-pe-test-" + Guid.NewGuid());
        fx.WriteTo(dir);
        return Path.Combine(dir, "GameAssembly.dll");
    }

    private static void DeleteDirOf(string dllPath) =>
        Directory.Delete(Path.GetDirectoryName(dllPath)!, recursive: true);

    [Fact]
    public void WriteTo_ProducesAParsablePe32PlusX64Image()
    {
        var fx = BuildDoc11Example();
        var dllPath = WriteToTempDir(fx);
        try
        {
            var result = PeImage.Load(dllPath);
            Assert.True(result.Ok, string.Join("; ", result.Diagnostics.Select(d => d.ToString())));
            using var image = result.Unwrap();
            Assert.Equal(fx.Binary.ImageBase, image.ImageBase);
        }
        finally
        {
            DeleteDirOf(dllPath);
        }
    }

    [Fact]
    public void WriteTo_SectionsMatchWhatFixtureBinaryPublished()
    {
        var fx = BuildDoc11Example();
        var dllPath = WriteToTempDir(fx);
        try
        {
            using var image = PeImage.Load(dllPath).Unwrap();
            Assert.Equal(fx.Binary.Sections.Length, image.Sections.Count);
            foreach (var expected in fx.Binary.Sections)
            {
                var actual = image.Sections.Single(s => s.Name == expected.Name);
                Assert.Equal(expected.Va, actual.Va);
                Assert.Equal(expected.VirtualSize, actual.VirtualSize);
                Assert.Equal(expected.RawOffset, actual.RawOffset);
                Assert.Equal(expected.RawSize, actual.RawSize);
            }

            var text = image.Sections.Single(s => s.Name == ".text");
            var rdata = image.Sections.Single(s => s.Name == ".rdata");
            var data = image.Sections.Single(s => s.Name == ".data");
            Assert.True(text.IsExecutable);
            Assert.False(rdata.IsExecutable);
            Assert.False(data.IsExecutable);
            Assert.True(data.IsWritable);
            Assert.False(rdata.IsWritable);
        }
        finally
        {
            DeleteDirOf(dllPath);
        }
    }

    [Fact]
    public void WriteTo_ExportsContainIl2cppInitAndFriends()
    {
        var fx = BuildDoc11Example();
        var dllPath = WriteToTempDir(fx);
        try
        {
            using var image = PeImage.Load(dllPath).Unwrap();
            Assert.Contains("il2cpp_init", image.Exports.Keys);
            foreach (var (name, va) in fx.Binary.Exports)
            {
                Assert.True(image.Exports.TryGetValue(name, out var actualVa), $"export '{name}' missing");
                Assert.Equal(va, actualVa);
                Assert.True(image.IsInExecutableSection(actualVa), $"export '{name}' should resolve into .text");
            }
        }
        finally
        {
            DeleteDirOf(dllPath);
        }
    }

    [Fact]
    public void WriteTo_MethodVasLandInExecutableSection()
    {
        // doc 05 §5.4 check 4's spot check, applied directly: every planted method VA must resolve
        // into .text. With only two methods this is 2/2 = 100%, comfortably over the 95% bar.
        var fx = BuildDoc11Example();
        var dllPath = WriteToTempDir(fx);
        try
        {
            using var image = PeImage.Load(dllPath).Unwrap();
            Assert.NotEmpty(fx.Binary.MethodVas);
            foreach (var va in fx.Binary.MethodVas)
            {
                Assert.True(image.IsInExecutableSection(va), $"method VA 0x{va:X} should be in .text");
                Assert.Equal((byte)0xC3, image.Read<byte>(va)); // the planted `ret` stub
            }
        }
        finally
        {
            DeleteDirOf(dllPath);
        }
    }

    [Fact]
    public void WriteTo_RegistrationStructsLandInADataSection()
    {
        var fx = BuildDoc11Example();
        var dllPath = WriteToTempDir(fx);
        try
        {
            using var image = PeImage.Load(dllPath).Unwrap();
            Assert.True(image.IsInDataSection(fx.Binary.CodeRegistrationVa));
            Assert.True(image.IsInDataSection(fx.Binary.MetadataRegistrationVa));
            Assert.False(image.IsInExecutableSection(fx.Binary.CodeRegistrationVa));
        }
        finally
        {
            DeleteDirOf(dllPath);
        }
    }

    [Fact]
    public void WriteTo_TypeVasLandInADataSection_OneVaPerTypeRef()
    {
        var fx = BuildDoc11Example();
        var dllPath = WriteToTempDir(fx);
        try
        {
            using var image = PeImage.Load(dllPath).Unwrap();
            Assert.Equal(fx.TypeRefs.Length, fx.Binary.TypeVas.Length);
            foreach (var va in fx.Binary.TypeVas)
            {
                Assert.True(image.IsInDataSection(va));
            }
        }
        finally
        {
            DeleteDirOf(dllPath);
        }
    }

    [Theory]
    [InlineData(FieldOffsetMode.Pointers)]
    [InlineData(FieldOffsetMode.Values)]
    public void WriteTo_BothFieldOffsetModes_ProduceAParsableImage(FieldOffsetMode mode)
    {
        var fx = BuildDoc11Example(mode);
        var dllPath = WriteToTempDir(fx);
        try
        {
            using var image = PeImage.Load(dllPath).Unwrap();
            Assert.Equal(mode, fx.Binary.FieldOffsetMode);
            Assert.True(image.IsInDataSection(fx.Binary.MetadataRegistrationVa));
        }
        finally
        {
            DeleteDirOf(dllPath);
        }
    }

    [Fact]
    public void WriteTo_DataSection_HasAZeroFilledTail()
    {
        // T-2's own version of the "subtle one, worth a real test" from the task brief: assert the
        // planted fixture itself actually has VirtualSize > RawSize on .data (not just that
        // PeImage's reader handles it correctly in the abstract — PeImageTests covers that).
        var fx = BuildDoc11Example();
        var data = fx.Binary.Sections.Single(s => s.Name == ".data");
        Assert.True(data.VirtualSize > data.RawSize, "the .data section should reserve virtual space beyond its raw content");
    }

    [Fact]
    public void EmptyFixture_StillWritesAValidPe()
    {
        var fx = new FixtureBuilder(schema: "v39").Build();
        var dllPath = WriteToTempDir(fx);
        try
        {
            var result = PeImage.Load(dllPath);
            Assert.True(result.Ok, string.Join("; ", result.Diagnostics.Select(d => d.ToString())));
            using var image = result.Unwrap();
            Assert.Contains("il2cpp_init", image.Exports.Keys);
            Assert.Empty(fx.Binary.MethodVas);
            Assert.Empty(fx.Binary.TypeVas);
        }
        finally
        {
            DeleteDirOf(dllPath);
        }
    }

    [Fact]
    public void MultiImageFixture_EachImageGetsItsOwnCodeGenModule()
    {
        var fx = new FixtureBuilder(schema: "v39")
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "PlayerController", t => t
                    .Method("TakeDamage", Prim.Void, rva: 0x1000, p => p.Param("amount", Prim.Single))))
            .Image("Game.Core.dll", img => img
                .Type("Game.Core", "GameManager", t => t
                    .StaticMethod("get_Instance", Ref("Game.Core", "GameManager"), rva: 0x4000)
                    .Method("Tick", Prim.Void, rva: 0x4100, p => p.Param("deltaTime", Prim.Single))))
            .Build();

        var dllPath = WriteToTempDir(fx);
        try
        {
            using var image = PeImage.Load(dllPath).Unwrap();
            Assert.Equal(3, fx.Binary.MethodVas.Length); // TakeDamage + get_Instance + Tick
            foreach (var va in fx.Binary.MethodVas)
            {
                Assert.True(image.IsInExecutableSection(va));
            }
        }
        finally
        {
            DeleteDirOf(dllPath);
        }
    }
}
