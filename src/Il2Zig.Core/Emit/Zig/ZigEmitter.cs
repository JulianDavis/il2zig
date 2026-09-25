using System.Collections.Immutable;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Naming;

namespace Il2Zig.Core.Emit.Zig;

/// <summary>What the Zig emitter produced.</summary>
/// <param name="Files">Every file of <c>gen/</c> except <c>symbols.json</c> (the caller writes that with
/// <see cref="Json.SymbolsJson"/>), sorted by <see cref="GeneratedFile.RelativePath"/>.</param>
/// <param name="TypeCount">Types declared in the tree.</param>
/// <param name="ShardCount">Files under <c>types/</c>.</param>
public sealed record ZigEmitResult(ImmutableArray<GeneratedFile> Files, int TypeCount, int ShardCount);

/// <summary>
/// Doc 07: a filtered, named <see cref="SymbolModel"/> → the <c>gen/</c> tree, in memory. A pure function
/// of its inputs (doc 07 §9): writing to disk, and everything outside <c>gen/</c>, is <c>generate</c>'s job.
/// </summary>
/// <remarks><b>SEAM STUB (M4).</b> Owned by the types track, which replaces this body.</remarks>
public static class ZigEmitter
{
    public static Result<ZigEmitResult> Emit(SymbolModel model, ImmutableArray<SymbolsMapEntry> symbolsMap, ZigEmitOptions options)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(options);
        _ = new EmitContext(model, symbolsMap, options);
        throw new NotImplementedException("M4 types track");
    }
}
