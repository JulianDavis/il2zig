namespace Il2Zig.Core.Binary.Discovery;

/// <summary>
/// One candidate pair located by a discovery strategy (doc 05 §5), before validation (§5.4) has
/// had a chance to accept or reject it.
/// </summary>
/// <param name="CodeRegistrationVa">VA of the candidate <c>Il2CppCodeRegistration</c>.</param>
/// <param name="MetadataRegistrationVa">VA of the candidate <c>Il2CppMetadataRegistration</c>.</param>
/// <param name="Confidence">How the strategy that found this pair rates its own confidence, before
/// validation runs (doc 05 §5: "Record which strategy won").</param>
/// <param name="StrategyName">Human-readable strategy name for diagnostics/<c>inspect</c> —
/// <c>"exports"</c> or <c>"data-scan"</c> (doc 10 §4's REGISTRATION section).</param>
public sealed record RegistrationCandidates(
    ulong CodeRegistrationVa,
    ulong MetadataRegistrationVa,
    Confidence Confidence,
    string StrategyName);
