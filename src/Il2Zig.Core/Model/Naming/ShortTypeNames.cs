using System.Collections.Immutable;
using System.Text;

namespace Il2Zig.Core.Model.Naming;

/// <summary>
/// The short-type-name rules doc 06 §3.3 defines for overload signature suffixes
/// (<c>Add(System.Int32) → Add__Int32</c>). Namespaces are dropped; arity markers become
/// <c>_N</c>; arrays/pointers/generics get a textual suffix. Used only to build
/// <see cref="OverloadSuffix.Compute"/>'s parameter tokens — it is not the type's
/// <see cref="TypeSymbol.FlatName"/>, which is a separate, globally-unique identifier.
/// </summary>
public static class ShortTypeNames
{
    /// <summary>The C# BCL-style short name for a primitive kind — <c>System.Int32 → "Int32"</c>,
    /// matching how the doc 06 §3.3 examples spell them.</summary>
    public static string OfPrimitive(PrimitiveKind kind) => kind switch
    {
        PrimitiveKind.Void => "Void",
        PrimitiveKind.Bool => "Boolean",
        PrimitiveKind.Char => "Char",
        PrimitiveKind.I8 => "SByte",
        PrimitiveKind.U8 => "Byte",
        PrimitiveKind.I16 => "Int16",
        PrimitiveKind.U16 => "UInt16",
        PrimitiveKind.I32 => "Int32",
        PrimitiveKind.U32 => "UInt32",
        PrimitiveKind.I64 => "Int64",
        PrimitiveKind.U64 => "UInt64",
        PrimitiveKind.F32 => "Single",
        PrimitiveKind.F64 => "Double",
        PrimitiveKind.IntPtr => "IntPtr",
        PrimitiveKind.UIntPtr => "UIntPtr",
        _ => kind.ToString(),
    };

    /// <summary>Converts a type's own simple <see cref="TypeSymbol.Name"/> to short-name form: the
    /// ECMA-335 arity backtick <c>`N</c> becomes <c>_N</c> (<c>List\`1 → List_1</c>). Everything
    /// else in the name (including angle brackets on compiler-generated names) is left as-is —
    /// doc 06 §3.3 only calls out the arity marker.</summary>
    public static string OfSimpleName(string name)
    {
        var tick = name.IndexOf('`');
        return tick < 0 ? name : name[..tick] + "_" + name[(tick + 1)..];
    }

    /// <summary>
    /// The short name of a <see cref="TypeRef"/>, doc 06 §3.3. <paramref name="lookupType"/>
    /// resolves a <see cref="TypeRef.Definition"/>/<see cref="TypeRef.GenericInstance"/>'s open
    /// <see cref="TypeId"/> to its <see cref="TypeSymbol"/>. Does not apply the "prepend namespace
    /// segments until unique" disambiguation — that is a per-signature concern handled by
    /// <see cref="OverloadSuffix"/>, which calls this once per parameter and disambiguates the
    /// results as a group.
    /// </summary>
    public static string Of(TypeRef typeRef, Func<TypeId, TypeSymbol> lookupType) => typeRef switch
    {
        TypeRef.Primitive p => OfPrimitive(p.Kind),
        TypeRef.Definition d => OfSimpleName(lookupType(d.Id).Name),
        TypeRef.Pointer p => Of(p.Pointee, lookupType) + "_ptr",
        TypeRef.ByRef r => Of(r.Referent, lookupType), // modifier prefix is applied by the caller, which knows Ref/Out/In
        TypeRef.SzArray a => Of(a.Element, lookupType) + "_arr",
        TypeRef.MdArray a => Of(a.Element, lookupType) + "_arr" + (a.Rank > 1 ? a.Rank.ToString() : ""),
        TypeRef.GenericInstance g => OfSimpleName(lookupType(g.Open).Name) + "_"
            + string.Join("_", g.Arguments.Select(a => Of(a, lookupType))) + "_",
        TypeRef.GenericParameter gp => gp.Name,
        TypeRef.Opaque o => LastSegment(o.OriginalName),
        _ => throw new ArgumentOutOfRangeException(nameof(typeRef), typeRef, "unknown TypeRef kind"),
    };

    private static string LastSegment(string fullName)
    {
        var dot = fullName.LastIndexOf('.');
        return dot < 0 ? fullName : fullName[(dot + 1)..];
    }

    /// <summary>Namespace segments of a type, outermost first — used to disambiguate two parameter
    /// types that share a short name by prepending segments "from the right" (nearest the simple
    /// name first) until they differ, per doc 06 §3.3.</summary>
    private static ImmutableArray<string> NamespaceSegments(TypeRef typeRef, Func<TypeId, TypeSymbol> lookupType)
    {
        var def = UnwrapToDefinition(typeRef);
        if (def is null)
        {
            return [];
        }

        var ns = lookupType(def.Value).Namespace;
        return ns.Length == 0 ? [] : [.. ns.Split('.')];
    }

    private static TypeId? UnwrapToDefinition(TypeRef typeRef) => typeRef switch
    {
        TypeRef.Definition d => d.Id,
        TypeRef.Pointer p => UnwrapToDefinition(p.Pointee),
        TypeRef.ByRef r => UnwrapToDefinition(r.Referent),
        TypeRef.SzArray a => UnwrapToDefinition(a.Element),
        TypeRef.MdArray a => UnwrapToDefinition(a.Element),
        TypeRef.GenericInstance g => g.Open,
        _ => null,
    };

    /// <summary>
    /// Doc 06 §3.3's parameter-type disambiguation: given the short names computed independently
    /// for each parameter of one method, when two or more are identical, prepend namespace segments
    /// (nearest first) to just those, one segment at a time, until every name in the group is
    /// unique. Types with no namespace (or that aren't type definitions, e.g. primitives/generic
    /// parameters) cannot be disambiguated this way and are left as-is — a genuine remaining
    /// collision falls through to the ordinary flat/member collision resolver on the whole method
    /// name.
    /// </summary>
    public static string[] DisambiguateGroup(
        ImmutableArray<TypeRef> parameterTypes, Func<TypeId, TypeSymbol> lookupType)
    {
        var baseNames = parameterTypes.Select(t => Of(t, lookupType)).ToArray();
        var segments = parameterTypes.Select(t => NamespaceSegments(t, lookupType)).ToArray();
        var prefixDepth = new int[baseNames.Length];

        var changed = true;
        while (changed)
        {
            changed = false;
            var current = ComposeAll(baseNames, segments, prefixDepth);
            var groups = current
                .Select((name, i) => (name, i))
                .GroupBy(x => x.name, StringComparer.Ordinal);

            foreach (var group in groups)
            {
                var indices = group.Select(x => x.i).ToArray();
                if (indices.Length <= 1)
                {
                    continue;
                }

                foreach (var i in indices)
                {
                    if (prefixDepth[i] < segments[i].Length)
                    {
                        prefixDepth[i]++;
                        changed = true;
                    }
                }
            }
        }

        return ComposeAll(baseNames, segments, prefixDepth);
    }

    private static string[] ComposeAll(string[] baseNames, ImmutableArray<string>[] segments, int[] prefixDepth)
    {
        var result = new string[baseNames.Length];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = Compose(baseNames[i], segments[i], prefixDepth[i]);
        }

        return result;
    }

    private static string Compose(string baseName, ImmutableArray<string> segments, int depth)
    {
        if (depth == 0 || segments.IsEmpty)
        {
            return baseName;
        }

        depth = Math.Min(depth, segments.Length);
        var sb = new StringBuilder();
        for (var i = segments.Length - depth; i < segments.Length; i++)
        {
            sb.Append(segments[i]).Append('_');
        }

        sb.Append(baseName);
        return sb.ToString();
    }
}
