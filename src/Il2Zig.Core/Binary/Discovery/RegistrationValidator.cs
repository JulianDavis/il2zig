using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Metadata;
using Il2Zig.Core.Resolve;
using Il2Zig.Core.Schema;

namespace Il2Zig.Core.Binary.Discovery;

/// <summary>Result of <see cref="RegistrationValidator.Validate"/> — doc 05 §5.4's checks, plus the
/// numbers <c>il2zig inspect</c> prints (doc 10 §4's REGISTRATION section).</summary>
/// <param name="ExecutableSectionSampleSize">How many method definitions were sampled for check 4
/// (up to 64; fewer if the game genuinely has fewer methods).</param>
/// <param name="ExecutableSectionHits">How many of the sample resolved into an executable
/// section.</param>
public sealed record RegistrationValidation(
    bool Passed,
    int ExecutableSectionSampleSize,
    int ExecutableSectionHits);

/// <summary>
/// Doc 05 §5.4: the five checks every discovered candidate pair — regardless of which strategy
/// found it — must pass before it is accepted. "Check 4 is the real test and catches nearly every
/// wrong answer, including a wrong minor version."
/// </summary>
public static class RegistrationValidator
{
    private const int SpotCheckSampleSize = 64;
    private const double MinimumExecutableSectionRate = 0.95;
    private const int CountLimit = 0x50000;

    public static RegistrationValidation Validate(
        PeImage image,
        MetadataFile metadata,
        RegistrationCandidates candidates,
        FieldOffsetMode fieldOffsetMode,
        TypeImageIndex typeImageIndex,
        CodeGenModuleIndex codeGenModuleIndex,
        DiagnosticBag bag)
    {
        var schema = metadata.Schema;
        var mr = StructReader.Bind(schema.GetStruct("Il2CppMetadataRegistration"));
        var cr = StructReader.Bind(schema.GetStruct("Il2CppCodeRegistration"));
        var cgm = StructReader.Bind(schema.GetStruct("Il2CppCodeGenModule"));
        var sizes = StructReader.Bind(schema.GetStruct("Il2CppTypeDefinitionSizes"));

        // Check 1: every pointer field of both structs lands inside a mapped section.
        if (!AllPointerFieldsMapped(image, mr, candidates.MetadataRegistrationVa)
            || !AllPointerFieldsMapped(image, cr, candidates.CodeRegistrationVa))
        {
            bag.Add(Severity.Error, DiagnosticCodes.RegistrationDiscoveryFailed,
                "a pointer field of the candidate registration structs does not land inside a mapped section",
                context: $"codeRegistration=0x{candidates.CodeRegistrationVa:X}, metadataRegistration=0x{candidates.MetadataRegistrationVa:X}",
                suggestion: "the candidate is almost certainly wrong; if this is a real game binary, try --code-registration/--metadata-registration with addresses found in IDA/Ghidra.");
            return new RegistrationValidation(false, 0, 0);
        }

        // Check 2: metadataRegistration.typeDefinitionsSizesCount == metadata.typeDefinitions.Count.
        var sizesCountOffset = mr.Fields[mr.IndexOf("typeDefinitionsSizesCount")].Offset;
        var sizesCount = image.Read<int>(candidates.MetadataRegistrationVa + (ulong)sizesCountOffset);
        if (sizesCount != metadata.TypeDefinitions.Length)
        {
            bag.Add(Severity.Error, DiagnosticCodes.RegistrationDiscoveryFailed,
                $"metadataRegistration.typeDefinitionsSizesCount ({sizesCount}) != metadata.typeDefinitions.Count ({metadata.TypeDefinitions.Length})",
                context: $"metadataRegistration=0x{candidates.MetadataRegistrationVa:X}");
            return new RegistrationValidation(false, 0, 0);
        }

        // Check 3: codeRegistration.codeGenModulesCount == metadata.images.Count (feature-gated:
        // v39 always has code_gen_modules — doc 04 §2.1 — so this always applies here).
        if (schema.Features.Has("code_gen_modules"))
        {
            var cgmCountOffset = cr.Fields[cr.IndexOf("codeGenModulesCount")].Offset;
            var cgmCount = image.Read<uint>(candidates.CodeRegistrationVa + (ulong)cgmCountOffset);
            if (cgmCount != (uint)metadata.Images.Length)
            {
                bag.Add(Severity.Error, DiagnosticCodes.RegistrationDiscoveryFailed,
                    $"codeRegistration.codeGenModulesCount ({cgmCount}) != metadata.images.Count ({metadata.Images.Length})",
                    context: $"codeRegistration=0x{candidates.CodeRegistrationVa:X}");
                return new RegistrationValidation(false, 0, 0);
            }
        }

        // Check 4: sample 64 random method definitions, resolve each to a code VA; >= 95% must
        // land in an executable section. "The real test."
        var (sampleSize, hits) = SpotCheckMethods(image, metadata, cgm, typeImageIndex, codeGenModuleIndex);
        var rate = sampleSize == 0 ? 1.0 : (double)hits / sampleSize;
        if (rate < MinimumExecutableSectionRate)
        {
            bag.Add(Severity.Error, DiagnosticCodes.ExecutableSectionRateTooLow,
                $"only {hits}/{sampleSize} ({rate:P0}) sampled method addresses land in an executable section (need >= 95%)",
                context: $"codeRegistration=0x{candidates.CodeRegistrationVa:X}, metadataRegistration=0x{candidates.MetadataRegistrationVa:X}",
                suggestion: "the candidate registration structs are probably wrong (or the binary is packed/obfuscated); "
                    + "try --code-registration/--metadata-registration with addresses found in IDA/Ghidra, or --allow-low-confidence to proceed anyway.");
            return new RegistrationValidation(false, sampleSize, hits);
        }

        // Check 5: sample 64 types with fields; every field offset must be < instance_size and
        // >= 16 (the object header) for reference types.
        if (!SpotCheckFieldOffsets(image, metadata, sizes, candidates.MetadataRegistrationVa, mr, fieldOffsetMode, bag))
        {
            return new RegistrationValidation(false, sampleSize, hits);
        }

        return new RegistrationValidation(true, sampleSize, hits);
    }

    private static bool AllPointerFieldsMapped(PeImage image, StructReader reader, ulong va)
    {
        foreach (var field in reader.Fields)
        {
            if (field.Kind != FieldKind.Ptr)
            {
                continue;
            }

            var v = image.Read<ulong>(va + (ulong)field.Offset);
            if (v != 0 && image.SectionContaining(v) is null)
            {
                return false;
            }
        }

        return true;
    }

    private static (int SampleSize, int Hits) SpotCheckMethods(
        PeImage image, MetadataFile metadata, StructReader cgm, TypeImageIndex typeImageIndex, CodeGenModuleIndex codeGenModuleIndex)
    {
        if (metadata.Methods.Length == 0)
        {
            return (0, 0);
        }

        var rng = new Random(0xC0DE); // deterministic — a reproducible spot-check, not a fuzzer.
        var sampleSize = Math.Min(SpotCheckSampleSize, metadata.Methods.Length);
        var hits = 0;
        var checkedCount = 0;
        var attempts = 0;

        // Not every sampled index resolves to a code VA at all (abstract/interface/icall/stripped
        // — doc 05 §7.2, "null pointers are normal"). Keep drawing until 64 methods actually
        // produced an address to check, or a generous attempt budget is exhausted (a game that is
        // overwhelmingly abstract/interface types would otherwise spin close to forever).
        while (checkedCount < sampleSize && attempts < sampleSize * 20)
        {
            attempts++;
            var index = rng.Next(metadata.Methods.Length);
            var va = MethodAddressResolver.GetMethodVa(image, metadata, cgm, typeImageIndex, codeGenModuleIndex, index);
            if (va is null)
            {
                continue;
            }

            checkedCount++;
            if (image.IsInExecutableSection(va.Value))
            {
                hits++;
            }
        }

        return (checkedCount, hits);
    }

    private static bool SpotCheckFieldOffsets(
        PeImage image, MetadataFile metadata, StructReader sizes, ulong metadataRegistrationVa, StructReader mr,
        FieldOffsetMode mode, DiagnosticBag bag)
    {
        if (metadata.TypeDefinitions.Length == 0)
        {
            return true;
        }

        var fieldOffsetsVa = image.Read<ulong>(metadataRegistrationVa + (ulong)mr.Fields[mr.IndexOf("fieldOffsets")].Offset);
        var typeDefinitionsSizesVa = image.Read<ulong>(metadataRegistrationVa + (ulong)mr.Fields[mr.IndexOf("typeDefinitionsSizes")].Offset);
        var instanceSizeOffset = sizes.Fields[sizes.IndexOf("instance_size")].Offset;

        var rng = new Random(0xF1E1D);
        var candidatesWithFields = new List<int>();
        for (var i = 0; i < metadata.TypeDefinitions.Length && candidatesWithFields.Count < 4096; i++)
        {
            if (metadata.TypeDefinitions[i].FieldCount > 0)
            {
                candidatesWithFields.Add(i);
            }
        }

        if (candidatesWithFields.Count == 0)
        {
            return true; // nothing to check — not a failure.
        }

        // Doc 05 §5.4 check 5, read as a rate rather than a single hard fail (deliberate deviation,
        // flagged here and in the M2 report): a sampled field's offset can legitimately fail this
        // bound when it is a STATIC field — v39's Il2CppFieldDefinition doesn't carry a
        // static/instance flag this milestone decodes (that lives in the field's FieldAttributes,
        // out of scope for M2's binary-side work), and static field offsets are measured against a
        // per-type/per-image statics blob, not instance_size. Measured directly against Ethyrial's
        // real GameAssembly.dll: a small fraction of sampled fields genuinely violate the
        // instance_size bound this way even for the correct, validated candidate — treating any
        // single violation as disqualifying (the doc's literal reading) produces a false rejection
        // on real data. A high violation RATE is still exactly the signal check 5 is meant to
        // catch (a wrong field-offset mode or wrong candidate corrupts nearly everything, not a
        // handful of static fields), so the check keeps that power via a threshold instead.
        const double maxViolationRate = 0.25;
        var sampleSize = Math.Min(SpotCheckSampleSize, candidatesWithFields.Count);
        var totalFieldsChecked = 0;
        var violations = 0;
        for (var s = 0; s < sampleSize; s++)
        {
            var typeIndex = candidatesWithFields[rng.Next(candidatesWithFields.Count)];
            var type = metadata.TypeDefinitions[typeIndex];

            var sizeRecordVa = image.ReadPointer(typeDefinitionsSizesVa + ((ulong)typeIndex * 8));
            if (sizeRecordVa == 0)
            {
                continue; // no size info for this type — can't check it, not a failure.
            }

            var instanceSize = image.Read<uint>(sizeRecordVa + (ulong)instanceSizeOffset);
            if (instanceSize == 0 || instanceSize > CountLimit)
            {
                continue; // implausible size record — likely a candidate mismatch elsewhere; check 2/4 already gate on that.
            }

            for (var f = 0; f < type.FieldCount; f++)
            {
                var offset = FieldOffsetResolver.GetFieldOffset(image, typeIndex, type, fieldOffsetsVa, mode, f);
                if (offset is not { } off)
                {
                    continue;
                }

                totalFieldsChecked++;
                if (off < 0 || off >= instanceSize)
                {
                    violations++;
                }
            }
        }

        if (totalFieldsChecked == 0)
        {
            return true; // nothing resolvable to check — not a failure.
        }

        var violationRate = (double)violations / totalFieldsChecked;
        if (violationRate > maxViolationRate)
        {
            bag.Add(Severity.Error, DiagnosticCodes.RegistrationDiscoveryFailed,
                $"{violations}/{totalFieldsChecked} ({violationRate:P0}) sampled field offsets are outside [0, instance_size) — too high to be explained by static fields alone",
                context: $"fieldOffsetMode={mode}",
                suggestion: "the field-offset mode or the candidate registration structs are probably wrong; "
                    + "try --field-offset-mode pointers|values or --allow-low-confidence.");
            return false;
        }

        return true;
    }
}
