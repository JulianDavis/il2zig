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
/// <remarks>
/// E-1, E-2, E-4, E-5, E-8, E-9 (doc 07 §12): file writer/determinism, type-expression printer (both
/// in <see cref="ZigTypeExprs"/>/<see cref="EmitContext"/>, the seam this replaces the stub of), type
/// emission for every <see cref="ZigTypeForm"/>, the flat barrel and shard assignment, and
/// <c>verify.zig</c>. Shards render in parallel (doc 07 §10) and are byte-identical across two runs
/// over the same model (doc 07 §9) because nothing here iterates a <c>Dictionary</c>/<c>HashSet</c>
/// for output order — every sequence going into a file is sorted first, by stable id or by the
/// already-unique flat/emit name.
/// </remarks>
public static class ZigEmitter
{
    public static Result<ZigEmitResult> Emit(SymbolModel model, ImmutableArray<SymbolsMapEntry> symbolsMap, ZigEmitOptions options)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(options);

        var ctx = new EmitContext(model, symbolsMap, options);
        var plan = ShardPlanner.Plan(model, ctx, options.MaxTypesPerShard);
        var log = new EmitLog();

        var shardFiles = new GeneratedFile[plan.Shards.Length];
        Parallel.For(0, plan.Shards.Length, i =>
        {
            shardFiles[i] = ShardFileEmitter.Emit(plan.Shards[i], plan.FileName(i), ctx, log, model.Provenance, options);
        });

        var (verifyRoot, verifyShards) = VerifyEmitter.Emit(model, ctx, plan, options);
        var barrel = BarrelEmitter.Emit(model, ctx, plan, options);
        var symbolsMapFile = SymbolsMapEmitter.Emit(model, ctx);

        var files = ImmutableArray.CreateBuilder<GeneratedFile>(shardFiles.Length + verifyShards.Length + 3);
        files.AddRange(shardFiles);
        files.AddRange(verifyShards);
        files.Add(verifyRoot);
        files.Add(barrel);
        files.Add(symbolsMapFile);

        var sorted = files.ToImmutable().Sort((a, b) => string.CompareOrdinal(a.RelativePath, b.RelativePath));

        var diagnostics = new DiagnosticBag();
        AddFormSummary(model, ctx, diagnostics);
        diagnostics.AddRange(log.ToDiagnostics());

        var typeCount = plan.Shards.Sum(s => s.Length);
        var result = new ZigEmitResult(sorted, typeCount, plan.Shards.Length);
        return Result.Success(result, diagnostics);
    }

    private static void AddFormSummary(SymbolModel model, EmitContext ctx, DiagnosticBag diagnostics)
    {
        var counts = new Dictionary<ZigTypeForm, int>();
        foreach (var t in model.Types)
        {
            var form = ctx.FormOf(t.Id);
            counts[form] = counts.GetValueOrDefault(form) + 1;
        }

        diagnostics.Add(
            Severity.Info,
            DiagnosticCodes.TypeFormSummary,
            $"{counts.GetValueOrDefault(ZigTypeForm.ReferenceStruct)} reference struct(s), "
            + $"{counts.GetValueOrDefault(ZigTypeForm.ValueStruct)} value struct(s), "
            + $"{counts.GetValueOrDefault(ZigTypeForm.Enum)} enum(s), "
            + $"{counts.GetValueOrDefault(ZigTypeForm.Opaque)} opaque type(s), "
            + $"{counts.GetValueOrDefault(ZigTypeForm.NotEmitted)} not emitted.");
    }
}
