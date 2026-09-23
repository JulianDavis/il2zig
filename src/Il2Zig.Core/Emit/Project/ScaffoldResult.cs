namespace Il2Zig.Core.Emit.Project;

/// <summary>Record of what <see cref="ProjectScaffoldWriter"/> actually did, for logging/tests.</summary>
/// <param name="FilesWritten">Every path written, relative to <see cref="ScaffoldOptions.OutputDirectory"/>.</param>
/// <param name="Fingerprint">The <c>build.zig.zon</c> fingerprint that was written, as computed by Zig itself.</param>
/// <param name="ZhookVendored">
/// True if the zhook dependency was copied into <c>lib/zhook/</c> instead of referenced by a
/// relative <c>.path</c> — the doc 08 §3 fallback for when the output directory and zhook are on
/// different drives, where no relative path exists.
/// </param>
/// <param name="ZhookRelativePath">
/// The <c>.path</c> value written into <c>build.zig.zon</c> (relative to the output directory),
/// or <c>null</c> when <see cref="ZhookVendored"/> is true.
/// </param>
public sealed record ScaffoldResult(
    IReadOnlyList<string> FilesWritten,
    ulong Fingerprint,
    bool ZhookVendored,
    string? ZhookRelativePath);
