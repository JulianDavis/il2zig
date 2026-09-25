using System.Globalization;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Layout;
using Il2Zig.Tests.Unit.Model.Build;
using Xunit.Abstractions;
using DiagnosticCodes = Il2Zig.Core.Model.DiagnosticCodes;

namespace Il2Zig.Tests.Unit.Model.Layout;

/// <summary>
/// I-3's real-game acceptance (doc 06 §8: "offsets match a known-good dump for 500 sampled
/// fields"), asserted against <see cref="Core.Model.Build.SymbolModelBuilder"/>'s own output —
/// <see cref="FieldSymbol.Offset"/>/<see cref="FieldSymbol.Storage"/>,
/// <see cref="TypeSymbol.Layout"/>, <see cref="TypeSymbol.InstanceSize"/> — plus S-2's numbers kept
/// as a regression check.
/// </summary>
public class RealGameLayoutTests(EthyrialModelFixture fixture, ITestOutputHelper output) : IClassFixture<EthyrialModelFixture>
{
    private static void SkipIfRealGameMissing() =>
        Skip.IfNot(EthyrialModelFixture.Available,
            $"'{EthyrialModelFixture.RealBinaryPath}' / '{TestPaths.RealEthyrialMetadataPath}' not found — Ethyrial: Echoes of Yore is not installed on this machine.");

    /// <summary>The model's types are in type-definition order (checked by token), each type's
    /// fields in metadata order.</summary>
    private (EthyrialModelFixture.Loaded Loaded, Dictionary<FieldId, FieldSymbol> Fields) Load()
    {
        var loaded = fixture.Get();
        for (var i = 0; i < loaded.Model.Types.Length; i++)
        {
            Assert.Equal(loaded.Metadata.TypeDefinitions[i].Token, loaded.Model.Types[i].Token);
        }

        return (loaded, loaded.Model.Fields.ToDictionary(f => f.Id));
    }

    /// <summary>
    /// The committed sample, against the model: every row's offset, storage and instance size, and
    /// the mapping to Redux's reference point stated in the file's header — class instance fields
    /// are absolute (model + 16), struct instance fields unboxed (model), statics raw (model),
    /// everything in an open generic type 0, thread statics and literals the raw value.
    /// </summary>
    [SkippableFact]
    public void FieldLayoutSample_ModelMatchesRedux()
    {
        SkipIfRealGameMissing();
        var (loaded, fieldsById) = Load();

        var rows = File.ReadAllLines(TestPaths.RealEthyrialFieldLayoutPath)
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => l.Split('\t'))
            .ToList();
        Assert.True(rows.Count >= 500, $"expected >= 500 sampled fields, found {rows.Count}");
        Assert.True(rows.Select(r => r[1]).Distinct().Count() >= 50, "expected >= 50 sampled types");
        Assert.Equal(["instance", "literal", "static", "threadstatic"], rows.Select(r => r[8]).Distinct().Order());
        Assert.Equal(["class", "enum", "struct"], rows.Select(r => r[3]).Distinct().Order());

        var failures = new List<string>();
        foreach (var r in rows)
        {
            var typeIndex = int.Parse(r[1], CultureInfo.InvariantCulture);
            var fieldIndex = int.Parse(r[6], CultureInfo.InvariantCulture);
            var type = loaded.Model.Types[typeIndex];
            var field = fieldsById[type.Fields[fieldIndex]];
            var where = $"{r[2]}::{r[7]}";

            if (type.FullName != r[2] || field.Name != r[7])
            {
                failures.Add($"{where}: row points at {type.FullName}::{field.Name}");
                continue;
            }

            var raw = unchecked((uint)loaded.Resolved.GetFieldOffset(typeIndex, fieldIndex)!.Value);
            var redux = long.Parse(r[10], CultureInfo.InvariantCulture);
            var expectedModel = r[11] == "-" ? (int?)null : int.Parse(r[11], CultureInfo.InvariantCulture);

            if (type.InstanceSize != int.Parse(r[5], CultureInfo.InvariantCulture))
            {
                failures.Add($"{where}: instance_size {type.InstanceSize} vs Redux {r[5]}");
            }

            if (!string.Equals(field.Storage.ToString(), r[8], StringComparison.OrdinalIgnoreCase))
            {
                failures.Add($"{where}: storage {field.Storage} vs {r[8]}");
            }

            if (field.Offset != expectedModel || raw != Convert.ToUInt32(r[9], 16))
            {
                failures.Add($"{where}: model offset {field.Offset?.ToString(CultureInfo.InvariantCulture) ?? "-"} (raw 0x{raw:X}) vs fixture {r[11]} (raw {r[9]})");
            }

            long? inReduxTerms = (type.Flags & TypeFlags.Generic) != 0
                ? 0
                : field.Storage switch
                {
                    FieldStorage.Instance => field.Offset + (r[4] == "1" ? 0 : FieldOffsetRules.ObjectHeaderSize),
                    FieldStorage.Static => field.Offset,
                    _ => raw,
                };
            if (inReduxTerms != redux)
            {
                failures.Add($"{where}: model offset in Redux's terms {inReduxTerms} vs Redux {redux}");
            }
        }

        output.WriteLine($"{rows.Count} fields of {rows.Select(r => r[1]).Distinct().Count()} types checked against Redux");
        Assert.True(failures.Count == 0, $"{failures.Count} mismatches:\n" + string.Join('\n', failures.Take(20)));
    }

    /// <summary>Every type's <see cref="TypeSymbol.InstanceSize"/> equals Redux's, all 20,999.</summary>
    [SkippableFact]
    public void InstanceSizes_AllTypes_ModelMatchesRedux()
    {
        SkipIfRealGameMissing();
        var (loaded, _) = Load();

        var rows = File.ReadAllLines(TestPaths.RealEthyrialInstanceSizesPath)
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => l.Split('\t'))
            .ToList();
        Assert.Equal(loaded.Model.Types.Length, rows.Count);

        var mismatches = rows
            .Where(r => loaded.Model.Types[int.Parse(r[0], CultureInfo.InvariantCulture)].InstanceSize != int.Parse(r[1], CultureInfo.InvariantCulture))
            .Select(r => $"type {r[0]} ({loaded.Model.Types[int.Parse(r[0], CultureInfo.InvariantCulture)].FullName}): model {loaded.Model.Types[int.Parse(r[0], CultureInfo.InvariantCulture)].InstanceSize}, Redux {r[1]}")
            .ToList();
        Assert.True(mismatches.Count == 0, $"{mismatches.Count} mismatches:\n" + string.Join('\n', mismatches.Take(20)));
    }

    /// <summary>
    /// The whole game, as built: no Degraded diagnostic at all (only IL2222, a Warning, for the
    /// explicit-layout unions), no negative offset, and the per-status counts recorded in
    /// docs/verified-games.md. Pinned to this game build.
    /// </summary>
    [SkippableFact]
    public void WholeGame_NoDegradation_OnlyExplicitLayoutUnionsAreUnknown()
    {
        SkipIfRealGameMissing();
        var (loaded, _) = Load();
        var model = loaded.Model;

        foreach (var d in model.Diagnostics)
        {
            output.WriteLine(d.ToString());
        }

        output.WriteLine($"SymbolModelBuilder.Build: {loaded.BuildTime.TotalMilliseconds:N0} ms");

        Assert.DoesNotContain(model.Diagnostics, d => d.Severity >= Severity.Degraded);
        Assert.Equal(Severity.Warning, Assert.Single(model.Diagnostics, d => d.Code == DiagnosticCodes.LayoutFieldsOverlap).Severity);
        Assert.All(model.Fields, f => Assert.True(f.Offset is null or >= 0));

        var byStatus = model.Types.GroupBy(t => t.Layout).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(18_819, byStatus[LayoutStatus.Exact]);
        Assert.Equal(2_148, byStatus[LayoutStatus.Approximate]);
        Assert.Equal(32, byStatus[LayoutStatus.Unknown]);
        Assert.All(model.Types.Where(t => t.Layout == LayoutStatus.Unknown), t => Assert.Equal(TypeKind.Struct, t.Kind));

        var storage = model.Fields.GroupBy(f => f.Storage).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(34, storage[FieldStorage.ThreadStatic]);
        Assert.Equal(19_637, storage[FieldStorage.Literal]);
        Assert.All(model.Fields.Where(f => f.Storage is FieldStorage.Literal or FieldStorage.ThreadStatic), f => Assert.Null(f.Offset));

        // Every non-generic type with instance fields and a usable layout gives each one an offset.
        var fieldsById = model.Fields.ToDictionary(f => f.Id);
        foreach (var t in model.Types.Where(t => t.Layout == LayoutStatus.Exact && (t.Flags & TypeFlags.Generic) == 0))
        {
            Assert.All(t.Fields.Select(id => fieldsById[id]).Where(f => f.Storage == FieldStorage.Instance), f => Assert.NotNull(f.Offset));
        }
    }

    /// <summary>
    /// S-2, re-measured: every value type with an instance field reports its smallest instance
    /// offset as 16 (the boxed header) — except the 373 open generic definitions, whose offsets and
    /// instance_size are placeholder zeros, and System.Collections.Concurrent.PaddedHeadAndTail,
    /// whose explicit layout puts its first field 128 bytes in (16 + 128 = 144).
    /// </summary>
    [SkippableFact]
    public void S2_ValueTypeOffsetsIncludeTheHeader()
    {
        SkipIfRealGameMissing();
        var (loaded, fieldsById) = Load();
        var model = loaded.Model;

        var histogram = new Dictionary<int, List<TypeSymbol>>();
        for (var i = 0; i < model.Types.Length; i++)
        {
            var t = model.Types[i];
            if (t.Kind is not (TypeKind.Struct or TypeKind.Enum))
            {
                continue;
            }

            var instanceRaw = t.Fields
                .Select((id, j) => (Field: fieldsById[id], Raw: loaded.Resolved.GetFieldOffset(i, j)))
                .Where(x => x.Field.Storage == FieldStorage.Instance)
                .Select(x => x.Raw!.Value)
                .ToList();
            if (instanceRaw.Count == 0)
            {
                continue;
            }

            var min = instanceRaw.Min();
            if (!histogram.TryGetValue(min, out var list))
            {
                histogram[min] = list = [];
            }

            list.Add(t);
        }

        Assert.Equal([0, 16, 144], histogram.Keys.Order());
        Assert.Equal(5_343, histogram[16].Count);
        Assert.Equal(373, histogram[0].Count);
        Assert.All(histogram[0], t => Assert.True((t.Flags & TypeFlags.Generic) != 0 && t.InstanceSize == 0, t.FullName));
        var outlier = Assert.Single(histogram[144]);
        Assert.Equal("System.Collections.Concurrent.PaddedHeadAndTail", outlier.FullName);
        Assert.Equal(400, outlier.InstanceSize);
    }
}
