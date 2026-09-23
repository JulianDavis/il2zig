namespace Il2Zig.Core.Binary.Discovery;

/// <summary>
/// Strategy A (doc 05 §5.1): check the export table for <c>g_CodeRegistration</c>/
/// <c>g_MetadataRegistration</c>. Rare on retail Windows builds, free to try, an instant win when
/// present — tried first because it costs nothing (a dictionary lookup) relative to Strategy B's
/// full data-section scan.
/// </summary>
public static class ExportsStrategy
{
    private const string CodeRegistrationExportName = "g_CodeRegistration";
    private const string MetadataRegistrationExportName = "g_MetadataRegistration";

    public static RegistrationCandidates? TryFind(PeImage image)
    {
        if (image.Exports.TryGetValue(CodeRegistrationExportName, out var codeRegVa)
            && image.Exports.TryGetValue(MetadataRegistrationExportName, out var metaRegVa))
        {
            return new RegistrationCandidates(codeRegVa, metaRegVa, Confidence.Certain, "exports");
        }

        return null;
    }
}
