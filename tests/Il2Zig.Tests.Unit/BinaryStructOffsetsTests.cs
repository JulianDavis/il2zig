using Il2Zig.Core.Metadata;
using Il2Zig.Core.Schema;
using Il2Zig.Fixtures.Layout;

namespace Il2Zig.Tests.Unit;

/// <summary>
/// Doc 05 §8 B-3's schema-comparison requirement: the offsets/sizes <see cref="StructReader.Bind"/>
/// computes from <c>schemas/v39.toml</c>'s <c>layout = "native"</c> structs must equal the
/// independently hand-typed constants in <see cref="Il2CppCodeRegistrationRecord"/> et al.
/// (<c>tests/Il2Zig.Fixtures/Layout/BinaryStructs.cs</c>), which were transcribed by hand, directly
/// from Unity 6000.3.11f1's own header, under standard MSVC x64 struct layout rules.
/// </summary>
/// <remarks>
/// This is agreement between two independent derivations of the same header — <b>not proof</b> that
/// either is correct. The actual proof is the real-game discovery run (doc 05 §5): finding
/// <c>Il2CppCodeRegistration</c>/<c>Il2CppMetadataRegistration</c> in Ethyrial's <c>GameAssembly.dll</c>
/// and having every validation check (doc 05 §5.4) pass against real data. See
/// <see cref="RealGameDiscoveryTests"/> for that half.
/// </remarks>
public class BinaryStructOffsetsTests
{
    private static VersionSchema LoadV39()
    {
        var text = File.ReadAllText(Path.Combine(TestPaths.SchemasDirectory, "v39.toml"));
        return SchemaLoader.Load(text, "v39.toml").Unwrap();
    }

    [Fact]
    public void Il2CppCodeRegistration_MatchesHandTypedLayout()
    {
        var reader = StructReader.Bind(LoadV39().GetStruct("Il2CppCodeRegistration"));

        Assert.Equal(Il2CppCodeRegistrationRecord.Size, reader.Size);
        Assert.Equal(Il2CppCodeRegistrationRecord.CodeGenModulesCountOffset, reader.Fields[reader.IndexOf("codeGenModulesCount")].Offset);
        Assert.Equal(Il2CppCodeRegistrationRecord.CodeGenModulesOffset, reader.Fields[reader.IndexOf("codeGenModules")].Offset);
    }

    [Fact]
    public void Il2CppMetadataRegistration_MatchesHandTypedLayout()
    {
        var reader = StructReader.Bind(LoadV39().GetStruct("Il2CppMetadataRegistration"));

        Assert.Equal(Il2CppMetadataRegistrationRecord.Size, reader.Size);
        Assert.Equal(Il2CppMetadataRegistrationRecord.TypesCountOffset, reader.Fields[reader.IndexOf("typesCount")].Offset);
        Assert.Equal(Il2CppMetadataRegistrationRecord.TypesOffset, reader.Fields[reader.IndexOf("types")].Offset);
        Assert.Equal(Il2CppMetadataRegistrationRecord.FieldOffsetsCountOffset, reader.Fields[reader.IndexOf("fieldOffsetsCount")].Offset);
        Assert.Equal(Il2CppMetadataRegistrationRecord.FieldOffsetsOffset, reader.Fields[reader.IndexOf("fieldOffsets")].Offset);
        Assert.Equal(Il2CppMetadataRegistrationRecord.TypeDefinitionsSizesCountOffset, reader.Fields[reader.IndexOf("typeDefinitionsSizesCount")].Offset);
        Assert.Equal(Il2CppMetadataRegistrationRecord.TypeDefinitionsSizesOffset, reader.Fields[reader.IndexOf("typeDefinitionsSizes")].Offset);
    }

    [Fact]
    public void Il2CppCodeGenModule_MatchesHandTypedLayout()
    {
        var reader = StructReader.Bind(LoadV39().GetStruct("Il2CppCodeGenModule"));

        Assert.Equal(Il2CppCodeGenModuleRecord.Size, reader.Size);
        Assert.Equal(Il2CppCodeGenModuleRecord.ModuleNameOffset, reader.Fields[reader.IndexOf("moduleName")].Offset);
        Assert.Equal(Il2CppCodeGenModuleRecord.MethodPointerCountOffset, reader.Fields[reader.IndexOf("methodPointerCount")].Offset);
        Assert.Equal(Il2CppCodeGenModuleRecord.MethodPointersOffset, reader.Fields[reader.IndexOf("methodPointers")].Offset);
        Assert.Equal(Il2CppCodeGenModuleRecord.MetadataRegistrationOffset, reader.Fields[reader.IndexOf("metadataRegistration")].Offset);
        Assert.Equal(Il2CppCodeGenModuleRecord.CodeRegistrationOffset, reader.Fields[reader.IndexOf("codeRegistration")].Offset);
    }

    [Fact]
    public void Il2CppTypeDefinitionSizes_MatchesHandTypedLayout()
    {
        var reader = StructReader.Bind(LoadV39().GetStruct("Il2CppTypeDefinitionSizes"));

        Assert.Equal(Il2CppTypeDefinitionSizesRecord.Size, reader.Size);
        Assert.Equal(Il2CppTypeDefinitionSizesRecord.InstanceSizeOffset, reader.Fields[reader.IndexOf("instance_size")].Offset);
        Assert.Equal(Il2CppTypeDefinitionSizesRecord.NativeSizeOffset, reader.Fields[reader.IndexOf("native_size")].Offset);
        Assert.Equal(Il2CppTypeDefinitionSizesRecord.StaticFieldsSizeOffset, reader.Fields[reader.IndexOf("static_fields_size")].Offset);
        Assert.Equal(Il2CppTypeDefinitionSizesRecord.ThreadStaticFieldsSizeOffset, reader.Fields[reader.IndexOf("thread_static_fields_size")].Offset);
    }

    [Fact]
    public void Il2CppTokenAdjustorThunkPair_IsSixteenBytes_TokenThenPointer()
    {
        // No independent hand-typed constant exists for this one (B-9 is out of scope; BinaryStructs.cs
        // doesn't declare a record for it) — asserted directly against il2cpp-class-internals.h
        // lines ~573-577 instead: { uint32_t token; Il2CppMethodPointer adjustorThunk; }.
        var reader = StructReader.Bind(LoadV39().GetStruct("Il2CppTokenAdjustorThunkPair"));

        Assert.Equal(0, reader.Fields[reader.IndexOf("token")].Offset);
        Assert.Equal(8, reader.Fields[reader.IndexOf("adjustorThunk")].Offset); // aligned up from 4 to 8 for the pointer
        Assert.Equal(16, reader.Size);
    }

    [Fact]
    public void NativeLayout_UnknownValue_FailsWithIL2008()
    {
        var toml = """
            [meta]
            version = "39"
            derived_from = "manual"
            source_note = "test"

            [header]
            entry = "offset_size_count"
            fields = []

            [struct.Bad]
            layout = "packed-but-misspelled"
            fields = [ { name = "a", type = "u32" } ]
            """;

        var result = SchemaLoader.Load(toml, "test.toml");
        Assert.False(result.Ok);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.MalformedSchema);
    }
}
