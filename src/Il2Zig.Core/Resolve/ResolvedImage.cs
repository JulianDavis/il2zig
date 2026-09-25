using System.Collections.Immutable;
using Il2Zig.Core.Binary;
using Il2Zig.Core.Binary.Discovery;
using Il2Zig.Core.Metadata;
using Il2Zig.Core.Schema;

namespace Il2Zig.Core.Resolve;

/// <summary>
/// Stage 3's output (doc 03 §3.3): <see cref="MetadataFile"/> and <see cref="PeImage"/> joined —
/// the registration structs located, the field-offset representation known, and every method's code
/// address resolvable on demand.
/// </summary>
public sealed class ResolvedImage
{
    private readonly PeImage _image;
    private readonly MetadataFile _metadata;
    private readonly StructReader _codeGenModuleReader;
    private readonly StructReader _metadataRegistrationReader;
    private readonly StructReader _typeDefinitionSizesReader;
    private readonly TypeImageIndex _typeImageIndex;
    private readonly CodeGenModuleIndex _codeGenModuleIndex;
    private readonly ulong _fieldOffsetsVa;
    private readonly ulong _typeDefinitionsSizesVa;
    private readonly int _instanceSizeFieldOffset;
    private readonly int _staticFieldsSizeFieldOffset;
    private readonly VersionSchema _schema;

    internal ResolvedImage(
        PeImage image,
        MetadataFile metadata,
        ulong codeRegistrationVa,
        ulong metadataRegistrationVa,
        StructReader codeGenModuleReader,
        StructReader metadataRegistrationReader,
        StructReader typeDefinitionSizesReader,
        TypeImageIndex typeImageIndex,
        CodeGenModuleIndex codeGenModuleIndex,
        FieldOffsetMode fieldOffsetMode,
        Confidence discoveryConfidence,
        string discoveryStrategy,
        int executableSectionSampleSize,
        int executableSectionHits,
        int instanceFieldsChecked,
        int fieldsSkippedStaticOrLiteral,
        int fieldOffsetViolations)
    {
        _image = image;
        _metadata = metadata;
        CodeRegistrationVa = codeRegistrationVa;
        MetadataRegistrationVa = metadataRegistrationVa;
        _codeGenModuleReader = codeGenModuleReader;
        _metadataRegistrationReader = metadataRegistrationReader;
        _typeDefinitionSizesReader = typeDefinitionSizesReader;
        _typeImageIndex = typeImageIndex;
        _codeGenModuleIndex = codeGenModuleIndex;
        FieldOffsetMode = fieldOffsetMode;
        DiscoveryConfidence = discoveryConfidence;
        DiscoveryStrategy = discoveryStrategy;
        ExecutableSectionSampleSize = executableSectionSampleSize;
        ExecutableSectionHits = executableSectionHits;
        InstanceFieldsChecked = instanceFieldsChecked;
        FieldsSkippedStaticOrLiteral = fieldsSkippedStaticOrLiteral;
        FieldOffsetViolations = fieldOffsetViolations;

        _fieldOffsetsVa = image.Read<ulong>(metadataRegistrationVa + (ulong)metadataRegistrationReader.Fields[metadataRegistrationReader.IndexOf("fieldOffsets")].Offset);
        _typeDefinitionsSizesVa = image.Read<ulong>(metadataRegistrationVa + (ulong)metadataRegistrationReader.Fields[metadataRegistrationReader.IndexOf("typeDefinitionsSizes")].Offset);
        _instanceSizeFieldOffset = typeDefinitionSizesReader.Fields[typeDefinitionSizesReader.IndexOf("instance_size")].Offset;
        _staticFieldsSizeFieldOffset = typeDefinitionSizesReader.Fields[typeDefinitionSizesReader.IndexOf("static_fields_size")].Offset;
        _schema = metadata.Schema;

        // M-7: metadataRegistration.types[] — the binary-side TypeIndex registry Il2CppTypeDecoder
        // decodes. Read eagerly here, same as fieldOffsets/typeDefinitionsSizes above, rather than
        // re-reading the registration struct on every TypesVa/TypesCount access.
        TypesVa = image.Read<ulong>(metadataRegistrationVa + (ulong)metadataRegistrationReader.Fields[metadataRegistrationReader.IndexOf("types")].Offset);
        TypesCount = image.Read<int>(metadataRegistrationVa + (ulong)metadataRegistrationReader.Fields[metadataRegistrationReader.IndexOf("typesCount")].Offset);
    }

    public MetadataFile Metadata => _metadata;

    public PeImage Binary => _image;

    public ulong CodeRegistrationVa { get; }

    public ulong MetadataRegistrationVa { get; }

    /// <summary>M-7: <c>metadataRegistration.types</c> — the VA of the <c>const Il2CppType* const*</c>
    /// array, <see cref="TypesCount"/> pointers long. Pass to <see cref="Il2CppTypeDecoder.DecodeAll"/>.</summary>
    public ulong TypesVa { get; }

    /// <summary>M-7: <c>metadataRegistration.typesCount</c>.</summary>
    public int TypesCount { get; }

    /// <summary>The schema this image was resolved against — <see cref="Il2CppTypeDecoder"/> needs
    /// it to bind the native structs it reads.</summary>
    public VersionSchema Schema => _schema;

    public FieldOffsetMode FieldOffsetMode { get; }

    /// <summary>How discovery found the registration structs, and how sure it is (doc 05 §5,
    /// doc 03 §3.3).</summary>
    public Confidence DiscoveryConfidence { get; }

    /// <summary><c>"exports"</c> or <c>"data-scan"</c> (doc 10 §4's REGISTRATION section).</summary>
    public string DiscoveryStrategy { get; }

    /// <summary>Doc 05 §5.4 check 4's sample size (up to 64) — published so <c>il2zig inspect</c>
    /// can print the exact spot-check numbers (doc 10 §4).</summary>
    public int ExecutableSectionSampleSize { get; }

    /// <summary>Doc 05 §5.4 check 4's hit count out of <see cref="ExecutableSectionSampleSize"/>.</summary>
    public int ExecutableSectionHits { get; }

    /// <summary>Doc 05 §5.4 check 5: how many instance fields (statics/literals excluded) had
    /// their offset validated — every field of every type with fields, not a sample.</summary>
    public int InstanceFieldsChecked { get; }

    /// <summary>Doc 05 §5.4 check 5: how many fields were excluded as static or literal (const) —
    /// they have no per-instance offset to validate.</summary>
    public int FieldsSkippedStaticOrLiteral { get; }

    /// <summary>Doc 05 §5.4 check 5: how many checked instance fields failed the bound. Always 0 —
    /// a nonzero value here would already have failed <see cref="ImageResolver.Resolve"/>.</summary>
    public int FieldOffsetViolations { get; }

    /// <summary>Every generic method instantiation IL2CPP actually compiled (doc 05 §7.2) — always
    /// empty in M2; see <see cref="GenericMethodInstance"/>'s remarks.</summary>
    public IReadOnlyList<GenericMethodInstance> GenericInstances { get; } = ImmutableArray<GenericMethodInstance>.Empty;

    /// <summary>Doc 05 §7: the code VA of <paramref name="methodDefIndex"/>, or <see langword="null"/>
    /// if it has no code (abstract/interface/extern/icall/stripped — normal, not an error).</summary>
    public ulong? GetMethodVa(int methodDefIndex) =>
        MethodAddressResolver.GetMethodVa(_image, _metadata, _codeGenModuleReader, _typeImageIndex, _codeGenModuleIndex, methodDefIndex);

    /// <summary>Doc 05 §6/§7: the byte offset of field <paramref name="fieldIndexInType"/> (0-based,
    /// within its declaring type) of <paramref name="typeDefIndex"/>, or <see langword="null"/> if
    /// unavailable.</summary>
    public int? GetFieldOffset(int typeDefIndex, int fieldIndexInType)
    {
        if (typeDefIndex < 0 || typeDefIndex >= _metadata.TypeDefinitions.Length)
        {
            return null;
        }

        var type = _metadata.TypeDefinitions[typeDefIndex];
        return FieldOffsetResolver.GetFieldOffset(_image, typeDefIndex, type, _fieldOffsetsVa, FieldOffsetMode, fieldIndexInType);
    }

    /// <summary>Doc 03 §3.3: <c>Il2CppTypeDefinitionSizes.instance_size</c> for
    /// <paramref name="typeDefIndex"/>, or <see langword="null"/> if the binary has no size record
    /// for it.</summary>
    public int? GetTypeSize(int typeDefIndex)
    {
        if (typeDefIndex < 0 || typeDefIndex >= _metadata.TypeDefinitions.Length)
        {
            return null;
        }

        var recordVa = _image.ReadPointer(_typeDefinitionsSizesVa + ((ulong)typeDefIndex * 8));
        return recordVa == 0 ? null : _image.Read<int>(recordVa + (ulong)_instanceSizeFieldOffset);
    }

    /// <summary>Doc 03 §3.3: <c>Il2CppTypeDefinitionSizes.static_fields_size</c> for
    /// <paramref name="typeDefIndex"/>, or <see langword="null"/> if the binary has no size record
    /// for it (M3 slice A2 addition, same shape as <see cref="GetTypeSize"/>).</summary>
    public int? GetStaticFieldsSize(int typeDefIndex)
    {
        if (typeDefIndex < 0 || typeDefIndex >= _metadata.TypeDefinitions.Length)
        {
            return null;
        }

        var recordVa = _image.ReadPointer(_typeDefinitionsSizesVa + ((ulong)typeDefIndex * 8));
        return recordVa == 0 ? null : _image.Read<int>(recordVa + (ulong)_staticFieldsSizeFieldOffset);
    }

    /// <summary>Doc 05 §7.2: how many methods have no resolvable code address, summarised once
    /// (<c>IL2160</c>) rather than per method. Walks every method — O(methods), acceptable for a
    /// one-shot CLI summary; not called in a hot loop.</summary>
    public (int WithCode, int WithoutCode) CountMethodsWithCode()
    {
        var withCode = 0;
        for (var i = 0; i < _metadata.Methods.Length; i++)
        {
            if (GetMethodVa(i) is not null)
            {
                withCode++;
            }
        }

        return (withCode, _metadata.Methods.Length - withCode);
    }
}
