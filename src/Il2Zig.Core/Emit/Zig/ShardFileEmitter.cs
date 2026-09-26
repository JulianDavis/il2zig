using System.Collections.Immutable;
using Il2Zig.Core.Model;

namespace Il2Zig.Core.Emit.Zig;

/// <summary>Writes one <c>gen/types/tNNNN.zig</c> shard: the doc 07 §2.2 import aliases, then every
/// type in the shard, in stable-id order, via <see cref="TypeEmitter"/>.</summary>
public static class ShardFileEmitter
{
    public static GeneratedFile Emit(
        ImmutableArray<TypeSymbol> types, string relativePath, EmitContext ctx, EmitLog log, Provenance provenance, ZigEmitOptions options)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(provenance);
        ArgumentNullException.ThrowIfNull(options);

        var w = new ZigSourceWriter();
        FileHeader.Write(w, provenance, options);
        w.Line("const std = @import(\"std\");");
        w.Line("const il2cpp = @import(\"il2cpp\");");
        w.Line("const _r = @import(\"../app.zig\");");

        var fileScopeNames = new HashSet<string>(EmitContext.ShardFileScopeNames, StringComparer.Ordinal);
        foreach (var t in types)
        {
            fileScopeNames.Add(t.FlatName!);
        }

        foreach (var type in types)
        {
            w.Line();
            TypeEmitter.Emit(type, w, ctx, log, fileScopeNames);
        }

        return new GeneratedFile(relativePath, w.ToString());
    }
}
