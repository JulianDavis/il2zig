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
    /// one row marked redux-int-min, where Redux misreads 0xFF (see the file's header). Checked
    /// against the built model: <see cref="FieldSymbol.ConstantValue"/> and
    /// <see cref="ParamSymbol.DefaultValue"/>.
    /// </summary>
    [SkippableFact]
    public void DefaultValueSample_ModelMatchesTheCrossCheckedFixture()
    {
        SkipIfRealGameMissing();
        var (loaded, types, _, _) = Decode();
        var md = loaded.Metadata;
        var (fieldAt, paramAt) = ModelLookups(loaded);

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
            var (value, rowKind, member) = r[0] == "field"
                ? (fieldAt(index).ConstantValue,
                    types[md.FieldDefaultValues.Single(x => x.FieldIndex == index).TypeIndex].Kind,
                    fieldAt(index).Name)
                : (paramAt(index).DefaultValue,
                    types[md.ParameterDefaultValues.Single(x => x.ParameterIndex == index).TypeIndex].Kind,
                    paramAt(index).Name);

            if (!r[3].Contains(member, StringComparison.Ordinal) || rowKind.ToString() != r[4])
            {
                failures.Add($"{r[0]} {index}: fixture names {r[3]} ({r[4]}), model has {member} ({rowKind})");
                continue;
            }

            var actual = value is not null ? Format(value) : "(missing)";
            var expected = r[5] + "\t" + r[6];
            if (actual != expected)
            {
                failures.Add($"{r[0]} {index} {r[2]}::{r[3]}: decoded {actual}, fixture {expected}");
            }
        }

        output.WriteLine($"{rows.Count} default values checked");
        Assert.True(failures.Count == 0, $"{failures.Count} mismatches:\n" + string.Join('\n', failures.Take(20)));
    }

    /// <summary>
    /// The model carries every decoded value: a <see cref="FieldSymbol.ConstantValue"/> on every
    /// literal field (and on nothing else), a <see cref="ParamSymbol.DefaultValue"/> on exactly the
    /// parameters with a <c>parameterDefaultValues</c> row. Each enum member's constant is typed by
    /// its enum's underlying type: signed → Int, unsigned → UInt, char → Char, bool → Bool.
    /// </summary>
    [SkippableFact]
    public void Model_CarriesEveryConstant_EnumMembersTypedByTheUnderlyingType()
    {
        SkipIfRealGameMissing();
        var (loaded, _, _, _) = Decode();
        var model = loaded.Model;
        var (_, paramAt) = ModelLookups(loaded);

        Assert.All(model.Fields, f => Assert.Equal(f.Storage == FieldStorage.Literal, f.ConstantValue is not null));
        Assert.Equal(19_637, model.Fields.Count(f => f.ConstantValue is not null));

        var withDefault = loaded.Metadata.ParameterDefaultValues.Select(r => r.ParameterIndex).ToHashSet();
        Assert.Equal(3_921, withDefault.Count);
        for (var p = 0; p < loaded.Metadata.Parameters.Length; p++)
        {
            Assert.Equal(withDefault.Contains(p), paramAt(p).DefaultValue is not null);
        }

        var fieldsById = model.Fields.ToDictionary(f => f.Id);
        var enumMembers = 0;
        var mistyped = new List<string>();
        foreach (var e in model.Types.Where(t => t.Kind == TypeKind.Enum))
        {
            var underlying = e.Enum!.UnderlyingType;
            foreach (var f in e.Fields.Select(id => fieldsById[id]).Where(f => f.Storage == FieldStorage.Literal))
            {
                enumMembers++;
                var ok = (underlying, f.ConstantValue) switch
                {
                    (PrimitiveKind.I8 or PrimitiveKind.I16 or PrimitiveKind.I32 or PrimitiveKind.I64, ConstantValue.Int) => true,
                    (PrimitiveKind.U8 or PrimitiveKind.U16 or PrimitiveKind.U32 or PrimitiveKind.U64, ConstantValue.UInt) => true,
                    (PrimitiveKind.Char, ConstantValue.Char) => true,
                    (PrimitiveKind.Bool, ConstantValue.Bool) => true,
                    _ => false,
                };
                if (!ok)
                {
                    mistyped.Add($"{e.FullName}.{f.Name}: {underlying} enum, constant {f.ConstantValue}");
                }
            }
        }

        output.WriteLine($"{enumMembers:N0} enum members checked");
        Assert.True(enumMembers > 17_000);
        Assert.True(mistyped.Count == 0, string.Join('\n', mistyped.Take(20)));
    }

    /// <summary>
    /// The fully populated model (offsets, thread statics, every constant kind) survives
    /// <c>symbols.json</c> exactly: deep-equal, floats compared bit for bit. Also checks the model
    /// really contains the hard cases — NaN, both infinities, <c>ulong.MaxValue</c>,
    /// <c>int.MinValue</c>, non-ASCII strings, thread statics — so the round trip proves something.
    /// </summary>
    [SkippableFact]
    public void SymbolsJson_FullyPopulatedModel_RoundTripsExactly()
    {
        SkipIfRealGameMissing();
        var model = fixture.Get().Model;

        var constants = model.Fields.Select(f => f.ConstantValue)
            .Concat(model.Methods.SelectMany(m => m.Parameters).Select(p => p.DefaultValue))
            .OfType<ConstantValue>()
            .ToList();
        Assert.Contains(constants, c => c is ConstantValue.Float f && double.IsNaN(f.Value));
        Assert.Contains(constants, c => c is ConstantValue.Float f && double.IsPositiveInfinity(f.Value));
        Assert.Contains(constants, c => c is ConstantValue.Float f && double.IsNegativeInfinity(f.Value));
        Assert.Contains(constants, c => c is ConstantValue.UInt { Value: ulong.MaxValue });
        Assert.Contains(constants, c => c is ConstantValue.Int { Value: int.MinValue });
        Assert.Contains(constants, c => c is ConstantValue.String s && s.Value.Any(ch => ch > 0x7F));
        Assert.Contains(constants, c => c is ConstantValue.Char);
        Assert.Contains(constants, c => c is ConstantValue.Bool);
        Assert.Contains(constants, c => c is ConstantValue.Null);
        Assert.Contains(model.Fields, f => f.Storage == FieldStorage.ThreadStatic);

        var back = Core.Emit.Json.SymbolsJson.ReadFromString(Core.Emit.Json.SymbolsJson.WriteToString(model));

        Emit.Json.SymbolModelDeepEqual.AssertEqual(model, back);
    }

    /// <summary>Global metadata field/parameter index → the model symbol. The model's types are in
    /// type-definition order, each type's fields and methods in metadata order.</summary>
    private static (Func<int, FieldSymbol> FieldAt, Func<int, ParamSymbol> ParamAt) ModelLookups(EthyrialModelFixture.Loaded loaded)
    {
        var md = loaded.Metadata;
        var model = loaded.Model;
        var fieldsById = model.Fields.ToDictionary(f => f.Id);
        var methodsById = model.Methods.ToDictionary(m => m.Id);

        var fieldByGlobal = new FieldSymbol[md.Fields.Length];
        var paramByGlobal = new ParamSymbol[md.Parameters.Length];
        for (var i = 0; i < md.TypeDefinitions.Length; i++)
        {
            var t = md.TypeDefinitions[i];
            var ts = model.Types[i];
            for (var j = 0; j < t.FieldCount; j++)
            {
                fieldByGlobal[t.FieldStart + j] = fieldsById[ts.Fields[j]];
            }

            for (var j = 0; j < t.MethodCount; j++)
            {
                var row = md.Methods[t.MethodStart + j];
                var m = methodsById[ts.Methods[j]];
                for (var p = 0; p < row.ParameterCount; p++)
                {
                    paramByGlobal[row.ParameterStart + p] = m.Parameters[p];
                }
            }
        }

        return (i => fieldByGlobal[i], i => paramByGlobal[i]);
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
