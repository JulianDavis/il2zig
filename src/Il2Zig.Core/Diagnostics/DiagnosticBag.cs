using System.Collections;

namespace Il2Zig.Core.Diagnostics;

/// <summary>
/// The accumulator every pipeline stage writes into. Not thread-safe by default; stages that
/// parallelise (doc 03 §6) collect into per-worker bags and merge with <see cref="AddRange"/>.
/// </summary>
public sealed class DiagnosticBag : IReadOnlyCollection<Diagnostic>
{
    private readonly List<Diagnostic> _items = [];

    public int Count => _items.Count;

    /// <summary>True if anything at <see cref="Severity.Error"/> was reported — no files may be written.</summary>
    public bool HasErrors { get; private set; }

    /// <summary>True if anything at <see cref="Severity.Degraded"/> was reported — output is incomplete.</summary>
    public bool HasDegraded { get; private set; }

    public void Add(Diagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        _items.Add(diagnostic);
        HasErrors |= diagnostic.Severity == Severity.Error;
        HasDegraded |= diagnostic.Severity == Severity.Degraded;
    }

    public void Add(Severity severity, string code, string message, string? context = null, string? suggestion = null)
        => Add(new Diagnostic(severity, code, message, context, suggestion));

    public void AddRange(IEnumerable<Diagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        foreach (var d in diagnostics)
        {
            Add(d);
        }
    }

    /// <summary>
    /// The process exit code implied by what's in the bag: 0 clean, 3 degraded, 4 error.
    /// Kept here so the CLI never has to re-derive it (doc 10 §6).
    /// </summary>
    public int ExitCode => HasErrors ? 4 : HasDegraded ? 3 : 0;

    public IEnumerator<Diagnostic> GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
