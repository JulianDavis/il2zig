using System.Text.RegularExpressions;
using Il2Zig.Core.Diagnostics;

namespace Il2Zig.Core.Emit.Project;

/// <summary>
/// Renders <c>Il2Zig.Templates/</c> and the runtime library (doc 09) into an output directory —
/// the static half of what <c>il2zig generate</c> eventually does (doc 08). Writes everything
/// except <c>gen/**</c>, which is the caller's problem (the M5 symbol emitter does not exist yet;
/// see doc 03 §2's <c>Emit/Zig/</c>). No CLI verb wraps this yet — that's C-4.
///
/// Placeholder strategy: the checked-in templates are themselves valid, compiling Zig/JSON — they
/// use doc 08's own example values (<c>MyMod</c>, <c>SomeGame.exe</c>, <c>../zhook</c>, and the
/// deliberately-wrong fingerprint <c>0x9e3f1a2b4c5d6e7f</c> doc 08 §3 itself uses as its
/// "an invented fingerprint is a hard error" example) rather than an invented token syntax. This
/// writer replaces those exact literals with real values and then asserts none of them survived
/// the substitution — see <see cref="AssertNoLeftoverPlaceholders"/>.
/// </summary>
public static class ProjectScaffoldWriter
{
    /// <summary>The exact literal doc 08's own template uses for the project/DLL name.</summary>
    public const string ProjectNamePlaceholder = "MyMod";

    /// <summary>The exact literal doc 08 §3 itself flags as an invented, must-not-ship fingerprint.</summary>
    public const string FingerprintPlaceholder = "0x9e3f1a2b4c5d6e7f";

    /// <summary>The exact literal doc 08 §3's own example uses for the zhook dependency path.</summary>
    public const string ZhookPathPlaceholder = "../zhook";

    /// <summary>The exact literal doc 08 §2/§8's own example uses for the target process.</summary>
    public const string ProcessNamePlaceholder = "SomeGame.exe";

    private static readonly Regex ValidZigIdentifier = new(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);

    public static Result<ScaffoldResult> Write(ScaffoldOptions options, EmbeddedTemplateSet? templates = null)
    {
        var diagnostics = new DiagnosticBag();

        if (!ValidZigIdentifier.IsMatch(options.ProjectName))
        {
            diagnostics.Add(Severity.Error, "IL4001",
                $"'{options.ProjectName}' is not a valid Zig identifier — it becomes `.name = .{{name}}` " +
                "in build.zig.zon (doc 08 §3), which only accepts identifier syntax.",
                context: options.ProjectName,
                suggestion: "use letters, digits and underscores, not starting with a digit");
            return Result.Failure<ScaffoldResult>(diagnostics);
        }

        if (options.PackageId is { } suppliedId && !ZigFingerprint.IsValidId(suppliedId))
        {
            diagnostics.Add(Severity.Error, "IL4003",
                $"PackageId 0x{suppliedId:x8} is invalid — a Zig fingerprint id must not be " +
                "0 or 0xFFFFFFFF (both reserved).",
                context: options.ProjectName,
                suggestion: "omit PackageId to generate a fresh random one, or pass a previously-recorded value");
            return Result.Failure<ScaffoldResult>(diagnostics);
        }

        var fingerprint = ZigFingerprint.Compute(options.ProjectName, options.PackageId);
        // Recover the id actually used (either the caller's, or the one Compute freshly generated
        // when PackageId was null) from the low 32 bits, so ScaffoldResult can report it back for
        // persistence (doc 08 §3) without generating it a second time.
        var packageId = (uint)(fingerprint & 0xFFFFFFFF);

        templates ??= new EmbeddedTemplateSet();
        Directory.CreateDirectory(options.OutputDirectory);

        var zhook = ZhookPathResolver.Resolve(options.ProjectDirectory ?? options.OutputDirectory, options.ZhookDirectory);
        if (zhook.Vendored)
        {
            ZhookPathResolver.Vendor(options.ZhookDirectory, options.OutputDirectory);
            diagnostics.Add(Severity.Info, "IL4002",
                "output directory and zhook are on different drives; no relative path exists, " +
                "so zhook's source was vendored into lib/zhook/ instead (doc 08 §3).",
                context: options.OutputDirectory);
        }

        var written = new List<string>();

        foreach (var relativePath in TemplateManifest.Templates)
        {
            var raw = templates.ReadTemplate(relativePath);
            var rendered = Render(raw, options, zhook, fingerprint);
            AssertNoLeftoverPlaceholders(rendered, relativePath, options, zhook, fingerprint);
            WriteFile(options.OutputDirectory, relativePath, rendered, written);
        }

        foreach (var fileName in TemplateManifest.RuntimeLibraryFiles)
        {
            var content = templates.ReadRuntimeLibraryFile(fileName);
            WriteFile(options.OutputDirectory, $"lib/il2cpp/{fileName}", content, written);
        }

        var result = new ScaffoldResult(
            FilesWritten: written,
            Fingerprint: fingerprint,
            PackageId: packageId,
            ZhookVendored: zhook.Vendored,
            ZhookRelativePath: zhook.RelativePath);
        return Result.Success(result, diagnostics);
    }

    private static string Render(string raw, ScaffoldOptions options, ZhookPathResolver.Resolution zhook, ulong fingerprint)
    {
        var text = raw;
        text = ReplaceWholeWord(text, ProjectNamePlaceholder, options.ProjectName);
        text = text.Replace(ProcessNamePlaceholder, options.ProcessName, StringComparison.Ordinal);
        // Vendored (cross-drive) fallback: zhook's source lives at <out>/lib/zhook, so the
        // dependency path is always "lib/zhook" regardless of where the real zhook checkout is.
        var zhookPath = zhook.Vendored ? "lib/zhook" : zhook.RelativePath!;
        text = text.Replace(ZhookPathPlaceholder, zhookPath, StringComparison.Ordinal);
        text = text.Replace(FingerprintPlaceholder, $"0x{fingerprint:x16}", StringComparison.Ordinal);

        return text;
    }

    /// <summary>
    /// Plain <see cref="string.Replace(string,string)"/> would also rewrite a project named e.g.
    /// <c>MyModThing</c> partway through its own name, or match "MyMod" inside an unrelated longer
    /// identifier in a future template edit. Word-boundary regex keeps the substitution exact.
    /// </summary>
    private static string ReplaceWholeWord(string text, string word, string replacement)
        => Regex.Replace(text, $@"\b{Regex.Escape(word)}\b", replacement.Replace("$", "$$"));

    /// <summary>
    /// Acceptance criterion (task brief): "placeholders all replaced, no leftover markers". A
    /// placeholder literal is allowed to remain only when the real value happens to equal it
    /// (e.g. a project genuinely named <c>MyMod</c>, or <c>--zhook</c> pointed at a directory whose
    /// relative path really is <c>../zhook</c>) — those are correct output, not leftover markers.
    /// </summary>
    private static void AssertNoLeftoverPlaceholders(
        string rendered, string relativePath, ScaffoldOptions options, ZhookPathResolver.Resolution zhook, ulong fingerprint)
    {
        void Check(string placeholder, string realValue)
        {
            if (realValue == placeholder)
            {
                return;
            }

            if (Regex.IsMatch(rendered, $@"\b{Regex.Escape(placeholder)}\b"))
            {
                throw new InvalidOperationException(
                    $"template '{relativePath}' still contains the placeholder '{placeholder}' after rendering " +
                    "— a Render() case is missing or a new occurrence was added without updating it");
            }
        }

        Check(ProjectNamePlaceholder, options.ProjectName);
        Check(ProcessNamePlaceholder, options.ProcessName);
        Check(ZhookPathPlaceholder, zhook.Vendored ? "lib/zhook" : zhook.RelativePath!);
        Check(FingerprintPlaceholder, $"0x{fingerprint:x16}");
    }

    private static void WriteFile(string outputDirectory, string relativePath, string content, List<string> written)
    {
        var fullPath = Path.Combine(outputDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        // Generated output is always LF, whatever line endings the embedded sources were checked
        // out with (core.autocrlf turns them CRLF on Windows): `zig fmt --check` treats CRLF as
        // unformatted, and non-negotiable 1 means the output must pass the gate out of the box.
        File.WriteAllText(fullPath, content.ReplaceLineEndings("\n"));
        written.Add(relativePath);
    }
}
