using System.Collections.Immutable;
using System.Globalization;
using Il2Zig.Core.Model;

namespace Il2Zig.Core.Emit.Zig;

/// <summary>E-8 (doc 07 §2.1): the whole sharding algorithm — sort emitted types by stable id, cut
/// into <see cref="ZigEmitOptions.MaxTypesPerShard"/>-sized chunks. Stable-id ordering means adding a
/// type shifts at most the tail of one shard, so regeneration diffs stay small.</summary>
public sealed record ShardPlan(ImmutableArray<ImmutableArray<TypeSymbol>> Shards, ImmutableDictionary<TypeId, int> ShardOf)
{
    /// <summary>How many hex digits <see cref="FileName"/> uses: at least 4 (doc 07 §2:
    /// <c>t0000.zig</c>), widened only if there are more than 10,000 shards.</summary>
    public int DigitWidth => Math.Max(4, Shards.IsEmpty ? 0 : (Shards.Length - 1).ToString(CultureInfo.InvariantCulture).Length);

    public string FileName(int shardIndex) =>
        "types/t" + shardIndex.ToString(CultureInfo.InvariantCulture).PadLeft(DigitWidth, '0') + ".zig";
}

public static class ShardPlanner
{
    public static ShardPlan Plan(SymbolModel model, EmitContext ctx, int maxTypesPerShard)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(ctx);
        if (maxTypesPerShard < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxTypesPerShard), maxTypesPerShard, "must be at least 1");
        }

        var emitted = model.Types
            .Where(t => ctx.FormOf(t.Id) != ZigTypeForm.NotEmitted)
            .OrderBy(t => t.Id.Value, StringComparer.Ordinal)
            .ToImmutableArray();

        var shards = ImmutableArray.CreateBuilder<ImmutableArray<TypeSymbol>>();
        var shardOf = ImmutableDictionary.CreateBuilder<TypeId, int>();

        for (var i = 0; i < emitted.Length; i += maxTypesPerShard)
        {
            var count = Math.Min(maxTypesPerShard, emitted.Length - i);
            var chunk = emitted.Slice(i, count);
            var index = shards.Count;
            shards.Add(chunk);
            foreach (var t in chunk)
            {
                shardOf[t.Id] = index;
            }
        }

        return new ShardPlan(shards.ToImmutable(), shardOf.ToImmutable());
    }
}
