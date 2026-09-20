using System.Collections.Immutable;

namespace Il2Zig.Core.Schema;

/// <summary>
/// The <c>[meta]</c> block of a schema file (doc 04 §2.1, ADR-0002). Provenance, not layout —
/// nothing here participates in reading a file, but <see cref="VerifiedBy"/> is the difference
/// between a schema someone can trust and one that silently produces wrong offsets (doc 04 §8:
/// "Don't commit a schema whose verified_by is empty").
/// </summary>
/// <param name="Version">The metadata major version this schema describes, e.g. <c>"39"</c>.</param>
/// <param name="Unity">Unity editor version(s) known to write this metadata version.</param>
/// <param name="DerivedFrom"><c>unity-header | il2cppdumper | manual | inferred</c>.</param>
/// <param name="SourceNote">Exactly which file + Unity version this was derived from.</param>
/// <param name="VerifiedBy">What actually confirmed this schema — fixture ids, game names. Never
/// stamped speculatively (doc 04 §8).</param>
public sealed record SchemaMeta(
    string Version,
    ImmutableArray<string> Unity,
    string DerivedFrom,
    string SourceNote,
    ImmutableArray<string> VerifiedBy);
