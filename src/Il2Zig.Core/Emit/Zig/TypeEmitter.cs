using System.Globalization;
using System.Text;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Layout;
using Il2Zig.Core.Model.Naming;

namespace Il2Zig.Core.Emit.Zig;

/// <summary>
/// E-4/E-5 (doc 07 §4): writes one type's whole container — doc comment, opening, layout (header,
/// <c>Fields</c>/<c>Statics</c>/<c>Boxed</c>, enum members), the doc 07 §4.1 metadata constants, the
/// <see cref="MemberEmitter"/> call, and the closing brace. The one place that decides how a
/// <see cref="ZigTypeForm"/> becomes Zig source; <see cref="ZigTypeExprs"/> remains the one place a
/// <see cref="TypeRef"/> becomes a type expression, which this class calls rather than duplicates.
/// </summary>
public static class TypeEmitter
{
    /// <summary>Writes <paramref name="type"/>'s full container at the writer's current (file) depth.
    /// A no-op for <see cref="ZigTypeForm.NotEmitted"/>. <paramref name="fileScopeNames"/> is every
    /// name the shard file declares before this call (doc 07 §2.2/§4.2) — passed straight through to
    /// <see cref="MemberEmitter"/>.</summary>
    public static void Emit(TypeSymbol type, ZigSourceWriter w, EmitContext ctx, EmitLog log, IReadOnlySet<string> fileScopeNames)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(w);
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(fileScopeNames);

        var form = ctx.FormOf(type.Id);
        if (form == ZigTypeForm.NotEmitted)
        {
            return;
        }

        var ident = EmitContext.Ident(type);
        switch (form)
        {
            case ZigTypeForm.ReferenceStruct:
                EmitReferenceStruct(type, ident, w, ctx, log, fileScopeNames);
                break;
            case ZigTypeForm.ValueStruct:
                EmitValueStruct(type, ident, w, ctx, log, fileScopeNames);
                break;
            case ZigTypeForm.Enum:
                EmitEnum(type, ident, w, ctx, log, fileScopeNames);
                break;
            case ZigTypeForm.Opaque:
                EmitOpaque(type, ident, w, ctx, log, fileScopeNames);
                break;
        }
    }

    private static void EmitReferenceStruct(
        TypeSymbol type, string ident, ZigSourceWriter w, EmitContext ctx, EmitLog log, IReadOnlySet<string> fileScopeNames)
    {
        // wholeStructSizeFix: false — a ReferenceStruct's Fields is never embedded or arrayed by
        // value, so its own @sizeOf is allowed to round up past InstanceSize (verify.zig's
        // alignForward assertion already accounts for that); see FieldsPlanner's remarks.
        var plan = FieldsPlanner.WithUnknownTail(FieldsPlanner.PlanInstanceFields(type, ctx, log, wholeStructSizeFix: false));
        if (plan.HasUnknownTail)
        {
            log.Count(
                DiagnosticCodes.FieldsApproximateTail, Severity.Degraded,
                "type's Fields struct truncated to a trusted prefix plus an _unknown_tail", type.FullName);
        }

        var statics = FieldsPlanner.PlanStaticFields(type, ctx, log);

        WriteTypeDocComment(type, ApproximateWarnings(plan), w, ctx);
        using (w.Block($"pub const {ident} = extern struct {{", "};"))
        {
            w.Line("const Self = @This();");
            w.Line();
            w.Line("klass: *il2cpp.Il2CppClass,");
            w.Line("monitor: ?*anyopaque,");
            w.Line("fields: Fields,");
            w.Line();

            w.Doc("Instance fields, at their real offsets. Inherited fields come first, as in the runtime layout.");
            WriteFieldsBlock("pub const Fields = extern struct {", plan, w, ctx);

            if (statics is not null)
            {
                w.Line();
                w.Doc("Static fields: the layout of this type's static storage block. Accessors (statics()) arrive in M5.");
                WriteFieldsBlock("pub const Statics = extern struct {", statics, w, ctx);
            }

            w.Line();
            WriteMetadataConstants(type, w, ctx);
            MemberEmitter.Emit(new MemberScope(type, ZigTypeForm.ReferenceStruct, fileScopeNames), w, ctx, log);
        }
    }

    private static void EmitValueStruct(
        TypeSymbol type, string ident, ZigSourceWriter w, EmitContext ctx, EmitLog log, IReadOnlySet<string> fileScopeNames)
    {
        // wholeStructSizeFix: true — a value type IS embedded by value (fields of other types,
        // array elements), so its own @sizeOf must exactly equal InstanceSize - 16; see
        // FieldsPlanner's remarks and the M4 correction notes in doc 07 §4.4.
        var plan = FieldsPlanner.WithUnknownTail(FieldsPlanner.PlanInstanceFields(type, ctx, log, wholeStructSizeFix: true));
        if (plan.HasUnknownTail)
        {
            log.Count(
                DiagnosticCodes.FieldsApproximateTail, Severity.Degraded,
                "type's fields truncated to a trusted prefix plus an _unknown_tail", type.FullName);
        }

        var statics = FieldsPlanner.PlanStaticFields(type, ctx, log);

        WriteTypeDocComment(type, ApproximateWarnings(plan), w, ctx);
        using (w.Block($"pub const {ident} = extern struct {{", "};"))
        {
            w.Line("const Self = @This();");
            w.Line();
            WriteFieldSlots(plan, w, ctx);

            if (statics is not null)
            {
                w.Line();
                w.Doc("Static fields: the layout of this type's static storage block. Accessors (statics()) arrive in M5.");
                WriteFieldsBlock("pub const Statics = extern struct {", statics, w, ctx);
            }

            w.Line();
            w.Doc("The boxed representation: object header followed by the value.");
            using (w.Block("pub const Boxed = extern struct {", "};"))
            {
                w.Line("klass: *il2cpp.Il2CppClass,");
                w.Line("monitor: ?*anyopaque,");
                w.Line("fields: Self,");
            }

            w.Line();
            WriteMetadataConstants(type, w, ctx);
            MemberEmitter.Emit(new MemberScope(type, ZigTypeForm.ValueStruct, fileScopeNames), w, ctx, log);
        }
    }

    private static void EmitEnum(
        TypeSymbol type, string ident, ZigSourceWriter w, EmitContext ctx, EmitLog log, IReadOnlySet<string> fileScopeNames)
    {
        var underlying = ZigTypeExprs.Primitive(type.Enum!.UnderlyingType);

        var literals = type.Fields
            .Select(ctx.Field)
            .Where(f => f.Storage == FieldStorage.Literal && f.ConstantValue is not null)
            .ToList();

        var firstNameForValue = new Dictionary<string, string>(StringComparer.Ordinal);
        var tags = new List<FieldSymbol>();
        var aliases = new List<(FieldSymbol Field, string TargetName)>();

        foreach (var f in literals)
        {
            var key = ConstantKey(f.ConstantValue!);
            if (firstNameForValue.TryGetValue(key, out var firstName))
            {
                aliases.Add((f, firstName));
                log.Count(
                    DiagnosticCodes.EnumAliasCollapsed, Severity.Info,
                    "enum member alias collapsed onto its first same-valued member (Zig enums reject duplicate tags)",
                    $"{type.FullName}.{f.Name}");
            }
            else
            {
                firstNameForValue[key] = f.EmitName!;
                tags.Add(f);
            }
        }

        WriteTypeDocComment(type, [], w, ctx);
        using (w.Block($"pub const {ident} = enum({underlying}) {{", "};"))
        {
            w.Line("const Self = @This();");
            w.Line();

            foreach (var f in tags)
            {
                w.Doc(CSharpSignatures.OfField(f, ctx));
                w.Line($"{FieldIdent(f.EmitName!)} = {ConstantText(f.ConstantValue!)},");
            }

            w.Line();
            w.Line("_,");

            if (aliases.Count > 0)
            {
                // Zig rejects a `pub const` between container fields (any decl before the
                // trailing `_,` counts) — every alias must come after the last field, `_,`
                // included, not interleaved with the tags above.
                w.Line();
                foreach (var (f, targetName) in aliases)
                {
                    w.Doc(CSharpSignatures.OfField(f, ctx) + " — alias, same value as " + targetName);
                    w.Line($"pub const {EmitContext.Ident(f.EmitName!)}: Self = .{FieldIdent(targetName)};");
                }
            }

            w.Line();
            WriteMetadataConstants(type, w, ctx);
            MemberEmitter.Emit(new MemberScope(type, ZigTypeForm.Enum, fileScopeNames), w, ctx, log);
        }
    }

    private static void EmitOpaque(
        TypeSymbol type, string ident, ZigSourceWriter w, EmitContext ctx, EmitLog log, IReadOnlySet<string> fileScopeNames)
    {
        log.Count(DiagnosticCodes.TypeOpaque, Severity.Degraded, "type emitted as opaque {} — no field layout", type.FullName);

        WriteTypeDocComment(type, [OpaqueReason(type)], w, ctx);
        using (w.Block($"pub const {ident} = opaque {{", "};"))
        {
            w.Line("const Self = @This();");
            w.Line();

            var statics = FieldsPlanner.PlanStaticFields(type, ctx, log);
            if (statics is not null)
            {
                w.Doc("Static fields: the layout of this type's static storage block. Accessors (statics()) arrive in M5.");
                WriteFieldsBlock("pub const Statics = extern struct {", statics, w, ctx);
                w.Line();
            }

            WriteMetadataConstants(type, w, ctx);
            MemberEmitter.Emit(new MemberScope(type, ZigTypeForm.Opaque, fileScopeNames), w, ctx, log);
        }
    }

    private static string OpaqueReason(TypeSymbol type) => type.Kind switch
    {
        TypeKind.Interface => "Interface: no instance layout.",
        TypeKind.Struct when (type.Flags & TypeFlags.Generic) != 0 => "Open generic struct definition: no instance layout.",
        TypeKind.Struct => "No usable instance size. Fields are not accessible.",
        _ when (type.Flags & TypeFlags.Generic) != 0 => "Open generic type definition: no instance layout.",
        _ when type.Layout == LayoutStatus.Unknown => "Layout unknown. Fields are not accessible. Methods below are still callable.",
        _ => "No usable instance size. Fields are not accessible.",
    };

    private static IReadOnlyList<string> ApproximateWarnings(FieldsPlan plan) => plan.HasUnknownTail
        ? [$"Layout approximate: {plan.SkippedOwnFieldCount} field(s) not laid out; see `_unknown_tail`."]
        : [];

    /// <summary>Writes a nested <c>Fields</c>/<c>Statics</c> <c>extern struct</c> declaration. A
    /// struct with no slots at all (a type whose <c>Fields</c> region is genuinely zero bytes — very
    /// common: most classes that only carry inherited/static state have no own instance fields) is
    /// collapsed onto one line, matching what <c>zig fmt</c> does to any empty container and so
    /// keeping this emitter's output byte-identical to its own <c>zig fmt --check</c> pass (doc 07
    /// §9) instead of producing a technically-equivalent-but-reformatted empty block.</summary>
    private static void WriteFieldsBlock(string opener, FieldsPlan plan, ZigSourceWriter w, EmitContext ctx)
    {
        if (plan.Slots.IsEmpty)
        {
            w.Line(opener + "};");
            return;
        }

        using var block = w.Block(opener, "};");
        WriteFieldSlots(plan, w, ctx);
    }

    private static void WriteFieldSlots(FieldsPlan plan, ZigSourceWriter w, EmitContext ctx)
    {
        foreach (var slot in plan.Slots)
        {
            if (slot.IsPadding)
            {
                w.Line($"{slot.PaddingLabel}: [{slot.Size.ToString(CultureInfo.InvariantCulture)}]u8 = " +
                       $"[_]u8{{0}} ** {slot.Size.ToString(CultureInfo.InvariantCulture)}, // +0x{slot.Offset:x2}");
                continue;
            }

            var sigLine = CSharpSignatures.OfField(slot.Field!, ctx);
            if (slot.Inherited)
            {
                sigLine += " — inherited from " + slot.DeclaringType!.Name;
            }

            if (slot.Renamed)
            {
                sigLine += " (renamed: name clash with a more-derived field of the same name)";
            }

            w.Doc(sigLine);
            if (slot.TypeNote is not null)
            {
                w.Doc("⚠ " + slot.TypeNote);
            }

            var align = slot.Align1 ? " align(1)" : "";
            w.Line($"{FieldIdent(slot.EmitName!)}: {slot.TypeExprText}{align}, // +0x{slot.Offset:x2}");
        }
    }

    /// <summary>
    /// A field/enum-tag identifier as Zig actually wants it — <b>not</b> the same rule as
    /// <see cref="EmitContext.Ident(string)"/>. A container field name is a plain
    /// <c>IDENTIFIER</c> token, never evaluated as an expression, so it cannot shadow anything —
    /// unlike a top-level <c>pub const</c> declaration, where <see cref="Model.Naming.ZigIdentifiers"/>
    /// is right to also quote a primitive-value name like <c>type</c> or <c>u8</c> (doc 06 §3.1's
    /// declaration-identifier rule; <see cref="ZigIdentifiersTests"/> pins that case). Discovered
    /// emitting real Ethyrial fields literally named <c>type</c>: quoting it <c>@"type"</c> compiled
    /// fine, but <c>zig fmt</c> silently rewrites it back to the bare <c>type</c> — so quoting it
    /// here would fail the doc 07 §9 <c>zig fmt --check</c> contract forever, on every regeneration,
    /// for every field whose C# name happens to be a Zig primitive name. Only a real keyword
    /// (<c>fn</c>, <c>const</c>, …) or invalid identifier syntax still needs <c>@"…"</c> here.
    /// </summary>
    private static string FieldIdent(string name)
    {
        if (ZigIdentifiers.NeedsFallbackEscaping(name))
        {
            return ZigIdentifiers.FallbackForm(name);
        }

        if (ZigIdentifiers.IsValidBareIdentifierSyntax(name) && !ZigIdentifiers.Keywords.Contains(name))
        {
            return name;
        }

        return "@\"" + ZigIdentifiers.EscapeForQuotedIdentifier(name) + "\"";
    }

    private static void WriteTypeDocComment(TypeSymbol type, IReadOnlyList<string> warnings, ZigSourceWriter w, EmitContext ctx)
    {
        w.Doc(CSharpSignatures.OfType(type, ctx));
        w.Doc("");
        foreach (var line in warnings)
        {
            w.Doc("⚠ " + line);
        }

        if (warnings.Count > 0)
        {
            w.Doc("");
        }

        var image = ctx.Image(type.Image).Name;
        var sizePart = type.InstanceSize is int sz ? $" · instance size `0x{sz:X}`" : "";
        w.Doc($"`{type.FullName}` · {image} · token `0x{type.Token:X8}`{sizePart}");
    }

    private static void WriteMetadataConstants(TypeSymbol type, ZigSourceWriter w, EmitContext ctx)
    {
        w.Line($"pub const image_name = \"{ZigString.Escape(ctx.Image(type.Image).Name)}\";");
        w.Line($"pub const cs_namespace = \"{ZigString.Escape(type.Namespace)}\";");
        w.Line($"pub const cs_name = \"{ZigString.Escape(type.Name)}\";");
        w.Line($"pub const cs_full_name = \"{ZigString.Escape(type.FullName)}\";");
        w.Line($"pub const token: u32 = 0x{type.Token:X8};");
        if (type.InstanceSize is int size)
        {
            w.Line($"pub const instance_size: usize = 0x{size:X};");
        }
    }

    /// <summary>A stable, comparable key for a <see cref="ConstantValue"/> so two enum members with
    /// the same underlying numeric value group together regardless of whether the decoder produced
    /// <see cref="ConstantValue.Int"/> or <see cref="ConstantValue.UInt"/> for each (both occur: the
    /// decoder types by the enum's own underlying primitive, which is signed for some enums and
    /// unsigned for others, but the bit pattern is what Zig's <c>enum(tag)</c> tests for
    /// uniqueness).</summary>
    private static string ConstantKey(ConstantValue value) => value switch
    {
        ConstantValue.Int i => unchecked((ulong)i.Value).ToString(CultureInfo.InvariantCulture),
        ConstantValue.UInt u => u.Value.ToString(CultureInfo.InvariantCulture),
        ConstantValue.Bool b => b.Value ? "1" : "0",
        ConstantValue.Char c => ((ulong)c.Value).ToString(CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "?",
    };

    private static string ConstantText(ConstantValue value) => value switch
    {
        ConstantValue.Int i => i.Value.ToString(CultureInfo.InvariantCulture),
        ConstantValue.UInt u => u.Value.ToString(CultureInfo.InvariantCulture),
        ConstantValue.Bool b => b.Value ? "1" : "0",
        ConstantValue.Char c => ((int)c.Value).ToString(CultureInfo.InvariantCulture),
        _ => "0",
    };
}

/// <summary>Escapes a C#/model string for a Zig <c>"…"</c> string literal (doc 07's metadata
/// constants: <c>image_name</c>, <c>cs_namespace</c>, …). Zig string-literal escapes are a superset
/// of what these names ever contain in practice, but obfuscated names can hold control characters,
/// so this handles the general case rather than assuming clean ASCII.</summary>
internal static class ZigString
{
    public static string Escape(string s)
    {
        var sb = new StringBuilder(s.Length + 8);
        foreach (var c in s)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20)
                    {
                        sb.Append("\\x").Append(((int)c).ToString("x2", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(c);
                    }

                    break;
            }
        }

        return sb.ToString();
    }
}
