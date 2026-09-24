using System.Collections.Immutable;

namespace Il2Zig.Core.Schema;

/// <summary>
/// One <c>[struct.*]</c> block: a structure's fields, in layout order, with explicit types
/// (doc 04 §2.1). Purely declarative — no offsets, no total size. Those are computed once by
/// <see cref="Metadata.StructReader.Bind"/>, the "Bind" step of doc 04 §3.
/// </summary>
/// <param name="Name">The struct's name, e.g. <c>"Il2CppTypeDefinition"</c> — matches the TOML
/// key <c>[struct.Il2CppTypeDefinition]</c>.</param>
/// <param name="Fields">Fields in on-disk order.</param>
/// <param name="Layout">How fields are packed into bytes (doc 04 §2.1). Defaults to
/// <see cref="StructLayout.Packed"/> — the metadata-side structs never set this key at all;
/// only the binary-side structs (doc 04 §4) declare <c>layout = "native"</c>.</param>
/// <param name="Table">The <c>[header].fields</c> section holding this struct's records — the
/// struct's <c>table = "..."</c> key (doc 04 §2.1), e.g. <c>"typeDefinitions"</c> for
/// <c>Il2CppTypeDefinition</c>. The pairing is schema data, not a naming rule the reader derives:
/// <c>Il2CppMethodDefinition</c> lives in <c>methods</c>, not <c>methodDefinitions</c>, and section
/// names change across Unity versions (v31's <c>string</c> is v39's <c>strings</c>), so hardcoding it
/// would make a renamed section a code change (non-negotiable #3). <see langword="null"/> for a
/// struct that isn't read from a header section — every binary-side (<c>layout = "native"</c>)
/// struct, which the loader forbids from declaring one.</param>
public sealed record StructDef(
    string Name, ImmutableArray<FieldDef> Fields, StructLayout Layout = StructLayout.Packed, string? Table = null);
