using System.Buffers.Binary;
using System.Reflection;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Metadata;
using Il2Zig.Core.Model;
using Il2Zig.Core.Resolve;
using Il2Zig.Core.Schema;
using Il2Zig.Fixtures;
using DiagnosticCodes = Il2Zig.Core.Model.DiagnosticCodes;

namespace Il2Zig.Tests.Unit;

/// <summary>
/// <see cref="DefaultValueDecoder"/> against libil2cpp 6000.3.11f1's
/// <c>BlobReader::GetConstantValueFromBlob</c> and <c>utils/MemoryRead.cpp</c>'s compressed integers.
/// </summary>
public class DefaultValueDecoderTests
{
    private static uint ReadU(params byte[] bytes)
    {
        var pos = 0;
        var value = DefaultValueDecoder.ReadCompressedUInt32(bytes, ref pos);
        Assert.Equal(bytes.Length, pos);
        return value;
    }

    private static int ReadI(params byte[] bytes)
    {
        var pos = 0;
        var value = DefaultValueDecoder.ReadCompressedInt32(bytes, ref pos);
        Assert.Equal(bytes.Length, pos);
        return value;
    }

    private static ConstantValue Decode(Il2CppTypeEnum kind, params byte[] bytes) => DefaultValueDecoder.Decode(bytes, 0, kind);

    [Fact]
    public void CompressedUInt32_EveryEncodingForm()
    {
        Assert.Equal(0u, ReadU(0x00));
        Assert.Equal(0x7Fu, ReadU(0x7F));
        Assert.Equal(0x80u, ReadU(0x80, 0x80));
        Assert.Equal(0x3FFFu, ReadU(0xBF, 0xFF));
        Assert.Equal(0x4000u, ReadU(0xC0, 0x00, 0x40, 0x00));
        Assert.Equal(0x1FFFFFFFu, ReadU(0xDF, 0xFF, 0xFF, 0xFF));
        Assert.Equal(0x20000000u, ReadU(0xF0, 0x00, 0x00, 0x00, 0x20)); // raw little-endian after 0xF0
        Assert.Equal(uint.MaxValue - 1, ReadU(0xFE));
        Assert.Equal(uint.MaxValue, ReadU(0xFF));
    }

    [Theory]
    [InlineData(new byte[] { 0xE0 })]
    [InlineData(new byte[] { 0xF1 })]
    [InlineData(new byte[] { 0x80 })]             // 2-byte form, truncated
    [InlineData(new byte[] { 0xC0, 0x00 })]       // 4-byte form, truncated
    [InlineData(new byte[] { 0xF0, 0x00, 0x00 })] // 5-byte form, truncated
    public void CompressedUInt32_InvalidOrTruncated_Throws(byte[] bytes)
    {
        Assert.Throws<DefaultValueDecodeException>(() =>
        {
            var pos = 0;
            DefaultValueDecoder.ReadCompressedUInt32(bytes, ref pos);
        });
    }

    /// <summary>Bit 0 is the sign; negatives are offset by one; 0xFF (UINT32_MAX) is INT32_MIN
    /// and 0xFE is INT32_MAX. (Il2CppInspectorRedux's Bin2Object returns int.MaxValue for 0xFF —
    /// libil2cpp is authoritative.)</summary>
    [Fact]
    public void CompressedInt32_SignInBitZero_WithTheSpecialExtremes()
    {
        Assert.Equal(0, ReadI(0x00));
        Assert.Equal(-1, ReadI(0x01));
        Assert.Equal(1, ReadI(0x02));
        Assert.Equal(-2, ReadI(0x03));
        Assert.Equal(1000, ReadI(0x87, 0xD0)); // 2000 in the 2-byte form
        Assert.Equal(int.MaxValue, ReadI(0xFE));
        Assert.Equal(int.MinValue, ReadI(0xFF));
        Assert.Equal(int.MinValue + 1, ReadI(0xF0, 0xFD, 0xFF, 0xFF, 0xFF));
    }

    [Fact]
    public void Decode_FixedWidthKinds_LittleEndian_SignedOrUnsignedByKind()
    {
        Assert.Equal(new ConstantValue.Bool(true), Decode(Il2CppTypeEnum.Boolean, 0x01));
        Assert.Equal(new ConstantValue.Bool(false), Decode(Il2CppTypeEnum.Boolean, 0x00));
        Assert.Equal(new ConstantValue.Int(-1), Decode(Il2CppTypeEnum.I1, 0xFF));
        Assert.Equal(new ConstantValue.UInt(255), Decode(Il2CppTypeEnum.U1, 0xFF));
        Assert.Equal(new ConstantValue.Char('A'), Decode(Il2CppTypeEnum.Char, 0x41, 0x00));
        Assert.Equal(new ConstantValue.Char('￿'), Decode(Il2CppTypeEnum.Char, 0xFF, 0xFF));
        Assert.Equal(new ConstantValue.Int(-2), Decode(Il2CppTypeEnum.I2, 0xFE, 0xFF));
        Assert.Equal(new ConstantValue.UInt(0xFFFE), Decode(Il2CppTypeEnum.U2, 0xFE, 0xFF));
        Assert.Equal(new ConstantValue.Int(long.MinValue), Decode(Il2CppTypeEnum.I8, 0, 0, 0, 0, 0, 0, 0, 0x80));
        Assert.Equal(new ConstantValue.UInt(ulong.MaxValue), Decode(Il2CppTypeEnum.U8, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF));
        Assert.Equal(new ConstantValue.Float(1.5), Decode(Il2CppTypeEnum.R4, 0x00, 0x00, 0xC0, 0x3F));
        Assert.Equal(new ConstantValue.Float(-0.25), Decode(Il2CppTypeEnum.R8, 0, 0, 0, 0, 0, 0, 0xD0, 0xBF));
    }

    [Fact]
    public void Decode_I4AndU4_AreCompressed()
    {
        Assert.Equal(new ConstantValue.Int(-2), Decode(Il2CppTypeEnum.I4, 0x03));
        Assert.Equal(new ConstantValue.Int(int.MinValue), Decode(Il2CppTypeEnum.I4, 0xFF));
        Assert.Equal(new ConstantValue.UInt(uint.MaxValue), Decode(Il2CppTypeEnum.U4, 0xFF));
        Assert.Equal(new ConstantValue.UInt(200), Decode(Il2CppTypeEnum.U4, 0x80, 0xC8));
    }

    [Fact]
    public void Decode_FloatSpecials_ArePreservedBitForBit()
    {
        var nan = (ConstantValue.Float)Decode(Il2CppTypeEnum.R4, 0x00, 0x00, 0xC0, 0xFF);
        Assert.True(double.IsNaN(nan.Value));
        var inf = (ConstantValue.Float)Decode(Il2CppTypeEnum.R8, 0, 0, 0, 0, 0, 0, 0xF0, 0x7F);
        Assert.True(double.IsPositiveInfinity(inf.Value));
    }

    [Fact]
    public void Decode_String_IsACompressedByteLengthThenUtf8_NoTerminator()
    {
        Assert.Equal(new ConstantValue.String("hi"), Decode(Il2CppTypeEnum.String, 0x04, (byte)'h', (byte)'i', 0xAA)); // trailing byte ignored
        Assert.Equal(new ConstantValue.String(""), Decode(Il2CppTypeEnum.String, 0x00));
        Assert.Equal(new ConstantValue.String("年"), Decode(Il2CppTypeEnum.String, 0x06, 0xE5, 0xB9, 0xB4));
        Assert.Equal(new ConstantValue.Null(), Decode(Il2CppTypeEnum.String, 0x01)); // length -1
    }

    [Fact]
    public void Decode_ReadsAtTheDataIndex()
    {
        byte[] blob = [0x99, 0x99, 0x04, 0x00];
        Assert.Equal(new ConstantValue.Int(2), DefaultValueDecoder.Decode(blob, 2, Il2CppTypeEnum.I4));
    }

    [Theory]
    [InlineData(Il2CppTypeEnum.String)]
    [InlineData(Il2CppTypeEnum.Class)]
    [InlineData(Il2CppTypeEnum.Object)]
    [InlineData(Il2CppTypeEnum.GenericInst)]
    [InlineData(Il2CppTypeEnum.SzArray)]
    [InlineData(Il2CppTypeEnum.ValueType)]
    [InlineData(Il2CppTypeEnum.Var)]
    [InlineData(Il2CppTypeEnum.MVar)]
    [InlineData(Il2CppTypeEnum.Ptr)]
    public void Decode_NoDataIndex_IsNull_ForReferenceValueAndGenericKinds(Il2CppTypeEnum kind) =>
        Assert.Equal(new ConstantValue.Null(), DefaultValueDecoder.Decode([], -1, kind));

    [Theory]
    [InlineData(Il2CppTypeEnum.I4)]
    [InlineData(Il2CppTypeEnum.Boolean)]
    [InlineData(Il2CppTypeEnum.R8)]
    public void Decode_NoDataIndex_ForAPrimitive_Throws(Il2CppTypeEnum kind) =>
        Assert.Throws<DefaultValueDecodeException>(() => DefaultValueDecoder.Decode([], -1, kind));

    [Fact]
    public void Decode_Malformed_Throws()
    {
        Assert.Throws<DefaultValueDecodeException>(() => DefaultValueDecoder.Decode([0x00], 5, Il2CppTypeEnum.I4));   // index past the end
        Assert.Throws<DefaultValueDecodeException>(() => Decode(Il2CppTypeEnum.I8, 0x00, 0x00));                    // truncated
        Assert.Throws<DefaultValueDecodeException>(() => Decode(Il2CppTypeEnum.String, 0x08, (byte)'a'));            // length past the end
        Assert.Throws<DefaultValueDecodeException>(() => Decode(Il2CppTypeEnum.String, 0x03));                       // length -2
        Assert.Throws<DefaultValueDecodeException>(() => Decode(Il2CppTypeEnum.String, 0x02, 0xC3));                 // invalid UTF-8
        Assert.Throws<DefaultValueDecodeException>(() => Decode(Il2CppTypeEnum.Class, 0x00));                        // CLASS with data
        Assert.Throws<DefaultValueDecodeException>(() => Decode(Il2CppTypeEnum.ValueType, 0x00));                    // a struct is not a constant
        Assert.Throws<DefaultValueDecodeException>(() => Decode(Il2CppTypeEnum.SzArray, 0x00));                      // custom-attribute-only
    }

    // --- DecodeAll over a forge-built metadata file ------------------------------------------

    private const ushort LiteralAttrs = (ushort)(FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal | FieldAttributes.HasDefault);
    private const ushort RvaAttrs = (ushort)(FieldAttributes.Assembly | FieldAttributes.Static | FieldAttributes.InitOnly | FieldAttributes.HasFieldRVA);

    private static byte[] Le64(long v)
    {
        var b = new byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(b, v);
        return b;
    }

    /// <summary>
    /// A forge metadata file, plus a stand-in for <c>metadataRegistration.types[]</c> that gives each
    /// field's and row's <c>TypeIndex</c> the kind and attributes a test wants (the forge's own binary
    /// side can't express Literal or HasFieldRVA). Keyed by member name.
    /// </summary>
    private static (MetadataFile Metadata, List<DecodedIl2CppType> Types) Build(
        Action<TypeBuilder> fields, Dictionary<string, (Il2CppTypeEnum Kind, ushort Attrs)> byName)
    {
        var fixture = new FixtureBuilder(schema: "v39")
            .Image("Game.dll", img => img.Type("Game", "Consts", t =>
            {
                fields(t);
                t.Method("Configure", Prim.Void, rva: 0x1000, m => m
                    .ParamWithDefault("retries", Prim.Int32, [0x06])      // 3
                    .ParamWithDefault("label", Prim.String, [0x01]));   // null string
            }))
            .Build();
        var metadata = MetadataReader.Read(fixture.GlobalMetadataBytes.AsSpan().ToArray(), SchemaSet.LoadDirectory(TestPaths.SchemasDirectory).Unwrap()).Unwrap();

        var count = metadata.Fields.Select(f => f.TypeIndex)
            .Concat(metadata.Parameters.Select(p => p.TypeIndex))
            .Concat(metadata.FieldDefaultValues.Select(r => r.TypeIndex))
            .Concat(metadata.ParameterDefaultValues.Select(r => r.TypeIndex))
            .Max() + 1;
        var types = Enumerable.Range(0, count)
            .Select(_ => new DecodedIl2CppType(0, Il2CppTypeEnum.Object, false, false, false, 0, Il2CppTypePayload.None.Instance))
            .ToList();

        foreach (var field in metadata.Fields)
        {
            if (byName.TryGetValue(metadata.GetString(field.NameIndex), out var spec))
            {
                types[field.TypeIndex] = types[field.TypeIndex] with { Kind = spec.Kind, Attrs = spec.Attrs };
            }
        }

        foreach (var row in metadata.ParameterDefaultValues)
        {
            var kind = metadata.GetString(metadata.Parameters[row.ParameterIndex].NameIndex) == "label" ? Il2CppTypeEnum.String : Il2CppTypeEnum.I4;
            types[row.TypeIndex] = types[row.TypeIndex] with { Kind = kind };
        }

        return (metadata, types);
    }

    private static int FieldIndex(MetadataFile metadata, string name) =>
        metadata.Fields.Select((f, i) => (f, i)).Single(x => metadata.GetString(x.f.NameIndex) == name).i;

    [Fact]
    public void DecodeAll_DecodesFieldConstantsAndParameterDefaults_ByTheRowsType()
    {
        var (metadata, types) = Build(
            t => t.ConstField("MaxHealth", Prim.Int32, [0xFF]).ConstField("Name", Prim.String, [0x04, (byte)'o', (byte)'k']),
            new() { ["MaxHealth"] = (Il2CppTypeEnum.I4, LiteralAttrs), ["Name"] = (Il2CppTypeEnum.String, LiteralAttrs) });
        var bag = new DiagnosticBag();

        var table = DefaultValueDecoder.DecodeAll(metadata, types, bag);

        Assert.Equal(new ConstantValue.Int(int.MinValue), table.FieldConstants[FieldIndex(metadata, "MaxHealth")]);
        Assert.Equal(new ConstantValue.String("ok"), table.FieldConstants[FieldIndex(metadata, "Name")]);
        var paramValues = metadata.ParameterDefaultValues.ToDictionary(
            r => metadata.GetString(metadata.Parameters[r.ParameterIndex].NameIndex), r => table.ParameterDefaults[r.ParameterIndex]);
        Assert.Equal(new ConstantValue.Int(3), paramValues["retries"]);
        Assert.Equal(new ConstantValue.Null(), paramValues["label"]);
        Assert.Equal(0, table.Failures);
        Assert.DoesNotContain(bag, d => d.Severity >= Severity.Degraded);
        var summary = Assert.Single(bag, d => d.Code == DiagnosticCodes.DefaultValueSummary);
        Assert.Equal(Severity.Info, summary.Severity);
        Assert.Contains("2 field constant(s), 2 parameter default(s)", summary.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DecodeAll_UndecodableRow_IsLeftOut_AndReported_IL2230()
    {
        var (metadata, types) = Build(
            t => t.ConstField("Good", Prim.Int32, [0x02]).ConstField("Bad", Prim.Int32, [0xE0]),
            new() { ["Good"] = (Il2CppTypeEnum.I4, LiteralAttrs), ["Bad"] = (Il2CppTypeEnum.I4, LiteralAttrs) });
        var bag = new DiagnosticBag();

        var table = DefaultValueDecoder.DecodeAll(metadata, types, bag);

        Assert.True(table.FieldConstants.ContainsKey(FieldIndex(metadata, "Good")));
        Assert.False(table.FieldConstants.ContainsKey(FieldIndex(metadata, "Bad")));
        Assert.Equal(1, table.Failures);
        var d = Assert.Single(bag, x => x.Code == DiagnosticCodes.DefaultValueDecodeFailed);
        Assert.Equal(Severity.Degraded, d.Severity);
        Assert.NotNull(d.Suggestion);
        Assert.Contains("0xE0", d.Context, StringComparison.Ordinal);
        Assert.DoesNotContain(bag, x => x.Code == DiagnosticCodes.LiteralWithoutDefaultValue); // it had a row
    }

    [Fact]
    public void DecodeAll_LiteralFieldWithNoRow_IsReported_IL2231()
    {
        var (metadata, types) = Build(
            t => t.ConstField("WithRow", Prim.Int32, [0x02]).Field("NoRow", Prim.Double, offset: 0x10),
            new() { ["WithRow"] = (Il2CppTypeEnum.I4, LiteralAttrs), ["NoRow"] = (Il2CppTypeEnum.R8, LiteralAttrs) });
        var bag = new DiagnosticBag();

        DefaultValueDecoder.DecodeAll(metadata, types, bag);

        var d = Assert.Single(bag, x => x.Code == DiagnosticCodes.LiteralWithoutDefaultValue);
        Assert.Equal(Severity.Degraded, d.Severity);
        Assert.NotNull(d.Suggestion);
        Assert.Contains(FieldIndex(metadata, "NoRow").ToString(System.Globalization.CultureInfo.InvariantCulture), d.Context, StringComparison.Ordinal);
    }

    /// <summary>Field::GetData: a HasFieldRVA field's row is its initialiser bytes (e.g. the
    /// backing store of a static array initialiser), not a constant — never decoded, never a failure.</summary>
    [Fact]
    public void DecodeAll_FieldRvaRow_IsSkipped_NotDecoded()
    {
        var (metadata, types) = Build(
            t => t.ConstField("Initialiser", Prim.Int64, Le64(0x0102030405060708)),
            new() { ["Initialiser"] = (Il2CppTypeEnum.ValueType, RvaAttrs) });
        var bag = new DiagnosticBag();

        var table = DefaultValueDecoder.DecodeAll(metadata, types, bag);

        Assert.Empty(table.FieldConstants);
        Assert.Equal(1, table.FieldRvaRows);
        Assert.Equal(0, table.Failures);
        Assert.DoesNotContain(bag, d => d.Severity >= Severity.Degraded);
    }
}
