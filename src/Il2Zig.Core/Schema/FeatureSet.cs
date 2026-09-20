using System.Collections.Immutable;

namespace Il2Zig.Core.Schema;

/// <summary>
/// The <c>[features]</c> block — named boolean/enum predicates and <b>the only thing downstream
/// code may branch on</b> (doc 04 §2.1, ADR-0002's binding rule: "Never write
/// <c>if (version &gt;= 27)</c>. Write <c>if (schema.Has(Feature.CodeGenModules))</c>.").
/// </summary>
/// <remarks>
/// Features are stored by name rather than through a fixed enum: doc 04 §2.1's example schema
/// invents feature names freely per version family (<c>code_gen_modules</c>,
/// <c>return_parameter_token</c>, <c>type_bits_layout</c>, ...), and ADR-0002's whole point is that
/// adding a version — and whatever feature predicates it needs — is a data change. A fixed C# enum
/// of feature names would reintroduce the "code change per version" problem for the one part of
/// the schema whose entire job is to describe what changed.
/// </remarks>
public sealed class FeatureSet
{
    private readonly ImmutableDictionary<string, object> _values;

    internal FeatureSet(ImmutableDictionary<string, object> values) => _values = values;

    /// <summary>
    /// Every feature name declared in this schema's <c>[features]</c> block, for tooling that
    /// wants to enumerate them (e.g. <c>il2zig inspect</c>'s SCHEMA section, doc 10 §4).
    /// </summary>
    public IEnumerable<string> Names => _values.Keys;

    /// <summary>
    /// A boolean feature predicate. Throws if <paramref name="name"/> was never declared in this
    /// schema's <c>[features]</c> block, or was declared as something other than a boolean —
    /// asking about a feature this version's schema doesn't mention is a bug at the call site, not
    /// something to silently treat as <c>false</c> (doc 03 §4.3: never guess).
    /// </summary>
    public bool Has(string name)
    {
        if (!_values.TryGetValue(name, out var value))
        {
            throw new KeyNotFoundException($"schema has no feature named '{name}'.");
        }

        if (value is not bool b)
        {
            throw new InvalidOperationException($"feature '{name}' is not a boolean (use {nameof(GetEnum)}).");
        }

        return b;
    }

    /// <summary>
    /// An enum-valued feature predicate, e.g. <c>type_bits_layout = "v27_2"</c> (doc 04 §4.1).
    /// Throws under the same conditions as <see cref="Has"/>.
    /// </summary>
    public string GetEnum(string name)
    {
        if (!_values.TryGetValue(name, out var value))
        {
            throw new KeyNotFoundException($"schema has no feature named '{name}'.");
        }

        if (value is not string s)
        {
            throw new InvalidOperationException($"feature '{name}' is not a string (use {nameof(Has)}).");
        }

        return s;
    }
}
