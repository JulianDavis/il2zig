namespace Il2Zig.Core.Emit.Project;

/// <summary>
/// Computes the <c>.zhook = .{ .path = "..." }</c> dependency in <c>build.zig.zon</c> (doc 08 §3).
///
/// Zig rejects an absolute <c>.path</c> dependency outright ("expected path relative to build
/// root; found absolute path" — confirmed by S-6 and the appendix cheat sheet §11a), so the path
/// must always be relative to the *output* directory, not to wherever il2zig itself runs from.
/// When the output directory and zhook are on different drives, no relative path exists at all —
/// doc 08 §3's documented fallback is to vendor zhook's source into <c>lib/zhook/</c> instead and
/// depend on that.
/// </summary>
public static class ZhookPathResolver
{
    public readonly record struct Resolution(bool Vendored, string? RelativePath);

    /// <summary>
    /// Returns the relative <c>.path</c> to use, or <see cref="Resolution.Vendored"/> = true if
    /// <paramref name="outputDirectory"/> and <paramref name="zhookDirectory"/> have no common
    /// relative path (different drives on Windows) and zhook must be vendored instead.
    /// </summary>
    public static Resolution Resolve(string outputDirectory, string zhookDirectory)
    {
        var outFull = Path.GetFullPath(outputDirectory);
        var zhookFull = Path.GetFullPath(zhookDirectory);

        var outRoot = Path.GetPathRoot(outFull);
        var zhookRoot = Path.GetPathRoot(zhookFull);

        if (!string.Equals(outRoot, zhookRoot, StringComparison.OrdinalIgnoreCase))
        {
            // Different drives (or different UNC roots) — no relative path can express this.
            return new Resolution(Vendored: true, RelativePath: null);
        }

        var relative = Path.GetRelativePath(outFull, zhookFull);
        // Zig's path parser wants forward slashes regardless of host OS (doc 08 §3's own example,
        // "../zhook", and every path in the template tree, uses '/').
        var zigPath = relative.Replace('\\', '/');
        return new Resolution(Vendored: false, RelativePath: zigPath);
    }

    /// <summary>
    /// Copies zhook's own source tree into <c>&lt;outputDirectory&gt;/lib/zhook/</c> for the
    /// cross-drive fallback. Copies everything <c>zhook</c>'s own <c>build.zig.zon</c> lists under
    /// <c>.paths</c> would need — pragmatically, the whole directory minus VCS/build junk, since a
    /// stale vendored copy silently diverging from the real zhook is worse than a slightly larger
    /// copy.
    /// </summary>
    public static void Vendor(string zhookDirectory, string outputDirectory)
    {
        var dest = Path.Combine(outputDirectory, "lib", "zhook");
        CopyDirectory(zhookDirectory, dest);
    }

    private static readonly string[] ExcludedDirNames = [".git", ".zig-cache", "zig-out"];

    private static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);
        }

        foreach (var dir in Directory.EnumerateDirectories(sourceDir))
        {
            var name = Path.GetFileName(dir);
            if (ExcludedDirNames.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            CopyDirectory(dir, Path.Combine(destDir, name));
        }
    }
}
