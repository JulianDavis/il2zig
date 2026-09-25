using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using Il2Zig.Core.Diagnostics;

namespace Il2Zig.Core.Emit.Zig;

/// <summary>
/// Collects what the emitter degraded or skipped, from many shard threads at once, and turns it into
/// one diagnostic per code at the end (doc 03 §4.1: one per code per run, with a count, never 20,000
/// lines). Deterministic whatever the thread interleaving: the example quoted is the ordinal-smallest.
/// </summary>
public sealed class EmitLog
{
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>Records one occurrence of <paramref name="code"/>. <paramref name="example"/> names the
    /// symbol (<c>Game.Foo.Bar(int)</c>: the reason) so the final message can quote one.</summary>
    public void Count(string code, Severity severity, string what, string example, string? suggestion = null)
    {
        _entries.AddOrUpdate(
            code,
            _ => new Entry(severity, what, suggestion, 1, example),
            (_, e) => e with
            {
                Count = e.Count + 1,
                Example = string.CompareOrdinal(example, e.Example) < 0 ? example : e.Example,
            });
    }

    /// <summary>How many times <paramref name="code"/> was counted.</summary>
    public int CountOf(string code) => _entries.TryGetValue(code, out var e) ? e.Count : 0;

    /// <summary>One diagnostic per code, in code order.</summary>
    public ImmutableArray<Diagnostic> ToDiagnostics()
    {
        var bag = new DiagnosticBag();
        foreach (var (code, e) in _entries.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            bag.Add(
                e.Severity,
                code,
                $"{e.Count.ToString("N0", CultureInfo.InvariantCulture)} {e.What}; e.g. {e.Example}",
                suggestion: e.Suggestion);
        }

        return [.. bag];
    }

    private sealed record Entry(Severity Severity, string What, string? Suggestion, int Count, string Example);
}
