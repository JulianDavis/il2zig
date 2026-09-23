using Il2Zig.Core.Binary;
using Il2Zig.Core.Diagnostics;

namespace Il2Zig.Core.Resolve;

/// <summary>
/// Doc 05 §6: figures out whether <c>Il2CppMetadataRegistration.fieldOffsets</c> is
/// <c>const int32_t**</c> (<see cref="FieldOffsetMode.Pointers"/>) or a flat <c>int32_t*</c>
/// (<see cref="FieldOffsetMode.Values"/>) by sampling up to the first 64 entries and applying two
/// independent heuristics. "This is a top-3 source of catastrophic silent corruption... any change
/// to this function requires both [fixtures] to pass."
/// </summary>
public static class FieldOffsetModeDetector
{
    private const int SampleSize = 64;

    /// <summary>
    /// A <see cref="FieldOffsetMode.Values"/> entry is a byte offset into a type — small, in
    /// practice always well under a page. A <see cref="FieldOffsetMode.Pointers"/> entry is a full
    /// VA, which for any real Windows x64 image is astronomically larger than this. Doc 05 §6:
    /// "the first non-zero entry should be a small number (&lt; the type's instance size, typically
    /// &lt; 0x1000)".
    /// </summary>
    public const ulong ValuesModeMagnitudeCeiling = 0x1000;

    /// <param name="forced">
    /// <c>--field-offset-mode</c> (doc 10 §2) — when supplied, both heuristics are skipped
    /// entirely; the override always wins, and no <c>IL2150</c> can fire.
    /// </param>
    public static FieldOffsetMode? Detect(
        PeImage image,
        ulong fieldOffsetsVa,
        int fieldOffsetsCount,
        DiagnosticBag bag,
        FieldOffsetMode? forced = null)
    {
        if (forced is { } f)
        {
            return f;
        }

        var sampleCount = Math.Min(fieldOffsetsCount, SampleSize);
        // 4-byte stride covers twice the byte range per Pointers-mode sample.
        var valuesSampleCount = Math.Min(fieldOffsetsCount, SampleSize * 2);

        var result = EvaluateHypotheses(
            sampleCount,
            valuesSampleCount,
            i => image.ReadPointer(fieldOffsetsVa + ((ulong)i * 8)),
            v => v >= image.ImageBase && image.SectionContaining(v) is not null,
            i => image.Read<uint>(fieldOffsetsVa + ((ulong)i * 4)));

        if (result.PointersHolds != result.ValuesHolds)
        {
            return result.PointersHolds ? FieldOffsetMode.Pointers : FieldOffsetMode.Values;
        }

        bag.Add(
            Severity.Error,
            DiagnosticCodes.FieldOffsetModeAmbiguous,
            result.PointersHolds
                ? "field-offset-mode heuristics disagree: BOTH the Pointers hypothesis (a sampled 8-byte "
                    + "entry is a valid VA) and the Values hypothesis (the first sampled 4-byte entry is small) hold"
                : "field-offset-mode heuristics disagree: NEITHER the Pointers hypothesis (a sampled 8-byte "
                    + "entry is a valid VA) nor the Values hypothesis (the first sampled 4-byte entry is small) holds",
            context: $"fieldOffsets=0x{fieldOffsetsVa:X}, sampled up to {sampleCount} (Pointers) / {valuesSampleCount} (Values) entries "
                + $"of {fieldOffsetsCount} total; first non-zero 4-byte entry = 0x{result.FirstNonZeroValue:X}",
            suggestion: "pass --field-offset-mode pointers|values explicitly.");
        return null;
    }

    /// <summary>One heuristic evaluation's outcome, before the ambiguity/agreement decision.</summary>
    public readonly record struct HypothesisResult(bool PointersHolds, bool ValuesHolds, uint FirstNonZeroValue);

    /// <summary>
    /// The pure decision core, independent of <see cref="PeImage"/> — factored out so the
    /// "both hold" and "neither holds" ambiguity paths can be unit-tested directly with synthetic
    /// samples. This matters concretely for this project: every real VA on a Windows x64 image based
    /// at <c>0x180000000</c> (this forge's fixed <c>PeConstants.DefaultImageBase</c>, matching every
    /// real IL2CPP <c>GameAssembly.dll</c> this project targets) has its low 32 bits &gt;=
    /// <c>0x80000000</c> for any RVA under 2&#160;GB — i.e. strictly greater than
    /// <see cref="ValuesModeMagnitudeCeiling"/> — so a genuine, mapped VA's low 4 bytes can never
    /// simultaneously read as a small Values-mode entry. The "both hold" ambiguity is therefore
    /// architecturally unreachable via any real PE fixture on this image base; it is only
    /// reachable — and only worth testing — as a property of the decision function itself, with
    /// hand-supplied samples. See <c>Il2Zig.Tests.Unit.FieldOffsetModeDetectorTests</c>.
    /// </summary>
    /// <param name="readEightByteEntry">Reads the raw 8-byte-strided entry at sample index
    /// <paramref name="i"/> (i.e. the bytes at <c>base + i*8</c>, interpreted as a little-endian
    /// <see cref="ulong"/>) — a candidate Pointers-mode pointer value.</param>
    /// <param name="isValidVa">True if the given value is a plausible mapped VA (>= image base,
    /// inside some section) — the "is this a real pointer" test.</param>
    /// <param name="readFourByteEntry">Reads the raw 4-byte-strided entry at sample index
    /// <paramref name="i"/> — a candidate Values-mode <c>int32_t</c> offset.</param>
    public static HypothesisResult EvaluateHypotheses(
        int eightByteSampleCount,
        int fourByteSampleCount,
        Func<int, ulong> readEightByteEntry,
        Func<ulong, bool> isValidVa,
        Func<int, uint> readFourByteEntry)
    {
        // Hypothesis "Pointers": every non-zero 8-byte-strided entry must be a valid VA — AND at
        // least one non-zero, valid entry must actually have been observed. Coordinator review
        // round 1 finding: an all-null head (every sampled type happens to have no fields yet, or
        // the sample starts on a run of nulls) satisfies "every non-null entry is a valid VA"
        // vacuously — there were zero non-null entries to check — which previously fell through to
        // silently returning Pointers with no positive evidence for it at all. Requiring at least
        // one confirmed valid VA closes that.
        var pointersHypothesisHolds = false;
        for (var i = 0; i < eightByteSampleCount; i++)
        {
            var v = readEightByteEntry(i);
            if (v == 0)
            {
                continue; // null is legitimate in Pointers mode (a type with no instance fields).
            }

            if (!isValidVa(v))
            {
                pointersHypothesisHolds = false;
                break;
            }

            pointersHypothesisHolds = true; // at least one non-zero entry that IS a valid VA so far.
        }

        // Hypothesis "Values": the first non-zero 4-byte-strided entry should be small.
        var foundNonZeroValue = false;
        var firstNonZeroValue = 0u;
        for (var i = 0; i < fourByteSampleCount; i++)
        {
            var v = readFourByteEntry(i);
            if (v == 0)
            {
                continue;
            }

            foundNonZeroValue = true;
            firstNonZeroValue = v;
            break;
        }

        var valuesHypothesisHolds = foundNonZeroValue && firstNonZeroValue < ValuesModeMagnitudeCeiling;

        return new HypothesisResult(pointersHypothesisHolds, valuesHypothesisHolds, firstNonZeroValue);
    }
}
