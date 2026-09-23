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

        // Heuristic 1 (the "shape" test): a Pointers-mode entry, if non-zero, must itself be a
        // valid VA — inside some mapped section, at or above the image base. The first entry that
        // fails this test flips the verdict to Values.
        var shapeMode = FieldOffsetMode.Pointers;
        var foundNonZero = false;
        var firstNonZero = 0ul;
        for (var i = 0; i < sampleCount; i++)
        {
            var v = image.ReadPointer(fieldOffsetsVa + ((ulong)i * 8));
            if (v == 0)
            {
                continue; // null is legitimate in Pointers mode (a type with no instance fields).
            }

            if (!foundNonZero)
            {
                foundNonZero = true;
                firstNonZero = v;
            }

            if (v < image.ImageBase || image.SectionContaining(v) is null)
            {
                shapeMode = FieldOffsetMode.Values;
                break;
            }
        }

        // Heuristic 2 (the magnitude cross-check), independent of heuristic 1's early-exit path —
        // it looks only at the very first non-zero sampled entry.
        FieldOffsetMode? magnitudeMode = foundNonZero
            ? (firstNonZero < ValuesModeMagnitudeCeiling ? FieldOffsetMode.Values : FieldOffsetMode.Pointers)
            : null;

        if (magnitudeMode is { } m && m != shapeMode)
        {
            bag.Add(
                Severity.Error,
                DiagnosticCodes.FieldOffsetModeAmbiguous,
                $"field-offset-mode heuristics disagree: the pointer-validity test says {shapeMode}, "
                    + $"the magnitude test says {m} (first non-zero sampled entry = 0x{firstNonZero:X})",
                context: $"fieldOffsets=0x{fieldOffsetsVa:X}, sampled {sampleCount} of {fieldOffsetsCount} entries",
                suggestion: "pass --field-offset-mode pointers|values explicitly.");
            return null;
        }

        return shapeMode;
    }
}
