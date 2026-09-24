using System.Collections.Immutable;
using Il2Zig.Core.Model.Select;

namespace Il2Zig.Core.Model.Naming;

/// <summary>
/// Doc 06 §3.2/§3.5, doc 07 §2.3: computes each type's globally-unique <see cref="TypeSymbol.FlatName"/>.
/// Candidate = the namespace, folded with <c>_</c>, followed by the declaring-type chain (outermost
/// first) and the type's own simple name, also <c>_</c>-joined — so a nested type folds in its
/// declaring type's name too (<c>Game.Outer+Inner → Game_Outer_Inner</c>). Collisions are resolved
/// doc 06 §3.5's way: cross-image collisions get the sorted-first image keeping the bare candidate
/// and the rest prefixed with their sanitised image name (step 1); anything still colliding after
/// that (same-image dot/underscore ambiguity, or two prefixed names that coincide) gets
/// <see cref="NameCollisionResolver"/>'s <c>_</c>/<c>_2</c>/<c>_3</c> escalation (steps 2–3), in
/// stable-id order.
/// </summary>
public static class FlatNameResolver
{
    public sealed record RenamedType(TypeId Id, string Candidate, string Final);

    public sealed record Result(
        ImmutableDictionary<TypeId, string> FlatNames,
        ImmutableArray<RenamedType> Renamed);

    public static Result Resolve(ImmutableArray<TypeSymbol> types, ImmutableArray<ImageSymbol> images)
    {
        var byId = types.ToDictionary(t => t.Id);
        var imageNameById = images.ToDictionary(i => i.Id, i => i.Name);

        var candidateOf = new Dictionary<TypeId, string>();
        foreach (var t in types)
        {
            candidateOf[t.Id] = ComputeCandidate(t, byId);
        }

        var finalNames = new Dictionary<TypeId, string>();
        var pending = new List<(TypeId Id, string Candidate)>();

        foreach (var group in types.GroupBy(t => candidateOf[t.Id], StringComparer.Ordinal)
                     .OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var members = group.ToArray();
            if (members.Length == 1)
            {
                finalNames[members[0].Id] = group.Key;
                continue;
            }

            var byImageName = members
                .Select(m => (Type: m, ImageName: imageNameById[m.Image]))
                .ToArray();
            var distinctImages = byImageName.Select(m => m.ImageName).Distinct(StringComparer.Ordinal).Count();

            if (distinctImages > 1)
            {
                var winnerImage = byImageName.Select(m => m.ImageName).Min(StringComparer.Ordinal)!;
                foreach (var (type, imageName) in byImageName)
                {
                    if (string.Equals(imageName, winnerImage, StringComparison.Ordinal))
                    {
                        finalNames[type.Id] = group.Key;
                    }
                    else
                    {
                        var prefixed = ImageNames.SanitizedForFlatNamePrefix(imageName) + "_" + group.Key;
                        pending.Add((type.Id, prefixed));
                    }
                }
            }
            else
            {
                // Same image, same candidate: dot/underscore ambiguity. Prefixing wouldn't help
                // (identical image), so all members go straight to suffix resolution.
                foreach (var (type, _) in byImageName)
                {
                    pending.Add((type.Id, group.Key));
                }
            }
        }

        var renamed = new List<RenamedType>();

        if (pending.Count > 0)
        {
            pending.Sort((a, b) => string.CompareOrdinal(a.Id.Value, b.Id.Value));
            var resolved = NameCollisionResolver.Resolve(
                pending.Select(p => p.Candidate).ToArray(),
                alreadyTaken: finalNames.Values);

            for (var i = 0; i < pending.Count; i++)
            {
                finalNames[pending[i].Id] = resolved[i].Name;
            }
        }

        foreach (var t in types)
        {
            var candidate = candidateOf[t.Id];
            var final = finalNames[t.Id];
            if (!string.Equals(candidate, final, StringComparison.Ordinal))
            {
                renamed.Add(new RenamedType(t.Id, candidate, final));
            }
        }

        return new Result(finalNames.ToImmutableDictionary(), [.. renamed]);
    }

    private static string ComputeCandidate(TypeSymbol type, Dictionary<TypeId, TypeSymbol> byId)
    {
        var segments = new List<string> { type.Name };
        var current = type;
        while (current.DeclaringType is { } declaringId)
        {
            current = byId[declaringId];
            segments.Insert(0, current.Name);
        }

        var joined = string.Join("_", segments);
        return current.Namespace.Length == 0 ? joined : current.Namespace.Replace('.', '_') + "_" + joined;
    }
}
