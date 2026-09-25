namespace Il2Zig.Core.Model;

/// <summary>
/// Field layout (doc 06 §4, <see cref="Layout.FieldLayoutCalculator"/>) and constant/default-value
/// decoding (<see cref="Resolve.DefaultValueDecoder"/>) diagnostics: the <c>IL2220</c>–<c>IL2239</c>
/// part of the model-building sub-range (see the parent partial's summary). Every code below has a
/// test that triggers it (<c>tests/Il2Zig.Tests.Unit/Model/Layout/</c>,
/// <c>tests/Il2Zig.Tests.Unit/DefaultValueDecoderTests.cs</c>). Each is reported once per code per
/// run, with a count and a few examples in <see cref="Diagnostics.Diagnostic.Context"/>, not once
/// per symbol.
/// </summary>
public static partial class DiagnosticCodes
{
    /// <summary>Doc 06 §4 guard: an instance field's raw offset is below the 16-byte object header
    /// (negative once header-adjusted). The type degrades to <see cref="LayoutStatus.Unknown"/> and
    /// the field's <see cref="FieldSymbol.Offset"/> is null.</summary>
    public const string LayoutOffsetBelowHeader = "IL2220";

    /// <summary>Doc 06 §4 guard: an instance field ends past the type's <c>instance_size</c>
    /// (<c>raw + sizeof(field) &gt; instance_size</c>). <see cref="LayoutStatus.Unknown"/>; the field's
    /// offset is null.</summary>
    public const string LayoutFieldExceedsInstanceSize = "IL2221";

    /// <summary>Doc 06 §4 guard: two instance fields overlap — <c>[FieldOffset]</c> explicit layout
    /// (a union). Legal, but not representable yet (M7), so the type degrades to
    /// <see cref="LayoutStatus.Unknown"/>. Each field's own offset is still correct and kept. A
    /// <c>Warning</c>, not <c>Degraded</c>: an expected, known-unsupported feature, not a data problem.</summary>
    public const string LayoutFieldsOverlap = "IL2222";

    /// <summary>An instance field starts before its base type's <c>instance_size</c> ends — it would
    /// overwrite an inherited field. <see cref="LayoutStatus.Unknown"/>; the field's offset is
    /// null.</summary>
    public const string LayoutFieldBeforeBaseEnd = "IL2223";

    /// <summary>A type has fields but the binary gave no usable size record
    /// (<c>Il2CppTypeDefinitionSizes</c> missing, or an <c>instance_size</c> smaller than the object
    /// header), or an instance field has no offset at all. Nothing can be checked:
    /// <see cref="LayoutStatus.Unknown"/>, and every affected offset is null.</summary>
    public const string LayoutMissingData = "IL2224";

    /// <summary>A static field's offset falls outside the type's <c>static_fields_size</c> block. The
    /// field's offset is null (statics do not affect <see cref="LayoutStatus"/>, which describes the
    /// instance <c>Fields</c> struct).</summary>
    public const string LayoutStaticOutOfRange = "IL2225";

    /// <summary>An inheritance cycle (<c>class A : B</c>, <c>class B : A</c>). IL2CPP itself
    /// refuses to load such a type, so seeing one means the input is
    /// corrupt. Every type on the cycle is <see cref="LayoutStatus.Unknown"/>.</summary>
    public const string LayoutCycle = "IL2226";

    /// <summary>A type's base type could not be laid out at all: it is a
    /// <see cref="TypeRef.Opaque"/>, or a <see cref="TypeRef.Definition"/> not in the model. The
    /// derived type's own fields may be fine, but its inherited region is unknown:
    /// <see cref="LayoutStatus.Unknown"/>.</summary>
    public const string LayoutBaseUnresolvable = "IL2227";

    /// <summary><c>Info</c>: how many types came out <see cref="LayoutStatus.Exact"/>,
    /// <see cref="LayoutStatus.Approximate"/> and <see cref="LayoutStatus.Unknown"/>, and how many
    /// fields were thread-static. Emitted once per run.</summary>
    public const string LayoutSummary = "IL2228";

    /// <summary>A <c>fieldDefaultValues</c> or <c>parameterDefaultValues</c> row could not be decoded
    /// the way libil2cpp's <c>BlobReader::GetConstantValueFromBlob</c> would (out-of-range data index,
    /// truncated blob, invalid compressed integer, invalid UTF-8, or a type libil2cpp itself cannot
    /// decode as a constant). The field's <see cref="FieldSymbol.ConstantValue"/> / the parameter's
    /// <see cref="ParamSymbol.DefaultValue"/> is left null.</summary>
    public const string DefaultValueDecodeFailed = "IL2230";

    /// <summary>A <see cref="FieldStorage.Literal"/> field has no <c>fieldDefaultValues</c> row, so
    /// its constant value is unknown (never observed on a real game: ECMA-335 requires every literal
    /// field to have a Constant row).</summary>
    public const string LiteralWithoutDefaultValue = "IL2231";

    /// <summary><c>Info</c>: how many field constants and parameter defaults were decoded, and how
    /// many <c>fieldDefaultValues</c> rows were field-RVA initialiser data rather than constants.
    /// Emitted once per run.</summary>
    public const string DefaultValueSummary = "IL2232";
}
