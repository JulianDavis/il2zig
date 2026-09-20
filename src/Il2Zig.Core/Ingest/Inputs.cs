namespace Il2Zig.Core.Ingest;

/// <summary>
/// The two files stage 1 (ingest) found, plus what doc [05 §2](../../../docs/05-binary-analysis.md#2-ingest)
/// calls "report exactly what it found" — size and sha256 for each, computed by streaming the file
/// rather than loading it whole (doc 03 §6). This is deliberately just paths and facts, not a
/// parsed <see cref="Il2Zig.Core.Binary.PeImage"/> or <c>MetadataFile</c> — those are stage 2
/// (Parse)'s output (doc 03 §1's pipeline table), and nothing downstream may reach back upstream.
/// <see cref="InputDiscovery"/> does briefly open the binary through <see cref="Il2Zig.Core.Binary.PeImage"/>
/// to confirm it's PE32+ x64 (and to get <c>IL2100</c> for free rather than re-implementing the
/// same signature checks — see its remarks), but disposes it immediately; nothing here keeps it
/// alive past that check.
/// </summary>
public sealed record Inputs(
    string BinaryPath,
    long BinarySizeBytes,
    string BinarySha256,
    string MetadataPath,
    long MetadataSizeBytes,
    string MetadataSha256);
