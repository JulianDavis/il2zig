using System.Collections.Immutable;
using System.Globalization;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Layout;
using Il2Zig.Core.Model.Naming;

namespace Il2Zig.Core.Emit.Zig;

/// <summary>One line of a <c>Fields</c>/<c>Statics</c> struct: either a real field at its absolute
/// offset, or explicit padding.</summary>
public sealed record FieldSlot(
    int Offset,
    int Size,
    bool IsPadding,
    FieldSymbol? Field,
    string? EmitName,
    string? TypeExprText,
    string? TypeNote,
    bool Align1,
    TypeSymbol? DeclaringType,
    bool Inherited,
    bool Renamed,
    string? PaddingLabel);

/// <summary>The finished layout of one <c>extern struct</c> body (<c>Fields</c> or <c>Statics</c>):
/// every slot in offset order, already padded and clash-resolved.</summary>
/// <param name="Slots">Offset-ordered; covers <c>[0, TotalSize)</c> with no gaps.</param>
/// <param name="TotalSize">The struct's own size (already header-subtracted for <c>Fields</c>).</param>
/// <param name="SkippedOwnFieldCount">How many of the type's own instance fields were left out of
/// the trusted prefix because layout is <see cref="LayoutStatus.Approximate"/> (doc 07 §4.4). Zero
/// for <see cref="LayoutStatus.Exact"/> types.</param>
public sealed record FieldsPlan(ImmutableArray<FieldSlot> Slots, int TotalSize, int SkippedOwnFieldCount)
{
    public bool HasUnknownTail => SkippedOwnFieldCount > 0;
}

/// <summary>
/// E-4/E-5 (doc 07 §4, doc 06 §1.1/§13 Q1): builds the flattened, padded, name-clash-resolved
/// <c>Fields</c> struct of a <see cref="ZigTypeForm.ReferenceStruct"/> or
/// <see cref="ZigTypeForm.ValueStruct"/>, and the (unflattened) <c>Statics</c> struct of any emitted
/// type. Pure with respect to the model; all degradation counts go through <see cref="EmitLog"/>.
/// </summary>
public static class FieldsPlanner
{
    /// <summary>
    /// Doc 13 Q1's flattening: walks the base chain collecting every ancestor whose own layout is
    /// trusted (a plain <see cref="TypeRef.Definition"/> class with <see cref="LayoutStatus.Exact"/>),
    /// includes their instance fields at their absolute offsets, and turns everything else — an
    /// untrusted/unresolvable ancestor's region, and any gap — into explicit byte padding. The
    /// type's own fields are included up to the first one that is not representable in field
    /// position (doc 07 §4.4's "stop at the first uncertainty"); the type's own <c>Layout</c> is
    /// <see cref="LayoutStatus.Exact"/> whenever this cannot happen.
    /// </summary>
    /// <param name="wholeStructSizeFix">Whether the "struct size isn't a multiple of its own
    /// alignment" fix below may force <c>align(1)</c> onto every field. Scoped to
    /// <see cref="ZigTypeForm.ValueStruct"/> only (coordinator review, M4): its justification is
    /// by-value embedding and array stride, both of which only apply to a value type. A
    /// <see cref="ZigTypeForm.ReferenceStruct"/>'s <c>Fields</c> is never embedded or arrayed by
    /// value, and IL2CPP class instance sizes routinely aren't a multiple of 8 (pointer + int =
    /// <c>0x1C</c>) — applying this fix there would force <c>align(1)</c> onto most classes' fields
    /// for no correctness gain, turning e.g. <c>&amp;player.fields.target</c> into an
    /// <c>*align(1)</c> pointer ordinary functions won't accept. A <see cref="ZigTypeForm.ReferenceStruct"/>'s
    /// own <c>@sizeOf</c> is allowed to round up past <c>InstanceSize</c> instead;
    /// <c>verify.zig</c>'s size assertion already accounts for that via
    /// <c>std.mem.alignForward</c> (doc 07 §7).</param>
    public static FieldsPlan PlanInstanceFields(TypeSymbol self, EmitContext ctx, EmitLog log, bool wholeStructSizeFix)
    {
        ArgumentNullException.ThrowIfNull(self);
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(log);

        var totalSize = self.InstanceSize!.Value - FieldOffsetRules.ObjectHeaderSize;

        var raw = new List<(FieldSymbol Field, TypeSymbol Owner, int Depth)>();
        var skipped = CollectOwnFields(self, ctx, raw);

        var visited = new HashSet<TypeId> { self.Id };
        var current = self;
        var depth = 1;
        while (current.BaseType is TypeRef.Definition baseDef)
        {
            if (ctx.TryType(baseDef.Id) is not { } baseType || !visited.Add(baseType.Id))
            {
                if (baseDef is not null && ctx.TryType(baseDef.Id) is null)
                {
                    log.Count(
                        DiagnosticCodes.FieldsAncestorPadded, Severity.Info,
                        "ancestor field region(s) replaced with padding while flattening Fields (base type not in model)",
                        self.FullName);
                }

                break;
            }

            if (baseType.Kind == TypeKind.Class && baseType.Layout == LayoutStatus.Exact)
            {
                foreach (var fid in baseType.Fields)
                {
                    var f = ctx.Field(fid);
                    if (f.Storage == FieldStorage.Instance && f.Offset is not null)
                    {
                        raw.Add((f, baseType, depth));
                    }
                }
            }
            else
            {
                log.Count(
                    DiagnosticCodes.FieldsAncestorPadded, Severity.Info,
                    "ancestor field region(s) replaced with padding while flattening Fields",
                    $"{self.FullName} <- {baseType.FullName}");
            }

            current = baseType;
            depth++;
        }
        // A base that is not a plain Definition (generic instance, opaque, or none) ends the walk:
        // System.Object / interfaces have no base at all (fine, nothing above to pad); a
        // generic-instance base's own region is unknown, so nothing further up it can be trusted
        // either, and the gap-fill below turns the untouched space into padding either way.

        var entries = ResolveNameClashes(raw, self.Id, ctx, log);
        var slots = LayOut(entries, totalSize, ctx, log, wholeStructSizeFix);
        return new FieldsPlan([.. slots], totalSize, skipped);
    }

    /// <summary>Doc 07 §4.1's <c>Statics</c> struct: the type's own static-storage fields (no
    /// inheritance — C# statics are never inherited into a derived type's own storage), at their raw
    /// (non-header-adjusted) offsets. Returns <see langword="null"/> when the type has none with a
    /// known offset and size.</summary>
    public static FieldsPlan? PlanStaticFields(TypeSymbol self, EmitContext ctx, EmitLog log)
    {
        ArgumentNullException.ThrowIfNull(self);
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(log);

        var entries = new List<PlannedField>();
        foreach (var fid in self.Fields)
        {
            var f = ctx.Field(fid);
            if (f.Storage != FieldStorage.Static || f.Offset is not int off)
            {
                continue;
            }

            var expr = ZigTypeExprs.Of(f.Type, TypePosition.Field, ctx, self.Id);
            if (!expr.IsRepresentable)
            {
                continue;
            }

            var size = ctx.SizeOf(f.Type)!.Value;
            entries.Add(new PlannedField(off, size, f, f.EmitName!, expr.Text!, expr.Note, AlignmentOf(f.Type, ctx), self, false, false));
        }

        if (entries.Count == 0)
        {
            return null;
        }

        var totalSize = self.StaticSize ?? entries.Max(e => e.Offset + e.Size);
        // Statics is never embedded or arrayed by value either (each field lives in the type's own
        // static-storage block, addressed individually) — same reasoning as PlanInstanceFields'
        // wholeStructSizeFix, so it never applies here (coordinator review, M4).
        var slots = LayOut(entries, totalSize, ctx, log, wholeStructSizeFix: false);
        return new FieldsPlan([.. slots], totalSize, 0);
    }

    private static int CollectOwnFields(TypeSymbol self, EmitContext ctx, List<(FieldSymbol, TypeSymbol, int)> raw)
    {
        var own = self.Fields
            .Select(ctx.Field)
            .Where(f => f.Storage == FieldStorage.Instance)
            .OrderBy(f => f.Offset ?? int.MaxValue)
            .ToList();

        var included = 0;
        foreach (var f in own)
        {
            if (f.Offset is null)
            {
                break;
            }

            var expr = ZigTypeExprs.Of(f.Type, TypePosition.Field, ctx, self.Id);
            if (!expr.IsRepresentable)
            {
                break;
            }

            raw.Add((f, self, 0));
            included++;
        }

        return own.Count - included;
    }

    private sealed record PlannedField(
        int Offset, int Size, FieldSymbol Field, string EmitName, string TypeExprText, string? TypeNote,
        int Alignment, TypeSymbol Owner, bool Inherited, bool Renamed);

    private static List<PlannedField> ResolveNameClashes(
        List<(FieldSymbol Field, TypeSymbol Owner, int Depth)> raw, TypeId selfId, EmitContext ctx, EmitLog log)
    {
        var byName = raw.GroupBy(r => r.Field.EmitName!, StringComparer.Ordinal);
        var taken = new HashSet<string>(StringComparer.Ordinal);
        var winners = new List<(FieldSymbol Field, TypeSymbol Owner, int Depth, string Name)>();
        var losers = new List<(FieldSymbol Field, TypeSymbol Owner, int Depth, string Candidate)>();

        foreach (var group in byName)
        {
            var members = group
                .OrderBy(m => m.Depth)
                .ThenBy(m => m.Owner.Id.Value, StringComparer.Ordinal)
                .ToArray();

            winners.Add((members[0].Field, members[0].Owner, members[0].Depth, group.Key));
            taken.Add(group.Key);

            for (var i = 1; i < members.Length; i++)
            {
                var m = members[i];
                var candidate = group.Key + "__" + SanitizeSimpleName(m.Owner.Name);
                losers.Add((m.Field, m.Owner, m.Depth, candidate));
            }
        }

        var result = new List<PlannedField>();
        foreach (var (field, owner, depth, name) in winners)
        {
            var expr = ZigTypeExprs.Of(field.Type, TypePosition.Field, ctx, selfId);
            result.Add(new PlannedField(
                field.Offset!.Value, ctx.SizeOf(field.Type)!.Value, field, name, expr.Text!, expr.Note,
                AlignmentOf(field.Type, ctx), owner, depth > 0, Renamed: false));
        }

        if (losers.Count > 0)
        {
            losers.Sort((a, b) => string.CompareOrdinal(a.Field.Id.Value, b.Field.Id.Value));
            var resolved = NameCollisionResolver.Resolve(losers.Select(l => l.Candidate).ToArray(), alreadyTaken: taken);
            for (var i = 0; i < losers.Count; i++)
            {
                var (field, owner, depth, _) = losers[i];
                var expr = ZigTypeExprs.Of(field.Type, TypePosition.Field, ctx, selfId);
                result.Add(new PlannedField(
                    field.Offset!.Value, ctx.SizeOf(field.Type)!.Value, field, resolved[i].Name, expr.Text!, expr.Note,
                    AlignmentOf(field.Type, ctx), owner, depth > 0, Renamed: true));

                log.Count(
                    DiagnosticCodes.FieldInheritedRenamed, Severity.Info,
                    "inherited field renamed to avoid a name clash with a more-derived field",
                    $"{owner.FullName}.{field.Name} -> {resolved[i].Name}");
            }
        }

        return result;
    }

    private static List<FieldSlot> LayOut(List<PlannedField> entries, int totalSize, EmitContext ctx, EmitLog log, bool wholeStructSizeFix)
    {
        entries.Sort((a, b) => a.Offset != b.Offset
            ? a.Offset.CompareTo(b.Offset)
            : string.CompareOrdinal(a.Owner.Id.Value, b.Owner.Id.Value));

        var kept = new List<PlannedField>(entries.Count);
        var cursor = 0;
        foreach (var e in entries)
        {
            if (e.Offset < cursor)
            {
                // Coordinator review (M4): downgraded to Info. Every occurrence measured on
                // Ethyrial is an explicit-layout union the model layer already reports as a
                // Warning (IL2222, doc 06 §4.1) — a second Warning for the same underlying fact on
                // every `generate` run is noise, not a new problem to surface.
                log.Count(
                    DiagnosticCodes.FieldsOverlapAfterFlattening, Severity.Info,
                    "a field overlapped an already-placed field or padding region after flattening; dropped in favour of padding",
                    $"{e.Owner.FullName}.{e.Field.Name}");
                continue;
            }

            kept.Add(e);
            cursor = e.Offset + e.Size;
        }

        // Doc 07 §7's warning generalised: IL2CPP's own field layout does not always pad a value
        // type's *own* trailing bytes up to a multiple of its widest field's alignment the way a
        // real C/C++ (and Zig extern struct) compiler would — found for real embedding
        // RPGLibrary.Map.TileData+Data (4 u64 + 1 u16 = 34 bytes, InstanceSize 16+34, no trailing
        // pad) inside RPGLibrary.Map.TileData inside TerrainTile: Zig's own @sizeOf naturally rounds
        // a struct with a u64 field up to a multiple of 8, giving 40 instead of the real 34 and
        // cascading a wrong @sizeOf all the way up through every type that embeds it by value. If
        // the struct's natural (Zig-computed) alignment does not evenly divide its metadata-declared
        // total size, every field is forced `align(1)`. S-5 found a single `align(1)` field drops a
        // containing struct's `@alignOf` to 1 *only when that field was itself the one driving the
        // container's maximum* — with several fields tied for the max (four `u64`s here),
        // `align(1)` on just the last one leaves the others still setting that same maximum and
        // `@sizeOf` keeps rounding up regardless (confirmed the hard way: a last-field-only version
        // of this fix still failed on `RPGLibrary.Map.TileData+Data` against real Ethyrial). Every
        // field is the only version that is unconditionally correct; the cost is a redundant
        // annotation on a field that didn't individually need it, which — per the per-field
        // `align(1)` case just below — is always safe, never wrong.
        //
        // Scoped to wholeStructSizeFix callers only (coordinator review, M4): by-value embedding
        // and array stride are the only reasons this matters, and both are ValueStruct-only. A
        // ReferenceStruct's Fields is never embedded/arrayed by value, and IL2CPP class instance
        // sizes routinely aren't a multiple of 8 (pointer + int = 0x1C) — applying this fix there
        // would force align(1) onto most classes' own fields for no correctness gain, and turn
        // e.g. &player.fields.target into an *align(1) pointer ordinary functions won't accept.
        var maxAlign = 1;
        foreach (var e in kept)
        {
            maxAlign = Math.Max(maxAlign, e.Alignment);
        }

        var forceAlign1 = wholeStructSizeFix && kept.Count > 0 && totalSize % maxAlign != 0;

        var slots = new List<FieldSlot>();
        cursor = 0;
        foreach (var e in kept)
        {
            if (e.Offset > cursor)
            {
                slots.Add(Padding(cursor, e.Offset - cursor));
            }

            var align1 = forceAlign1 || e.Offset % Math.Max(1, e.Alignment) != 0;
            slots.Add(new FieldSlot(
                e.Offset, e.Size, IsPadding: false, e.Field, e.EmitName, e.TypeExprText, e.TypeNote,
                align1, e.Owner, e.Inherited, e.Renamed, null));
            cursor = e.Offset + e.Size;
        }

        if (cursor < totalSize)
        {
            slots.Add(Padding(cursor, totalSize - cursor));
        }

        return slots;
    }

    private static FieldSlot Padding(int offset, int size) =>
        new(offset, size, IsPadding: true, null, null, null, null, false, null, false, false, $"_pad_{offset.ToString("x2", CultureInfo.InvariantCulture)}");

    /// <summary>Marks the trailing padding slot as the doc 07 §4.4 <c>_unknown_tail</c> instead of an
    /// ordinary <c>_pad_…</c>, once the caller knows how many own fields were left out.</summary>
    public static FieldsPlan WithUnknownTail(FieldsPlan plan)
    {
        if (!plan.HasUnknownTail || plan.Slots.IsEmpty || !plan.Slots[^1].IsPadding)
        {
            return plan;
        }

        var last = plan.Slots[^1];
        var relabeled = last with { PaddingLabel = "_unknown_tail" };
        return plan with { Slots = plan.Slots.SetItem(plan.Slots.Length - 1, relabeled) };
    }

    /// <summary>Doc 07's flattening name-clash rule: strip everything that is not a bare-identifier
    /// character from a declaring type's simple name, so the generated suffix is itself always a
    /// legal identifier tail (backticked generic arity markers, <c>&lt;&gt;</c> in compiler-generated
    /// names, …) before <see cref="ZigIdentifiers.Format"/> quotes the whole result if still needed.</summary>
    private static string SanitizeSimpleName(string name)
    {
        var sb = new System.Text.StringBuilder(name.Length);
        foreach (var c in name)
        {
            sb.Append(c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_' ? c : '_');
        }

        return sb.Length == 0 ? "_" : sb.ToString();
    }

    /// <summary>Doc 07 §4.5 / S-5: the natural Zig alignment of a field's type, used to decide
    /// whether it needs an explicit <c>align(1)</c> to land at its metadata offset. Primitives,
    /// pointers/references and enums are computed exactly. An embedded value struct's alignment is
    /// the maximum alignment of its own instance fields, computed recursively over the model (a
    /// struct field embedded inside another struct field, arbitrarily deep) — matching how Zig's
    /// own <c>extern struct</c> alignment rule works, since this field <i>is</i> emitted as a real
    /// nested <c>extern struct</c> when it has one (doc 07 §4.3). Where the embedded type isn't
    /// resolvable to a real struct (opaque byte blob, generic instance of unknown shape), the
    /// pointer size (8) is used as a safe upper bound: this can only ever <i>over</i>-apply
    /// <c>align(1)</c> on a field that didn't strictly need it, which is inert (the field is still
    /// placed at the correct, metadata-derived offset — <c>align(1)</c> just stops Zig inserting
    /// its own extra padding, and nothing insists it must be needed to be harmless), never
    /// <i>under</i>-apply it. Under-applying is the one direction that is not self-correcting at
    /// compile time and was found for real running this against Ethyrial — see the M4 correction
    /// note below §4.5.</summary>
    internal static int AlignmentOf(TypeRef type, EmitContext ctx)
    {
        switch (type)
        {
            case TypeRef.Primitive p:
                return p.Kind switch
                {
                    PrimitiveKind.Bool or PrimitiveKind.I8 or PrimitiveKind.U8 => 1,
                    PrimitiveKind.Char or PrimitiveKind.I16 or PrimitiveKind.U16 => 2,
                    PrimitiveKind.I32 or PrimitiveKind.U32 or PrimitiveKind.F32 => 4,
                    _ => 8,
                };

            case TypeRef.Pointer or TypeRef.ByRef or TypeRef.SzArray or TypeRef.MdArray:
                return FieldSizes.PointerSize;

            case TypeRef.Definition d when ctx.TryType(d.Id) is { } t:
                return AlignmentOfTypeSymbol(t, ctx, []);

            case TypeRef.GenericInstance gi when ctx.TryType(gi.Open) is { } ot:
                return AlignmentOfTypeSymbol(ot, ctx, []);

            default:
                return 1;
        }
    }

    private static int AlignmentOfTypeSymbol(TypeSymbol t, EmitContext ctx, HashSet<TypeId> visiting)
    {
        switch (t.Kind)
        {
            case TypeKind.Class or TypeKind.Interface or TypeKind.Delegate:
                return FieldSizes.PointerSize;
            case TypeKind.Enum:
                return t.Enum is { } e ? FieldSizes.OfPrimitive(e.UnderlyingType) ?? 4 : 4;
        }

        // A struct: its alignment is the max of its own instance fields' alignments (Zig's own
        // extern struct rule). Cycle guard is defensive only — a struct cannot embed itself by
        // value (infinite size), but a field of unknown shape must not recurse forever.
        if (!visiting.Add(t.Id))
        {
            return FieldSizes.PointerSize;
        }

        var best = 1;
        foreach (var fid in t.Fields)
        {
            var f = ctx.Field(fid);
            if (f.Storage != FieldStorage.Instance)
            {
                continue;
            }

            best = Math.Max(best, AlignmentOfField(f.Type, ctx, visiting));
        }

        visiting.Remove(t.Id);
        return best;
    }

    private static int AlignmentOfField(TypeRef type, EmitContext ctx, HashSet<TypeId> visiting) => type switch
    {
        TypeRef.Primitive or TypeRef.Pointer or TypeRef.ByRef or TypeRef.SzArray or TypeRef.MdArray => AlignmentOf(type, ctx),
        TypeRef.Definition d when ctx.TryType(d.Id) is { } t => AlignmentOfTypeSymbol(t, ctx, visiting),
        TypeRef.GenericInstance gi when ctx.TryType(gi.Open) is { } ot => AlignmentOfTypeSymbol(ot, ctx, visiting),
        _ => FieldSizes.PointerSize, // unresolvable — safe upper bound, see AlignmentOf's remarks.
    };
}
