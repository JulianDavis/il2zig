namespace Il2Zig.Cli;

/// <summary>
/// Codes the CLI raises itself. Doc 10 §6 reserves no range for the CLI. <c>IL2000</c> sits just
/// below the metadata range (<c>IL2001</c>–<c>IL2099</c>) and was already in use (M0) for "not
/// implemented"; it is kept here so it appears in exactly one place in the source. Usage errors
/// the argument parser finds use its own codes in the symbol-model block's config sub-range
/// (<c>IL2243</c>/<c>IL2244</c>, <c>IL2261</c>–<c>IL2263</c>).
/// </summary>
public static class CliDiagnosticCodes
{
    /// <summary>Error. A command, or a flag a command accepts per doc 10, that this build cannot
    /// honour yet (e.g. <c>generate</c>, or <c>symbols --force-version</c>). Refused, never silently
    /// ignored: a run that dropped <c>--force-version</c> would write output the user did not ask
    /// for. Also used for an unknown command.</summary>
    public const string NotImplemented = "IL2000";
}
