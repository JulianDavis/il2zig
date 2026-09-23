namespace Il2Zig.Core.Binary;

/// <summary>
/// Every diagnostic code the binary/discovery half of the pipeline (doc 05) can produce. Doc 10
/// §6 reserves <c>IL2100</c>-<c>IL2199</c> for this area; every constant below appears at exactly
/// one <c>DiagnosticBag.Add</c> call site, mirroring the pattern
/// <see cref="Il2Zig.Core.Metadata.DiagnosticCodes"/> established for the metadata reader.
/// </summary>
/// <remarks>
/// <c>IL2100</c>-<c>IL2104</c> were already allocated by M0/M2's ingest and PE-reader work
/// (<see cref="PeImage"/>, <see cref="Il2Zig.Core.Ingest.InputDiscovery"/>) before this class
/// existed; they are listed here too, as plain string literals at their original call sites
/// (unchanged, to avoid touching already-reviewed, already-tested code), so this class stays the
/// single place that documents the whole <c>IL21xx</c> range end to end.
/// </remarks>
public static class DiagnosticCodes
{
    /// <summary>Doc 05 §3: the file is not a well-formed PE32+ x64 image. Raised from exactly one
    /// place, <see cref="PeImage"/>'s private <c>Fail</c> helper.</summary>
    public const string NotPe32PlusX64 = "IL2100";

    /// <summary>Doc 05 §2: no <c>GameAssembly.dll</c> found under a <c>--game</c> directory.</summary>
    public const string BinaryNotFoundInGameDir = "IL2101";

    /// <summary>Doc 05 §2: no <c>global-metadata.dat</c> found under any <c>*_Data</c> directory.</summary>
    public const string MetadataNotFoundInGameDir = "IL2102";

    /// <summary>Doc 05 §2: several <c>*_Data</c> directories carry metadata and no single sibling
    /// <c>.exe</c> disambiguates them.</summary>
    public const string AmbiguousGameDirectory = "IL2103";

    /// <summary>Doc 05 §2: an explicit <c>--binary</c>/<c>--metadata</c> path does not exist.</summary>
    public const string InputFileNotFound = "IL2104";

    /// <summary>
    /// Doc 05 §5.4: registration discovery exhausted every strategy (exports, data-scan) without
    /// a candidate pair that passed validation. The CLI's <c>generate</c>/<c>inspect</c> maps this
    /// to exit code 5 (doc 10 §5, "registration discovery failure").
    /// </summary>
    public const string RegistrationDiscoveryFailed = "IL2140";

    /// <summary>
    /// Doc 05 §5.4 check 4: fewer than 95% of a 64-method spot-check resolved into an executable
    /// section. Reported alongside <see cref="RegistrationDiscoveryFailed"/> when a candidate is
    /// rejected for this reason specifically, so the pass rate — "the most useful number when
    /// something goes wrong" — is never silently dropped.
    /// </summary>
    public const string ExecutableSectionRateTooLow = "IL2141";

    /// <summary>
    /// Doc 05 §6: the two field-offset-mode heuristics (pointer-shaped vs. value-shaped first
    /// entry) disagree. Requires <c>--field-offset-mode pointers|values</c> to proceed — "this is a
    /// top-3 source of catastrophic silent corruption," never resolved silently.
    /// </summary>
    public const string FieldOffsetModeAmbiguous = "IL2150";

    /// <summary>
    /// ADR-0008's stage-3 confirmation: once the registration structs are located,
    /// <c>GetIndexSize(Il2CppMetadataRegistration.typesCount)</c> — the binary-side count the
    /// metadata reader alone never sees — must equal the <c>TypeIndex</c> width the metadata
    /// reader's <c>infer_from</c> already resolved from the metadata side alone. A mismatch is a
    /// hard error: it means the metadata was read with the wrong <c>TypeIndex</c> width and every
    /// <c>TypeIndex</c>-typed field decoded from it is suspect. It is a check, not a re-read
    /// (ADR-0008; this is deliberately not doc 04 §5's minor-version-inference backward edge).
    /// </summary>
    public const string TypeIndexWidthMismatch = "IL2151";

    /// <summary>
    /// Doc 05 §7.2: a single-line summary of how many methods have no resolvable code address.
    /// <c>Info</c>, not a per-method warning — "null pointers are normal" (abstract, interface,
    /// icall, stripped).
    /// </summary>
    public const string MethodsWithNoCodeSummary = "IL2160";
}
