using System.Globalization;
using System.Reflection;
using System.Text;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Model;
using Il2Zig.Core.Resolve;
using Il2Zig.Tests.Unit.Model.Build;
using Xunit.Abstractions;

namespace Il2Zig.Tests.Unit;

/// <summary>
/// The default-value decoder over every <c>fieldDefaultValues</c>/<c>parameterDefaultValues</c> row
/// of Ethyrial, and a committed sample cross-checked against Il2CppInspectorRedux 2026.2.
/// </summary>
public class RealGameDefaultValueTests(EthyrialModelFixture fixture, ITestOutputHelper output) : IClassFixture<EthyrialModelFixture>
{
    private static void SkipIfRealGameMissing() =>
        Skip.IfNot(EthyrialModelFixture.Available,
            $"'{EthyrialModelFixture.RealBinaryPath}' / '{TestPaths.RealEthyrialMetadataPath}' not found — Ethyrial: Echoes of Yore is not installed on this machine.");

    private (EthyrialModelFixture.Loaded Loaded, IReadOnlyList<DecodedIl2CppType> Types, DefaultValueTable Table, DiagnosticBag Bag) Decode()
    {
        var loaded = fixture.Get();
        var types = Il2CppTypeDecoder.DecodeAll(loaded.Image, loaded.Resolved.TypesVa, loaded.Resolved.TypesCount, loaded.Resolved.Schema).Types;
        var bag = new DiagnosticBag();
        var table = DefaultValueDecoder.DecodeAll(loaded.Metadata, types, bag);
        return (loaded, types, table, bag);
    }

    [SkippableFact]
    public void DecodeAll_EveryRow_ZeroFailures()
    {
        SkipIfRealGameMissing();
        var (loaded, _, table, bag) = Decode();

        foreach (var d in bag)
        {
            output.WriteLine(d.ToString());
        }

        Assert.Equal(0, table.Failures);
        Assert.DoesNotContain(bag, d => d.Severity >= Severity.Degraded);
        Assert.Equal(20_071, loaded.Metadata.FieldDefaultValues.Length);
        Assert.Equal(19_637, table.FieldConstants.Count);
        Assert.Equal(434, table.FieldRvaRows);
        Assert.Equal(3_921, table.ParameterDefaults.Count);
        Assert.Equal(loaded.Metadata.ParameterDefaultValues.Length, table.ParameterDefaults.Count);
    }

    /// <summary>
    /// What the rows mean on a real game: every literal field (const, enum member) has exactly one row
    /// and HasDefault is set exactly on literals; the only non-literal rows are HasFieldRVA statics
    /// (static array initialiser data, e.g. &lt;PrivateImplementationDetails&gt;); and an enum member's
    /// row carries the enum's underlying primitive, not the enum type.
    /// </summary>
    [SkippableFact]
    public void Rows_LiteralsAndFieldRvaAreTheOnlyRowOwners_AndEnumRowsUseTheUnderlyingType()
    {
        SkipIfRealGameMissing();
        var (loaded, types, table, _) = Decode();
        var md = loaded.Metadata;
        FieldAttributes AttrsOf(int field) => (FieldAttributes)types[md.Fields[field].TypeIndex].Attrs;

        var rowFields = md.FieldDefaultValues.Select(r => r.FieldIndex).ToHashSet();
        var literals = Enumerable.Range(0, md.Fields.Length).Where(f => (AttrsOf(f) & FieldAttributes.Literal) != 0).ToHashSet();
        var hasDefault = Enumerable.Range(0, md.Fields.Length).Where(f => (AttrsOf(f) & FieldAttributes.HasDefault) != 0).ToHashSet();

        Assert.Equal(md.FieldDefaultValues.Length, rowFields.Count); // one row per field
        Assert.Equal(19_637, literals.Count);
        Assert.True(literals.SetEquals(hasDefault));
        Assert.Subset(rowFields, literals);
        var nonLiteralRows = rowFields.Except(literals).ToList();
        Assert.Equal(434, nonLiteralRows.Count);
        Assert.All(nonLiteralRows, f => Assert.Equal(FieldAttributes.Static | FieldAttributes.HasFieldRVA, AttrsOf(f) & (FieldAttributes.Static | FieldAttributes.HasFieldRVA | FieldAttributes.Literal)));
        Assert.Equal(literals.Count, table.FieldConstants.Count);

        var enumMemberRows = md.FieldDefaultValues.Where(r => literals.Contains(r.FieldIndex) && types[md.Fields[r.FieldIndex].TypeIndex].Kind == Il2CppTypeEnum.ValueType).ToList();
        Assert.True(enumMemberRows.Count > 17_000, $"only {enumMemberRows.Count} enum-member rows");
        Assert.All(enumMemberRows, r => Assert.NotEqual(Il2CppTypeEnum.ValueType, types[r.TypeIndex].Kind));
    }

    /// <summary>
    /// The committed sample (enum members, const fields of every row kind, extremes, non-ASCII
    /// strings, parameter defaults including null ones), each also produced by Redux — except the
    /// one row marked redux-int-min, where Redux misreads 0xFF (see the file's header).
    /// </summary>
    [SkippableFact]
    public void DefaultValueSample_MatchesTheCrossCheckedFixture()
    {
        SkipIfRealGameMissing();
        var (loaded, types, table, _) = Decode();
        var md = loaded.Metadata;

        var rows = File.ReadAllLines(TestPaths.RealEthyrialDefaultValuesPath)
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => l.Split('\t'))
            .ToList();
        Assert.True(rows.Count >= 100, $"expected >= 100 sampled rows, found {rows.Count}");
        foreach (var kind in new[] { "Int", "UInt", "Float", "Bool", "Char", "String", "Null" })
        {
            Assert.Contains(rows, r => r[5] == kind);
        }

        Assert.Contains(rows, r => r[6] == "18446744073709551615");
        Assert.Contains(rows, r => r[7] == "redux-int-min");

        var failures = new List<string>();
        foreach (var r in rows)
        {
            var index = int.Parse(r[1], CultureInfo.InvariantCulture);
            var (found, value, rowKind, member) = r[0] == "field"
                ? (table.FieldConstants.TryGetValue(index, out var fv), fv,
                    types[md.FieldDefaultValues.Single(x => x.FieldIndex == index).TypeIndex].Kind,
                    md.GetString(md.Fields[index].NameIndex))
                : (table.ParameterDefaults.TryGetValue(index, out var pv), pv,
                    types[md.ParameterDefaultValues.Single(x => x.ParameterIndex == index).TypeIndex].Kind,
                    md.GetString(md.Parameters[index].NameIndex));

            if (!r[3].Contains(member, StringComparison.Ordinal) || rowKind.ToString() != r[4])
            {
                failures.Add($"{r[0]} {index}: fixture names {r[3]} ({r[4]}), metadata has {member} ({rowKind})");
                continue;
            }

            var actual = found ? Format(value!) : "(missing)";
            var expected = r[5] + "\t" + r[6];
            if (actual != expected)
            {
                failures.Add($"{r[0]} {index} {r[2]}::{r[3]}: decoded {actual}, fixture {expected}");
            }
        }

        output.WriteLine($"{rows.Count} default values checked");
        Assert.True(failures.Count == 0, $"{failures.Count} mismatches:\n" + string.Join('\n', failures.Take(20)));
    }

    /// <summary>The fixture's text form: see its header.</summary>
    private static string Format(ConstantValue value) => value switch
    {
        ConstantValue.Null => "Null\t-",
        ConstantValue.Bool b => "Bool\t" + (b.Value ? "true" : "false"),
        ConstantValue.Char c => $"Char\tU+{(int)c.Value:X4}",
        ConstantValue.Int i => "Int\t" + i.Value.ToString(CultureInfo.InvariantCulture),
        ConstantValue.UInt u => "UInt\t" + u.Value.ToString(CultureInfo.InvariantCulture),
        ConstantValue.Float f => $"Float\t0x{BitConverter.DoubleToInt64Bits(f.Value):X16}",
        ConstantValue.String s => "String\t" + Escape(s.Value),
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    private static string Escape(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
        {
            sb.Append(ch switch
            {
                '\\' => "\\\\",
                '\t' => "\\t",
                '\n' => "\\n",
                '\r' => "\\r",
                _ when ch < 0x20 || ch > 0x7E => $"\\u{(int)ch:X4}",
                _ => ch.ToString(),
            });
        }

        return sb.ToString();
    }
}
