using System.Buffers.Binary;
using System.Diagnostics;
using Il2Zig.Core.Binary;
using Il2Zig.Core.Metadata;
using Il2Zig.Core.Resolve;
using Il2Zig.Core.Schema;

namespace Il2Zig.Tests.Unit;

/// <summary>
/// M2's real-game acceptance criteria (task brief): discovery on Ethyrial: Echoes of Yore's real
/// <c>GameAssembly.dll</c> in under 5 seconds, high confidence, ≥95% executable-section spot-check
/// rate, and doc 12's M2 gate — 100 sampled resolved method VAs matching a known-good dump. The
/// known-good dump (<see cref="TestPaths.RealEthyrialMethodRvasPath"/>) was produced independently
/// by Il2CppInspectorRedux 2026.2 (commit 335c379) on the same files; see
/// docs/verified-games.md for the full cross-check record. This supersedes the project-owned
/// <c>.pdata</c>/<c>RUNTIME_FUNCTION</c> self-consistency check an earlier pass of this test used in
/// its place (kept below, <see cref="ExceptionDirectoryReader"/>, only as a reported diagnostic —
/// see <see cref="RealGame_MethodVasMatchKnownGoodDump_PdataObservationOnly"/>'s remarks for why ~30%
/// of real method starts still have no <c>RUNTIME_FUNCTION</c> entry even though the addresses are
/// now independently confirmed correct).
/// </summary>
public class RealGameDiscoveryTests
{
    private static readonly string RealBinaryPath = TestPaths.RealEthyrialMetadataPath.Replace(
        @"Ethyrial_Data\il2cpp_data\Metadata\global-metadata.dat", "GameAssembly.dll");

    private static bool RealGameAvailable => File.Exists(RealBinaryPath) && File.Exists(TestPaths.RealEthyrialMetadataPath);

    private static void SkipIfRealGameMissing() =>
        Skip.IfNot(RealGameAvailable, $"'{RealBinaryPath}' / '{TestPaths.RealEthyrialMetadataPath}' not found — Ethyrial: Echoes of Yore is not installed on this machine.");

    [SkippableFact]
    public void RealGame_MethodVasMatchKnownGoodDump_PdataObservationOnly()
    {
        SkipIfRealGameMissing();

        var schemas = SchemaSet.LoadDirectory(TestPaths.SchemasDirectory).Unwrap();
        var metadataBytes = File.ReadAllBytes(TestPaths.RealEthyrialMetadataPath);
        var metadataResult = MetadataReader.Read(metadataBytes, schemas);
        Assert.True(metadataResult.Ok, string.Join("\n", metadataResult.Diagnostics));
        var metadata = metadataResult.Unwrap();

        using var image = PeImage.Load(RealBinaryPath).Unwrap();

        var sw = Stopwatch.StartNew();
        var resolveResult = ImageResolver.Resolve(metadata, image);
        sw.Stop();

        Assert.True(resolveResult.Ok, string.Join("\n", resolveResult.Diagnostics.Select(d => d.ToString())));
        var resolved = resolveResult.Unwrap();

        // ADR-0008 stage 3: ImageResolver.Resolve already ran the TypeIndex width confirmation
        // (GetIndexSize(metadataRegistration.typesCount) must equal the metadata's infer_from-
        // resolved width) as part of the Ok result above — resolveResult.Ok being true means it
        // passed. Report the real typesCount directly here too, independently of that internal
        // check, for the record.
        var mr = StructReader.Bind(metadata.Schema.GetStruct("Il2CppMetadataRegistration"));
        var typesCount = image.Read<int>(resolved.MetadataRegistrationVa + (ulong)mr.Fields[mr.IndexOf("typesCount")].Offset);
        Console.WriteLine($"ADR-0008 stage 3: Il2CppMetadataRegistration.typesCount = {typesCount:N0} (GetIndexSize -> {(typesCount <= 255 ? 1 : typesCount <= 65535 ? 2 : 4)} byte(s), matches metadata's resolved TypeIndex width)");

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5),
            $"discovery took {sw.Elapsed.TotalSeconds:F2} s (budget: < 5 s)");
        Assert.Equal(Il2Zig.Core.Binary.Discovery.Confidence.High, resolved.DiscoveryConfidence);

        var execRate = resolved.ExecutableSectionSampleSize == 0 ? 1.0 : (double)resolved.ExecutableSectionHits / resolved.ExecutableSectionSampleSize;
        Assert.True(execRate >= 0.95,
            $"executable-section spot-check: {resolved.ExecutableSectionHits}/{resolved.ExecutableSectionSampleSize} ({execRate:P0}) — need >= 95%");

        // Check 5 (doc 05 §5.4), exhaustive and zero-tolerance (coordinator review round 1) — every
        // instance field checked, statics/literals excluded, no violations tolerated.
        Console.WriteLine(
            $"check 5: {resolved.InstanceFieldsChecked:N0} instance fields checked, "
            + $"{resolved.FieldsSkippedStaticOrLiteral:N0} skipped (static/literal), "
            + $"{resolved.FieldOffsetViolations:N0} violations");
        Assert.Equal(0, resolved.FieldOffsetViolations);

        // --- doc 12's M2 gate: 100 sampled resolved method VAs match a known-good dump
        // (Il2CppInspectorRedux 2026.2, commit 335c379 — see docs/verified-games.md). Joined by
        // (typeIndex, type name, method name) as well as methodIndex, so an index-alignment bug
        // couldn't accidentally pass by comparing the right RVA to the wrong row. ---
        Assert.True(File.Exists(TestPaths.RealEthyrialMethodRvasPath),
            $"known-good dump not found at '{TestPaths.RealEthyrialMethodRvasPath}'");

        var dumpRows = KnownGoodDump.Read(TestPaths.RealEthyrialMethodRvasPath);
        Assert.Equal(100, dumpRows.Count);

        foreach (var row in dumpRows)
        {
            Assert.True(row.MethodIndex < metadata.Methods.Length, $"methodIndex {row.MethodIndex} out of range");
            var method = metadata.Methods[row.MethodIndex];
            var actualTypeIndex = method.DeclaringType;
            var actualTypeName = metadata.GetString(metadata.TypeDefinitions[actualTypeIndex].NameIndex);
            var actualMethodName = metadata.GetString(method.NameIndex);

            Assert.True(actualTypeIndex == row.TypeIndex && actualTypeName == row.TypeName && actualMethodName == row.MethodName,
                $"row methodIndex={row.MethodIndex} ({row.TypeName}.{row.MethodName}) doesn't identify the same method here: "
                + $"got typeIndex={actualTypeIndex} ({actualTypeName}.{actualMethodName}) — an index-alignment mismatch, not just an address mismatch.");

            var va = resolved.GetMethodVa(row.MethodIndex);
            Assert.True(va is not null, $"methodIndex={row.MethodIndex} ({row.TypeName}.{row.MethodName}) resolved to null; known-good dump has RVA 0x{row.Rva:X}");
            var actualRva = (uint)(va!.Value - image.ImageBase);
            Assert.True(actualRva == row.Rva,
                $"methodIndex={row.MethodIndex} ({row.TypeName}.{row.MethodName}): expected RVA 0x{row.Rva:X}, got 0x{actualRva:X}");
        }

        // --- .pdata/RUNTIME_FUNCTION: kept only as a reported observation, not an assertion (round 2
        // review: the earlier ~60%/2.0 thresholds were tuned to one binary and are a weaker signal
        // than the known-good dump above, which is now the real gate). Now that resolved addresses
        // are independently confirmed correct (100/100 above, and Redux's full 119,263-method
        // agreement per docs/verified-games.md), the ~30% of real method starts with no
        // RUNTIME_FUNCTION entry is worth recording as a property of the binary, not of this
        // project's resolution: leaf functions (no stack frame, nothing to unwind) are exempt from
        // needing unwind data under the x64 ABI, and IL2CPP's full generic sharing means many
        // MethodDef entries legitimately point at one shared, often-leaf, code body — see
        // docs/verified-games.md for the measured numbers this run reproduces. ---
        var runtimeFunctionBeginRvas = ExceptionDirectoryReader.ReadBeginAddresses(RealBinaryPath);
        var checkedCount = 0;
        var matched = 0;
        for (var i = 0; i < metadata.Methods.Length; i++)
        {
            var mva = resolved.GetMethodVa(i);
            if (mva is null)
            {
                continue;
            }

            checkedCount++;
            var rva = (uint)(mva.Value - image.ImageBase);
            if (runtimeFunctionBeginRvas.Contains(rva))
            {
                matched++;
            }
        }

        var pdataRate = checkedCount == 0 ? 0.0 : (double)matched / checkedCount;
        Console.WriteLine(
            $"discovery: {sw.Elapsed.TotalMilliseconds:F0} ms, strategy={resolved.DiscoveryStrategy}, "
            + $"confidence={resolved.DiscoveryConfidence}, fieldOffsetMode={resolved.FieldOffsetMode}\n"
            + $"known-good dump: 100/100 rows match (Il2CppInspectorRedux 2026.2)\n"
            + $".pdata observation (not asserted): {matched:N0}/{checkedCount:N0} ({pdataRate:P2}) resolved VAs equal a "
            + $"RUNTIME_FUNCTION.BeginAddress ({runtimeFunctionBeginRvas.Count:N0} entries total)");
    }
}

/// <summary>Reads <see cref="TestPaths.RealEthyrialMethodRvasPath"/>'s tab-separated rows, skipping
/// <c>#</c>-prefixed comment/header lines.</summary>
internal static class KnownGoodDump
{
    public readonly record struct Row(int MethodIndex, int TypeIndex, string TypeName, string MethodName, uint Rva);

    public static IReadOnlyList<Row> Read(string path)
    {
        var rows = new List<Row>();
        foreach (var line in File.ReadLines(path))
        {
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            var parts = line.Split('\t');
            if (parts.Length != 5)
            {
                throw new FormatException($"'{path}': expected 5 tab-separated columns, got {parts.Length}: '{line}'");
            }

            var rvaText = parts[4].StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? parts[4][2..] : parts[4];
            rows.Add(new Row(
                int.Parse(parts[0]),
                int.Parse(parts[1]),
                parts[2],
                parts[3],
                uint.Parse(rvaText, System.Globalization.NumberStyles.HexNumber)));
        }

        return rows;
    }
}

/// <summary>
/// A minimal, standalone reader for the PE exception directory (<c>DataDirectory[3]</c>) — an array
/// of 12-byte <c>RUNTIME_FUNCTION { u32 BeginAddress; u32 EndAddress; u32 UnwindInfoAddress; }</c>
/// entries (all RVAs), one per function the x64 compiler emitted unwind data for. Deliberately
/// independent of <see cref="PeImage"/> (see the remarks on <see cref="RealGameDiscoveryTests"/>).
/// </summary>
internal static class ExceptionDirectoryReader
{
    public static HashSet<uint> ReadBeginAddresses(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var span = bytes.AsSpan();

        var eLfanew = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(0x3C, 4));
        var coffStart = eLfanew + 4;
        var sizeOfOptionalHeader = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(coffStart + 16, 2));
        var optionalStart = coffStart + 20;

        const int dataDirectoryOffset = 0x70; // IMAGE_OPTIONAL_HEADER64.DataDirectory
        const int exceptionDirectoryIndex = 3;
        var entryOffset = optionalStart + dataDirectoryOffset + (exceptionDirectoryIndex * 8);
        var exceptionRva = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(entryOffset, 4));
        var exceptionSize = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(entryOffset + 4, 4));

        // Map the exception directory's RVA to a file offset via the section table — same
        // approach PeImage.TryMapVaToFileOffset uses, reimplemented minimally here to stay
        // independent of the class under test.
        var numberOfSections = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(coffStart + 2, 2));
        var sectionTableStart = optionalStart + sizeOfOptionalHeader;

        var result = new HashSet<uint>();
        for (var i = 0; i < numberOfSections; i++)
        {
            var b = sectionTableStart + (i * 40);
            var virtualAddress = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(b + 0x0C, 4));
            var virtualSize = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(b + 0x08, 4));
            var rawSize = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(b + 0x10, 4));
            var rawOffset = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(b + 0x14, 4));

            if (exceptionRva < virtualAddress || exceptionRva - virtualAddress >= virtualSize)
            {
                continue;
            }

            var deltaIntoSection = exceptionRva - virtualAddress;
            if (deltaIntoSection >= rawSize)
            {
                break; // in the zero-filled tail — no real RUNTIME_FUNCTION entries there.
            }

            var fileOffset = rawOffset + deltaIntoSection;
            var available = Math.Min(exceptionSize, rawSize - deltaIntoSection);
            var entryCount = available / 12;
            for (var e = 0u; e < entryCount; e++)
            {
                var entryStart = (int)(fileOffset + (e * 12));
                var beginRva = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(entryStart, 4));
                result.Add(beginRva);
            }

            break;
        }

        return result;
    }
}
