using System.Collections.Immutable;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Emit.Zig;
using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Naming;
using Il2Zig.Tests.Unit.Model;

namespace Il2Zig.Tests.Unit.Emit.Zig.Types;

/// <summary>
/// M4 types track (doc 07 E-4/E-5/E-8/E-9): unit tests over small, hand-built models, covering every
/// <see cref="ZigTypeForm"/>, field flattening (incl. the name-clash rule), padding, <c>align(1)</c>,
/// the <c>Approximate</c> tail, enum aliases, reserved flat names, and shard/barrel ordering — the
/// acceptance list in the M4 brief. Every model is built with <see cref="ModelTestBuilders"/> and run
/// through the real <see cref="NamingPass"/> (never hand-faked <c>FlatName</c>/<c>EmitName</c>), so
/// these tests exercise the real naming contract the emitter depends on.
/// </summary>
public class ZigEmitterTypesTests
{
    private static (SymbolModel Model, ImmutableArray<SymbolsMapEntry> SymbolsMap) Name(SymbolModel model)
    {
        var bag = new DiagnosticBag();
        var result = NamingPass.Run(model, NamingOptions.Default, bag);
        Assert.DoesNotContain(bag, d => d.Severity is Severity.Error);
        return (result.Model, result.SymbolsMap);
    }

    private static EmitContext BuildContext(SymbolModel model, out ImmutableArray<SymbolsMapEntry> symbolsMap)
    {
        var (named, map) = Name(model);
        symbolsMap = map;
        return new EmitContext(named, map, ZigEmitOptions.Default);
    }

    private static string EmitOne(EmitContext ctx, TypeId id, EmitLog? log = null)
    {
        var w = new ZigSourceWriter();
        var fileScope = new HashSet<string>(EmitContext.ShardFileScopeNames) { ctx.Type(id).FlatName! };
        TypeEmitter.Emit(ctx.Type(id), w, ctx, log ?? new EmitLog(), fileScope);
        return w.ToString();
    }

    [Fact]
    public void Enum_WithNoMembers_HasNoDoubleBlankLine()
    {
        // Found by the fixtures compile gate: the blank line that separates the members from `_,`
        // doubled up with the one after `Self` when there were no members, and zig fmt rejects that.
        var image = ModelTestBuilders.Image("Game.dll");
        var e = ModelTestBuilders.Type("Game.dll", "Game", "Empty", TypeKind.Enum) with { Enum = new EnumInfo(PrimitiveKind.U8) };
        var model = new SymbolModel(ModelTestBuilders.Provenance(), [image], [e], [], [], [], []);
        var ctx = BuildContext(model, out _);

        var text = EmitOne(ctx, e.Id);

        Assert.Contains("const Self = @This();\n\n    _,\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ReferenceStruct_SimpleType_EmitsHeaderFieldsAndPadding()
    {
        var image = ModelTestBuilders.Image("Game.dll");
        var t = ModelTestBuilders.Type("Game.dll", "Game", "Foo", TypeKind.Class)
            with
            { InstanceSize = 24 }; // header 16 + 4 (health) + 4 pad = 24
        var health = ModelTestBuilders.Field(t.Id, "health", new TypeRef.Primitive(PrimitiveKind.F32), offset: 0);
        t = t with { Fields = [health.Id] };

        var model = new SymbolModel(ModelTestBuilders.Provenance(), [image], [t], [], [health], [], []);
        var ctx = BuildContext(model, out _);

        Assert.Equal(ZigTypeForm.ReferenceStruct, ctx.FormOf(t.Id));
        var text = EmitOne(ctx, t.Id);

        Assert.Contains("pub const Game_Foo = extern struct {", text, StringComparison.Ordinal);
        Assert.Contains("const Self = @This();", text, StringComparison.Ordinal);
        Assert.Contains("klass: *il2cpp.Il2CppClass,", text, StringComparison.Ordinal);
        Assert.Contains("monitor: ?*anyopaque,", text, StringComparison.Ordinal);
        Assert.Contains("fields: Fields,", text, StringComparison.Ordinal);
        Assert.Contains("health: f32, // +0x00", text, StringComparison.Ordinal);
        Assert.Contains("_pad_04: [4]u8 = [_]u8{0} ** 4, // +0x04", text, StringComparison.Ordinal);
        Assert.Contains("pub const cs_full_name = \"Game.Foo\";", text, StringComparison.Ordinal);
        Assert.Contains("pub const token: u32 = 0x00000001;", text, StringComparison.Ordinal);
        Assert.Contains("pub const instance_size: usize = 0x18;", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ValueStruct_IsItsOwnFields_AndHasBoxed()
    {
        var image = ModelTestBuilders.Image("UnityEngine.CoreModule.dll");
        var t = ModelTestBuilders.Type("UnityEngine.CoreModule.dll", "UnityEngine", "Vector2", TypeKind.Struct)
            with
            { InstanceSize = 24 }; // header 16 + 8 (x,y)
        var x = ModelTestBuilders.Field(t.Id, "x", new TypeRef.Primitive(PrimitiveKind.F32), offset: 0);
        var y = ModelTestBuilders.Field(t.Id, "y", new TypeRef.Primitive(PrimitiveKind.F32), offset: 4);
        t = t with { Fields = [x.Id, y.Id] };

        var model = new SymbolModel(ModelTestBuilders.Provenance(), [image], [t], [], [x, y], [], []);
        var ctx = BuildContext(model, out _);

        Assert.Equal(ZigTypeForm.ValueStruct, ctx.FormOf(t.Id));
        var text = EmitOne(ctx, t.Id);

        Assert.Contains("pub const UnityEngine_Vector2 = extern struct {", text, StringComparison.Ordinal);
        Assert.Contains("x: f32, // +0x00", text, StringComparison.Ordinal);
        Assert.Contains("y: f32, // +0x04", text, StringComparison.Ordinal);
        Assert.Contains("pub const Boxed = extern struct {", text, StringComparison.Ordinal);
        Assert.Contains("fields: Self,", text, StringComparison.Ordinal);
        Assert.DoesNotContain("pub const Fields", text, StringComparison.Ordinal); // the struct IS the fields
    }

    [Fact]
    public void Flattening_InheritsBaseFields_AtAbsoluteOffsets()
    {
        var image = ModelTestBuilders.Image("Game.dll");
        var baseType = ModelTestBuilders.Type("Game.dll", "Game", "Base", TypeKind.Class) with { InstanceSize = 20 }; // header16+4
        var baseField = ModelTestBuilders.Field(baseType.Id, "id", new TypeRef.Primitive(PrimitiveKind.I32), offset: 0);
        baseType = baseType with { Fields = [baseField.Id] };

        var derived = ModelTestBuilders.Type(
                "Game.dll", "Game", "Derived", TypeKind.Class,
                baseType: new TypeRef.Definition(baseType.Id))
            with
            { InstanceSize = 24 }; // header16 + inherited id(4) + own health(4)
        var health = ModelTestBuilders.Field(derived.Id, "health", new TypeRef.Primitive(PrimitiveKind.F32), offset: 4);
        derived = derived with { Fields = [health.Id] };

        var model = new SymbolModel(
            ModelTestBuilders.Provenance(), [image], [baseType, derived], [], [baseField, health], [], []);
        var ctx = BuildContext(model, out _);

        var text = EmitOne(ctx, derived.Id);
        Assert.Contains("— inherited from Base", text, StringComparison.Ordinal);
        Assert.Contains("id: i32, // +0x00", text, StringComparison.Ordinal);
        Assert.Contains("health: f32, // +0x04", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Flattening_NameClash_MostDerivedKeepsBareName_InheritedGetsSuffixed()
    {
        var image = ModelTestBuilders.Image("Game.dll");
        var baseType = ModelTestBuilders.Type("Game.dll", "Game", "Base", TypeKind.Class) with { InstanceSize = 20 };
        var baseField = ModelTestBuilders.Field(baseType.Id, "value", new TypeRef.Primitive(PrimitiveKind.I32), offset: 0);
        baseType = baseType with { Fields = [baseField.Id] };

        var derived = ModelTestBuilders.Type(
                "Game.dll", "Game", "Derived", TypeKind.Class,
                baseType: new TypeRef.Definition(baseType.Id))
            with
            { InstanceSize = 24 };
        var derivedField = ModelTestBuilders.Field(derived.Id, "value", new TypeRef.Primitive(PrimitiveKind.F32), offset: 4);
        derived = derived with { Fields = [derivedField.Id] };

        var model = new SymbolModel(
            ModelTestBuilders.Provenance(), [image], [baseType, derived], [], [baseField, derivedField], [], []);
        var ctx = BuildContext(model, out _);

        var text = EmitOne(ctx, derived.Id);

        // Most-derived (own) field keeps the bare name.
        Assert.Contains("value: f32, // +0x04", text, StringComparison.Ordinal);
        // Inherited field is renamed to avoid the clash.
        Assert.Contains("value__Base: i32, // +0x00", text, StringComparison.Ordinal);
        Assert.Contains("renamed: name clash", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Flattening_UntrustedAncestor_BecomesPadding()
    {
        var image = ModelTestBuilders.Image("Game.dll");
        // Base has Approximate layout: its fields must not be flattened in; the whole region pads.
        var baseType = ModelTestBuilders.Type("Game.dll", "Game", "Base", TypeKind.Class)
            with
            { InstanceSize = 20, Layout = LayoutStatus.Approximate };
        var baseField = ModelTestBuilders.Field(baseType.Id, "hidden", new TypeRef.Primitive(PrimitiveKind.I32), offset: 0);
        baseType = baseType with { Fields = [baseField.Id] };

        var derived = ModelTestBuilders.Type(
                "Game.dll", "Game", "Derived", TypeKind.Class,
                baseType: new TypeRef.Definition(baseType.Id))
            with
            { InstanceSize = 24 };
        var own = ModelTestBuilders.Field(derived.Id, "health", new TypeRef.Primitive(PrimitiveKind.F32), offset: 4);
        derived = derived with { Fields = [own.Id] };

        var model = new SymbolModel(
            ModelTestBuilders.Provenance(), [image], [baseType, derived], [], [baseField, own], [], []);
        var ctx = BuildContext(model, out _);

        var text = EmitOne(ctx, derived.Id);
        Assert.DoesNotContain("hidden", text, StringComparison.Ordinal);
        Assert.Contains("_pad_00: [4]u8 = [_]u8{0} ** 4, // +0x00", text, StringComparison.Ordinal);
        Assert.Contains("health: f32, // +0x04", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Approximate_StopsAtFirstUnrepresentableField_AndEmitsUnknownTail()
    {
        var image = ModelTestBuilders.Image("Game.dll");
        var t = ModelTestBuilders.Type("Game.dll", "Game", "Foo", TypeKind.Class)
            with
            { InstanceSize = 28, Layout = LayoutStatus.Approximate };
        var known = ModelTestBuilders.Field(t.Id, "id", new TypeRef.Primitive(PrimitiveKind.I32), offset: 0);
        var unknown = ModelTestBuilders.Field(t.Id, "weird", new TypeRef.GenericParameter(0, false, "T"), offset: 4);
        t = t with { Fields = [known.Id, unknown.Id] };

        var model = new SymbolModel(ModelTestBuilders.Provenance(), [image], [t], [], [known, unknown], [], []);
        var ctx = BuildContext(model, out _);
        var log = new EmitLog();

        var text = EmitOne(ctx, t.Id, log);

        Assert.Contains("id: i32, // +0x00", text, StringComparison.Ordinal);
        Assert.Contains("_unknown_tail: [8]u8 = [_]u8{0} ** 8, // +0x04", text, StringComparison.Ordinal);
        Assert.Contains("Layout approximate: 1 field(s) not laid out", text, StringComparison.Ordinal);
        Assert.Equal(1, log.CountOf(Il2Zig.Core.Emit.DiagnosticCodes.FieldsApproximateTail));
    }

    [Fact]
    public void MisalignedOffset_GetsAlign1()
    {
        var image = ModelTestBuilders.Image("Game.dll");
        // InstanceSize chosen so totalSize (16) is already a multiple of the container's own max
        // field alignment (8, from `big`) — isolating the per-field offset%alignment check this
        // test is about from the separate whole-container forcing case (see
        // StructNotAMultipleOfItsOwnAlignment_ForcesAlign1OnLastField).
        var t = ModelTestBuilders.Type("Game.dll", "Game", "Packed", TypeKind.Class) with { InstanceSize = 32 };
        var flag = ModelTestBuilders.Field(t.Id, "flag", new TypeRef.Primitive(PrimitiveKind.Bool), offset: 0);
        var big = ModelTestBuilders.Field(t.Id, "big", new TypeRef.Primitive(PrimitiveKind.I64), offset: 1);
        t = t with { Fields = [flag.Id, big.Id] };

        var model = new SymbolModel(ModelTestBuilders.Provenance(), [image], [t], [], [flag, big], [], []);
        var ctx = BuildContext(model, out _);

        var text = EmitOne(ctx, t.Id);
        Assert.Contains("flag: bool, // +0x00", text, StringComparison.Ordinal);
        Assert.Contains("big: i64 align(1), // +0x01", text, StringComparison.Ordinal);
    }

    [Fact]
    public void MisalignedEmbeddedStructField_GetsAlign1()
    {
        // Regression: found running this emitter against real Ethyrial (`TerrainTile`,
        // `RPGLibrary.Map.TileAt`). An embedded value-struct field's alignment must be computed
        // from its OWN fields, not assumed to be 1 — a leading struct field with real alignment > 1
        // can push a later field to a different offset than the metadata says unless align(1) is
        // applied, and the first version of this emitter got that wrong (assumed alignment 1,
        // silently under-applying align(1); see docs/07-zig-emitter.md §4.4's correction note).
        var image = ModelTestBuilders.Image("Game.dll");

        // A 6-byte struct (two i32... no: use i16 x3 = 6 bytes, alignment 2) so the container's
        // second field lands at an offset (6) that is a multiple of 2 (this struct's own alignment)
        // but not of 4 — reproducing the exact TerrainTile shape: a leading embedded struct whose
        // own alignment (not 1) determines whether the next field needs align(1).
        var inner = ModelTestBuilders.Type("Game.dll", "Game", "Position16", TypeKind.Struct) with { InstanceSize = 22 }; // header16+6
        var ix = ModelTestBuilders.Field(inner.Id, "x", new TypeRef.Primitive(PrimitiveKind.I16), offset: 0);
        var iy = ModelTestBuilders.Field(inner.Id, "y", new TypeRef.Primitive(PrimitiveKind.I16), offset: 2);
        var iz = ModelTestBuilders.Field(inner.Id, "z", new TypeRef.Primitive(PrimitiveKind.I16), offset: 4);
        inner = inner with { Fields = [ix.Id, iy.Id, iz.Id] };

        // InstanceSize chosen so totalSize (24) is a multiple of the container's own max field
        // alignment (4, from `data`), isolating this per-field case from the whole-container case.
        var outer = ModelTestBuilders.Type("Game.dll", "Game", "TileWithData", TypeKind.Struct) with { InstanceSize = 40 };
        var position = ModelTestBuilders.Field(outer.Id, "position", new TypeRef.Definition(inner.Id), offset: 0);
        // A trailing i32 at offset 6: Zig's natural layout for `extern struct { position: Position16,
        // data: i32 }` would insert 2 bytes of padding to reach offset 8 (i32's own alignment), which
        // is WRONG relative to the real metadata offset (6) unless align(1) forces it there.
        var data = ModelTestBuilders.Field(outer.Id, "data", new TypeRef.Primitive(PrimitiveKind.I32), offset: 6);
        outer = outer with { Fields = [position.Id, data.Id] };

        var model = new SymbolModel(
            ModelTestBuilders.Provenance(), [image], [inner, outer], [], [ix, iy, iz, position, data], [], []);
        var ctx = BuildContext(model, out _);

        var text = EmitOne(ctx, outer.Id);
        Assert.Contains("position: _r.Game_Position16, // +0x00", text, StringComparison.Ordinal);
        Assert.Contains("data: i32 align(1), // +0x06", text, StringComparison.Ordinal);
    }

    [Fact]
    public void StructNotAMultipleOfItsOwnAlignment_ForcesAlign1OnEveryField()
    {
        // Regression: found running this emitter against real Ethyrial
        // (RPGLibrary.Map.TileData+Data: 4 u64 fields + 1 u16 = 34 bytes, InstanceSize 16+34 with
        // no trailing pad in the metadata). A plain Zig extern struct with a u64 field always rounds
        // its own @sizeOf up to a multiple of 8 (40, not 34) — wrong, and it cascades: every type
        // that embeds this one by value inherits the wrong size too.
        //
        // A first version of this fix put align(1) on only the struct's LAST field, reasoning from
        // S-5 that a single align(1) field drops the whole container's @alignOf to 1 — but S-5's
        // own text already qualifies that: it only holds "when that's the field driving the
        // maximum". Here four fields (a-d) tie for the maximum (u64, alignment 8); align(1) on just
        // the last field (e, a u16) leaves a-d still setting that same maximum, so @sizeOf kept
        // rounding up regardless — confirmed failing against real Ethyrial before every field was
        // marked instead of just the last one.
        var image = ModelTestBuilders.Image("Game.dll");
        var t = ModelTestBuilders.Type("Game.dll", "Game", "Data", TypeKind.Struct) with { InstanceSize = 50 }; // header16+34
        var a = ModelTestBuilders.Field(t.Id, "a", new TypeRef.Primitive(PrimitiveKind.I64), offset: 0);
        var b = ModelTestBuilders.Field(t.Id, "b", new TypeRef.Primitive(PrimitiveKind.I64), offset: 8);
        var c = ModelTestBuilders.Field(t.Id, "c", new TypeRef.Primitive(PrimitiveKind.I64), offset: 16);
        var d = ModelTestBuilders.Field(t.Id, "d", new TypeRef.Primitive(PrimitiveKind.I64), offset: 24);
        var e = ModelTestBuilders.Field(t.Id, "e", new TypeRef.Primitive(PrimitiveKind.U16), offset: 32);
        t = t with { Fields = [a.Id, b.Id, c.Id, d.Id, e.Id] };

        var model = new SymbolModel(ModelTestBuilders.Provenance(), [image], [t], [], [a, b, c, d, e], [], []);
        var ctx = BuildContext(model, out _);

        var text = EmitOne(ctx, t.Id);
        Assert.Contains("a: i64 align(1), // +0x00", text, StringComparison.Ordinal);
        Assert.Contains("b: i64 align(1), // +0x08", text, StringComparison.Ordinal);
        Assert.Contains("c: i64 align(1), // +0x10", text, StringComparison.Ordinal);
        Assert.Contains("d: i64 align(1), // +0x18", text, StringComparison.Ordinal);
        Assert.Contains("e: u16 align(1), // +0x20", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ReferenceStruct_SizeNotAMultipleOfAlignment_DoesNotForceAlign1()
    {
        // Coordinator review (M4): the whole-struct align(1) fix (previous test) must be scoped to
        // ValueStruct only. Its justification is by-value embedding and array stride, both of which
        // only apply to a value type; a ReferenceStruct's Fields is never embedded or arrayed by
        // value, and IL2CPP class instance sizes routinely aren't a multiple of 8 — a pointer field
        // plus an int field is exactly 0x1C (28), not a multiple of 8. Forcing align(1) here would
        // be a pure ergonomic regression (an *align(1) pointer that ordinary functions won't accept)
        // for no correctness gain, since @sizeOf is allowed to round up past InstanceSize for a
        // ReferenceStruct (verify.zig's alignForward assertion already accounts for that).
        var image = ModelTestBuilders.Image("Game.dll");
        var t = ModelTestBuilders.Type("Game.dll", "Game", "Widget", TypeKind.Class) with { InstanceSize = 28 }; // header16+8+4 = 0x1C
        var target = ModelTestBuilders.Field(t.Id, "target", new TypeRef.Pointer(new TypeRef.Primitive(PrimitiveKind.I32)), offset: 0);
        var count = ModelTestBuilders.Field(t.Id, "count", new TypeRef.Primitive(PrimitiveKind.I32), offset: 8);
        t = t with { Fields = [target.Id, count.Id] };

        var model = new SymbolModel(ModelTestBuilders.Provenance(), [image], [t], [], [target, count], [], []);
        var ctx = BuildContext(model, out _);

        Assert.Equal(ZigTypeForm.ReferenceStruct, ctx.FormOf(t.Id));
        var text = EmitOne(ctx, t.Id);
        Assert.Contains("target: ?*i32, // +0x00", text, StringComparison.Ordinal);
        Assert.Contains("count: i32, // +0x08", text, StringComparison.Ordinal);
        Assert.DoesNotContain("align(1)", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Enum_DuplicateValue_BecomesAlias()
    {
        var image = ModelTestBuilders.Image("Game.dll");
        var t = ModelTestBuilders.Type("Game.dll", "Game", "Weapon", TypeKind.Enum)
            with
            { Enum = new EnumInfo(PrimitiveKind.I32) };

        var none = ModelTestBuilders.Field(t.Id, "None", new TypeRef.Definition(t.Id))
            with
            { Storage = FieldStorage.Literal, ConstantValue = new ConstantValue.Int(0) };
        var sword = ModelTestBuilders.Field(t.Id, "Sword", new TypeRef.Definition(t.Id))
            with
            { Storage = FieldStorage.Literal, ConstantValue = new ConstantValue.Int(1) };
        var oldSword = ModelTestBuilders.Field(t.Id, "OldSword", new TypeRef.Definition(t.Id))
            with
            { Storage = FieldStorage.Literal, ConstantValue = new ConstantValue.Int(1) };
        t = t with { Fields = [none.Id, sword.Id, oldSword.Id] };

        var model = new SymbolModel(ModelTestBuilders.Provenance(), [image], [t], [], [none, sword, oldSword], [], []);
        var ctx = BuildContext(model, out _);
        var log = new EmitLog();

        Assert.Equal(ZigTypeForm.Enum, ctx.FormOf(t.Id));
        var text = EmitOne(ctx, t.Id, log);

        Assert.Contains("None = 0,", text, StringComparison.Ordinal);
        Assert.Contains("Sword = 1,", text, StringComparison.Ordinal);
        Assert.DoesNotContain("OldSword = 1,", text, StringComparison.Ordinal);
        Assert.Contains("pub const OldSword: Self = .Sword;", text, StringComparison.Ordinal);
        Assert.Contains("_,", text, StringComparison.Ordinal);
        Assert.Equal(1, log.CountOf(Il2Zig.Core.Emit.DiagnosticCodes.EnumAliasCollapsed));

        // Zig rejects a `pub const` between container fields (found running this against real
        // Ethyrial: "declarations are not allowed between container fields") — the alias decl must
        // come after the trailing `_,` non-exhaustive marker, never between it and the last tag.
        var underscoreIndex = text.IndexOf("\n    _,\n", StringComparison.Ordinal);
        var aliasIndex = text.IndexOf("pub const OldSword", StringComparison.Ordinal);
        Assert.True(underscoreIndex >= 0 && aliasIndex > underscoreIndex, "alias const must come after `_,`");
    }

    [Fact]
    public void FieldNamedLikeAPrimitive_StaysBare()
    {
        // "type" is a Zig primitive-value name, quoted for a top-level declaration (doc 06 §3.1),
        // but a struct FIELD is a different grammar production that cannot shadow anything — and
        // `zig fmt` silently un-quotes `@"type"` back to bare `type` (found running this against
        // real Ethyrial), so quoting it here would fail zig fmt --check forever.
        var image = ModelTestBuilders.Image("Game.dll");
        var t = ModelTestBuilders.Type("Game.dll", "Game", "Weapon", TypeKind.Class) with { InstanceSize = 24 };
        var type = ModelTestBuilders.Field(t.Id, "type", new TypeRef.Primitive(PrimitiveKind.I32), offset: 0);
        t = t with { Fields = [type.Id] };

        var model = new SymbolModel(ModelTestBuilders.Provenance(), [image], [t], [], [type], [], []);
        var ctx = BuildContext(model, out _);

        var text = EmitOne(ctx, t.Id);
        Assert.Contains("type: i32, // +0x00", text, StringComparison.Ordinal);
        Assert.DoesNotContain("@\"type\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public void EmptyFieldsStruct_CollapsesToOneLine()
    {
        // zig fmt collapses an empty `extern struct { }` onto one line; a type with no own or
        // inherited instance fields (very common — most classes that only carry inherited/static
        // state) must match, or `zig fmt --check` fails on every such type (found running this
        // against real Ethyrial).
        var image = ModelTestBuilders.Image("Game.dll");
        var t = ModelTestBuilders.Type("Game.dll", "Game", "Marker", TypeKind.Class) with { InstanceSize = 16 };

        var model = new SymbolModel(ModelTestBuilders.Provenance(), [image], [t], [], [], [], []);
        var ctx = BuildContext(model, out _);

        var text = EmitOne(ctx, t.Id);
        Assert.Contains("pub const Fields = extern struct {};", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Opaque_ForUnknownLayout_HasNoFields()
    {
        var image = ModelTestBuilders.Image("Game.dll");
        var t = ModelTestBuilders.Type("Game.dll", "Game", "Mystery", TypeKind.Class)
            with
            { InstanceSize = 40, Layout = LayoutStatus.Unknown };

        var model = new SymbolModel(ModelTestBuilders.Provenance(), [image], [t], [], [], [], []);
        var ctx = BuildContext(model, out _);

        Assert.Equal(ZigTypeForm.Opaque, ctx.FormOf(t.Id));
        var text = EmitOne(ctx, t.Id);
        Assert.Contains("pub const Game_Mystery = opaque {", text, StringComparison.Ordinal);
        Assert.Contains("⚠ Layout unknown", text, StringComparison.Ordinal);
        Assert.DoesNotContain("pub const Fields", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ReservedFlatName_IsRenamed_ViaNamingPass()
    {
        var image = ModelTestBuilders.Image("Game.dll");
        var t = ModelTestBuilders.Type("Game.dll", "", "std", TypeKind.Class) with { InstanceSize = 16 };

        var model = new SymbolModel(ModelTestBuilders.Provenance(), [image], [t], [], [], [], []);
        var (named, symbolsMap) = Name(model);

        var final = named.Types.Single().FlatName;
        Assert.NotEqual("std", final);
        Assert.StartsWith("std", final, StringComparison.Ordinal);
        Assert.Contains(symbolsMap, e => e.Kind == "Type" && e.OriginalName == "std" && e.EmittedName == final);

        // And EmitContext must accept the result without throwing (the reserved-name guard it carries).
        _ = new EmitContext(named, symbolsMap, ZigEmitOptions.Default);
    }

    [Fact]
    public void ShardPlanner_ChunksByMaxTypesPerShard_InStableIdOrder()
    {
        var image = ModelTestBuilders.Image("Game.dll");
        var types = Enumerable.Range(0, 5)
            .Select(i => ModelTestBuilders.Type("Game.dll", "Game", $"T{i}", TypeKind.Class) with { InstanceSize = 16 })
            .ToImmutableArray();

        var model = new SymbolModel(ModelTestBuilders.Provenance(), [image], types, [], [], [], []);
        var ctx = BuildContext(model, out _);

        var plan = ShardPlanner.Plan(ctx.Model, ctx, maxTypesPerShard: 2);
        Assert.Equal(3, plan.Shards.Length);
        Assert.Equal(2, plan.Shards[0].Length);
        Assert.Equal(2, plan.Shards[1].Length);
        Assert.Single(plan.Shards[2]);
        Assert.Equal("types/t0000.zig", plan.FileName(0));
        Assert.Equal("types/t0002.zig", plan.FileName(2));

        // Stable-id order: each shard's ids are ascending ordinal.
        foreach (var shard in plan.Shards)
        {
            var ids = shard.Select(t => t.Id.Value).ToArray();
            Assert.Equal(ids.OrderBy(x => x, StringComparer.Ordinal), ids);
        }
    }

    [Fact]
    public void Barrel_SortedByFlatName_ImportsCorrectShard()
    {
        var image = ModelTestBuilders.Image("Game.dll");
        var a = ModelTestBuilders.Type("Game.dll", "Game", "Zeta", TypeKind.Class) with { InstanceSize = 16 };
        var b = ModelTestBuilders.Type("Game.dll", "Game", "Alpha", TypeKind.Class) with { InstanceSize = 16 };

        var model = new SymbolModel(ModelTestBuilders.Provenance(), [image], [a, b], [], [], [], []);
        var ctx = BuildContext(model, out _);
        var plan = ShardPlanner.Plan(ctx.Model, ctx, maxTypesPerShard: 400);
        var barrel = BarrelEmitter.Emit(ctx.Model, ctx, plan, ZigEmitOptions.Default);

        var alphaIndex = barrel.Content.IndexOf("Game_Alpha", StringComparison.Ordinal);
        var zetaIndex = barrel.Content.IndexOf("Game_Zeta", StringComparison.Ordinal);
        Assert.True(alphaIndex >= 0 && zetaIndex >= 0 && alphaIndex < zetaIndex, "barrel entries must be ordinal-sorted by flat name");
        Assert.Contains($"@import(\"{plan.FileName(0)}\").Game_Alpha", barrel.Content, StringComparison.Ordinal);
    }

    [Fact]
    public void Emit_TwoRunsOverSameModel_AreByteIdentical()
    {
        var image = ModelTestBuilders.Image("Game.dll");
        var baseType = ModelTestBuilders.Type("Game.dll", "Game", "Base", TypeKind.Class) with { InstanceSize = 20 };
        var baseField = ModelTestBuilders.Field(baseType.Id, "id", new TypeRef.Primitive(PrimitiveKind.I32), offset: 0);
        baseType = baseType with { Fields = [baseField.Id] };

        var derived = ModelTestBuilders.Type(
                "Game.dll", "Game", "Derived", TypeKind.Class, baseType: new TypeRef.Definition(baseType.Id))
            with
            { InstanceSize = 24 };
        var health = ModelTestBuilders.Field(derived.Id, "health", new TypeRef.Primitive(PrimitiveKind.F32), offset: 4);
        derived = derived with { Fields = [health.Id] };

        var value = ModelTestBuilders.Type("Game.dll", "Game", "Vec", TypeKind.Struct) with { InstanceSize = 20 };
        var x = ModelTestBuilders.Field(value.Id, "x", new TypeRef.Primitive(PrimitiveKind.F32), offset: 0);
        value = value with { Fields = [x.Id] };

        var e = ModelTestBuilders.Type("Game.dll", "Game", "Kind", TypeKind.Enum) with { Enum = new EnumInfo(PrimitiveKind.I32) };
        var m0 = ModelTestBuilders.Field(e.Id, "A", new TypeRef.Definition(e.Id))
            with
            { Storage = FieldStorage.Literal, ConstantValue = new ConstantValue.Int(0) };
        e = e with { Fields = [m0.Id] };

        var model = new SymbolModel(
            ModelTestBuilders.Provenance(), [image], [baseType, derived, value, e], [],
            [baseField, health, x, m0], [], []);
        var (named, symbolsMap) = Name(model);

        var run1 = ZigEmitter.Emit(named, symbolsMap, ZigEmitOptions.Default);
        var run2 = ZigEmitter.Emit(named, symbolsMap, ZigEmitOptions.Default);

        Assert.True(run1.Ok);
        Assert.True(run2.Ok);
        var files1 = run1.Value!.Files;
        var files2 = run2.Value!.Files;
        Assert.Equal(files1.Length, files2.Length);
        for (var i = 0; i < files1.Length; i++)
        {
            Assert.Equal(files1[i].RelativePath, files2[i].RelativePath);
            Assert.Equal(files1[i].Content, files2[i].Content);
        }

        // Every file: LF only, ends with exactly one trailing newline, no trailing whitespace on any line.
        foreach (var f in files1)
        {
            Assert.DoesNotContain('\r', f.Content);
            Assert.EndsWith("\n", f.Content, StringComparison.Ordinal);
            Assert.False(f.Content.EndsWith("\n\n", StringComparison.Ordinal), $"{f.RelativePath}: more than one trailing newline");
            foreach (var line in f.Content.Split('\n'))
            {
                Assert.False(line.Length > 0 && (line[^1] == ' ' || line[^1] == '\t'), $"{f.RelativePath}: trailing whitespace");
            }
        }
    }
}
