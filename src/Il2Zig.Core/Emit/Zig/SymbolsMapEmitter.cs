using System.Text;
using Il2Zig.Core.Model;

namespace Il2Zig.Core.Emit.Zig;

/// <summary>E-8 (doc 07 §2): <c>symbols.map</c> — plain text, sorted, greppable. One line per emitted
/// type (<c>flat name TAB C# full name TAB image</c>), then every doc 06 §3.5 collision rename
/// (<c>kind TAB original TAB emitted TAB context TAB mechanism</c>). Not compiled; not JSON, so it
/// greps and diffs cleanly in a PR.</summary>
public static class SymbolsMapEmitter
{
    public static GeneratedFile Emit(SymbolModel model, EmitContext ctx)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(ctx);

        var sb = new StringBuilder();
        sb.Append("# flat name\tC# full name\timage\n");

        var typeLines = model.Types
            .Where(t => ctx.FormOf(t.Id) != ZigTypeForm.NotEmitted)
            .Select(t => $"{t.FlatName}\t{t.FullName}\t{ctx.Image(t.Image).Name}")
            .OrderBy(l => l, StringComparer.Ordinal);

        foreach (var line in typeLines)
        {
            sb.Append(line).Append('\n');
        }

        sb.Append('\n');
        sb.Append("# collisions (doc 06 §3.5): kind\toriginal\temitted\tcontext\tmechanism\n");

        var renameLines = ctx.SymbolsMap
            .Select(e => $"{e.Kind}\t{e.OriginalName}\t{e.EmittedName}\t{e.Context}\t{e.RenameKind}")
            .OrderBy(l => l, StringComparer.Ordinal);

        foreach (var line in renameLines)
        {
            sb.Append(line).Append('\n');
        }

        var text = sb.ToString().TrimEnd('\n') + "\n";
        return new GeneratedFile("symbols.map", text);
    }
}
