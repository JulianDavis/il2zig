using System.Collections.Immutable;
using System.Reflection;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Layout;
using DiagnosticCodes = Il2Zig.Core.Model.DiagnosticCodes;

namespace Il2Zig.Tests.Unit.Model.Layout;

/// <summary>I-3 (doc 06 §4): every rule of <see cref="FieldLayoutCalculator"/> on hand-built inputs.
/// Raw offsets are written the way <c>fieldOffsets</c> reports them (header included).</summary>
public class FieldLayoutCalculatorTests
{
    private static readonly TypeRef I8 = new TypeRef.Primitive(PrimitiveKind.I8);
    private static readonly TypeRef I16 = new TypeRef.Primitive(PrimitiveKind.I16);
    private static readonly TypeRef I32 = new TypeRef.Primitive(PrimitiveKind.I32);
    private static readonly TypeRef I64 = new TypeRef.Primitive(PrimitiveKind.I64);
    private static readonly TypeRef F32 = new TypeRef.Primitive(PrimitiveKind.F32);

    private static readonly LayoutTypeInput SystemObject = Type("System.Object", TypeKind.Class, 16, baseType: null);
    private static readonly LayoutTypeInput SystemValueType = Type("System.ValueType", TypeKind.Class, 16, Def("System.Object"));
    private static readonly LayoutTypeInput SystemEnum = Type("System.Enum", TypeKind.Class, 16, Def("System.ValueType"));
    private static readonly LayoutTypeInput SystemString = Type("System.String", TypeKind.Class, 22, Def("System.Object"),
        fields: [Inst("_stringLength", I32, 16), Inst("_firstChar", new TypeRef.Primitive(PrimitiveKind.Char), 20)]);

    private static TypeId Id(string name) => new(name);

    private static TypeRef.Definition Def(string name) => new(Id(name));

    private static LayoutFieldInput Inst(string name, TypeRef type, int? raw) => new(name, type, FieldAttributes.Public, raw);

    private static LayoutFieldInput Static(string name, TypeRef type, int? raw) => new(name, type, FieldAttributes.Public | FieldAttributes.Static, raw);

    private static LayoutFieldInput Literal(string name, TypeRef type, int? raw = 0) =>
        new(name, type, FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal | FieldAttributes.HasDefault, raw);

    private static LayoutTypeInput Type(
        string name, TypeKind kind, int? instanceSize, TypeRef? baseType, int? staticSize = 0, bool generic = false,
        PrimitiveKind? underlying = null, ImmutableArray<LayoutFieldInput> fields = default) =>
        new(Id(name), name, new TypeShape(kind, instanceSize, underlying, generic), baseType, staticSize, fields.IsDefault ? [] : fields);

    private static LayoutTypeInput Class(string name, int? instanceSize, params LayoutFieldInput[] fields) =>
        Type(name, TypeKind.Class, instanceSize, Def("System.Object"), fields: [.. fields]);

    private static LayoutTypeInput Struct(string name, int? instanceSize, params LayoutFieldInput[] fields) =>
        Type(name, TypeKind.Struct, instanceSize, Def("System.ValueType"), fields: [.. fields]);

    private static LayoutTypeInput Enum(string name, PrimitiveKind underlying, int instanceSize) =>
        Type(name, TypeKind.Enum, instanceSize, Def("System.Enum"), underlying: underlying,
            fields: [Inst("value__", new TypeRef.Primitive(underlying), 16), Literal("A", Def(name))]);

    private static (ImmutableDictionary<TypeId, TypeLayout> Layouts, DiagnosticBag Bag) Compute(params LayoutTypeInput[] types)
    {
        var bag = new DiagnosticBag();
        var all = new List<LayoutTypeInput> { SystemObject, SystemValueType, SystemEnum, SystemString };
        all.AddRange(types);
        return (FieldLayoutCalculator.Compute(all, bag), bag);
    }

    private static IEnumerable<string> DegradedCodes(DiagnosticBag bag) =>
        bag.Where(d => d.Severity == Severity.Degraded).Select(d => d.Code);

    [Fact]
    public void Class_InstanceOffsets_AreHeaderAdjusted_AndExact()
    {
        var (layouts, bag) = Compute(Class("Game.Player", 32, Inst("health", F32, 16), Inst("name", Def("System.String"), 24)));

        var player = layouts[Id("Game.Player")];
        Assert.Equal(LayoutStatus.Exact, player.Status);
        Assert.Equal([0, 8], player.Fields.Select(f => f.Offset));
        Assert.Equal([4, 8], player.Fields.Select(f => f.Size));
        Assert.All(player.Fields, f => Assert.Equal(FieldStorage.Instance, f.Storage));
        Assert.Empty(DegradedCodes(bag));
    }

    /// <summary>S-2: a value type's offsets are in the boxed convention too, so the same subtraction
    /// gives the unboxed layout (UnityEngine.Vector3 on Ethyrial: raw 16/20/24, instance_size 28).</summary>
    [Fact]
    public void Struct_InstanceOffsets_UseTheSameHeaderAdjustment()
    {
        var (layouts, _) = Compute(Struct("UnityEngine.Vector3", 28, Inst("x", F32, 16), Inst("y", F32, 20), Inst("z", F32, 24)));

        var v = layouts[Id("UnityEngine.Vector3")];
        Assert.Equal(LayoutStatus.Exact, v.Status);
        Assert.Equal([0, 4, 8], v.Fields.Select(f => f.Offset));
    }

    [Fact]
    public void Static_Offsets_AreRaw_NotHeaderAdjusted()
    {
        var (layouts, bag) = Compute(Type("Game.Config", TypeKind.Class, 16, Def("System.Object"), staticSize: 16,
            fields: [Static("instance", Def("Game.Config"), 0), Static("count", I32, 8)]));

        var config = layouts[Id("Game.Config")];
        Assert.Equal([0, 8], config.Fields.Select(f => f.Offset));
        Assert.All(config.Fields, f => Assert.Equal(FieldStorage.Static, f.Storage));
        Assert.Equal(LayoutStatus.Exact, config.Status);
        Assert.Empty(DegradedCodes(bag));
    }

    /// <summary>libil2cpp's THREAD_LOCAL_STATIC_MASK: the binary stores <c>0x80000000 | offset</c>;
    /// -1 (0xFFFFFFFF) shows up on open generic definitions. Both are thread-static, never an offset.</summary>
    [Theory]
    [InlineData(unchecked((int)0x80000000))]
    [InlineData(unchecked((int)0x80000018))]
    [InlineData(-1)]
    public void ThreadStatic_SignBitSentinel_BecomesThreadStaticWithNoOffset(int raw)
    {
        var (layouts, bag) = Compute(Type("System.Threading.Thread", TypeKind.Class, 24, Def("System.Object"), staticSize: 0,
            fields: [Inst("id", I32, 16), Static("current_thread", Def("System.Threading.Thread"), raw)]));

        var thread = layouts[Id("System.Threading.Thread")];
        Assert.Equal(FieldStorage.ThreadStatic, thread.Fields[1].Storage);
        Assert.Null(thread.Fields[1].Offset);
        Assert.Equal(LayoutStatus.Exact, thread.Status);
        Assert.Empty(DegradedCodes(bag));
        Assert.Contains(bag, d => d.Code == DiagnosticCodes.LayoutSummary && d.Message.Contains("1 thread-static", StringComparison.Ordinal));
    }

    [Fact]
    public void ClassifyStorage_LiteralWinsOverTheOffset_AndOnlyStaticsCanBeThreadStatic()
    {
        Assert.Equal(FieldStorage.Literal, FieldOffsetRules.ClassifyStorage(FieldAttributes.Static | FieldAttributes.Literal, -1));
        Assert.Equal(FieldStorage.ThreadStatic, FieldOffsetRules.ClassifyStorage(FieldAttributes.Static, -1));
        Assert.Equal(FieldStorage.Static, FieldOffsetRules.ClassifyStorage(FieldAttributes.Static, null));
        Assert.Equal(FieldStorage.Instance, FieldOffsetRules.ClassifyStorage(FieldAttributes.Public, -1));
    }

    [Fact]
    public void Literal_HasNoOffset_WhateverTheRawValue()
    {
        var (layouts, _) = Compute(Class("Game.Consts", 16, Literal("Max", I32, raw: 1234)));

        var field = layouts[Id("Game.Consts")].Fields[0];
        Assert.Equal(FieldStorage.Literal, field.Storage);
        Assert.Null(field.Offset);
        Assert.Null(field.Size);
    }

    [Fact]
    public void Enum_ValueField_IsExact_AndAnEnumFieldIsItsUnderlyingSize()
    {
        var (layouts, bag) = Compute(
            Enum("Game.Rarity", PrimitiveKind.U8, 17),
            Class("Game.Item", 24, Inst("rarity", Def("Game.Rarity"), 16), Inst("count", I32, 20)));

        Assert.Equal(LayoutStatus.Exact, layouts[Id("Game.Rarity")].Status);
        Assert.Equal(0, layouts[Id("Game.Rarity")].Fields[0].Offset);
        var item = layouts[Id("Game.Item")];
        Assert.Equal(LayoutStatus.Exact, item.Status);
        Assert.Equal(1, item.Fields[0].Size);
        Assert.Empty(DegradedCodes(bag));
    }

    [Fact]
    public void OpenGenericDefinition_IsApproximate_WithEveryOffsetNull()
    {
        var (layouts, bag) = Compute(Type("System.Collections.Generic.List`1", TypeKind.Class, 0, Def("System.Object"), generic: true,
            fields: [
                Inst("_items", new TypeRef.SzArray(new TypeRef.GenericParameter(0, false, "T")), 0),
                Inst("_size", I32, 0),
                Static("s_emptyArray", new TypeRef.SzArray(new TypeRef.GenericParameter(0, false, "T")), 0),
            ]));

        var list = layouts[Id("System.Collections.Generic.List`1")];
        Assert.Equal(LayoutStatus.Approximate, list.Status);
        Assert.All(list.Fields, f => Assert.Null(f.Offset));
        Assert.Empty(DegradedCodes(bag));
    }

    [Fact]
    public void FieldOfUnknownSize_MakesTheTypeApproximate_ButKeepsItsOffset()
    {
        var nullableInt = new TypeRef.GenericInstance(Id("System.Nullable`1"), [I32]);
        var (layouts, bag) = Compute(
            Type("System.Nullable`1", TypeKind.Struct, 0, Def("System.ValueType"), generic: true),
            Class("Game.Pet", 32, Inst("level", nullableInt, 16), Inst("hunger", I32, 24)));

        var pet = layouts[Id("Game.Pet")];
        Assert.Equal(LayoutStatus.Approximate, pet.Status);
        Assert.Equal([0, 8], pet.Fields.Select(f => f.Offset));
        Assert.Null(pet.Fields[0].Size);
        Assert.Empty(DegradedCodes(bag));
    }

    [Fact]
    public void ByValueStruct_ThatIsExact_KeepsTheContainerExact()
    {
        var (layouts, _) = Compute(
            Struct("UnityEngine.Vector3", 28, Inst("x", F32, 16), Inst("y", F32, 20), Inst("z", F32, 24)),
            Class("Game.Mover", 40, Inst("position", Def("UnityEngine.Vector3"), 16), Inst("speed", F32, 28)));

        var mover = layouts[Id("Game.Mover")];
        Assert.Equal(LayoutStatus.Exact, mover.Status);
        Assert.Equal(12, mover.Fields[0].Size);
    }

    /// <summary>UnityEngine.Color32 is an explicit-layout union (rgba overlaps r/g/b/a), so it is
    /// Unknown itself. Its size is still exact, so a container's offsets and sizes are all known and
    /// the container stays Exact; the emitter renders the field as bytes (doc 07 §4.4).</summary>
    [Fact]
    public void ByValueStruct_ThatIsNotExact_DoesNotDemoteTheContainer()
    {
        var (layouts, _) = Compute(
            Struct("UnityEngine.Color32", 20, Inst("rgba", I32, 16), Inst("r", I8, 16), Inst("g", I8, 17), Inst("b", I8, 18), Inst("a", I8, 19)),
            Class("Game.Tint", 24, Inst("color", Def("UnityEngine.Color32"), 16)));

        Assert.Equal(LayoutStatus.Unknown, layouts[Id("UnityEngine.Color32")].Status);
        var tint = layouts[Id("Game.Tint")];
        Assert.Equal(LayoutStatus.Exact, tint.Status);
        Assert.Equal(4, tint.Fields[0].Size);
        Assert.Equal(0, tint.Fields[0].Offset);
    }

    /// <summary>System.Collections.Concurrent.PaddedHeadAndTail on Ethyrial: explicit layout with gaps
    /// but no overlaps (raw 144/272, instance_size 400). Gaps are just padding.</summary>
    [Fact]
    public void ExplicitLayout_WithGapsButNoOverlap_IsExact()
    {
        var (layouts, bag) = Compute(Struct("System.Collections.Concurrent.PaddedHeadAndTail", 400, Inst("Head", I32, 144), Inst("Tail", I32, 272)));

        var padded = layouts[Id("System.Collections.Concurrent.PaddedHeadAndTail")];
        Assert.Equal(LayoutStatus.Exact, padded.Status);
        Assert.Equal([128, 256], padded.Fields.Select(f => f.Offset));
        Assert.Empty(DegradedCodes(bag));
    }

    [Fact]
    public void EmptyStruct_IsExact_AndEmbedsAsOneByte()
    {
        var (layouts, _) = Compute(
            Struct("Game.Marker", 17),
            Class("Game.Holder", 24, Inst("marker", Def("Game.Marker"), 16), Inst("id", I32, 20)));

        Assert.Equal(LayoutStatus.Exact, layouts[Id("Game.Marker")].Status);
        Assert.Equal(1, layouts[Id("Game.Holder")].Fields[0].Size);
        Assert.Equal(LayoutStatus.Exact, layouts[Id("Game.Holder")].Status);
    }

    [Fact]
    public void Inheritance_StatusIsTheTypesOwnVerdict_TheBaseDoesNotPropagate()
    {
        var nullableInt = new TypeRef.GenericInstance(Id("System.Nullable`1"), [I32]);
        var (layouts, bag) = Compute(
            Type("System.Nullable`1", TypeKind.Struct, 0, Def("System.ValueType"), generic: true),
            Class("Game.Base", 32, Inst("maybe", nullableInt, 16), Inst("id", I32, 24)),
            Type("Game.Derived", TypeKind.Class, 40, Def("Game.Base"), fields: [Inst("extra", I64, 32)]));

        Assert.Equal(LayoutStatus.Approximate, layouts[Id("Game.Base")].Status);
        var derived = layouts[Id("Game.Derived")];
        Assert.Equal(LayoutStatus.Exact, derived.Status);
        Assert.Equal(16, derived.Fields[0].Offset);
        Assert.Empty(DegradedCodes(bag));
    }

    [Fact]
    public void Inheritance_AnUnknownBaseDoesNotPropagateEither()
    {
        var (layouts, _) = Compute(
            Class("Game.Base", 24, Inst("a", I32, 8)), // below the header: Unknown
            Type("Game.Derived", TypeKind.Class, 32, Def("Game.Base"), fields: [Inst("b", I64, 24)]));

        Assert.Equal(LayoutStatus.Unknown, layouts[Id("Game.Base")].Status);
        Assert.Equal(LayoutStatus.Exact, layouts[Id("Game.Derived")].Status);
    }

    [Fact]
    public void GenericInstanceBase_DoesNotDemote()
    {
        var (layouts, bag) = Compute(
            Type("Game.Singleton`1", TypeKind.Class, 0, Def("System.Object"), generic: true),
            Type("Game.Manager", TypeKind.Class, 24, new TypeRef.GenericInstance(Id("Game.Singleton`1"), [Def("Game.Manager")]),
                fields: [Inst("state", I32, 16)]));

        var manager = layouts[Id("Game.Manager")];
        Assert.Equal(LayoutStatus.Exact, manager.Status);
        Assert.Equal(0, manager.Fields[0].Offset);
        Assert.Empty(DegradedCodes(bag));
    }

    [Fact]
    public void Guard_OffsetBelowHeader_IsUnknown_IL2220()
    {
        var (layouts, bag) = Compute(Class("Game.Bad", 24, Inst("a", I32, 8)));

        var bad = layouts[Id("Game.Bad")];
        Assert.Equal(LayoutStatus.Unknown, bad.Status);
        Assert.Null(bad.Fields[0].Offset);
        var d = Assert.Single(bag, x => x.Code == DiagnosticCodes.LayoutOffsetBelowHeader);
        Assert.Equal(Severity.Degraded, d.Severity);
        Assert.NotNull(d.Suggestion);
        Assert.Contains("Game.Bad", d.Context, StringComparison.Ordinal);
    }

    [Fact]
    public void Guard_StructOffsetBelowHeader_IsUnknownToo()
    {
        var (layouts, bag) = Compute(Struct("Game.BadStruct", 24, Inst("a", I32, 0)));

        Assert.Equal(LayoutStatus.Unknown, layouts[Id("Game.BadStruct")].Status);
        Assert.Contains(bag, d => d.Code == DiagnosticCodes.LayoutOffsetBelowHeader);
    }

    [Theory]
    [InlineData(20)] // an 8-byte field at 20 ends at 28 > 24
    [InlineData(24)] // starts exactly at instance_size
    public void Guard_FieldEndsPastInstanceSize_IsUnknown_IL2221(int raw)
    {
        var (layouts, bag) = Compute(Class("Game.Overrun", 24, Inst("big", I64, raw)));

        Assert.Equal(LayoutStatus.Unknown, layouts[Id("Game.Overrun")].Status);
        Assert.Null(layouts[Id("Game.Overrun")].Fields[0].Offset);
        var d = Assert.Single(bag, x => x.Code == DiagnosticCodes.LayoutFieldExceedsInstanceSize);
        Assert.Equal(Severity.Degraded, d.Severity);
        Assert.NotNull(d.Suggestion);
    }

    [Fact]
    public void Guard_FieldOfUnknownSizeStartingAtInstanceSize_IsStillCaught()
    {
        var (layouts, bag) = Compute(Class("Game.Overrun", 24, Inst("t", new TypeRef.GenericParameter(0, false, "T"), 24)));

        Assert.Equal(LayoutStatus.Unknown, layouts[Id("Game.Overrun")].Status);
        Assert.Contains(bag, d => d.Code == DiagnosticCodes.LayoutFieldExceedsInstanceSize);
    }

    [Fact]
    public void Guard_OverlappingFields_IsUnknown_ButEachOffsetIsKept_IL2222()
    {
        var (layouts, bag) = Compute(Struct("System.Variant", 32, Inst("bVal", I8, 24), Inst("sVal", I16, 24), Inst("lVal", I64, 24)));

        var variant = layouts[Id("System.Variant")];
        Assert.Equal(LayoutStatus.Unknown, variant.Status);
        Assert.Equal([8, 8, 8], variant.Fields.Select(f => f.Offset));
        var d = Assert.Single(bag, x => x.Code == DiagnosticCodes.LayoutFieldsOverlap);
        Assert.Equal(Severity.Warning, d.Severity);
        Assert.NotNull(d.Suggestion);
        Assert.Empty(DegradedCodes(bag)); // explicit layout is expected, not a degradation
    }

    [Fact]
    public void Guard_Overlap_IsFoundWhateverTheDeclarationOrder()
    {
        var (layouts, _) = Compute(Struct("Game.U", 32, Inst("c", I16, 20), Inst("a", I64, 16)));

        Assert.Equal(LayoutStatus.Unknown, layouts[Id("Game.U")].Status);
    }

    [Fact]
    public void Guard_FieldInsideTheBaseTypesRegion_IsUnknown_IL2223()
    {
        var (layouts, bag) = Compute(
            Class("Game.Base", 32, Inst("a", I64, 16), Inst("b", I64, 24)),
            Type("Game.Derived", TypeKind.Class, 40, Def("Game.Base"), fields: [Inst("c", I64, 24)]));

        var derived = layouts[Id("Game.Derived")];
        Assert.Equal(LayoutStatus.Unknown, derived.Status);
        Assert.Null(derived.Fields[0].Offset);
        var d = Assert.Single(bag, x => x.Code == DiagnosticCodes.LayoutFieldBeforeBaseEnd);
        Assert.Equal(Severity.Degraded, d.Severity);
        Assert.NotNull(d.Suggestion);
    }

    [Fact]
    public void Guard_NoSizeRecord_IsUnknown_IL2224()
    {
        var (layouts, bag) = Compute(Class("Game.NoSize", null, Inst("a", I32, 16)));

        Assert.Equal(LayoutStatus.Unknown, layouts[Id("Game.NoSize")].Status);
        Assert.Null(layouts[Id("Game.NoSize")].Fields[0].Offset);
        var d = Assert.Single(bag, x => x.Code == DiagnosticCodes.LayoutMissingData);
        Assert.Equal(Severity.Degraded, d.Severity);
        Assert.NotNull(d.Suggestion);
    }

    [Fact]
    public void Guard_MissingInstanceOffset_IsUnknown_IL2224()
    {
        var (layouts, bag) = Compute(Class("Game.NoOffset", 24, Inst("a", I32, null)));

        Assert.Equal(LayoutStatus.Unknown, layouts[Id("Game.NoOffset")].Status);
        Assert.Contains(bag, d => d.Code == DiagnosticCodes.LayoutMissingData);
    }

    [Fact]
    public void Guard_StaticWithoutStaticSize_HasNoOffset_IL2224()
    {
        var (layouts, bag) = Compute(Type("Game.S", TypeKind.Class, 16, Def("System.Object"), staticSize: null, fields: [Static("x", I32, 0)]));

        Assert.Null(layouts[Id("Game.S")].Fields[0].Offset);
        Assert.Equal(LayoutStatus.Exact, layouts[Id("Game.S")].Status); // statics don't affect the instance layout
        Assert.Contains(bag, d => d.Code == DiagnosticCodes.LayoutMissingData);
    }

    [Theory]
    [InlineData(4, 4)]  // an 8-byte static at 4 in a 4-byte block
    [InlineData(8, 8)]  // starts at the end
    public void Guard_StaticOutsideItsBlock_HasNoOffset_IL2225(int raw, int staticSize)
    {
        var (layouts, bag) = Compute(Type("Game.S", TypeKind.Class, 16, Def("System.Object"), staticSize: staticSize, fields: [Static("x", I64, raw)]));

        Assert.Null(layouts[Id("Game.S")].Fields[0].Offset);
        var d = Assert.Single(bag, x => x.Code == DiagnosticCodes.LayoutStaticOutOfRange);
        Assert.Equal(Severity.Degraded, d.Severity);
        Assert.NotNull(d.Suggestion);
    }

    [Fact]
    public void Guard_InheritanceCycle_IsUnknown_IL2226()
    {
        var (layouts, bag) = Compute(
            Type("Game.A", TypeKind.Class, 16, Def("Game.B")),
            Type("Game.B", TypeKind.Class, 16, Def("Game.A")));

        Assert.Equal(LayoutStatus.Unknown, layouts[Id("Game.A")].Status);
        Assert.Equal(LayoutStatus.Unknown, layouts[Id("Game.B")].Status);
        var d = Assert.Single(bag, x => x.Code == DiagnosticCodes.LayoutCycle);
        Assert.Equal(Severity.Degraded, d.Severity);
        Assert.NotNull(d.Suggestion);
    }

    [Fact]
    public void Guard_InheritanceCycle_OnlyTheTypesOnTheCycleAreUnknown()
    {
        var (layouts, _) = Compute(
            Type("Game.A", TypeKind.Class, 16, Def("Game.B")),
            Type("Game.B", TypeKind.Class, 16, Def("Game.A")),
            Type("Game.C", TypeKind.Class, 24, Def("Game.A"), fields: [Inst("x", I32, 16)]));

        Assert.Equal(LayoutStatus.Exact, layouts[Id("Game.C")].Status);
    }

    [Fact]
    public void Guard_UnresolvableBaseType_IsUnknown_IL2227()
    {
        var (layouts, bag) = Compute(
            Type("Game.Orphan", TypeKind.Class, 24, new TypeRef.Opaque("Missing.Base", "unresolved"), fields: [Inst("a", I32, 16)]),
            Type("Game.Lost", TypeKind.Class, 24, Def("Not.In.Model"), fields: [Inst("a", I32, 16)]));

        Assert.Equal(LayoutStatus.Unknown, layouts[Id("Game.Orphan")].Status);
        Assert.Equal(LayoutStatus.Unknown, layouts[Id("Game.Lost")].Status);
        var d = Assert.Single(bag, x => x.Code == DiagnosticCodes.LayoutBaseUnresolvable);
        Assert.Equal(Severity.Degraded, d.Severity);
        Assert.NotNull(d.Suggestion);
        Assert.Contains("2 type(s)", d.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Summary_IL2228_CountsEachStatus_Once()
    {
        var (_, bag) = Compute(
            Class("Game.Ok", 24, Inst("a", I32, 16)),
            Class("Game.Bad", 24, Inst("a", I32, 8)),
            Type("Game.G`1", TypeKind.Class, 0, Def("System.Object"), generic: true));

        var summary = Assert.Single(bag, d => d.Code == DiagnosticCodes.LayoutSummary);
        Assert.Equal(Severity.Info, summary.Severity);
        // 4 always-present BCL types + Game.Ok are exact.
        Assert.Contains("5 exact, 1 approximate, 1 unknown", summary.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Diagnostics_AreAggregatedPerCode_NotPerField()
    {
        var (_, bag) = Compute(
            Class("Game.Bad1", 24, Inst("a", I32, 0), Inst("b", I32, 4)),
            Class("Game.Bad2", 24, Inst("a", I32, 8)));

        var d = Assert.Single(bag, x => x.Code == DiagnosticCodes.LayoutOffsetBelowHeader);
        Assert.Contains("3 occurrence(s) in 2 type(s)", d.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Compute_RejectsDuplicateTypeIds()
    {
        var a = Class("Game.Dup", 16);
        Assert.Throws<ArgumentException>(() => FieldLayoutCalculator.Compute([a, a], new DiagnosticBag()));
    }

    [Fact]
    public void LayoutTypeInput_From_PairsFieldsWithTheirRawOffsets()
    {
        var type = ModelTestBuilders.Type("Game.dll", "Game", "Player") with { InstanceSize = 24, StaticSize = 4 };
        var hp = ModelTestBuilders.Field(type.Id, "hp", I32) with { Offset = null };
        var count = ModelTestBuilders.Field(type.Id, "count", I32) with { Attributes = FieldAttributes.Static, Offset = null };

        var input = LayoutTypeInput.From(type, [hp, count], [16, 0]);

        Assert.Equal(type.Id, input.Id);
        Assert.Equal(new TypeShape(TypeKind.Class, 24, null, false), input.Shape);
        Assert.Equal(4, input.StaticSize);
        Assert.Equal([16, 0], input.Fields.Select(f => f.RawOffset));
        Assert.Equal(FieldAttributes.Static, input.Fields[1].Attributes);
        Assert.Throws<ArgumentException>(() => LayoutTypeInput.From(type, [hp], [16, 0]));
    }
}
