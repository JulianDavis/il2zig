namespace Il2Zig.Core.Diagnostics;

/// <summary>
/// The return type of every fallible stage: a value that may be absent, plus the diagnostics
/// produced on the way (doc 03 §4.1). A <see cref="Result{T}"/> with a value and warnings is the
/// normal, expected shape — "degrade, don't die" (doc 03 §4.2).
/// </summary>
public readonly record struct Result<T>(T? Value, DiagnosticBag Diagnostics)
{
    /// <summary>True when a usable value was produced, even if diagnostics were reported.</summary>
    public bool Ok => Value is not null && !Diagnostics.HasErrors;

    /// <summary>The value, or a throw. Only call after checking <see cref="Ok"/>.</summary>
    public T Unwrap() => Ok
        ? Value!
        : throw new InvalidOperationException(
            $"Result has no value; {Diagnostics.Count} diagnostic(s): "
            + string.Join("; ", Diagnostics.Where(d => d.Severity == Severity.Error).Select(d => d.Code)));
}

/// <summary>Factories for <see cref="Result{T}"/>, so <c>T</c> is inferred at the call site.</summary>
public static class Result
{
    public static Result<T> Success<T>(T value, DiagnosticBag? diagnostics = null)
        => new(value, diagnostics ?? new DiagnosticBag());

    public static Result<T> Failure<T>(DiagnosticBag diagnostics) => new(default, diagnostics);
}
