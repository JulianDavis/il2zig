namespace Il2Zig.Core.Emit;

/// <summary>
/// Stage 5, emit: doc 10 §6's <c>IL2300</c>–<c>IL2399</c>. Every code here appears at exactly one
/// <c>DiagnosticBag.Add</c> call site and has a test that triggers it.
/// </summary>
public static partial class DiagnosticCodes
{
    /// <summary>Error. An output file could not be written (disk full, access denied, the path is a
    /// directory, the target is locked by another process). Raised by <see cref="AtomicFile.Write"/>,
    /// which guarantees that a previous file at the path is left untouched and that no temporary
    /// file is left behind. The CLI maps it to exit code 6 (doc 10 §5).</summary>
    public const string OutputWriteFailed = "IL2300";

    /// <summary>Info. Doc 08 §1.1 / doc 10 §7.4: <c>build.zig</c> or <c>build.zig.zon</c> already
    /// exists and its content differs from the freshly-rendered template, so a <c>.new</c> sibling
    /// was written instead of overwriting the user's file (<c>src/**</c>-style ownership extended to
    /// these two: "written only if absent").</summary>
    public const string TemplateChangedWroteNewSibling = "IL2301";

    /// <summary>Info. Doc 10 §7.4: a previous <c>gen/symbols.json</c> existed and was preserved as
    /// <c>gen/symbols.prev.json</c> before this run's <c>gen/</c> replaced it wholesale, so
    /// <c>il2zig diff</c> has something to compare against even across two back-to-back runs.</summary>
    public const string PreviousSymbolsJsonKept = "IL2302";
}
