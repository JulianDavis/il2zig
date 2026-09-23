namespace Il2Zig.Core.Binary.Discovery;

/// <summary>
/// How registration discovery (doc 05 §5) found <see cref="RegistrationCandidates"/>, and how sure
/// it is. Recorded on <c>ResolvedImage.DiscoveryConfidence</c> (doc 03 §3.3) and printed by
/// <c>il2zig inspect</c> (doc 10 §4).
/// </summary>
public enum Confidence
{
    /// <summary>Strategy A — exported <c>g_CodeRegistration</c>/<c>g_MetadataRegistration</c>
    /// symbols (doc 05 §5.1). Rare on retail builds, but unambiguous when present.</summary>
    Certain,

    /// <summary>Strategy B — the data-section scan (doc 05 §5.2), validated by doc 05 §5.4's five
    /// checks. The workhorse; what finds registrations on a stripped retail build.</summary>
    High,

    /// <summary>Strategy C — addresses supplied via <c>--code-registration</c>/
    /// <c>--metadata-registration</c> (doc 05 §5.3). Out of scope for M2 (B-8); listed here only so
    /// the enum's shape matches doc 03 §3.3 and a later milestone doesn't have to touch every
    /// switch over this type.</summary>
    UserAsserted,
}
