using System.Diagnostics;

namespace Il2Zig.Tests.Integration;

/// <summary>
/// Compiles the tiny host/testdll/injector fixtures under <c>Fixtures/Injector/</c> straight with
/// `zig build-exe` / `zig build-lib` — no `build.zig` needed for these, they're single-file,
/// dependency-free (the injector genuinely has none per doc 08 §8; the host/testdll fixtures are
/// test-only and were written to have none either).
/// </summary>
internal static class InjectorFixtures
{
    private static string FixturesDir => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Injector");

    /// <summary>The real injector template, compiled from <c>src/Il2Zig.Templates/lib/inject/main.zig</c>.</summary>
    private static string TemplatesInjectorSource
    {
        get
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "src", "Il2Zig.Templates", "lib", "inject", "main.zig");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            throw new InvalidOperationException("could not find src/Il2Zig.Templates/lib/inject/main.zig above " + AppContext.BaseDirectory);
        }
    }

    public static string BuildInjector(string zig, string outDir)
    {
        var exePath = Path.Combine(outDir, "inject.exe");
        Run(zig, ["build-exe", TemplatesInjectorSource, "-target", "x86_64-windows-gnu",
            "-femit-bin=" + exePath, "--cache-dir", Path.Combine(outDir, ".zig-cache")], outDir);
        return exePath;
    }

    public static string BuildHost(string zig, string outDir)
    {
        var exePath = Path.Combine(outDir, "il2zigtesthost.exe");
        Run(zig, ["build-exe", Path.Combine(FixturesDir, "host.zig"), "-target", "x86_64-windows-gnu",
            "-femit-bin=" + exePath, "--cache-dir", Path.Combine(outDir, ".zig-cache")], outDir);
        return exePath;
    }

    public static string BuildTestDll(string zig, string outDir)
    {
        var dllPath = Path.Combine(outDir, "testmarker.dll");
        Run(zig, ["build-lib", Path.Combine(FixturesDir, "testdll.zig"), "-dynamic", "-target", "x86_64-windows-gnu",
            "-femit-bin=" + dllPath, "--cache-dir", Path.Combine(outDir, ".zig-cache")], outDir);
        return dllPath;
    }

    private static void Run(string zig, string[] args, string workDir)
    {
        var result = IntegrationTestEnvironment.Run(zig, args, workDir);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"'{zig} {string.Join(' ', args)}' exited {result.ExitCode}:\n{result.Combined}");
        }
    }
}
