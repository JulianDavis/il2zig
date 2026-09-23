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
    private const ulong ValuesModeMagnitudeCeiling = 0x1000;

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

        // The two hypotheses are sampled independently, each at the stride its OWN shape implies —
        // Pointers mode is an array of 8-byte pointers; Values mode is a flat array of 4-byte
        // int32s. Reusing one 8-byte-strided read for both (reading a Values-mode array as if it
        // were 8-byte pointers, which is what doc 05 §6's literal pseudocode pairs together) means a
        // pair of adjacent small int32 offsets gets reinterpreted as one much larger 64-bit number —
        // still usually caught by the "is this a valid VA" test (heuristic 1 still flips to Values
        // correctly), but it corrupts heuristic 2's "first non-zero entry is small" cross-check,
        // which then reads a value that was never actually written as a single field, producing a
        // false IL2150 on real Values-mode data. Sampling each hypothesis at its own natural width
        // avoids that entirely and is a strictly more faithful reading of doc 05 §6's intent
        // ("in Values mode the first non-zero entry should be small... in Pointers mode it's a full
        // VA" — describing each mode's own entries, not one shared byte offset).

        // Hypothesis "Pointers": every non-zero 8-byte-strided entry must be a valid VA.
        var pointersHypothesisHolds = true;
        for (var i = 0; i < sampleCount; i++)
        {
            var v = image.ReadPointer(fieldOffsetsVa + ((ulong)i * 8));
            if (v == 0)
            {
                continue; // null is legitimate in Pointers mode (a type with no instance fields).
            }

            if (v < image.ImageBase || image.SectionContaining(v) is null)
            {
                pointersHypothesisHolds = false;
                break;
            }
        }

        // Hypothesis "Values": the first non-zero 4-byte-strided entry should be small.
        var valuesSampleCount = Math.Min(fieldOffsetsCount, SampleSize * 2); // 4-byte stride covers twice the byte range per Pointers-mode sample
        var foundNonZeroValue = false;
        var firstNonZeroValue = 0u;
        for (var i = 0; i < valuesSampleCount; i++)
        {
            var v = image.Read<uint>(fieldOffsetsVa + ((ulong)i * 4));
            if (v == 0)
            {
                continue;
            }

            foundNonZeroValue = true;
            firstNonZeroValue = v;
            break;
        }

        var valuesHypothesisHolds = foundNonZeroValue && firstNonZeroValue < ValuesModeMagnitudeCeiling;

        if (pointersHypothesisHolds && !valuesHypothesisHolds)
        {
            return FieldOffsetMode.Pointers;
        }

        if (!pointersHypothesisHolds && valuesHypothesisHolds)
        {
            return FieldOffsetMode.Values;
        }

        if (pointersHypothesisHolds && valuesHypothesisHolds)
        {
            // Genuinely ambiguous data (e.g. every sampled Pointers-mode entry happened to be a
            // small, in-range-looking value too) — extremely unlikely on a real 20k+-type binary,
            // but not impossible on a tiny fixture. Prefer Pointers, doc 05 §6's own default
            // ("mode = Pointers" before the loop runs), rather than failing outright when both
            // readings are self-consistent.
            return FieldOffsetMode.Pointers;
        }

        // Neither hypothesis holds — most likely a wrong candidate elsewhere in the pipeline, not
        // actually an ambiguous field-offset mode, but there is nothing more this detector can do.
        bag.Add(
            Severity.Error,
            DiagnosticCodes.FieldOffsetModeAmbiguous,
            "field-offset-mode heuristics disagree: neither the Pointers hypothesis (all sampled 8-byte "
                + "entries look like valid VAs) nor the Values hypothesis (the first sampled 4-byte entry is small) holds",
            context: $"fieldOffsets=0x{fieldOffsetsVa:X}, sampled up to {sampleCount} (Pointers) / {valuesSampleCount} (Values) entries "
                + $"of {fieldOffsetsCount} total; first non-zero 4-byte entry = 0x{firstNonZeroValue:X}",
            suggestion: "pass --field-offset-mode pointers|values explicitly.");
        return null;
    }
}
