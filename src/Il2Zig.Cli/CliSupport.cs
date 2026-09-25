using System.Globalization;
using Il2Zig.Core.Diagnostics;

namespace Il2Zig.Cli;

/// <summary>Helpers shared by the CLI's commands.</summary>
internal static class CliSupport
{
    /// <summary>The repo's <c>schemas/</c> directory, found by walking up from the executable (the
    /// same search <c>inspect</c> has used since M1).</summary>
    public static string? FindSchemasDirectory()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "schemas");
            if (File.Exists(Path.Combine(candidate, "v39.toml")))
            {
                return candidate;
            }
        }

        return null;
    }

    public static string FormatBytes(long bytes)
    {
        var mb = bytes / (1024.0 * 1024.0);
        return $"{mb.ToString("F1", CultureInfo.InvariantCulture)} MB";
    }

    /// <summary>
    /// Doc 10 §6's diagnostic format:
    /// <code>
    /// warning IL2020: 1,204 identifiers are not valid UTF-8
    ///   --> global-metadata.dat: string blob
    ///   These are almost certainly obfuscated names. ...
    /// </code>
    /// The <c>--&gt;</c> line is the <see cref="Diagnostic.Context"/> and is omitted when there is
    /// none; the last line is the <see cref="Diagnostic.Suggestion"/>.
    /// </summary>
    public static void WriteDiagnostic(TextWriter writer, Diagnostic d)
    {
        writer.WriteLine($"{SeverityLabel(d.Severity)} {d.Code}: {d.Message}");
        if (d.Context is not null)
        {
            writer.WriteLine($"  --> {d.Context}");
        }

        if (d.Suggestion is not null)
        {
            writer.WriteLine($"  {d.Suggestion}");
        }
    }

    public static string SeverityLabel(Severity severity) => severity switch
    {
        Severity.Info => "info",
        Severity.Warning => "warning",
        Severity.Degraded => "degraded",
        Severity.Error => "error",
        _ => severity.ToString().ToLowerInvariant(),
    };
}
