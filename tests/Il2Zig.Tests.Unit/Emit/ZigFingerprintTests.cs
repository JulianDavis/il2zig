using Il2Zig.Core.Emit.Project;

namespace Il2Zig.Tests.Unit.Emit;

public class ZigFingerprintTests
{
    // Coordinator review: three real fingerprints `zig build` itself generated in this repo,
    // used here as literal test vectors. In every case the high 32 bits equal CRC-32 (IEEE, the
    // zlib polynomial) of the package name.
    [Theory]
    [InlineData("MyMod", 0xa08e4849d124dcceUL, 0xa08e4849u)]
    [InlineData("il2zig_runtime", 0x52da395f9c059eecUL, 0x52da395fu)]
    [InlineData("zhook", 0xf05c933add3183d9UL, 0xf05c933au)]
    public void Crc32_OfPackageName_MatchesTheHigh32BitsOfARealZigFingerprint(
        string name, ulong realFingerprint, uint expectedCrc)
    {
        var crc = Crc32.Compute(name);
        Assert.Equal(expectedCrc, crc);

        // And the formula end to end: feeding the SAME low 32 bits back in reproduces the exact
        // real fingerprint zig build generated.
        var id = (uint)(realFingerprint & 0xFFFFFFFF);
        var recomputed = ZigFingerprint.Compute(name, id);
        Assert.Equal(realFingerprint, recomputed);
    }

    [Fact]
    public void Compute_WithExplicitId_IsDeterministic()
    {
        var a = ZigFingerprint.Compute("SomeProject", 0x12345678);
        var b = ZigFingerprint.Compute("SomeProject", 0x12345678);
        Assert.Equal(a, b);
    }

    [Fact]
    public void Compute_WithoutId_GeneratesADifferentIdEachTime()
    {
        var a = ZigFingerprint.Compute("SomeProject");
        var b = ZigFingerprint.Compute("SomeProject");
        // High 32 bits (the name's CRC) must agree; low 32 bits (the random id) essentially never
        // collide across two calls (1 in 2^32), so this also incidentally proves randomness works.
        Assert.Equal(a >> 32, b >> 32);
        Assert.NotEqual(a, b);
    }

    [Theory]
    [InlineData(0x00000000u)]
    [InlineData(0xFFFFFFFFu)]
    public void Compute_RejectsReservedIds(uint reservedId)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ZigFingerprint.Compute("SomeProject", reservedId));
    }

    [Theory]
    [InlineData(0x00000000u, false)]
    [InlineData(0xFFFFFFFFu, false)]
    [InlineData(0x00000001u, true)]
    [InlineData(0xFFFFFFFEu, true)]
    [InlineData(0x12345678u, true)]
    public void IsValidId_MatchesTheReservedRange(uint id, bool expectedValid)
    {
        Assert.Equal(expectedValid, ZigFingerprint.IsValidId(id));
    }

    [Fact]
    public void Compute_NeverGeneratesAReservedId_AcrossManyRuns()
    {
        // Not a proof, but cheap insurance: exercise the random path many times and confirm
        // IsValidId agrees with what Compute actually produced.
        for (var i = 0; i < 10_000; i++)
        {
            var fingerprint = ZigFingerprint.Compute("SomeProject");
            var id = (uint)(fingerprint & 0xFFFFFFFF);
            Assert.True(ZigFingerprint.IsValidId(id));
        }
    }
}
