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
public sealed record StructDef(string Name, ImmutableArray<FieldDef> Fields);
