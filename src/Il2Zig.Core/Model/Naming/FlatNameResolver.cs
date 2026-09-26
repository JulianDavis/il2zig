using System.Collections.Frozen;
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
    /// <summary>Doc 07 §2.2's shard file-scope import aliases: reserved at flat-name scope too,
    /// because every emitted type sits directly in a shard file next to these. A type whose
    /// candidate flat name is one of these is treated exactly like any other flat-scope collision
    /// (doc 06 §3.5 steps 2-3: <c>_</c>, then <c>_2</c>, <c>_3</c>, … in stable-id order) rather than
    /// being silently accepted and then rejected by the emitter's <c>EmitContext</c> constructor
    /// guard, which mirrors this same set (<c>Emit.Zig.EmitContext.ShardFileScopeNames</c>) — kept
    /// here, in the model layer, so naming does not depend on the emitter.</summary>
    public static readonly FrozenSet<string> ReservedFlatNames =
        new[] { "std", "il2cpp", "_r" }.ToFrozenSet(StringComparer.Ordinal);
    /// <summary>
    /// Which doc 06 §3.5 step produced a rename, for diagnostics purposes (coordinator review,
    /// M3): <see cref="ImagePrefix"/> renames (step 1 — same full name in two assemblies, or every
    /// image's own <c>&lt;Module&gt;</c> colliding with every other image's) are the design's
    /// expected handling of a real, common phenomenon and are not evidence of a problem, unlike
    /// <see cref="Suffix"/> renames (steps 2–3 — same-image dot/underscore ambiguity, or a
    /// coincidental collision between two already-prefixed names), which are rarer and worth
    /// flagging if they spike. See <see cref="Naming.NamingPass"/>'s IL2241 threshold.
    /// </summary>
    public enum RenameKind
    {
        ImagePrefix,
        Suffix,
    }

    public sealed record RenamedType(TypeId Id, string Candidate, string Final, RenameKind Kind);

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
        var pending = new List<(TypeId Id, string Candidate, RenameKind Kind)>();

        foreach (var group in types.GroupBy(t => candidateOf[t.Id], StringComparer.Ordinal)
                     .OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var members = group.ToArray();
            var reserved = ReservedFlatNames.Contains(group.Key);

            if (members.Length == 1 && !reserved)
            {
                finalNames[members[0].Id] = group.Key;
                continue;
            }

            if (members.Length == 1)
            {
                // Collides with a shard file-scope import alias (std/il2cpp/_r), not with another
                // type. No image to prefix with — straight to suffix resolution, like a same-image
                // dot/underscore ambiguity below.
                pending.Add((members[0].Id, group.Key, RenameKind.Suffix));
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
                    if (string.Equals(imageName, winnerImage, StringComparison.Ordinal) && !reserved)
                    {
                        finalNames[type.Id] = group.Key;
                    }
                    else if (string.Equals(imageName, winnerImage, StringComparison.Ordinal))
                    {
                        // The winner's bare candidate is itself reserved (std/il2cpp/_r) — it still
                        // needs a suffix, same as the single-member case above.
                        pending.Add((type.Id, group.Key, RenameKind.Suffix));
                    }
                    else
                    {
                        var prefixed = ImageNames.SanitizedForFlatNamePrefix(imageName) + "_" + group.Key;
                        pending.Add((type.Id, prefixed, RenameKind.ImagePrefix));
                    }
                }
            }
            else
            {
                // Same image, same candidate: dot/underscore ambiguity. Prefixing wouldn't help
                // (identical image), so all members go straight to suffix resolution.
                foreach (var (type, _) in byImageName)
                {
                    pending.Add((type.Id, group.Key, RenameKind.Suffix));
                }
            }
        }

        var renamed = new List<RenamedType>();
        var pendingKindById = new Dictionary<TypeId, RenameKind>();

        if (pending.Count > 0)
        {
            pending.Sort((a, b) => string.CompareOrdinal(a.Id.Value, b.Id.Value));
            var resolved = NameCollisionResolver.Resolve(
                pending.Select(p => p.Candidate).ToArray(),
                alreadyTaken: finalNames.Values.Concat(ReservedFlatNames));

            for (var i = 0; i < pending.Count; i++)
            {
                finalNames[pending[i].Id] = resolved[i].Name;
                pendingKindById[pending[i].Id] = pending[i].Kind;
            }
        }

        foreach (var t in types)
        {
            var candidate = candidateOf[t.Id];
            var final = finalNames[t.Id];
            if (!string.Equals(candidate, final, StringComparison.Ordinal))
            {
                // A pending entry's Kind reflects which step *originated* it: ImagePrefix entries
                // stay classified ImagePrefix even on the rare occasion NameCollisionResolver also
                // had to append a numeric suffix on top of the image prefix — the image-name
                // collision is still the reason this symbol needed any rename at all.
                renamed.Add(new RenamedType(t.Id, candidate, final, pendingKindById[t.Id]));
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
