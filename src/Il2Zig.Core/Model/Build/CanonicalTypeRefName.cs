using System.Text;

namespace Il2Zig.Core.Model.Build;

/// <summary>
/// The canonical full-name text of a <see cref="TypeRef"/> — part of the stable-id contract
/// (doc 06 §7): <see cref="MethodId"/>'s input string is built from this format applied to a
/// method's return type and every parameter's type, so the format itself is load-bearing and must
/// never change silently (a format change would change every method id).
/// </summary>
/// <remarks>
/// Format, by <see cref="TypeRef"/> case:
/// <list type="bullet">
/// <item><see cref="TypeRef.Definition"/>: the type's <see cref="TypeSymbol.FullName"/> verbatim
/// (<c>"Game.Outer+Inner"</c>, <c>"System.Collections.Generic.List`1"</c> — the open generic
/// definition's own name, arity marker included, never its arguments).</item>
/// <item><see cref="TypeRef.Primitive"/>: the BCL full name (<c>"System.Int32"</c>,
/// <c>"System.Void"</c>, <c>"System.IntPtr"</c>) — deliberately the SAME string a
/// <see cref="TypeRef.Definition"/> pointing at that same BCL type would produce, so a primitive
/// and its definition-typed equivalent are indistinguishable in a method id (there is exactly one
/// canonical name per real type, regardless of which <see cref="TypeRef"/> case reached it).</item>
/// <item><see cref="TypeRef.SzArray"/>: <c>Name(Element) + "[]"</c>.</item>
/// <item><see cref="TypeRef.MdArray"/>: <c>Name(Element) + "[" + new string(',', Rank - 1) + "]"</c>
/// (rank 2 → one comma, <c>"T[,]"</c> — the same convention <c>System.Type.FullName</c> uses).</item>
/// <item><see cref="TypeRef.Pointer"/>: <c>Name(Pointee) + "*"</c>.</item>
/// <item><see cref="TypeRef.ByRef"/>: <c>Name(Referent) + "&amp;"</c>.</item>
/// <item><see cref="TypeRef.GenericInstance"/>: <c>OpenName + "&lt;" + Name(arg0) + "," + Name(arg1)
/// + ... + "&gt;"</c>, no spaces — <c>OpenName</c> is the open definition's bare
/// <see cref="TypeSymbol.Name"/> (arity marker, no namespace: ``"List`1<System.Int32>"``), not its
/// <see cref="TypeSymbol.FullName"/>. This is a deliberate asymmetry from the
/// <see cref="TypeRef.Definition"/> case above, fixed by the contract as written.</item>
/// <item><see cref="TypeRef.GenericParameter"/>: positional, never by name (so renaming <c>T</c>
/// never changes an id) — <c>"!" + Index</c> for a type-level parameter, <c>"!!" + Index</c> for a
/// method-level one (the ECMA-335/C# reflection convention for open generic signatures).</item>
/// <item><see cref="TypeRef.Opaque"/>: <c>OriginalName</c> verbatim.</item>
/// </list>
/// </remarks>
public static class CanonicalTypeRefName
{
    /// <summary>BCL full names for every <see cref="PrimitiveKind"/> — the strings a
    /// <see cref="TypeRef.Definition"/> pointing at the same real BCL type would produce as its
    /// <see cref="TypeSymbol.FullName"/>, so the two never disagree.</summary>
    private static readonly Dictionary<PrimitiveKind, string> PrimitiveNames = new()
    {
        [PrimitiveKind.Void] = "System.Void",
        [PrimitiveKind.Bool] = "System.Boolean",
        [PrimitiveKind.Char] = "System.Char",
        [PrimitiveKind.I8] = "System.SByte",
        [PrimitiveKind.U8] = "System.Byte",
        [PrimitiveKind.I16] = "System.Int16",
        [PrimitiveKind.U16] = "System.UInt16",
        [PrimitiveKind.I32] = "System.Int32",
        [PrimitiveKind.U32] = "System.UInt32",
        [PrimitiveKind.I64] = "System.Int64",
        [PrimitiveKind.U64] = "System.UInt64",
        [PrimitiveKind.F32] = "System.Single",
        [PrimitiveKind.F64] = "System.Double",
        [PrimitiveKind.IntPtr] = "System.IntPtr",
        [PrimitiveKind.UIntPtr] = "System.UIntPtr",
    };

    /// <param name="typeRef">The reference to name.</param>
    /// <param name="fullNameOf">Resolves a <see cref="TypeId"/> (from a <see cref="TypeRef.Definition"/>
    /// or a <see cref="TypeRef.GenericInstance"/>'s <c>Open</c>) to its <see cref="TypeSymbol.FullName"/>/
    /// <see cref="TypeSymbol.Name"/> — a lookup the builder already has, passed in rather than
    /// captured so this stays a pure function.</param>
    public static string Format(TypeRef typeRef, Func<TypeId, (string FullName, string Name)> fullNameOf)
    {
        var sb = new StringBuilder();
        Write(sb, typeRef, fullNameOf);
        return sb.ToString();
    }

    private static void Write(StringBuilder sb, TypeRef typeRef, Func<TypeId, (string FullName, string Name)> fullNameOf)
    {
        switch (typeRef)
        {
            case TypeRef.Definition d:
                sb.Append(fullNameOf(d.Id).FullName);
                break;

            case TypeRef.Primitive p:
                sb.Append(PrimitiveNames[p.Kind]);
                break;

            case TypeRef.SzArray a:
                Write(sb, a.Element, fullNameOf);
                sb.Append("[]");
                break;

            case TypeRef.MdArray m:
                Write(sb, m.Element, fullNameOf);
                sb.Append('[').Append(',', Math.Max(0, m.Rank - 1)).Append(']');
                break;

            case TypeRef.Pointer ptr:
                Write(sb, ptr.Pointee, fullNameOf);
                sb.Append('*');
                break;

            case TypeRef.ByRef br:
                Write(sb, br.Referent, fullNameOf);
                sb.Append('&');
                break;

            case TypeRef.GenericInstance gi:
                sb.Append(fullNameOf(gi.Open).Name).Append('<');
                for (var i = 0; i < gi.Arguments.Length; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(',');
                    }

                    Write(sb, gi.Arguments[i], fullNameOf);
                }

                sb.Append('>');
                break;

            case TypeRef.GenericParameter gp:
                sb.Append(gp.IsMethodParameter ? "!!" : "!").Append(gp.Index);
                break;

            case TypeRef.Opaque op:
                sb.Append(op.OriginalName);
                break;

            default:
                throw new NotSupportedException($"Unknown TypeRef case: {typeRef.GetType()}");
        }
    }
}
