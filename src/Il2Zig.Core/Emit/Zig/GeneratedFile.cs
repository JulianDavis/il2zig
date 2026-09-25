namespace Il2Zig.Core.Emit.Zig;

/// <summary>One file of the <c>gen/</c> tree, in memory.</summary>
/// <param name="RelativePath">Relative to <c>gen/</c>, forward slashes (<c>"types/t0000.zig"</c>).</param>
/// <param name="Content">The file's full text: LF line endings, ending in exactly one newline,
/// written as UTF-8 without a BOM (doc 07 §9).</param>
public sealed record GeneratedFile(string RelativePath, string Content);
