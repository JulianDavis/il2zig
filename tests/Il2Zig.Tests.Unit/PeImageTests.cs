using Il2Zig.Core.Binary;
using Il2Zig.Fixtures;

namespace Il2Zig.Tests.Unit;

/// <summary>
/// B-1 acceptance (doc 05 §8): VA↔file-offset round-trips on a real <c>GameAssembly.dll</c>, and
/// the exports list contains <c>il2cpp_init</c>. Also the zero-filled-tail behaviour doc 05 §3 /
/// doc 03 §4.3 call out as the one subtlety worth a real test, using a fixture built precisely to
/// exercise it.
/// </summary>
public class PeImageTests
{
    // docs/verified-games.md — the primary development target. Real games aren't committed to the
    // repo (doc 11 §4.1), so every test here skips (not fails) when it isn't installed, per the
    // task brief: "must skip gracefully when the game is not installed".
    private const string RealGamePath =
        @"C:\SteamLibrary\steamapps\common\Ethyrial Echoes of Yore\GameAssembly.dll";

    private static bool RealGameAvailable => File.Exists(RealGamePath);

    /// <summary>
    /// This project has no test-skipping package (e.g. Xunit.SkippableFact) referenced, and adding
    /// one means editing <c>Il2Zig.Tests.Unit.csproj</c> — outside this task's "new files only"
    /// remit for this directory. So "skip gracefully" (task brief: "the suite still passes on
    /// another machine) — not fail") is implemented as a plain early return from an ordinary
    /// <see cref="FactAttribute"/> test: xunit reports that as a pass, not a distinct "skipped"
    /// result, but it satisfies the actual requirement — this suite is green on a machine without
    /// the game installed.
    /// </summary>
    private static bool SkipIfRealGameMissing()
    {
        if (RealGameAvailable)
        {
            return false;
        }

        Console.WriteLine($"SKIPPED: '{RealGamePath}' not found — Ethyrial: Echoes of Yore is not installed on this machine.");
        return true;
    }

    [Fact]
    public void RealGame_Loads_AsPe32PlusX64()
    {
        if (SkipIfRealGameMissing())
        {
            return;
        }

        var result = PeImage.Load(RealGamePath);
        Assert.True(result.Ok, string.Join("; ", result.Diagnostics.Select(d => d.ToString())));
        using var image = result.Unwrap();
        Assert.NotEqual(0ul, image.ImageBase);
        Assert.NotEmpty(image.Sections);
    }

    [Fact]
    public void RealGame_ExportsContainIl2cppInit()
    {
        if (SkipIfRealGameMissing())
        {
            return;
        }

        using var image = PeImage.Load(RealGamePath).Unwrap();
        Assert.Contains("il2cpp_init", image.Exports.Keys);
        Assert.True(image.IsInExecutableSection(image.Exports["il2cpp_init"]));
    }

    [Fact]
    public void RealGame_VaFileOffsetRoundTrips_ForEverySectionStart()
    {
        if (SkipIfRealGameMissing())
        {
            return;
        }

        using var image = PeImage.Load(RealGamePath).Unwrap();
        foreach (var section in image.Sections.Where(s => s.RawSize > 0))
        {
            Assert.True(image.TryMapVaToFileOffset(section.Va, out var offset));
            Assert.Equal(section.RawOffset, offset);
            Assert.True(image.TryMapFileOffsetToVa(offset, out var va));
            Assert.Equal(section.Va, va);
        }
    }

    [Fact]
    public void RealGame_TextSectionIsExecutable_DataSectionsAreNot()
    {
        if (SkipIfRealGameMissing())
        {
            return;
        }

        using var image = PeImage.Load(RealGamePath).Unwrap();
        var text = image.Sections.FirstOrDefault(s => s.Name == ".text");
        Assert.NotNull(text);
        Assert.True(text!.IsExecutable);
        Assert.True(image.IsInExecutableSection(text.Va));
        Assert.False(image.IsInDataSection(text.Va));
    }

    [Fact]
    public void ZeroFilledTail_ReadsAsZero_NotGarbageAndNotAThrow()
    {
        // "The subtle one, worth a real test" (task brief / doc 05 §3 / doc 03 §4.3): a section
        // whose raw size is smaller than its virtual size has a zero-filled tail. T-2's own writer
        // deliberately gives .data such a tail (PeWriterTests asserts that directly); this test is
        // B-1's side of the same fact — PeImage must read that gap as zero, not throw, and not
        // silently read bytes belonging to whatever comes after .data in the file.
        var fx = new FixtureBuilder(schema: "v39")
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "PlayerController", t => t
                    .Field("health", Prim.Single, offset: 0x18)
                    .Method("TakeDamage", Prim.Void, rva: 0x1000)))
            .Build();

        var dir = Path.Combine(Path.GetTempPath(), "il2zig-zerotail-" + Guid.NewGuid());
        fx.WriteTo(dir);
        var dllPath = Path.Combine(dir, "GameAssembly.dll");
        try
        {
            using var image = PeImage.Load(dllPath).Unwrap();
            var data = image.Sections.Single(s => s.Name == ".data");
            Assert.True(data.VirtualSize > data.RawSize, "fixture should have planted a real zero-filled tail on .data");

            // An address squarely inside the unbacked tail.
            var tailVa = data.Va + data.RawSize + ((data.VirtualSize - data.RawSize) / 2);

            // No real file offset backs it.
            Assert.False(image.TryMapVaToFileOffset(tailVa, out _));

            // Reads return zero, not a throw and not neighbouring-section bytes.
            Assert.Equal(0ul, image.Read<ulong>(tailVa));
            Assert.Equal((byte)0, image.Read<byte>(tailVa));
            Assert.All(image.Slice(tailVa, 64).ToArray(), b => Assert.Equal(0, b));

            // A read that starts inside the raw data but crosses into the tail must return the real
            // prefix bytes followed by zeros, not throw.
            var straddleVa = data.Va + data.RawSize - 4;
            var straddle = image.Slice(straddleVa, 16).ToArray();
            Assert.All(straddle[12..], b => Assert.Equal(0, b));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void TruncatedFile_SectionRawRangePastEndOfFile_FailsWithIL2100()
    {
        // Coordinator review finding 2: a section whose declared raw range runs past end of file
        // (section headers still claim the original offsets/sizes, but the file itself is shorter)
        // must fail the load with a diagnostic, not silently succeed and later hand back plausible-
        // looking zeros or throw an undiagnosed exception out of the accessor.
        var fx = new FixtureBuilder(schema: "v39")
            .Image("Assembly-CSharp.dll", img => img
                .Type("Game", "PlayerController", t => t
                    .Method("TakeDamage", Prim.Void, rva: 0x1000)))
            .Build();

        var dir = Path.Combine(Path.GetTempPath(), "il2zig-truncated-" + Guid.NewGuid());
        fx.WriteTo(dir);
        var dllPath = Path.Combine(dir, "GameAssembly.dll");
        try
        {
            var fullBytes = File.ReadAllBytes(dllPath);
            File.WriteAllBytes(dllPath, fullBytes[..(fullBytes.Length / 2)]);

            var result = PeImage.Load(dllPath);

            Assert.False(result.Ok);
            Assert.Contains(result.Diagnostics, d => d.Code == "IL2100");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void NonPeFile_FailsWithIL2100()
    {
        var path = Path.Combine(Path.GetTempPath(), "il2zig-not-a-pe-" + Guid.NewGuid() + ".dll");
        File.WriteAllBytes(path, [1, 2, 3, 4, 5, 6, 7, 8, 9, 10]);
        try
        {
            var result = PeImage.Load(path);
            Assert.False(result.Ok);
            Assert.Contains(result.Diagnostics, d => d.Code == "IL2100");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Pe32Image_NotPe32Plus_FailsWithIL2100()
    {
        // A minimal, deliberately-wrong PE32 (32-bit) optional header: right signatures, wrong
        // magic (0x10B instead of 0x20B). Exercises doc 05 §3's "verify magic 0x20B" gate directly,
        // and doubles as B-2's "rejects a non-x64 PE" fixture (see IngestTests).
        var path = Path.Combine(Path.GetTempPath(), "il2zig-pe32-" + Guid.NewGuid() + ".dll");
        File.WriteAllBytes(path, BuildMinimalPe32());
        try
        {
            var result = PeImage.Load(path);
            Assert.False(result.Ok);
            Assert.Contains(result.Diagnostics, d => d.Code == "IL2100");
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Builds just enough of a PE32 (not PE32+) header to reach the optional-header magic
    /// check — DOS header, PE signature, COFF header with a plausible x86 machine type, and an
    /// optional header whose Magic is <c>0x10B</c>.</summary>
    internal static byte[] BuildMinimalPe32()
    {
        const int dosSize = 0x40;
        const int peHeaderStart = dosSize;
        const int coffSize = 20;
        const int optSize = 0x60; // PE32's fixed part is smaller than PE32+'s; irrelevant here, magic is checked first
        var file = new byte[peHeaderStart + 4 + coffSize + optSize];
        var span = file.AsSpan();
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(span[..2], 0x5A4D); // "MZ"
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(span.Slice(0x3C, 4), peHeaderStart);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(peHeaderStart, 4), 0x0000_4550); // "PE\0\0"
        var coff = span.Slice(peHeaderStart + 4, coffSize);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(coff[0x00..], 0x014C); // IMAGE_FILE_MACHINE_I386
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(coff[0x10..], optSize); // SizeOfOptionalHeader
        var opt = span.Slice(peHeaderStart + 4 + coffSize, optSize);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(opt[..2], 0x10B); // PE32 magic, not PE32+
        return file;
    }
}
