namespace Il2Zig.Core.Schema;

/// <summary>
/// The <c>[blobs]</c> table (doc 04 §2.1): which <c>[header].fields</c> section holds each raw byte
/// blob the reader consumes. A blob is not a struct table (it has no records and no stride), so
/// <c>[struct.*].table</c> cannot name it, but the pairing is the same kind of schema data: section
/// names change across Unity versions (v31's <c>string</c> is v39's <c>strings</c>), and hardcoding
/// one would make a renamed section a code change (non-negotiable #3).
/// </summary>
/// <param name="Strings">The section holding the NUL-terminated UTF-8 identifier string blob that
/// every <c>StringIndex</c> points into (doc 04 §3.1) — the <c>strings = "..."</c> key.
/// <see langword="null"/> when the schema doesn't declare it; the reader reports that as
/// <c>IL2008</c>.</param>
/// <param name="DefaultValueData">M3 slice A1(c): the section holding the raw
/// <c>fieldAndParameterDefaultValueData</c> blob that <c>Il2CppFieldDefaultValue</c>/
/// <c>Il2CppParameterDefaultValue</c>'s <c>dataIndex</c> points into — the
/// <c>defaultValueData = "..."</c> key. This milestone exposes the raw bytes only; decoding them
/// into a typed <c>ConstantValue</c> is item 8, a separate track. <see langword="null"/> when the
/// schema doesn't declare it.</param>
public sealed record BlobSections(string? Strings, string? DefaultValueData = null)
{
    /// <summary>The TOML keys <c>[blobs]</c> may contain — one per blob role the reader knows.</summary>
    public static readonly IReadOnlyList<string> Roles = ["strings", "defaultValueData"];

    /// <summary>A schema with no <c>[blobs]</c> table.</summary>
    public static BlobSections None { get; } = new((string?)null);
}
