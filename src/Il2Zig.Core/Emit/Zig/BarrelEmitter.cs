using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Naming;

namespace Il2Zig.Core.Emit.Zig;

/// <summary>E-8 (doc 07 §2): <c>app.zig</c>, the flat barrel — one <c>pub const</c> re-export per
/// emitted type, sorted ordinally by flat name (doc 06 §2.3's stated order), each pointing at its
/// shard.</summary>
public static class BarrelEmitter
{
    public static GeneratedFile Emit(SymbolModel model, EmitContext ctx, ShardPlan plan, ZigEmitOptions options)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(options);

        var w = new ZigSourceWriter();
        FileHeader.Write(w, model.Provenance, options);

        var entries = model.Types
            .Where(t => ctx.FormOf(t.Id) != ZigTypeForm.NotEmitted)
            .Select(t => (Ident: EmitContext.Ident(t), Type: t))
            .OrderBy(e => e.Ident, StringComparer.Ordinal)
            .ToList();

        foreach (var (ident, type) in entries)
        {
            var file = plan.FileName(plan.ShardOf[type.Id]);
            w.Line($"pub const {ident} = @import(\"{file}\").{ZigIdentifiers.ForMemberAccess(ident)};");
        }

        return new GeneratedFile("app.zig", w.ToString());
    }
}
