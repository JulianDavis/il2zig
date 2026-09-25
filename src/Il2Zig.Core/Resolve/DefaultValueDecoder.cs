using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Reflection;
using System.Text;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Metadata;
using Il2Zig.Core.Model;
using DiagnosticCodes = Il2Zig.Core.Model.DiagnosticCodes;

namespace Il2Zig.Core.Resolve;

/// <summary>Why one default-value blob entry could not be decoded.</summary>
public sealed class DefaultValueDecodeException(string message) : Exception(message);

/// <summary>
/// Decodes <c>fieldDefaultValues</c>/<c>parameterDefaultValues</c> rows out of
/// <see cref="MetadataFile.DefaultValueData"/> into typed <see cref="ConstantValue"/>s, exactly the
/// way libil2cpp reads them (Unity 6000.3.11f1, v39):
/// <list type="bullet">
/// <item><c>GlobalMetadata::GetFieldDefaultValue</c>/<c>GetParameterDefaultValue</c>: the row's
/// <c>dataIndex</c> is a byte offset into <c>fieldAndParameterDefaultValueData</c>;
/// <c>kDefaultValueIndexNull</c> (-1) means "no data" (a <c>null</c> default).</item>
/// <item><c>BlobReader::GetConstantValueFromBlob</c> (<c>vm-utils/BlobReader.cpp</c>) decodes by the
/// <b>row's</b> <c>typeIndex</c>, not the field's type — for an enum member that is the underlying
/// primitive. <c>BOOLEAN</c>/<c>I1</c>/<c>U1</c>: 1 byte. <c>CHAR</c>/<c>I2</c>/<c>U2</c>: 2 bytes LE.
/// <c>I4</c>/<c>U4</c>: <b>compressed</b> (<c>ReadCompressedInt32</c>/<c>ReadCompressedUInt32</c>,
/// <c>utils/MemoryRead.cpp</c>). <c>I8</c>/<c>U8</c>/<c>R8</c>: 8 bytes LE. <c>R4</c>: 4 bytes LE.
/// <c>STRING</c>: a compressed <c>int32</c> byte length (-1 = null) then that many UTF-8 bytes, no
/// terminator. <c>CLASS</c>/<c>OBJECT</c>/<c>GENERICINST</c>: must have no data (null).</item>
/// </list>
/// </summary>
public static class DefaultValueDecoder
{
    /// <summary><c>FIELD_ATTRIBUTE_HAS_FIELD_RVA</c>: the field's row holds its RVA initialiser bytes
    /// (<c>Field::GetData</c>), not a constant.</summary>
    private const FieldAttributes HasFieldRva = FieldAttributes.HasFieldRVA;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Decodes the value at <paramref name="dataIndex"/> as <paramref name="kind"/>. Throws
    /// <see cref="DefaultValueDecodeException"/> for anything libil2cpp could not decode either
    /// (out-of-range index, truncated data, a malformed compressed integer, invalid UTF-8, a kind that
    /// is not a constant type, or <c>-1</c> for a primitive, which libil2cpp would dereference).
    /// </summary>
    /// <remarks>A <c>-1</c> index on a value-type or generic-parameter parameter is how C#'s
    /// <c>= default</c> is encoded (ECMA-335 stores it as a null-reference constant); it decodes to
    /// <see cref="ConstantValue.Null"/> too, meaning "the type's default value".</remarks>
    public static ConstantValue Decode(ReadOnlySpan<byte> data, int dataIndex, Il2CppTypeEnum kind)
    {
        if (dataIndex == -1)
        {
            return kind switch
            {
                Il2CppTypeEnum.String or Il2CppTypeEnum.Class or Il2CppTypeEnum.Object or Il2CppTypeEnum.GenericInst
                    or Il2CppTypeEnum.SzArray or Il2CppTypeEnum.Array or Il2CppTypeEnum.ValueType or Il2CppTypeEnum.Var
                    or Il2CppTypeEnum.MVar or Il2CppTypeEnum.Ptr or Il2CppTypeEnum.FnPtr => new ConstantValue.Null(),
                _ => throw new DefaultValueDecodeException($"no data (index -1) for a {kind} constant"),
            };
        }

        if (dataIndex < 0 || dataIndex > data.Length)
        {
            throw new DefaultValueDecodeException($"data index {dataIndex} is outside the {data.Length}-byte blob");
        }

        var pos = dataIndex;
        switch (kind)
        {
            case Il2CppTypeEnum.Boolean:
                return new ConstantValue.Bool(Take(data, ref pos, 1)[0] != 0);
            case Il2CppTypeEnum.I1:
                return new ConstantValue.Int((sbyte)Take(data, ref pos, 1)[0]);
            case Il2CppTypeEnum.U1:
                return new ConstantValue.UInt(Take(data, ref pos, 1)[0]);
            case Il2CppTypeEnum.Char:
                return new ConstantValue.Char((char)BinaryPrimitives.ReadUInt16LittleEndian(Take(data, ref pos, 2)));
            case Il2CppTypeEnum.I2:
                return new ConstantValue.Int(BinaryPrimitives.ReadInt16LittleEndian(Take(data, ref pos, 2)));
            case Il2CppTypeEnum.U2:
                return new ConstantValue.UInt(BinaryPrimitives.ReadUInt16LittleEndian(Take(data, ref pos, 2)));
            case Il2CppTypeEnum.I4:
                return new ConstantValue.Int(ReadCompressedInt32(data, ref pos));
            case Il2CppTypeEnum.U4:
                return new ConstantValue.UInt(ReadCompressedUInt32(data, ref pos));
            case Il2CppTypeEnum.I8:
                return new ConstantValue.Int(BinaryPrimitives.ReadInt64LittleEndian(Take(data, ref pos, 8)));
            case Il2CppTypeEnum.U8:
                return new ConstantValue.UInt(BinaryPrimitives.ReadUInt64LittleEndian(Take(data, ref pos, 8)));
            case Il2CppTypeEnum.R4:
                return new ConstantValue.Float(BinaryPrimitives.ReadSingleLittleEndian(Take(data, ref pos, 4)));
            case Il2CppTypeEnum.R8:
                return new ConstantValue.Float(BinaryPrimitives.ReadDoubleLittleEndian(Take(data, ref pos, 8)));
            case Il2CppTypeEnum.String:
            {
                var length = ReadCompressedInt32(data, ref pos);
                if (length == -1)
                {
                    return new ConstantValue.Null();
                }

                if (length < 0)
                {
                    throw new DefaultValueDecodeException($"string length {length} at {dataIndex}");
                }

                var bytes = Take(data, ref pos, length);
                try
                {
                    return new ConstantValue.String(StrictUtf8.GetString(bytes));
                }
                catch (DecoderFallbackException ex)
                {
                    throw new DefaultValueDecodeException($"string at {dataIndex} is not valid UTF-8: {ex.Message}");
                }
            }

            default:
                throw new DefaultValueDecodeException($"a {kind} value with data (index {dataIndex}) is not a constant libil2cpp can decode");
        }
    }

    /// <summary>libil2cpp's <c>ReadCompressedUInt32</c> (<c>utils/MemoryRead.cpp</c>): 1 byte
    /// <c>0xxxxxxx</c>; 2 bytes <c>10xxxxxx</c>; 4 bytes <c>110xxxxx</c>, big-endian payload;
    /// <c>0xF0</c> then a raw little-endian <c>uint32</c>; <c>0xFE</c> = <c>UINT32_MAX - 1</c>;
    /// <c>0xFF</c> = <c>UINT32_MAX</c>. Any other lead byte is invalid.</summary>
    public static uint ReadCompressedUInt32(ReadOnlySpan<byte> data, ref int pos)
    {
        var lead = Take(data, ref pos, 1)[0];
        if ((lead & 0x80) == 0)
        {
            return lead;
        }

        if ((lead & 0xC0) == 0x80)
        {
            return ((uint)(lead & 0x3F) << 8) | Take(data, ref pos, 1)[0];
        }

        if ((lead & 0xE0) == 0xC0)
        {
            var rest = Take(data, ref pos, 3);
            return ((uint)(lead & 0x1F) << 24) | ((uint)rest[0] << 16) | ((uint)rest[1] << 8) | rest[2];
        }

        return lead switch
        {
            0xF0 => BinaryPrimitives.ReadUInt32LittleEndian(Take(data, ref pos, 4)),
            0xFE => uint.MaxValue - 1,
            0xFF => uint.MaxValue,
            _ => throw new DefaultValueDecodeException($"invalid compressed-integer lead byte 0x{lead:X2} at {pos - 1}"),
        };
    }

    /// <summary>libil2cpp's <c>ReadCompressedInt32</c>: the unsigned encoding, zig-zag style — bit 0
    /// is the sign, <c>n &gt;&gt; 1</c> the magnitude, negative values offset by one — with
    /// <c>UINT32_MAX</c> standing for <c>INT32_MIN</c>.</summary>
    public static int ReadCompressedInt32(ReadOnlySpan<byte> data, ref int pos)
    {
        var encoded = ReadCompressedUInt32(data, ref pos);
        if (encoded == uint.MaxValue)
        {
            return int.MinValue;
        }

        var magnitude = (int)(encoded >> 1);
        return (encoded & 1) != 0 ? -(magnitude + 1) : magnitude;
    }

    /// <summary>
    /// Decodes every <c>fieldDefaultValues</c> and <c>parameterDefaultValues</c> row of
    /// <paramref name="metadata"/>. <paramref name="types"/> is the decoded
    /// <c>metadataRegistration.types[]</c> (<see cref="Il2CppTypeDecoder.DecodeAll"/>), indexed by
    /// <c>TypeIndex</c>: it gives each row's value type and each field's attributes. A row that fails
    /// is left out and reported (<see cref="DiagnosticCodes.DefaultValueDecodeFailed"/>, one
    /// aggregated diagnostic); a literal field with no row is reported
    /// (<see cref="DiagnosticCodes.LiteralWithoutDefaultValue"/>).
    /// </summary>
    public static DefaultValueTable DecodeAll(MetadataFile metadata, IReadOnlyList<DecodedIl2CppType> types, DiagnosticBag bag)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(bag);

        var data = metadata.DefaultValueData.AsSpan();
        var failures = new List<string>();
        var fieldRvaRows = 0;

        var fields = ImmutableDictionary.CreateBuilder<int, ConstantValue>();
        foreach (var row in metadata.FieldDefaultValues)
        {
            var where = $"fieldDefaultValues[field {row.FieldIndex}]";
            if (row.FieldIndex < 0 || row.FieldIndex >= metadata.Fields.Length)
            {
                failures.Add($"{where}: field index out of range");
                continue;
            }

            var fieldAttrs = AttributesOf(types, metadata.Fields[row.FieldIndex].TypeIndex);
            if ((fieldAttrs & HasFieldRva) != 0 && (fieldAttrs & FieldAttributes.HasDefault) == 0)
            {
                // Field::GetData: an RVA field's row holds its initialiser bytes (the backing store of
                // a static array initialiser), not a constant. Not a failure — just not ours to decode.
                fieldRvaRows++;
                continue;
            }

            if (TryDecode(data, row.TypeIndex, row.DataIndex, types, where, failures) is { } value)
            {
                fields[row.FieldIndex] = value;
            }
        }

        var parameters = ImmutableDictionary.CreateBuilder<int, ConstantValue>();
        foreach (var row in metadata.ParameterDefaultValues)
        {
            var where = $"parameterDefaultValues[parameter {row.ParameterIndex}]";
            if (TryDecode(data, row.TypeIndex, row.DataIndex, types, where, failures) is { } value)
            {
                parameters[row.ParameterIndex] = value;
            }
        }

        // A literal whose row exists but failed to decode is already counted as a failure above.
        var fieldsWithRow = metadata.FieldDefaultValues.Select(r => r.FieldIndex).ToHashSet();
        var literalsWithoutValue = new List<int>();
        for (var i = 0; i < metadata.Fields.Length; i++)
        {
            if ((AttributesOf(types, metadata.Fields[i].TypeIndex) & FieldAttributes.Literal) != 0 && !fieldsWithRow.Contains(i))
            {
                literalsWithoutValue.Add(i);
            }
        }

        if (failures.Count > 0)
        {
            bag.Add(Severity.Degraded, DiagnosticCodes.DefaultValueDecodeFailed,
                $"{failures.Count:N0} default-value row(s) could not be decoded; those constants and parameter defaults are omitted",
                context: string.Join("; ", failures.Take(5)),
                suggestion: "the default-value data does not match libil2cpp's encoding for this metadata version; check the schema's fieldDefaultValues/parameterDefaultValues widths (ADR-0008) and report the game.");
        }

        if (literalsWithoutValue.Count > 0)
        {
            bag.Add(Severity.Degraded, DiagnosticCodes.LiteralWithoutDefaultValue,
                $"{literalsWithoutValue.Count:N0} literal field(s) have no default-value row; their values are omitted",
                context: "field indices: " + string.Join(", ", literalsWithoutValue.Take(10)),
                suggestion: "every const/enum member should have a fieldDefaultValues row; if many are missing, the fieldDefaultValues table is probably mis-read (check its schema widths).");
        }

        bag.Add(Severity.Info, DiagnosticCodes.DefaultValueSummary,
            $"default values: {fields.Count:N0} field constant(s), {parameters.Count:N0} parameter default(s) decoded; "
                + $"{fieldRvaRows:N0} field-RVA initialiser row(s) skipped; {failures.Count:N0} failure(s)");

        return new DefaultValueTable(fields.ToImmutable(), parameters.ToImmutable(), fieldRvaRows, failures.Count);
    }

    private static ConstantValue? TryDecode(
        ReadOnlySpan<byte> data, int typeIndex, int dataIndex, IReadOnlyList<DecodedIl2CppType> types, string where, List<string> failures)
    {
        if (typeIndex < 0 || typeIndex >= types.Count)
        {
            failures.Add($"{where}: type index {typeIndex} out of range");
            return null;
        }

        try
        {
            return Decode(data, dataIndex, types[typeIndex].Kind);
        }
        catch (DefaultValueDecodeException ex)
        {
            failures.Add($"{where}: {ex.Message}");
            return null;
        }
    }

    private static FieldAttributes AttributesOf(IReadOnlyList<DecodedIl2CppType> types, int typeIndex) =>
        typeIndex >= 0 && typeIndex < types.Count ? (FieldAttributes)types[typeIndex].Attrs : default;

    private static ReadOnlySpan<byte> Take(ReadOnlySpan<byte> data, ref int pos, int count)
    {
        if (count < 0 || pos > data.Length - count)
        {
            throw new DefaultValueDecodeException($"{count} byte(s) at {pos} run past the end of the {data.Length}-byte blob");
        }

        var slice = data.Slice(pos, count);
        pos += count;
        return slice;
    }
}

/// <summary><see cref="DefaultValueDecoder.DecodeAll"/>'s result.</summary>
/// <param name="FieldConstants">Keyed by global field index (<c>typeDef.fieldStart + i</c>): what
/// <see cref="FieldSymbol.ConstantValue"/> gets for a <see cref="FieldStorage.Literal"/> field.</param>
/// <param name="ParameterDefaults">Keyed by global parameter index (<c>method.parameterStart + i</c>):
/// what <see cref="ParamSymbol.DefaultValue"/> gets.</param>
/// <param name="FieldRvaRows">Rows that were field-RVA initialiser bytes, not constants.</param>
/// <param name="Failures">Rows that could not be decoded.</param>
public sealed record DefaultValueTable(
    ImmutableDictionary<int, ConstantValue> FieldConstants,
    ImmutableDictionary<int, ConstantValue> ParameterDefaults,
    int FieldRvaRows,
    int Failures);
