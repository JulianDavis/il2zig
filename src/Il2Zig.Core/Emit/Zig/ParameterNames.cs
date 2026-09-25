using System.Collections.Immutable;
using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Naming;

namespace Il2Zig.Core.Emit.Zig;

/// <summary>
/// E-6 (doc 07 §5, work item bullet "Parameter names"): decides the Zig parameter names for one
/// method's wrapper and its <c>M</c> entry's <c>fn</c> type.
/// </summary>
/// <remarks>
/// <para>Zig rejects a local (a function parameter is a local) that shadows any declaration visible
/// in an enclosing scope. Verified directly against the pinned Zig 0.16.0 compiler (not assumed):
/// a parameter named after a sibling <c>pub const</c> in the same container is a compile error
/// (<c>function parameter shadows declaration of '…'</c>), but a parameter named after an
/// <c>extern struct</c> field, or an enum member, compiles clean — fields and enum members are not
/// container-scope declarations in Zig; they are only reachable through <c>self.field</c> /
/// <c>Enum.Member</c>. So field and enum-member names are <b>not</b> in the avoid-set below.</para>
/// <para>The avoid-set is therefore: <c>self</c>, <c>method</c>, the shard file's own scope names
/// (<see cref="MemberScope.FileScopeNames"/>, which already includes every type identifier in the
/// shard and the import aliases), every reserved member name (<see cref="ZigIdentifiers.ReservedMemberNames"/>),
/// and every method's own <c>EmitName</c> on the declaring type (they are all <c>pub</c> container
/// decls of the same container the parameter list nests inside).</para>
/// </remarks>
public static class ParameterNames
{
    /// <summary>Assigns one Zig-legal, non-shadowing, unique-within-the-signature name per parameter,
    /// in declaration order. Never returns <c>self</c> or <c>method</c> — those are reserved for the
    /// synthesised leading/trailing parameters the caller adds itself.</summary>
    public static ImmutableArray<string> Assign(MethodSymbol method, MemberScope scope, EmitContext ctx)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(ctx);

        var avoid = new HashSet<string>(StringComparer.Ordinal)
        {
            "self",
            "method",
            "Self",
        };
        avoid.UnionWith(ZigIdentifiers.ReservedMemberNames);
        avoid.UnionWith(scope.FileScopeNames);

        foreach (var mid in scope.Type.Methods)
        {
            var m = ctx.Method(mid);
            if (m.EmitName is { Length: > 0 } emitName)
            {
                avoid.Add(emitName);
            }
        }

        var used = new HashSet<string>(StringComparer.Ordinal);
        var result = ImmutableArray.CreateBuilder<string>(method.Parameters.Length);

        for (var i = 0; i < method.Parameters.Length; i++)
        {
            var raw = method.Parameters[i].Name;
            var candidate = raw.Length == 0 || !ZigIdentifiers.IsValidBareIdentifierSyntax(raw)
                ? "arg" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : raw;

            // A raw name that happens to be a Zig keyword/primitive/reserved word is still a legal
            // *source* identifier once @"…"-quoted (ZigIdentifiers.Format handles that at print
            // time), so it does not need renaming here purely for that reason — only for collision
            // with something it would actually shadow, or for being unusable syntax to begin with.
            //
            // The __il2zig-prefixed namespace is reserved end to end (ZigIdentifiers.GeneratedLocalPrefix)
            // for the emitter's own generated locals (e.g. klassOf's walk locals), so a parameter is
            // never allowed to land there either — even a C# parameter literally named "__il2zig_k".
            // Escaping the prefix has to change the *front* of the name (appending "_" to the end
            // never leaves the "__il2zig..." family, which would loop forever), so that one rewrite
            // happens once, up front, before the ordinary suffix-escalation loop below.
            if (ZigIdentifiers.HasGeneratedLocalPrefix(candidate))
            {
                candidate = "_" + candidate;
            }

            while (avoid.Contains(candidate) || used.Contains(candidate))
            {
                candidate += "_";
            }

            used.Add(candidate);
            result.Add(candidate);
        }

        return result.MoveToImmutable();
    }
}
