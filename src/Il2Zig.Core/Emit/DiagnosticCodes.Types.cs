namespace Il2Zig.Core.Emit;

/// <summary><c>IL2310</c>–<c>IL2329</c>: the Zig emitter's type track — layout, shards, the barrel,
/// <c>verify.zig</c> (M4). Owned by that track. Every code below is raised through
/// <see cref="Zig.EmitLog"/>, so it is reported at most once per run, with a count and one example
/// (doc 03 §4.1); each has a unit test that triggers it.</summary>
public static partial class DiagnosticCodes
{
    /// <summary>Info. How many emitted types took each <c>ZigTypeForm</c>
    /// (ReferenceStruct/ValueStruct/Enum/Opaque) and how many types the filter excluded entirely.
    /// Emitted once per run regardless of whether any type needed it — the summary line itself, not
    /// a degradation.</summary>
    public const string TypeFormSummary = "IL2310";

    /// <summary>Degraded. A <see cref="LayoutStatus.Approximate"/> type's <c>Fields</c> struct emits
    /// a trusted prefix and then an <c>_unknown_tail</c> byte array for the rest (doc 07 §4.4): one
    /// or more of the type's own fields has an offset but no representable Zig type (unknown size,
    /// unresolved generic parameter, …).</summary>
    public const string FieldsApproximateTail = "IL2311";

    /// <summary>Degraded. A type that would otherwise be a struct/class form is emitted
    /// <c>opaque {}</c> instead: <see cref="LayoutStatus.Unknown"/>, an open generic definition, an
    /// interface, or no usable <c>instance_size</c> (doc 07 §4.4). Fields are not accessible;
    /// methods and <c>klassOf</c> still are.</summary>
    public const string TypeOpaque = "IL2312";

    /// <summary>Warning. A by-value field whose struct type is not declared as a Zig value in this
    /// tree (not emitted as <see cref="Zig.ZigTypeForm.ValueStruct"/>, e.g. an explicit-layout union
    /// such as <c>UnityEngine.Color32</c>, or filtered out) is rendered as a raw <c>[N]u8</c> instead
    /// (doc 07 §4.4's note, doc 06 §4.4). The container's own layout status is unaffected.</summary>
    public const string FieldByValueBlob = "IL2313";

    /// <summary>Info. Flattening a <c>Fields</c> struct (doc 13 Q1) skipped an ancestor's own
    /// instance fields — replacing that region with byte padding instead — because that ancestor is
    /// not a plain, <see cref="LayoutStatus.Exact"/> type definition (a generic-instance base, an
    /// unresolvable base, or a base whose own layout is <see cref="LayoutStatus.Approximate"/> or
    /// <see cref="LayoutStatus.Unknown"/>). Absolute offsets mean the type's own fields stay exact
    /// regardless.</summary>
    public const string FieldsAncestorPadded = "IL2314";

    /// <summary>Info. Flattening two same-named fields from different levels of the base chain: the
    /// most-derived one keeps its bare name and the inherited one is renamed
    /// <c>&lt;EmitName&gt;__&lt;DeclaringTypeSimpleName&gt;</c> (then <c>_2</c>, <c>_3</c>, … if that
    /// still collides), per doc 07's flattening decision. Common with private fields re-declared
    /// down a hierarchy.</summary>
    public const string FieldInheritedRenamed = "IL2315";

    /// <summary>Info. Two <c>Literal</c> members of an emitted enum share the same underlying value;
    /// Zig's <c>enum(T)</c> cannot declare the same tag twice, so every member after the first
    /// (metadata order) with that value becomes <c>pub const Alias: Self = .First;</c> instead of an
    /// enum tag.</summary>
    public const string EnumAliasCollapsed = "IL2316";

    /// <summary>Info (downgraded from Warning on coordinator review, M4: every occurrence measured
    /// on Ethyrial is an explicit-layout union the model layer already reports as a Warning —
    /// <see cref="Il2Zig.Core.Model.DiagnosticCodes.LayoutFieldsOverlap"/>, IL2222, doc 06 §4.1 — so a second
    /// Warning for the same underlying fact on every <c>generate</c> run would be noise, not a new
    /// problem). Two instance fields at the same absolute offset survived flattening's gap-fill (an
    /// explicit-layout overlap, or two trusted ancestors whose regions genuinely overlap). The
    /// later one (offset order, ties by declaring type id) is dropped in favour of padding, since
    /// guessing which is real would violate "wrong is worse than missing".</summary>
    public const string FieldsOverlapAfterFlattening = "IL2317";
}
