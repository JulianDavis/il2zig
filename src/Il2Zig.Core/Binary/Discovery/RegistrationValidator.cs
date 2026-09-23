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
/// <param name="InstanceFieldsChecked">Check 5: how many instance fields (statics/literals
/// excluded) had their offset validated against <c>[0, instance_size)</c> — every field of every
/// type with fields, not a sample (see <see cref="RegistrationValidator.SpotCheckFieldOffsets"/>'s
/// remarks for why this one check is exhaustive rather than sampled).</param>
/// <param name="FieldsSkippedStaticOrLiteral">Check 5: how many fields were excluded as static or
/// literal (const) — doc 05 §5.4 originally didn't distinguish these, but they have no per-instance
/// offset to validate at all.</param>
/// <param name="FieldOffsetViolations">Check 5: how many checked instance fields failed the bound.
/// Zero tolerance — doc 05 §5.4 says "must be", not "usually is".</param>
public sealed record RegistrationValidation(
    bool Passed,
    int ExecutableSectionSampleSize,
    int ExecutableSectionHits,
    int InstanceFieldsChecked = 0,
    int FieldsSkippedStaticOrLiteral = 0,
    int FieldOffsetViolations = 0);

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

        // Check 5: every instance field's offset must be in [0, instance_size), and >= 16 (the
        // object header, ADR-0005) for reference types. Static/literal fields are excluded — they
        // have no per-instance offset at all.
        var fieldCheck = SpotCheckFieldOffsets(image, metadata, sizes, candidates.MetadataRegistrationVa, mr, fieldOffsetMode, bag);
        if (!fieldCheck.Passed)
        {
            return new RegistrationValidation(false, sampleSize, hits,
                fieldCheck.Checked, fieldCheck.Skipped, fieldCheck.Violations);
        }

        return new RegistrationValidation(true, sampleSize, hits,
            fieldCheck.Checked, fieldCheck.Skipped, fieldCheck.Violations);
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

    private sealed record FieldCheckResult(bool Passed, int Checked, int Skipped, int Violations);

    /// <summary>
    /// Doc 05 §5.4 check 5, done properly rather than tolerated statistically (coordinator review
    /// round 1 finding): a sampled field's offset previously appeared to "fail" the
    /// <c>[0, instance_size)</c> bound at a small but nonzero rate even on the correct, validated
    /// candidate — but that was never a real ambiguity in the check, it was this code not knowing
    /// which fields were static/literal (no per-instance offset at all) and checking them anyway.
    /// With that distinction available (<see cref="Il2CppTypeBits"/>), every INSTANCE field's offset
    /// is checked with zero tolerance, exactly as doc 05 §5.4 states ("must be"), and the
    /// reference-type lower bound (<c>&gt;= 16</c>, the object header) the doc's check 5 also
    /// specifies — previously unimplemented — is checked too, decided from the declaring type's own
    /// <c>valuetype</c> bit rather than by name.
    /// </summary>
    /// <remarks>
    /// Exhaustive, not sampled: doc 05 §5.4 says "sample 64 types with fields", but every field of
    /// every type is cheap here (one pointer chase and one bitfield read per field; ~90k fields on
    /// the real target game runs in well under the 5 s discovery budget) and a full pass is strictly
    /// more thorough than any sample — there is no reason to leave detection power on the table once
    /// the check no longer needs the "statistical tolerance" a sample was partly compensating for.
    /// </remarks>
    private static FieldCheckResult SpotCheckFieldOffsets(
        PeImage image, MetadataFile metadata, StructReader sizes, ulong metadataRegistrationVa, StructReader mr,
        FieldOffsetMode mode, DiagnosticBag bag)
    {
        if (metadata.TypeDefinitions.Length == 0)
        {
            return new FieldCheckResult(true, 0, 0, 0);
        }

        var fieldOffsetsVa = image.Read<ulong>(metadataRegistrationVa + (ulong)mr.Fields[mr.IndexOf("fieldOffsets")].Offset);
        var typeDefinitionsSizesVa = image.Read<ulong>(metadataRegistrationVa + (ulong)mr.Fields[mr.IndexOf("typeDefinitionsSizes")].Offset);
        var typesVa = image.Read<ulong>(metadataRegistrationVa + (ulong)mr.Fields[mr.IndexOf("types")].Offset);
        var instanceSizeOffset = sizes.Fields[sizes.IndexOf("instance_size")].Offset;
        var typeBitsLayout = metadata.Schema.Features.GetEnum("type_bits_layout");

        var checkedCount = 0;
        var skipped = 0;
        var violations = 0;
        const int maxReportedViolations = 10;
        var reportedViolations = new List<string>();

        for (var typeIndex = 0; typeIndex < metadata.TypeDefinitions.Length; typeIndex++)
        {
            var type = metadata.TypeDefinitions[typeIndex];
            if (type.FieldCount == 0)
            {
                continue;
            }

            var sizeRecordVa = image.ReadPointer(typeDefinitionsSizesVa + ((ulong)typeIndex * 8));
            if (sizeRecordVa == 0)
            {
                continue; // no size info for this type — can't check it, not a failure.
            }

            var instanceSize = image.Read<uint>(sizeRecordVa + (ulong)instanceSizeOffset);
            if (instanceSize > CountLimit)
            {
                continue; // implausible size record — likely a candidate mismatch elsewhere; check 2/4 already gate on that.
            }

            // instance_size == 0 is not "no fields" — it's IL2CPP's answer for a type whose real
            // per-instance layout doesn't exist yet: an open generic type definition (confirmed
            // against the real game: every instance_size==0 case hit here has
            // genericContainerIndex != -1) has fields declared, and each field's fieldOffsets entry
            // is a small SYMBOLIC offset meaningful only once combined with a concrete
            // instantiation's own layout (Il2CppGenericClass), not a real instance offset to bound
            // against this type definition's own (absent) instance_size. There is nothing to check
            // here — skip, don't fail.
            if (instanceSize == 0)
            {
                continue;
            }

            // The declaring type's own reference/value-type-ness (doc 05 §5.4: ">= 16 for reference
            // types") — decided once per type, from byvalTypeIndex's Il2CppType, not by name.
            var declaringTypeIsReferenceType = false;
            if (type.ByvalTypeIndex >= 0)
            {
                var byvalTypeVa = image.ReadPointer(typesVa + ((ulong)type.ByvalTypeIndex * 8));
                if (byvalTypeVa != 0 && image.SectionContaining(byvalTypeVa) is not null)
                {
                    var (_, valueType) = Il2CppTypeBits.Decode(image, byvalTypeVa, typeBitsLayout);
                    declaringTypeIsReferenceType = !valueType;
                }
            }

            for (var f = 0; f < type.FieldCount; f++)
            {
                var globalFieldIndex = type.FieldStart + f;
                if (globalFieldIndex < 0 || globalFieldIndex >= metadata.Fields.Length)
                {
                    continue;
                }

                var fieldTypeIndex = metadata.Fields[globalFieldIndex].TypeIndex;
                if (fieldTypeIndex < 0)
                {
                    continue;
                }

                var fieldTypeVa = image.ReadPointer(typesVa + ((ulong)fieldTypeIndex * 8));
                if (fieldTypeVa == 0 || image.SectionContaining(fieldTypeVa) is null)
                {
                    continue; // can't decode this field's attrs — not enough information, not a violation.
                }

                var (attrs, _) = Il2CppTypeBits.Decode(image, fieldTypeVa, typeBitsLayout);
                if (Il2CppTypeBits.IsStaticOrLiteral(attrs))
                {
                    // Static/literal fields (including [ThreadStatic] ones, which IL2CPP still
                    // marks Static — there is no separate FieldAttributes bit for ThreadStatic,
                    // it's a custom attribute in ECMA-335) have no per-instance storage offset in
                    // this array at all; whatever sentinel or thread-static-blob offset is sitting
                    // there is simply never read.
                    skipped++;
                    continue;
                }

                var offset = FieldOffsetResolver.GetFieldOffset(image, typeIndex, type, fieldOffsetsVa, mode, f);
                if (offset is not { } off)
                {
                    continue;
                }

                checkedCount++;
                var lowerBound = declaringTypeIsReferenceType ? 16 : 0;
                if (off < lowerBound || off >= instanceSize)
                {
                    violations++;
                    if (reportedViolations.Count < maxReportedViolations)
                    {
                        reportedViolations.Add(
                            $"typeIndex={typeIndex} field={f} offset={off} bound=[{lowerBound}, {instanceSize}) refType={declaringTypeIsReferenceType}");
                    }
                }
            }
        }

        if (violations > 0)
        {
            bag.Add(Severity.Error, DiagnosticCodes.RegistrationDiscoveryFailed,
                $"{violations}/{checkedCount} instance field offsets are outside their required bound (zero tolerance, doc 05 §5.4 check 5)",
                context: $"fieldOffsetMode={mode}; examples: {string.Join("; ", reportedViolations)}",
                suggestion: "the field-offset mode or the candidate registration structs are probably wrong; "
                    + "try --field-offset-mode pointers|values or --allow-low-confidence.");
            return new FieldCheckResult(false, checkedCount, skipped, violations);
        }

        return new FieldCheckResult(true, checkedCount, skipped, violations);
    }
}
