using Il2Zig.Core.Metadata;
using Il2Zig.Core.Schema;

namespace Il2Zig.Core.Binary.Discovery;

/// <summary>
/// Strategy B (doc 05 §5.2) — the workhorse. Scans every 8-byte-aligned position in the data
/// sections and tests whether the bytes there form a struct whose count fields match what the
/// metadata already told us to expect: <c>typeDefinitionsSizesCount == typeDefinitions.Count</c>
/// for <c>Il2CppMetadataRegistration</c>, <c>codeGenModulesCount == images.Count</c> for
/// <c>Il2CppCodeRegistration</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Zero per-candidate allocation.</b> Every field read in the hot loop goes through
/// <see cref="PeImage.Read{T}"/> at a precomputed byte offset (from <see cref="StructReader.Bind"/>,
/// called once before the scan starts, not per candidate) — never through
/// <see cref="StructReader.ReadUnsigned"/>/<see cref="StructReader.ReadSigned"/>, which take a
/// <see cref="ReadOnlySpan{Byte}"/> and would force a <see cref="PeImage.Slice"/> allocation per
/// field per candidate. This mirrors the fix doc 05 §5.2 calls out by name ("do not allocate per
/// candidate") and that <c>PeImage.Read&lt;T&gt;</c>'s own remarks document as "coordinator review
/// finding 1."
/// </para>
/// <para>
/// <b>Two independent single passes, not one loop testing both structs at every VA.</b> The
/// <c>Il2CppCodeRegistration</c> pass additionally verifies doc 05 §5.2's third signal — "(v27+)
/// <c>codeGenModules[i]-&gt;codeRegistration</c> points back at the candidate itself" — the moment a
/// count match is found, which is rare enough (in practice: at most a handful of times per binary)
/// that doing it inline costs nothing measurable. Splitting the two structs into separate passes
/// (rather than testing both struct shapes at every aligned address in one loop) keeps each pass's
/// per-iteration work to the cheapest possible single comparison for the overwhelming majority of
/// addresses that don't match, at the cost of scanning the data sections twice — a few extra
/// seconds at most on a 400 MB binary, well inside the &lt; 5 s / doc 05 §8 B-3 budscript.
/// </para>
/// <para>
/// <b><c>fieldOffsetsCount</c>'s expected value is relaxed, deliberately, from doc 05 §5.2's
/// literal pseudocode.</b> The doc's worked example compares
/// <c>Il2CppMetadataRegistration.fieldOffsetsCount</c> against
/// <c>metadata.typeDefinitions.Count</c> unconditionally. That is exactly right for
/// <c>FieldOffsetMode.Pointers</c> (one pointer slot per type), but the fixture forge's
/// <c>FieldOffsetMode.Values</c> fixtures — and real IL2CPP builds using the flat
/// <c>int32_t*</c> representation (doc 05 §6) — size the array by total field count instead. This
/// scan accepts either <c>typeDefinitions.Count</c> or <c>fields.Count</c> so both real-world
/// shapes are discoverable; which one actually matched is not decided here (that is
/// <see cref="Resolve.FieldOffsetModeDetector"/>'s job, §6). Flagged here because it is a real
/// deviation from the doc's literal text, not an oversight.
/// </para>
/// </remarks>
public static class DataScanStrategy
{
    /// <summary>Doc 05 §5.2: "any count field is negative or &gt; LIMIT" — a coarse sanity ceiling
    /// no real Unity game gets remotely close to, used to reject obviously-wrong candidates cheaply
    /// before any pointer chase.</summary>
    private const int CountLimit = 0x50000;

    public static RegistrationCandidates? TryFind(PeImage image, MetadataFile metadata)
    {
        var schema = metadata.Schema;
        var mr = StructReader.Bind(schema.GetStruct("Il2CppMetadataRegistration"));
        var cr = StructReader.Bind(schema.GetStruct("Il2CppCodeRegistration"));
        var cgm = StructReader.Bind(schema.GetStruct("Il2CppCodeGenModule"));

        var imageNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var img in metadata.Images)
        {
            imageNames.Add(metadata.GetString(img.NameIndex));
        }

        var metaRegVa = FindMetadataRegistration(image, metadata, mr);
        var codeRegVa = FindCodeRegistration(image, metadata, cr, cgm, imageNames);

        if (metaRegVa is null || codeRegVa is null)
        {
            return null;
        }

        return new RegistrationCandidates(codeRegVa.Value, metaRegVa.Value, Confidence.High, "data-scan");
    }

    private static ulong? FindMetadataRegistration(PeImage image, MetadataFile metadata, StructReader mr)
    {
        var typeDefCount = metadata.TypeDefinitions.Length;
        var fieldCount = metadata.Fields.Length;

        var offSizesCount = mr.Fields[mr.IndexOf("typeDefinitionsSizesCount")].Offset;
        var offFieldOffsetsCount = mr.Fields[mr.IndexOf("fieldOffsetsCount")].Offset;
        var offTypes = mr.Fields[mr.IndexOf("types")].Offset;
        var offTypesCount = mr.Fields[mr.IndexOf("typesCount")].Offset;
        var offTypeDefSizes = mr.Fields[mr.IndexOf("typeDefinitionsSizes")].Offset;
        var offFieldOffsets = mr.Fields[mr.IndexOf("fieldOffsets")].Offset;
        var sizesReader = StructReader.Bind(metadata.Schema.GetStruct("Il2CppTypeDefinitionSizes"));
        var offInstanceSize = sizesReader.Fields[sizesReader.IndexOf("instance_size")].Offset;

        foreach (var candidate in ScanAlignedPositions(image, mr.Size))
        {
            var sizesCount = image.Read<int>(candidate + (ulong)offSizesCount);
            if (sizesCount != typeDefCount)
            {
                continue;
            }

            var fieldOffsetsCount = image.Read<int>(candidate + (ulong)offFieldOffsetsCount);
            if (fieldOffsetsCount != typeDefCount && fieldOffsetsCount != fieldCount)
            {
                continue;
            }

            var typesCount = image.Read<int>(candidate + (ulong)offTypesCount);
            if (typesCount < 0 || typesCount > CountLimit)
            {
                continue;
            }

            var typeDefSizesArrayVa = image.Read<ulong>(candidate + (ulong)offTypeDefSizes);
            if (!LooksLikeMappedPointer(image, image.Read<ulong>(candidate + (ulong)offTypes))
                || !LooksLikeMappedPointer(image, typeDefSizesArrayVa)
                || !LooksLikeMappedPointer(image, image.Read<ulong>(candidate + (ulong)offFieldOffsets)))
            {
                continue;
            }

            // Extra confirmation beyond doc 05 §5.2's literal pseudocode: dereference the first few
            // typeDefinitionsSizes entries (Il2CppTypeDefinitionSizes** — one pointer per type) and
            // check they yield a plausible instance_size. `sizesCount == typeDefinitions.Count`
            // alone is a strong signal on a 90 MB real binary where that count is a specific,
            // essentially-unique five- or six-digit number, but on a small synthetic fixture a
            // count like "5" or "9" can coincidentally match unrelated bytes elsewhere in the file
            // — this two-level pointer chase is cheap and collapses that false-positive rate back
            // down, without changing behaviour on a real game (a garbage candidate essentially never
            // survives it).
            if (typeDefSizesArrayVa != 0 && !LooksLikeRealTypeDefinitionSizes(image, typeDefSizesArrayVa, sizesCount, offInstanceSize))
            {
                continue;
            }

            return candidate;
        }

        return null;
    }

    /// <summary>Dereferences up to 8 entries of a candidate <c>typeDefinitionsSizes</c> array
    /// (<c>Il2CppTypeDefinitionSizes**</c>) and checks each non-null entry yields a plausible
    /// <c>instance_size</c> — see the call site's remarks for why this exists.</summary>
    private static bool LooksLikeRealTypeDefinitionSizes(PeImage image, ulong arrayVa, int count, int instanceSizeOffset)
    {
        var sampleLimit = Math.Min(count, 8);
        var checkedAny = false;
        try
        {
            for (var i = 0; i < sampleLimit; i++)
            {
                var recordVa = image.ReadPointer(arrayVa + ((ulong)i * 8));
                if (recordVa == 0)
                {
                    continue;
                }

                if (image.SectionContaining(recordVa) is null)
                {
                    return false;
                }

                // instance_size == 0 is legitimate (interfaces, static-only types, <Module>) — only
                // an implausibly huge value disqualifies the candidate.
                var instanceSize = image.Read<uint>(recordVa + (ulong)instanceSizeOffset);
                if (instanceSize > CountLimit)
                {
                    return false;
                }

                checkedAny = true;
            }
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }

        return checkedAny; // at least one real, plausible record — not every type is nullable.
    }

    private static ulong? FindCodeRegistration(PeImage image, MetadataFile metadata, StructReader cr, StructReader cgm, HashSet<string> imageNames)
    {
        var imageCount = metadata.Images.Length;
        var offCgmCount = cr.Fields[cr.IndexOf("codeGenModulesCount")].Offset;
        var offCgm = cr.Fields[cr.IndexOf("codeGenModules")].Offset;
        var offCgmCodeReg = cgm.Fields[cgm.IndexOf("codeRegistration")].Offset;
        var offCgmModuleName = cgm.Fields[cgm.IndexOf("moduleName")].Offset;

        foreach (var candidate in ScanAlignedPositions(image, cr.Size))
        {
            var cgmCount = image.Read<uint>(candidate + (ulong)offCgmCount);
            if (cgmCount != (uint)imageCount || cgmCount > CountLimit)
            {
                continue;
            }

            var cgmArrayVa = image.Read<ulong>(candidate + (ulong)offCgm);
            if (cgmArrayVa == 0 || image.IsInExecutableSection(cgmArrayVa) || image.SectionContaining(cgmArrayVa) is null)
            {
                continue;
            }

            if (cgmCount == 0)
            {
                return candidate; // degenerate but structurally valid (no images ⇒ no modules to check).
            }

            // Doc 05 §5.2's signals 2 and 3, evaluated together. A count-match this far in is
            // already rare, so the extra pointer-chases below are cheap in aggregate; any
            // out-of-range read means the "array" pointer doesn't actually have cgmCount*8 real
            // bytes behind it — exactly the kind of plausible-garbage candidate doc 03 §4.3 warns
            // about, so it is a rejection, not a crash.
            //
            // Signal 3 (codeGenModules[i]->codeRegistration self-reference) is checked when
            // present, but is NOT required: il2cpp-class-internals.h documents both back-pointer
            // fields as "Per-assembly mode only", and measured against Ethyrial: Echoes of Yore's
            // real GameAssembly.dll, every module's codeRegistration back-pointer is 0 — this build
            // was not compiled in per-assembly mode, so the doc's "eliminates false positives
            // entirely" signal simply isn't available on this (and presumably most normal, non
            // per-assembly-mode) retail builds. Falling back to signal 2 (moduleName matches a real
            // image name) as the confirming check, since it is always available, is a deliberate,
            // measured deviation from the doc's literal text — flagged here and in the M2 report.
            var sampleLimit = (int)Math.Min(cgmCount, 32);
            var nameMatches = 0;
            var sampled = 0;
            var anySelfRefNonZero = false;
            var selfRefConfirmed = false;
            try
            {
                for (var i = 0u; i < cgmCount; i++)
                {
                    var modulePtrVa = image.ReadPointer(cgmArrayVa + (i * 8));
                    if (modulePtrVa == 0 || image.SectionContaining(modulePtrVa) is null)
                    {
                        continue;
                    }

                    var backPointer = image.ReadPointer(modulePtrVa + (ulong)offCgmCodeReg);
                    if (backPointer != 0)
                    {
                        anySelfRefNonZero = true;
                        if (backPointer == candidate)
                        {
                            selfRefConfirmed = true;
                        }
                    }

                    if (sampled < sampleLimit)
                    {
                        sampled++;
                        var nameVa = image.ReadPointer(modulePtrVa + (ulong)offCgmModuleName);
                        if (nameVa != 0 && image.SectionContaining(nameVa) is not null)
                        {
                            var name = image.ReadCString(nameVa);
                            if (imageNames.Contains(name))
                            {
                                nameMatches++;
                            }
                        }
                    }
                }
            }
            catch (ArgumentOutOfRangeException)
            {
                continue;
            }

            // If any self-ref pointer was populated at all, this build IS in per-assembly mode, so
            // the doc's strong signal applies and must actually match — a populated-but-wrong
            // back-pointer is a real rejection, not something moduleName matching should paper
            // over.
            if (anySelfRefNonZero)
            {
                if (selfRefConfirmed)
                {
                    return candidate;
                }

                continue;
            }

            // Per-assembly mode is off (or this cgmCount==imageCount match is coincidental):
            // require the overwhelming majority of sampled module names to be real image names.
            if (sampled > 0 && nameMatches >= sampled * 0.9)
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>True for a null pointer (legitimately empty for several optional fields) or one
    /// that lands inside a section this image actually maps — doc 05 §5.2's "any pointer field
    /// does not land in a mapped section" rejection, phrased as the positive form.</summary>
    private static bool LooksLikeMappedPointer(PeImage image, ulong va) => va == 0 || image.SectionContaining(va) is not null;

    /// <summary>Every 8-byte-aligned VA in a data section (doc 05 §3's <see cref="PeImage.IsInDataSection"/>
    /// sense) with at least <paramref name="structSize"/> bytes of real, raw-file-backed data
    /// remaining — a struct can never legitimately start inside the zero-filled tail (doc 05 §3),
    /// so positions that would read past <c>RawSize</c> are skipped without a bounds-checked read.</summary>
    private static IEnumerable<ulong> ScanAlignedPositions(PeImage image, int structSize)
    {
        for (var i = 0; i < image.Sections.Count; i++)
        {
            var section = image.Sections[i];
            if (section.RawSize == 0 || section.IsExecutable || !section.IsReadable)
            {
                continue;
            }

            // doc 05 §3 "discovery leans on this": a section with CNT_INITIALIZED_DATA or
            // CNT_UNINITIALIZED_DATA and not CNT_CODE. IsInDataSection tests a VA, not a section
            // directly, but section.Va itself is always inside its own range, so it's a faithful
            // per-section test here.
            if (!image.IsInDataSection(section.Va))
            {
                continue;
            }

            var alignedStart = AlignUp8(section.Va);

            // Bounded by the SMALLER of RawSize and VirtualSize: RawSize is padded up to file
            // alignment and can exceed VirtualSize by a few dozen bytes of on-disk padding that
            // isn't part of this section's VA range at all (SectionContaining tests against
            // VirtualSize) — scanning into that gap produces a VA that PeImage.Read then rejects
            // with "not within any section", since it typically falls in the alignment gap before
            // the next section's Va. Never scan past the zero-filled tail either (RawSize side).
            var end = section.Va + Math.Min(section.RawSize, section.VirtualSize);
            if (alignedStart + (ulong)structSize > end)
            {
                continue;
            }

            for (var va = alignedStart; va + (ulong)structSize <= end; va += 8)
            {
                yield return va;
            }
        }
    }

    private static ulong AlignUp8(ulong va) => (va + 7) & ~7ul;
}
