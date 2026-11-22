using System.Globalization;
using Il2Zig.Core.Model;

namespace Il2Zig.Core.Emit.Zig;

/// <summary>Where a type expression is written. Fields and signatures degrade differently.</summary>
public enum TypePosition
{
    /// <summary>An instance field inside an <c>extern struct</c>. Needs an exact size.</summary>
    Field,

    /// <summary>A parameter of a <c>callconv(.c)</c> function. Needs an exact Win64 ABI match.</summary>
    Parameter,

    /// <summary>A return type of a <c>callconv(.c)</c> function. <c>void</c> is allowed.</summary>
    Return,
}

/// <summary>A rendered type expression, or the reason there is none.</summary>
/// <param name="Text">The Zig expression (<c>?*_r.UnityEngine_Transform</c>), or <see langword="null"/>
/// when the type cannot be written here without guessing.</param>
/// <param name="Note">Set when <paramref name="Text"/> is a degraded stand-in the reader should know
/// about (<c>?*anyopaque</c> for an excluded class): the doc-comment <c>⚠</c> line (doc 07 §4.5).
/// When <paramref name="Text"/> is null, why.</param>
public readonly record struct ZigTypeExpr(string? Text, string? Note)
{
    public bool IsRepresentable => Text is not null;

    internal static ZigTypeExpr Ok(string text) => new(text, null);

    internal static ZigTypeExpr Degraded(string text, string note) => new(text, note);

    internal static ZigTypeExpr No(string reason) => new(null, reason);
}

/// <summary>
/// Doc 07 §4.5: <see cref="TypeRef"/> → Zig type expression. The single place that decides how any
/// type is spelled, so a field, a parameter and a return of the same type can never disagree.
/// </summary>
/// <remarks>
/// <para>The rules, beyond doc 07 §4.5's table:</para>
/// <list type="bullet">
/// <item>A reference to another emitted type goes through the barrel, <c>_r.Name</c> (doc 07 §2.2);
/// a reference to the type being emitted is <c>Self</c>.</item>
/// <item><c>System.String</c> is <c>il2cpp.Il2CppString</c> and <c>System.Object</c> is
/// <c>il2cpp.Il2CppObject</c>, whether or not the filter emits them.</item>
/// <item>A reference type the filter did not emit is <c>?*anyopaque</c>, with a note. An enum the
/// filter did not emit is its underlying integer.</item>
/// <item>A by-value struct the tree does not declare as a value (not emitted, or no known size) is a
/// byte array of its exact size in a field. In a signature it is <b>not representable</b>: Win64
/// passes and returns aggregates by size, and there is no named type of that size to use. The
/// member emitter skips such a method rather than guess (doc 07 §1.6).</item>
/// <item>A generic parameter is <c>?*anyopaque</c> in a signature (shared generic code takes every
/// <c>T</c> as a pointer-sized value) and not representable in a field.</item>
/// </list>
/// </remarks>
public static class ZigTypeExprs
{
    public static ZigTypeExpr Of(TypeRef type, TypePosition position, EmitContext ctx, TypeId? self)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(ctx);

        switch (type)
        {
            case TypeRef.Primitive p:
                if (p.Kind == PrimitiveKind.Void)
                {
                    return position == TypePosition.Return ? ZigTypeExpr.Ok("void") : ZigTypeExpr.No("a void-typed value");
                }

                return ZigTypeExpr.Ok(Primitive(p.Kind));

            case TypeRef.Definition d:
                return Definition(d.Id, position, ctx, self);

            case TypeRef.GenericInstance gi:
                return GenericInstance(gi, position, ctx, self);

            case TypeRef.Pointer ptr:
                return ptr.Pointee is TypeRef.Primitive { Kind: PrimitiveKind.Void }
                    ? ZigTypeExpr.Ok("?*anyopaque")
                    : Indirect("?*", ptr.Pointee, ctx, self);

            case TypeRef.ByRef byRef:
                return Indirect("*", byRef.Referent, ctx, self);

            case TypeRef.SzArray arr:
            {
                var element = Of(arr.Element, TypePosition.Field, ctx, self);
                return element.IsRepresentable
                    ? new ZigTypeExpr($"?*il2cpp.Array({element.Text})", element.Note)
                    : ZigTypeExpr.Degraded("?*il2cpp.Il2CppObject", $"array element type not representable: {element.Note}");
            }

            case TypeRef.MdArray:
                return ZigTypeExpr.Degraded("?*il2cpp.Il2CppObject", "multi-dimensional arrays have no typed view");

            case TypeRef.GenericParameter g:
                return position == TypePosition.Field
                    ? ZigTypeExpr.No($"generic parameter {g.Name} has no fixed size")
                    : ZigTypeExpr.Degraded("?*anyopaque", $"generic parameter {g.Name}");

            case TypeRef.Opaque o:
                return ZigTypeExpr.No($"unresolved type {o.OriginalName} ({o.Reason})");

            default:
                throw new ArgumentOutOfRangeException(nameof(type), type.GetType().Name, "unhandled TypeRef");
        }
    }

    /// <summary>The Zig spelling of a primitive (never <see cref="PrimitiveKind.Void"/>).</summary>
    public static string Primitive(PrimitiveKind kind) => kind switch
    {
        PrimitiveKind.Bool => "bool",
        PrimitiveKind.Char => "u16",
        PrimitiveKind.I8 => "i8",
        PrimitiveKind.U8 => "u8",
        PrimitiveKind.I16 => "i16",
        PrimitiveKind.U16 => "u16",
        PrimitiveKind.I32 => "i32",
        PrimitiveKind.U32 => "u32",
        PrimitiveKind.I64 => "i64",
        PrimitiveKind.U64 => "u64",
        PrimitiveKind.F32 => "f32",
        PrimitiveKind.F64 => "f64",
        PrimitiveKind.IntPtr => "isize",
        PrimitiveKind.UIntPtr => "usize",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "no Zig spelling"),
    };

    private static string Name(TypeSymbol t, TypeId? self) => t.Id == self ? "Self" : "_r." + EmitContext.Ident(t);

    private static ZigTypeExpr Definition(TypeId id, TypePosition position, EmitContext ctx, TypeId? self)
    {
        if (ctx.TryType(id) is not { } t)
        {
            return ZigTypeExpr.No($"type {id} is not in the model");
        }

        switch (t.Kind)
        {
            case TypeKind.Class or TypeKind.Interface or TypeKind.Delegate:
                if (EmitContext.IsSystemString(t))
                {
                    return ZigTypeExpr.Ok("?*il2cpp.Il2CppString");
                }

                if (EmitContext.IsSystemObject(t))
                {
                    return ZigTypeExpr.Ok("?*il2cpp.Il2CppObject");
                }

                return ctx.FormOf(id) == ZigTypeForm.NotEmitted
                    ? ZigTypeExpr.Degraded("?*anyopaque", $"{t.FullName} is not emitted (filtered out)")
                    : ZigTypeExpr.Ok("?*" + Name(t, self));

            case TypeKind.Enum:
                if (ctx.FormOf(id) == ZigTypeForm.Enum)
                {
                    return ZigTypeExpr.Ok(Name(t, self));
                }

                return t.Enum is { } e && e.UnderlyingType != PrimitiveKind.Void
                    ? ZigTypeExpr.Degraded(Primitive(e.UnderlyingType), $"enum {t.FullName} is not emitted; its underlying type is used")
                    : ZigTypeExpr.No($"enum {t.FullName} has no known underlying type");

            default: // Struct
                if (ctx.FormOf(id) == ZigTypeForm.ValueStruct)
                {
                    return ZigTypeExpr.Ok(Name(t, self));
                }

                return ByValueBlob(new TypeRef.Definition(id), t.FullName, position, ctx);
        }
    }

    private static ZigTypeExpr GenericInstance(TypeRef.GenericInstance gi, TypePosition position, EmitContext ctx, TypeId? self)
    {
        if (ctx.TryType(gi.Open) is not { } open)
        {
            return ZigTypeExpr.No($"type {gi.Open} is not in the model");
        }

        switch (open.Kind)
        {
            case TypeKind.Class or TypeKind.Interface or TypeKind.Delegate:
                // A pointer to the open definition: its methods are the instance's methods, and it is
                // opaque, so nothing reads a field through it at the wrong offset.
                return ctx.FormOf(gi.Open) == ZigTypeForm.NotEmitted
                    ? ZigTypeExpr.Degraded("?*anyopaque", $"{open.FullName} is not emitted (filtered out)")
                    : ZigTypeExpr.Ok("?*" + Name(open, self));

            case TypeKind.Enum:
                return open.Enum is { } e && e.UnderlyingType != PrimitiveKind.Void
                    ? ZigTypeExpr.Degraded(Primitive(e.UnderlyingType), $"generic enum {open.FullName}; its underlying type is used")
                    : ZigTypeExpr.No($"enum {open.FullName} has no known underlying type");

            default:
                return ByValueBlob(gi, open.FullName, position, ctx);
        }
    }

    private static ZigTypeExpr ByValueBlob(TypeRef type, string fullName, TypePosition position, EmitContext ctx)
    {
        if (ctx.SizeOf(type) is not int size)
        {
            return ZigTypeExpr.No($"by-value {fullName} has no known size");
        }

        return position == TypePosition.Field
            ? ZigTypeExpr.Degraded($"[{size.ToString(CultureInfo.InvariantCulture)}]u8", $"{fullName} by value, not laid out: raw bytes")
            : ZigTypeExpr.No($"by-value {fullName} is not declared as a value type in this tree");
    }

    private static ZigTypeExpr Indirect(string prefix, TypeRef target, EmitContext ctx, TypeId? self)
    {
        var inner = Of(target, TypePosition.Field, ctx, self);
        return inner.IsRepresentable
            ? new ZigTypeExpr(prefix + inner.Text, inner.Note)
            : ZigTypeExpr.Degraded(prefix + "anyopaque", $"pointee not representable: {inner.Note}");
    }
}
