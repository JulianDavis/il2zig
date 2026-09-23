namespace Il2Zig.Core.Emit.Project;

/// <summary>
/// The fixed list of files this track ships, and where each one lands relative to the output
/// directory's root (doc 08 §1's tree). Kept as an explicit list rather than "whatever the SDK
/// happened to embed" so a missing/renamed template file is a clear exception at scaffold time,
/// not a silently incomplete project.
///
/// <c>Il2Zig.Templates/</c> mirrors the generated project's own tree 1:1 (its <c>src/main.zig</c>
/// lands at <c>&lt;out&gt;/src/main.zig</c>, etc.), so the embedded-resource logical name's suffix
/// after <c>Il2Zig.Templates/</c> already equals the desired output path — no separate mapping
/// needed. <see cref="EmbeddedTemplateSet"/> matches each entry by that suffix (forward-slash
/// normalised) against <c>Assembly.GetManifestResourceNames()</c> rather than parsing the SDK's
/// exact directory-to-dot mangling, which isn't a contract worth depending on byte-for-byte.
/// </summary>
public static class TemplateManifest
{
    public static readonly IReadOnlyList<string> Templates =
    [
        "build.zig",
        "build.zig.zon",
        ".gitignore",
        ".gitattributes",
        "src/main.zig",
        "src/mod.zig",
        ".vscode/settings.json",
        ".vscode/tasks.json",
        ".vscode/launch.json",
        "lib/inject/main.zig",
    ];

    /// <summary>The runtime support library (doc 09), shipped verbatim — no placeholders inside it.</summary>
    public static readonly IReadOnlyList<string> RuntimeLibraryFiles =
    [
        "api.zig", "class.zig", "hook.zig", "il2cpp.zig",
        "log.zig", "string.zig", "sync.zig", "thread.zig", "types.zig",
    ];
}
