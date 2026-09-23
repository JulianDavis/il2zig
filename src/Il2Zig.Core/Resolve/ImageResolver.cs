using Il2Zig.Core.Binary;
using Il2Zig.Core.Binary.Discovery;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Metadata;
using Il2Zig.Core.Schema;
using DiagnosticCodes = Il2Zig.Core.Binary.DiagnosticCodes;

namespace Il2Zig.Core.Resolve;

/// <summary>Options for <see cref="ImageResolver.Resolve"/>. Empty defaults run the full pipeline:
/// discovery (doc 05 §5.1 then §5.2), field-offset mode detection (§6), validation (§5.4).</summary>
/// <param name="ForcedFieldOffsetMode">
/// <c>--field-offset-mode pointers|values</c> (doc 10 §2) — skips both heuristics in §6 entirely
/// when set.
/// </param>
public readonly record struct ResolveOptions(FieldOffsetMode? ForcedFieldOffsetMode = null);

/// <summary>
/// Stage 3's entry point (doc 03 §1): joins <see cref="MetadataFile"/> and <see cref="PeImage"/>
/// into a <see cref="ResolvedImage"/>. Runs discovery (doc 05 §5) in descending confidence order —
/// exports, then the data scan — stopping at the first candidate that survives validation (§5.4).
/// </summary>
public static class ImageResolver
{
    public static Result<ResolvedImage> Resolve(MetadataFile metadata, PeImage image, ResolveOptions options = default)
    {
        var bag = new DiagnosticBag();
        var schema = metadata.Schema;

        var tried = new List<string>();

        var candidates = ExportsStrategy.TryFind(image);
        if (candidates is not null)
        {
            tried.Add("exports (found g_CodeRegistration/g_MetadataRegistration)");
        }
        else
        {
            tried.Add("exports (no g_CodeRegistration)");
            candidates = DataScanStrategy.TryFind(image, metadata);
            tried.Add(candidates is not null
                ? "data scan (found a self-consistent candidate)"
                : $"data scan (0 candidates matched codeGenModulesCount={metadata.Images.Length} across the data sections)");
        }

        if (candidates is null)
        {
            AddDiscoveryFailure(bag, tried);
            return Result.Failure<ResolvedImage>(bag);
        }

        var mr = StructReader.Bind(schema.GetStruct("Il2CppMetadataRegistration"));
        var cr = StructReader.Bind(schema.GetStruct("Il2CppCodeRegistration"));
        var cgm = StructReader.Bind(schema.GetStruct("Il2CppCodeGenModule"));
        var sizes = StructReader.Bind(schema.GetStruct("Il2CppTypeDefinitionSizes"));

        var fieldOffsetsCountOffset = mr.Fields[mr.IndexOf("fieldOffsetsCount")].Offset;
        var fieldOffsetsVaOffset = mr.Fields[mr.IndexOf("fieldOffsets")].Offset;
        var fieldOffsetsCount = image.Read<int>(candidates.MetadataRegistrationVa + (ulong)fieldOffsetsCountOffset);
        var fieldOffsetsVa = image.Read<ulong>(candidates.MetadataRegistrationVa + (ulong)fieldOffsetsVaOffset);

        var fieldOffsetMode = FieldOffsetModeDetector.Detect(image, fieldOffsetsVa, fieldOffsetsCount, bag, options.ForcedFieldOffsetMode);
        if (fieldOffsetMode is null)
        {
            // IL2150 already added by the detector.
            return Result.Failure<ResolvedImage>(bag);
        }

        var typeImageIndex = TypeImageIndex.Build(metadata);
        var codeGenModuleIndex = CodeGenModuleIndex.Build(image, cr, cgm, candidates.CodeRegistrationVa);

        var validation = RegistrationValidator.Validate(image, metadata, candidates, fieldOffsetMode.Value, typeImageIndex, codeGenModuleIndex, bag);
        if (!validation.Passed)
        {
            return Result.Failure<ResolvedImage>(bag);
        }

        var resolved = new ResolvedImage(
            image, metadata,
            candidates.CodeRegistrationVa, candidates.MetadataRegistrationVa,
            cgm, mr, sizes,
            typeImageIndex, codeGenModuleIndex,
            fieldOffsetMode.Value, candidates.Confidence, candidates.StrategyName,
            validation.ExecutableSectionSampleSize, validation.ExecutableSectionHits,
            validation.InstanceFieldsChecked, validation.FieldsSkippedStaticOrLiteral, validation.FieldOffsetViolations);

        var (withCode, withoutCode) = resolved.CountMethodsWithCode();
        bag.Add(Severity.Info, DiagnosticCodes.MethodsWithNoCodeSummary,
            $"{withoutCode:N0} of {metadata.Methods.Length:N0} methods have no code (abstract/interface/icall/stripped)",
            context: $"{withCode:N0} methods resolved to a code address");

        return Result.Success(resolved, bag);
    }

    private static void AddDiscoveryFailure(DiagnosticBag bag, List<string> tried)
    {
        bag.Add(Severity.Error, DiagnosticCodes.RegistrationDiscoveryFailed,
            "could not locate IL2CPP registration structures.",
            context: string.Join("; ", tried),
            suggestion: "this usually means the binary is packed or the registration structs are obfuscated. "
                + "Find the addresses in IDA/Ghidra and pass --code-registration <VA> --metadata-registration <VA>.");
    }
}
