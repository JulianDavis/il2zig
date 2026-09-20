namespace Il2Zig.Core.Diagnostics;

/// <summary>
/// How bad a <see cref="Diagnostic"/> is. See doc 03 §4.1 — the severity determines the process
/// exit code, so these values are part of the tool's contract with scripts.
/// </summary>
public enum Severity
{
    /// <summary>Notable but fine. Printed with <c>-v</c>. Exit code unaffected.</summary>
    Info,

    /// <summary>We handled it, but you should know. Printed; exit code still 0.</summary>
    Warning,

    /// <summary>
    /// A symbol or group of symbols could not be produced; the rest is fine. The affected symbols
    /// are omitted or emitted as opaque. Exit code 3.
    /// </summary>
    Degraded,

    /// <summary>The output would be wrong. No files are written. Exit code 4+.</summary>
    Error,
}

/// <summary>
/// A single reported problem. Failures in a reverse-engineering tool are normal, not exceptional,
/// so every stage accumulates these rather than throwing (doc 03 §4.1).
/// </summary>
/// <param name="Severity">How bad it is.</param>
/// <param name="Code">
/// A stable code such as <c>IL2012</c>, so it can be searched for and matched on by scripts.
/// Never renumber a code that has shipped.
/// </param>
/// <param name="Message">What went wrong, with the concrete numbers that make it diagnosable.</param>
/// <param name="Context">Where it went wrong — a file, a table name, a symbol, an address.</param>
/// <param name="Suggestion">What the user can do about it. Present on every Error worth acting on.</param>
public sealed record Diagnostic(
    Severity Severity,
    string Code,
    string Message,
    string? Context = null,
    string? Suggestion = null)
{
    public override string ToString()
    {
        var head = $"{Code} {Message}";
        if (Context is not null)
        {
            head += $" [{Context}]";
        }

        return Suggestion is null ? head : $"{head}\n  suggestion: {Suggestion}";
    }
}
