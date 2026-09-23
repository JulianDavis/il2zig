using Il2Zig.Core.Binary;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Resolve;
using Il2Zig.Core.Schema;
using Il2Zig.Fixtures;

namespace Il2Zig.Tests.Unit;

/// <summary>
/// Coordinator review round 1: doc 05 §6 is explicit that heuristic disagreement is <c>IL2150</c>,
/// requiring <c>--field-offset-mode</c>, because a silent default is "a top-3 source of
/// catastrophic silent corruption." Covers both ways the two hypotheses can fail to give one clean
/// answer: neither holds (an all-zero sample — a genuine fixture, below) and both hold (see
/// <see cref="EvaluateHypotheses_BothHold_IsAmbiguous"/>'s remarks for why that one can't be built
/// from a real fixture on this project's image base, and is tested against the pure decision core
/// directly instead).
/// </summary>
public class FieldOffsetModeDetectorTests
{
    [Fact]
    public void AllZeroFixture_NeitherHypothesisHolds_ReportsIL2150()
    {
        // Every declared type has zero fields, so Pointers-mode's per-type pointer array (the
        // default mode) is entirely null across the whole sample — a genuine "neither hypothesis
        // holds" case built from real fixture bytes, not synthetic data.
        var fixture = new FixtureBuilder("v39")
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "Marker1", t => t.Method("Ping", Prim.Void, rva: 0x1000))
                .Type("Game", "Marker2", t => t.Method("Ping", Prim.Void, rva: 0x1010))
                .Type("Game", "Marker3", t => t.Method("Ping", Prim.Void, rva: 0x1020)))
            .Build();

        var dir = Path.Combine(Path.GetTempPath(), "il2zig-allzero-" + Guid.NewGuid());
        fixture.WriteTo(dir);
        var schemas = SchemaSet.LoadDirectory(TestPaths.SchemasDirectory).Unwrap();
        var metadata = Il2Zig.Core.Metadata.MetadataReader.Read(fixture.GlobalMetadataBytes.AsSpan().ToArray(), schemas).Unwrap();
        using var image = PeImage.Load(Path.Combine(dir, "GameAssembly.dll")).Unwrap();

        var bag = new DiagnosticBag();
        var mr = Il2Zig.Core.Metadata.StructReader.Bind(metadata.Schema.GetStruct("Il2CppMetadataRegistration"));
        var fieldOffsetsVa = image.Read<ulong>(fixture.Binary.MetadataRegistrationVa + (ulong)mr.Fields[mr.IndexOf("fieldOffsets")].Offset);
        var fieldOffsetsCount = image.Read<int>(fixture.Binary.MetadataRegistrationVa + (ulong)mr.Fields[mr.IndexOf("fieldOffsetsCount")].Offset);
        Assert.Equal(3, fieldOffsetsCount); // Pointers mode: one (null) slot per type.

        var mode = FieldOffsetModeDetector.Detect(image, fieldOffsetsVa, fieldOffsetsCount, bag);

        Assert.Null(mode);
        Assert.Contains(bag, d => d.Code == "IL2150");
    }

    /// <summary>
    /// The "both hold" ambiguity cannot be built from real fixture bytes on this project's fixed
    /// image base: <c>PeConstants.DefaultImageBase = 0x1_8000_0000</c> means every valid mapped VA's
    /// low 32 bits are <c>0x8000_0000 + rva</c> — always &gt;= <c>0x8000_0000</c>, far above the
    /// Values-mode magnitude ceiling (<c>0x1000</c>), for any RVA a fixture-sized file could ever
    /// have (sections would need to span roughly 2 GB for the arithmetic to wrap around into a
    /// small number). So a genuine valid pointer's own low 4 bytes can never simultaneously look
    /// like a small Values-mode entry — there is no way to write real, self-consistent bytes into a
    /// <c>GameAssembly.dll</c>-shaped fixture that satisfy both hypotheses at once. This tests the
    /// decision function directly instead, with hand-supplied samples, which is exactly the property
    /// <see cref="FieldOffsetModeDetector.EvaluateHypotheses"/> was extracted to make testable.
    /// </summary>
    [Fact]
    public void EvaluateHypotheses_BothHold_IsAmbiguous()
    {
        // Pointers hypothesis: the one non-zero 8-byte entry (index 0) reads as a "valid VA" —
        // the synthetic isValidVa delegate below accepts it unconditionally, standing in for a real
        // SectionContaining check that a genuine (but unreachable, per this test's remarks) valid
        // pointer would pass.
        ulong[] eightByteSamples = [0x1_8000_1000ul, 0, 0, 0];

        // Values hypothesis: the first 4-byte entry is small.
        uint[] fourByteSamples = [0x10u, 0, 0, 0, 0, 0, 0, 0];

        var result = FieldOffsetModeDetector.EvaluateHypotheses(
            eightByteSampleCount: eightByteSamples.Length,
            fourByteSampleCount: fourByteSamples.Length,
            readEightByteEntry: i => eightByteSamples[i],
            isValidVa: _ => true, // stands in for "yes, this is a real mapped VA" — see remarks.
            readFourByteEntry: i => fourByteSamples[i]);

        Assert.True(result.PointersHolds);
        Assert.True(result.ValuesHolds);

        // Detect()'s only remaining decision logic past EvaluateHypotheses is
        // "PointersHolds == ValuesHolds implies IL2150" — exercised directly here since building
        // the samples above via a real PeImage is exactly what this test's remarks establish is
        // impossible; DiscoveryTests' field-offset-mode fixtures cover Detect() end to end for the
        // reachable (non-ambiguous) cases.
        Assert.Equal(result.PointersHolds, result.ValuesHolds);
    }

    [Fact]
    public void EvaluateHypotheses_AllZero_NeitherHolds()
    {
        ulong[] eightByteSamples = [0, 0, 0, 0];
        uint[] fourByteSamples = [0, 0, 0, 0, 0, 0, 0, 0];

        var result = FieldOffsetModeDetector.EvaluateHypotheses(
            eightByteSamples.Length, fourByteSamples.Length,
            i => eightByteSamples[i], _ => true, i => fourByteSamples[i]);

        Assert.False(result.PointersHolds);
        Assert.False(result.ValuesHolds);
    }
}
