using System.Diagnostics;

namespace Il2Zig.Tests.Integration;

/// <summary>
/// The pinned Zig compiler and the zhook checkout this machine has, plus a small process-running
/// helper. Mirrors <c>tests/Il2Zig.Tests.Unit/Emit/ScaffoldTestEnvironment.cs</c> — duplicated
/// rather than shared, since the two test projects intentionally don't reference each other.
/// </summary>
internal static class IntegrationTestEnvironment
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

    public readonly record struct ProcessOutput(int ExitCode, string Stdout, string Stderr)
    {
        public string Combined => Stdout + "\n" + Stderr;
    }

    /// <summary>
    /// Runs a process and captures its output reliably. Deliberately not
    /// `Process.Start(...).WaitForExit()` with the streams read after the fact — that deadlocks
    /// on a chatty child once its stdout/stderr pipe buffer fills, so both streams are drained
    /// concurrently with the wait (the same hazard `scripts/compile-gate.ps1`'s own comment
    /// documents for Windows PowerShell 5.1's native-command redirection, for the same
    /// underlying reason: a full pipe blocks the child).
    /// </summary>
    public static ProcessOutput Run(string exe, IEnumerable<string> args, string workingDirectory, IDictionary<string, string?>? env = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        if (env is not null)
        {
            foreach (var (k, v) in env)
            {
                psi.Environment[k] = v;
            }
        }

        using var process = Process.Start(psi) ?? throw new InvalidOperationException($"could not start '{exe}'");

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        Task.WaitAll(stdoutTask, stderrTask);
        process.WaitForExit();

        return new ProcessOutput(process.ExitCode, stdoutTask.Result, stderrTask.Result);
    }
}
