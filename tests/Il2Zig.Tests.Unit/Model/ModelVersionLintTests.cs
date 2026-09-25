using System.Text.RegularExpressions;

namespace Il2Zig.Tests.Unit.Model;

/// <summary>
/// Doc 03 §1: above stage 3 the metadata version is gone. The word <c>version</c> may not appear in
/// <c>Model/</c> or <c>Emit/</c> code outside comments and the provenance record, so an
/// <c>if (version &gt;= 27)</c> can never creep into the IR or the emitter.
/// </summary>
public sealed partial class ModelVersionLintTests
{
    [Fact]
    public void Model_And_Emit_Code_Never_Mention_Version_Outside_Comments_And_Provenance()
    {
        var core = Path.Combine(TestPaths.RepoRoot, "src", "Il2Zig.Core");
        var offenders = new List<string>();

        foreach (var dir in new[] { "Model", "Emit" })
        {
            var root = Path.Combine(core, dir);
            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                var lines = File.ReadAllLines(file);
                for (var i = 0; i < lines.Length; i++)
                {
                    var code = StripComment(lines[i]);
                    if (!VersionWord().IsMatch(code))
                    {
                        continue;
                    }

                    // The provenance record is the one sanctioned carrier, and the tool's own
                    // version (not the metadata's) is legitimately named ToolVersion.
                    // SymbolsFormatVersion (added M3, Emit/Json/) is symbols.json's own on-disk
                    // format version — a serialisation-format concern, not a metadata version, and
                    // narrowly named so it can't be confused with one; extended here rather than
                    // widening the regex.
                    if (code.Contains("MetadataVersion", StringComparison.Ordinal)
                        || code.Contains("ToolVersion", StringComparison.Ordinal)
                        || code.Contains("SymbolsFormatVersion", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    offenders.Add($"{Path.GetRelativePath(TestPaths.RepoRoot, file)}:{i + 1}: {lines[i].Trim()}");
                }
            }
        }

        Assert.True(offenders.Count == 0, "version mentioned in Model/ or Emit/ code:\n" + string.Join('\n', offenders));
    }

    private static string StripComment(string line)
    {
        var at = line.IndexOf("//", StringComparison.Ordinal);
        return at < 0 ? line : line[..at];
    }

    [GeneratedRegex("version", RegexOptions.IgnoreCase)]
    private static partial Regex VersionWord();
}
