namespace Il2Zig.Fixtures;

/// <summary>
/// A reference to a type, as written at a call site in the fluent DSL — e.g. <c>Prim.Single</c> or
/// <c>Ref("UnityEngine", "Transform")</c>. Unresolved: <see cref="FixtureBuilder.Build"/> turns
/// every distinct <see cref="TypeRef"/> reachable from the tree into one entry in the type-
/// reference registry (see <see cref="TypeRefEntry"/> for why that registry exists and what it
/// stands in for).
/// </summary>
public abstract record TypeRef
{
    /// <summary>Lets <c>Prim.Single</c> be passed anywhere a <see cref="TypeRef"/> is expected.</summary>
    public static implicit operator TypeRef(Prim prim) => new PrimitiveTypeRef(prim);
}

/// <summary>A built-in ECMA-335 primitive (see <see cref="Prim"/>).</summary>
public sealed record PrimitiveTypeRef(Prim Prim) : TypeRef;

/// <summary>
/// A named type, by namespace + name. Resolved at <c>Build()</c> time against every type declared
/// with <c>.Type(...)</c> across every <c>.Image(...)</c> in the same builder — resolution has to
/// be deferred because <c>Ref("Game", "PlayerController")</c> can legitimately name the very type
/// whose own <c>.Type(...)</c> block is still being built (see
/// <c>StaticMethod("get_Local", Ref("Game", "PlayerController"), ...)</c> in doc 11 §2's example).
/// If nothing in the builder defines that (namespace, name), it becomes an <b>external</b>
/// reference — see <see cref="TypeRefEntry"/>.
/// </summary>
public sealed record NamedTypeRef(string Namespace, string Name) : TypeRef;

/// <summary>
/// Static entry point for the fluent DSL's type-reference helper, so test code can write
/// <c>using static Il2Zig.Fixtures.FixtureRefs;</c> and then call <c>Ref(...)</c> unqualified, as
/// shown in doc 11 §2.
/// </summary>
public static class FixtureRefs
{
    /// <summary>References a named type by namespace + name. See <see cref="NamedTypeRef"/>.</summary>
    public static TypeRef Ref(string @namespace, string name) => new NamedTypeRef(@namespace, name);
}
