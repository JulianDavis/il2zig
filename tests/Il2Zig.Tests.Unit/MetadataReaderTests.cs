using Il2Zig.Core.Metadata;
using Il2Zig.Core.Schema;
using Il2Zig.Fixtures;
using static Il2Zig.Fixtures.FixtureRefs;

namespace Il2Zig.Tests.Unit;

/// <summary>
/// M-3 acceptance (doc 04 §9): "Reads a v29.1 fixture; all counts match expectations" — adapted to
/// v39, the only version M1 targets. M-4 (string blob + cache) is covered here too, since it's
/// exercised by the same <see cref="MetadataReader.Read"/> call.
/// </summary>
public class MetadataReaderTests
{
    private static SchemaSet LoadSchemas()
    {
        var result = SchemaSet.LoadDirectory(TestPaths.SchemasDirectory);
        Assert.False(result.Diagnostics.HasErrors);
        return result.Unwrap();
    }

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
    public void Read_ValidFixture_Succeeds_WithNoDiagnosticErrors()
    {
        var fx = BuildDoc11Example();
        var schemas = LoadSchemas();

        var result = MetadataReader.Read(fx.GlobalMetadataBytes.ToArray(), schemas);

        Assert.False(result.Diagnostics.HasErrors, string.Join("\n", result.Diagnostics));
        Assert.True(result.Ok);
    }

    [Fact]
    public void Read_ValidFixture_TableCountsMatchFixtureModel()
    {
        var fx = BuildDoc11Example();
        var schemas = LoadSchemas();

        var file = MetadataReader.Read(fx.GlobalMetadataBytes.ToArray(), schemas).Unwrap();

        // Cross-checked against Fixture's own counts — computed by FixtureResolver, a component
        // independent of MetadataReader — rather than a hand-picked literal, per doc 11 §2's "a
        // test that imports the constant it is checking verifies nothing" standard.
        Assert.Equal(fx.TotalTypeCount, file.TypeDefinitions.Length);
        Assert.Equal(fx.TotalMethodCount, file.Methods.Length);
        Assert.Equal(fx.TotalFieldCount, file.Fields.Length);
        Assert.Equal(fx.Images.Length, file.Images.Length);
    }

    [Fact]
    public void Read_ValidFixture_VersionAndSchemaSelected()
    {
        var fx = BuildDoc11Example();
        var schemas = LoadSchemas();

        var file = MetadataReader.Read(fx.GlobalMetadataBytes.ToArray(), schemas).Unwrap();

        Assert.Equal(39, file.Version.Major);
        Assert.Null(file.Version.Minor);
        Assert.Equal("39", file.Schema.Meta.Version);
    }

    [Fact]
    public void Read_ValidFixture_StringsResolveToExpectedIdentifiers()
    {
        var fx = BuildDoc11Example();
        var schemas = LoadSchemas();

        var file = MetadataReader.Read(fx.GlobalMetadataBytes.ToArray(), schemas).Unwrap();

        var playerController = file.TypeDefinitions.Single(t => file.GetString(t.NameIndex) == "PlayerController");
        Assert.Equal("Game", file.GetString(playerController.NamespaceIndex));

        var takeDamage = file.Methods.Single(m => file.GetString(m.NameIndex) == "TakeDamage");
        var param = file.Parameters[takeDamage.ParameterStart];
        Assert.Equal("amount", file.GetString(param.NameIndex));

        var healthField = file.Fields.Single(f => file.GetString(f.NameIndex) == "health");
        Assert.NotEqual(default, healthField);
    }

    [Fact]
    public void Read_ValidFixture_GetString_CachesByOffset()
    {
        var fx = BuildDoc11Example();
        var schemas = LoadSchemas();
        var file = MetadataReader.Read(fx.GlobalMetadataBytes.ToArray(), schemas).Unwrap();

        var t = file.TypeDefinitions.Single(t => file.GetString(t.NameIndex) == "PlayerController");
        var first = file.GetString(t.NameIndex);
        var second = file.GetString(t.NameIndex);

        // Same string content each time (correctness); StringBlob's own cache-by-offset behaviour
        // is exercised implicitly by every repeated GetString call across these tests.
        Assert.Equal(first, second);
        Assert.Same(first, second); // interned via the offset cache — same string instance, not just equal content.
    }

    [Fact]
    public void Read_FixtureWithInvalidUtf8InStringBlob_ReportsIL2020ButStillSucceeds()
    {
        var fx = BuildDoc11Example();
        var bytes = fx.GlobalMetadataBytes.ToArray();

        // Corrupt one byte of "PlayerController" in the strings blob to an invalid UTF-8 lead
        // byte (0xFF is never valid in UTF-8), without changing the string's length or the NUL
        // terminator position — every offset elsewhere in the file stays valid.
        var marker = "PlayerController"u8.ToArray();
        var index = IndexOf(bytes, marker);
        Assert.True(index >= 0, "fixture did not contain the expected identifier bytes");
        bytes[index] = 0xFF;

        var schemas = LoadSchemas();
        var result = MetadataReader.Read(bytes, schemas);
        Assert.True(result.Ok, string.Join("\n", result.Diagnostics));
        var file = result.Unwrap();

        // GetString decodes (and reports IL2020) lazily, on demand — Read() itself only bounds-
        // checks StringIndex values (IL2016), it doesn't eagerly decode every string (doc 04 §3.1:
        // decoding happens in GetString, cached by offset). So the diagnostic only appears once
        // something actually asks for this string, exactly as a real consumer (stage 4+) would.
        var decoded = file.GetString(file.TypeDefinitions[0].NameIndex);
        Assert.Equal("�layerController", decoded);

        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.NonUtf8String);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Il2Zig.Core.Diagnostics.Severity.Error);
    }

    private static int IndexOf(byte[] haystack, byte[] needle)
    {
        for (var i = 0; i <= haystack.Length - needle.Length; i++)
        {
            var match = true;
            for (var j = 0; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j])
                {
                    match = false;
                    break;
                }
            }

            if (match)
            {
                return i;
            }
        }

        return -1;
    }
}
