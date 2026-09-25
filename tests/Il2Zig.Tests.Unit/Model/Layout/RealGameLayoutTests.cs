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
/// fields"), and S-2's numbers kept as a regression check. Runs the calculator over Ethyrial's real
/// model, built by <see cref="Core.Model.Build.SymbolModelBuilder"/>, the way A3 will.
/// </summary>
public class RealGameLayoutTests(EthyrialModelFixture fixture, ITestOutputHelper output) : IClassFixture<EthyrialModelFixture>
{
    private static void SkipIfRealGameMissing() =>
        Skip.IfNot(EthyrialModelFixture.Available,
            $"'{EthyrialModelFixture.RealBinaryPath}' / '{TestPaths.RealEthyrialMetadataPath}' not found — Ethyrial: Echoes of Yore is not installed on this machine.");

    private (List<LayoutTypeInput> Inputs, IReadOnlyDictionary<TypeId, TypeLayout> Layouts, DiagnosticBag Bag) Compute()
    {
        var loaded = fixture.Get();
        var inputs = ModelLayoutInputs.Build(loaded.Model, loaded.Resolved);
        var bag = new DiagnosticBag();
        var layouts = FieldLayoutCalculator.Compute(inputs, bag);
        return (inputs, layouts, bag);
    }

    /// <summary>
    /// The committed sample: every row's model offset, storage and instance size, and the mapping
    /// to Redux's reference point stated in the file's header — class instance fields are absolute
    /// (model + 16), struct instance fields unboxed (model), statics raw (model), everything in an
    /// open generic type 0, thread statics and literals the raw value.
    /// </summary>
    [SkippableFact]
    public void FieldLayoutSample_MatchesRedux()
    {
        SkipIfRealGameMissing();
        var loaded = fixture.Get();
        var (inputs, layouts, _) = Compute();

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
            var input = inputs[typeIndex];
            var ours = layouts[type.Id].Fields[fieldIndex];
            var where = $"{r[2]}::{r[7]}";

            var raw = unchecked((uint)input.Fields[fieldIndex].RawOffset!.Value);
            var redux = long.Parse(r[10], CultureInfo.InvariantCulture);
            var expectedModel = r[11] == "-" ? (int?)null : int.Parse(r[11], CultureInfo.InvariantCulture);

            if (type.FullName != r[2] || input.Fields[fieldIndex].Name != r[7])
            {
                failures.Add($"{where}: row points at {type.FullName}::{input.Fields[fieldIndex].Name}");
                continue;
            }

            if (type.InstanceSize != int.Parse(r[5], CultureInfo.InvariantCulture))
            {
                failures.Add($"{where}: instance_size {type.InstanceSize} vs Redux {r[5]}");
            }

            if (!string.Equals(ours.Storage.ToString(), r[8], StringComparison.OrdinalIgnoreCase))
            {
                failures.Add($"{where}: storage {ours.Storage} vs {r[8]}");
            }

            if (ours.Offset != expectedModel || raw != Convert.ToUInt32(r[9], 16))
            {
                failures.Add($"{where}: model offset {ours.Offset?.ToString(CultureInfo.InvariantCulture) ?? "-"} (raw 0x{raw:X}) vs fixture {r[11]} (raw {r[9]})");
            }

            long? inReduxTerms = (type.Flags & TypeFlags.Generic) != 0
                ? 0
                : ours.Storage switch
                {
                    FieldStorage.Instance => ours.Offset + (r[4] == "1" ? 0 : FieldOffsetRules.ObjectHeaderSize),
                    FieldStorage.Static => ours.Offset,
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

    /// <summary>
    /// The whole game: the only guard that fires is the explicit-layout overlap (unions such as
    /// UnityEngine.Color32), no offset is negative after adjustment, and the per-status counts are
    /// the ones recorded in docs/verified-games.md. Pinned to this game build.
    /// </summary>
    [SkippableFact]
    public void WholeGame_NoDegradation_OnlyExplicitLayoutUnionsAreUnknown()
    {
        SkipIfRealGameMissing();
        var (inputs, layouts, bag) = Compute();

        foreach (var d in bag)
        {
            output.WriteLine(d.ToString());
        }

        Assert.DoesNotContain(bag, d => d.Severity >= Severity.Degraded);
        Assert.Equal(Severity.Warning, Assert.Single(bag, d => d.Code == DiagnosticCodes.LayoutFieldsOverlap).Severity);
        Assert.All(layouts.Values.SelectMany(l => l.Fields), f => Assert.True(f.Offset is null or >= 0));

        var byStatus = inputs.GroupBy(i => layouts[i.Id].Status).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(18_819, byStatus[LayoutStatus.Exact]);
        Assert.Equal(2_148, byStatus[LayoutStatus.Approximate]);
        Assert.Equal(32, byStatus[LayoutStatus.Unknown]);
        Assert.All(inputs.Where(i => layouts[i.Id].Status == LayoutStatus.Unknown), i => Assert.Equal(TypeKind.Struct, i.Shape.Kind));

        var storage = layouts.Values.SelectMany(l => l.Fields).GroupBy(f => f.Storage).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(34, storage[FieldStorage.ThreadStatic]);
        Assert.Equal(19_637, storage[FieldStorage.Literal]);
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
        var (inputs, _, _) = Compute();

        var histogram = new Dictionary<int, List<LayoutTypeInput>>();
        foreach (var t in inputs.Where(i => i.Shape.Kind is TypeKind.Struct or TypeKind.Enum))
        {
            var instance = t.Fields.Where(f => FieldOffsetRules.ClassifyStorage(f.Attributes, f.RawOffset) == FieldStorage.Instance).ToList();
            if (instance.Count == 0)
            {
                continue;
            }

            var min = instance.Min(f => f.RawOffset!.Value);
            if (!histogram.TryGetValue(min, out var list))
            {
                histogram[min] = list = [];
            }

            list.Add(t);
        }

        Assert.Equal([0, 16, 144], histogram.Keys.Order());
        Assert.Equal(5_343, histogram[16].Count);
        Assert.Equal(373, histogram[0].Count);
        Assert.All(histogram[0], t => Assert.True(t.Shape.IsGenericDefinition && t.Shape.InstanceSize == 0, t.FullName));
        var outlier = Assert.Single(histogram[144]);
        Assert.Equal("System.Collections.Concurrent.PaddedHeadAndTail", outlier.FullName);
        Assert.Equal(400, outlier.Shape.InstanceSize);
    }
}
