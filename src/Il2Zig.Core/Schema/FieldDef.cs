namespace Il2Zig.Core.Schema;

/// <summary>
/// One field of a <see cref="StructDef"/>, in the order it appears on disk (doc 04 §2.1: "Field
/// order is layout order"). Byte offset is <b>not</b> stored here — it is a pure function of the
/// preceding fields' widths, computed once by <see cref="Metadata.StructReader.Bind"/> (doc 04 §3
/// step 5), not duplicated in the declarative schema model.
/// </summary>
/// <param name="Name">The field's name, exactly as written in the TOML (e.g. <c>"nameIndex"</c>).</param>
/// <param name="Kind">The on-disk primitive representation.</param>
/// <param name="Semantic">
/// What the field means, if anything — drives the doc 04 §6 bounds checks. <see cref="SemanticKind.None"/>
/// for plain primitives such as <c>flags</c>/<c>bitfield</c>.
/// </param>
public sealed record FieldDef(string Name, FieldKind Kind, SemanticKind Semantic);
