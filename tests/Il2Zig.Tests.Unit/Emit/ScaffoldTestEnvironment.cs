namespace Il2Zig.Tests.Unit.Emit;

/// <summary>
/// Locates the pinned Zig compiler and the zhook checkout this machine has (task brief: "Zig is
/// pinned to 0.16.0 at C:\zig-x86_64-windows-0.16.0\zig.exe ... zhook lives at
/// C:\Users\Julian\git\zhook"), mirroring <c>scripts/zig.ps1</c>'s own candidate list so a test
/// run and a `test.ps1` run agree on what "pinned" means. Absent on another machine, tests using
/// these guard with <c>Skip.IfNot</c> — a real skip, never a silent early return.
/// </summary>
internal static class ScaffoldTestEnvironment
{
    private static readonly string[] ZigCandidates =
    [
        Environment.GetEnvironmentVariable("IL2ZIG_ZIG") ?? "",
        @"C:\zig-x86_64-windows-0.16.0\zig.exe",
    ];

    public static string? PinnedZigPath => ZigCandidates.FirstOrDefault(p => p.Length > 0 && File.Exists(p));

    public static string? ZhookDirectory
    {
        get
        {
            var candidate = Environment.GetEnvironmentVariable("IL2ZIG_ZHOOK") ?? @"C:\Users\Julian\git\zhook";
            return File.Exists(Path.Combine(candidate, "build.zig.zon")) ? candidate : null;
        }
    }
}
