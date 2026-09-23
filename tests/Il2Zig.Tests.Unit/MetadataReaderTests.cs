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

    /// <summary>Loads a <see cref="SchemaSet"/> from a single schema text, via a scratch directory
    /// (<see cref="SchemaSet.LoadDirectory"/> is the only public constructor).</summary>
    private static SchemaSet LoadSchemaText(string text)
    {
        var dir = Path.Combine(Path.GetTempPath(), "il2zig-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "v39.toml"), text);
            var result = SchemaSet.LoadDirectory(dir);
            Assert.False(result.Diagnostics.HasErrors, string.Join("\n", result.Diagnostics));
            return result.Unwrap();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static string RealV39Text() => File.ReadAllText(Path.Combine(TestPaths.SchemasDirectory, "v39.toml"));

    [Fact]
    public void Read_SchemaThatRenamesAHeaderSection_StillReads_BecauseThePairingIsSchemaData()
    {
        // Non-negotiable #3: a Unity version that renames a section (as v31 "string" -> v39
        // "strings" did) is a schema edit, not a code change. Rename "methods" in both places the
        // schema mentions it — the header list and [struct.Il2CppMethodDefinition].table — and the
        // same bytes must read identically, with no reader change.
        var renamed = RealV39Text()
            .Replace("\"events\", \"properties\", \"methods\",", "\"events\", \"properties\", \"methodDefinitions\",", StringComparison.Ordinal)
            .Replace("table  = \"methods\"", "table  = \"methodDefinitions\"", StringComparison.Ordinal);
        Assert.NotEqual(RealV39Text(), renamed);
        var fx = BuildDoc11Example();

        var result = MetadataReader.Read(fx.GlobalMetadataBytes.ToArray(), LoadSchemaText(renamed));

        Assert.False(result.Diagnostics.HasErrors, string.Join("\n", result.Diagnostics));
        Assert.Equal(fx.TotalMethodCount, result.Unwrap().Methods.Length);
    }

    [Fact]
    public void Read_SchemaThatRenamesTheStringBlobSection_StillReads_BecauseThePairingIsSchemaData()
    {
        // The v31 -> v39 rename itself, run backwards: call the string blob's section "string" in
        // both the header list and [blobs].strings. The same bytes must read identically, names
        // included, with no reader change.
        var renamed = RealV39Text()
            .Replace("\"stringLiteralData\", \"strings\",", "\"stringLiteralData\", \"string\",", StringComparison.Ordinal)
            .Replace("strings = \"strings\"", "strings = \"string\"", StringComparison.Ordinal);
        Assert.Equal(2, CountLineDifferences(RealV39Text(), renamed));
        var fx = BuildDoc11Example();

        var result = MetadataReader.Read(fx.GlobalMetadataBytes.ToArray(), LoadSchemaText(renamed));

        Assert.False(result.Diagnostics.HasErrors, string.Join("\n", result.Diagnostics));
        var expected = MetadataReader.Read(fx.GlobalMetadataBytes.ToArray(), LoadSchemaText(RealV39Text())).Unwrap();
        var actual = result.Unwrap();
        Assert.Equal(expected.TypeDefinitions.Length, actual.TypeDefinitions.Length);
        Assert.Equal(
            expected.TypeDefinitions.Select(t => expected.GetString(t.NameIndex)),
            actual.TypeDefinitions.Select(t => actual.GetString(t.NameIndex)));
    }

    [Fact]
    public void Read_SchemaWithoutStringBlobKey_ReportsIL2008_DoesNotThrow()
    {
        var noBlobs = RealV39Text().Replace("strings = \"strings\"", "", StringComparison.Ordinal);
        Assert.NotEqual(RealV39Text(), noBlobs);
        var fx = BuildDoc11Example();

        var result = MetadataReader.Read(fx.GlobalMetadataBytes.ToArray(), LoadSchemaText(noBlobs));

        Assert.False(result.Ok);
        var diag = Assert.Single(result.Diagnostics, d => d.Code == DiagnosticCodes.MalformedSchema);
        Assert.Contains("[blobs].strings", diag.Message, StringComparison.Ordinal);
    }

    private static int CountLineDifferences(string a, string b) =>
        a.Split('\n').Zip(b.Split('\n')).Count(p => p.First != p.Second);

    [Fact]
    public void Read_SchemaStructWithoutTable_ReportsIL2008_DoesNotThrow()
    {
        var noTable = RealV39Text().Replace("table  = \"methods\"\r\n", "", StringComparison.Ordinal)
            .Replace("table  = \"methods\"\n", "", StringComparison.Ordinal);
        Assert.NotEqual(RealV39Text(), noTable);
        var fx = BuildDoc11Example();

        var result = MetadataReader.Read(fx.GlobalMetadataBytes.ToArray(), LoadSchemaText(noTable));

        Assert.False(result.Ok);
        var diag = Assert.Single(result.Diagnostics, d => d.Code == DiagnosticCodes.MalformedSchema);
        Assert.Contains("Il2CppMethodDefinition", diag.Message, StringComparison.Ordinal);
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
