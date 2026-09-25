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
}
