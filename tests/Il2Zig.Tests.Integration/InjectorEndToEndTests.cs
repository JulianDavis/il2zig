using System.Diagnostics;

namespace Il2Zig.Tests.Integration;

/// <summary>
/// Item 5 of the M4 templates track: exercise the real injector (compiled from doc 08 §8's
/// template, <c>src/Il2Zig.Templates/lib/inject/main.zig</c>) against a real Windows process this
/// test itself spawns — never a real game, and never a process this test didn't create.
///
/// Builds a tiny host exe and a tiny test DLL whose `DllMain` worker thread writes a marker file
/// (see <c>Fixtures/Injector/host.zig</c> / <c>testdll.zig</c>), spawns the host, injects with the
/// real <c>inject.exe</c> by both <c>--pid</c> and <c>--process</c>, and checks the marker. Also
/// exercises the two failure paths that are safe to trigger without a real target: a nonexistent
/// process name/pid, and a nonexistent DLL path against a real, running process.
/// </summary>
public class InjectorEndToEndTests
{
    private static void SkipIfZigMissing() =>
        Skip.IfNot(IntegrationTestEnvironment.PinnedZigPath is not null,
            "pinned Zig 0.16.0 not found (checked $env:IL2ZIG_ZIG and C:\\zig-x86_64-windows-0.16.0\\zig.exe)");

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "il2zig-inject-e2e-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Spawns the fixture host exe with IL2ZIG_TEST_MARKER pointed at a fresh temp file path.</summary>
    private static (Process Process, string MarkerPath) SpawnHost(string hostExe, string workDir)
    {
        var markerPath = Path.Combine(workDir, "marker-" + Guid.NewGuid() + ".txt");
        var psi = new ProcessStartInfo
        {
            FileName = hostExe,
            UseShellExecute = false,
        };
        psi.Environment["IL2ZIG_TEST_MARKER"] = markerPath;
        var process = Process.Start(psi) ?? throw new InvalidOperationException("could not start test host");
        return (process, markerPath);
    }

    private static bool WaitForMarker(string path, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (File.Exists(path) && new FileInfo(path).Length > 0)
            {
                return true;
            }

            Thread.Sleep(100);
        }

        return false;
    }

    private static void KillQuietly(Process p)
    {
        try
        {
            if (!p.HasExited)
            {
                p.Kill(entireProcessTree: true);
                p.WaitForExit(5000);
            }
        }
        catch (InvalidOperationException)
        {
            // already exited between the check and the kill — fine.
        }
    }

    [SkippableFact]
    public void Inject_ByPid_MarkerFileAppears()
    {
        SkipIfZigMissing();
        var zig = IntegrationTestEnvironment.PinnedZigPath!;
        var work = NewTempDir();
        Process? host = null;
        try
        {
            var injectExe = InjectorFixtures.BuildInjector(zig, work);
            var hostExe = InjectorFixtures.BuildHost(zig, work);
            var dllPath = InjectorFixtures.BuildTestDll(zig, work);

            (host, var markerPath) = SpawnHost(hostExe, work);

            var result = IntegrationTestEnvironment.Run(injectExe,
                ["--pid", host.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), dllPath], work);

            Assert.True(result.ExitCode == 0, $"inject.exe --pid exited {result.ExitCode}:\n{result.Combined}");
            Assert.True(WaitForMarker(markerPath, TimeSpan.FromSeconds(10)),
                $"marker file '{markerPath}' never appeared after injection:\n{result.Combined}");
            Assert.Contains($"injected pid {host.Id}", File.ReadAllText(markerPath), StringComparison.Ordinal);
        }
        finally
        {
            if (host is not null)
            {
                KillQuietly(host);
            }

            TryDelete(work);
        }
    }

    [SkippableFact]
    public void Inject_ByProcessName_MarkerFileAppears()
    {
        SkipIfZigMissing();
        var zig = IntegrationTestEnvironment.PinnedZigPath!;
        var work = NewTempDir();
        Process? host = null;
        try
        {
            var injectExe = InjectorFixtures.BuildInjector(zig, work);
            var hostExe = InjectorFixtures.BuildHost(zig, work);
            var dllPath = InjectorFixtures.BuildTestDll(zig, work);

            (host, var markerPath) = SpawnHost(hostExe, work);

            // --process matches by executable NAME (doc 08 §8) — Process32NextW enumerates every
            // process on the machine, so a name collision with something else running injects
            // into the wrong target. This is not hypothetical: the fixture host was originally
            // named "testhost.exe", which collides with VSTest's own per-assembly worker process
            // (also literally testhost.exe) — `dotnet test` genuinely injected into VSTest's host
            // instead of this test's spawned one, silently "succeeding" while the real marker file
            // never appeared. Renamed to "il2zigtesthost.exe" to make this collision implausible.
            var result = IntegrationTestEnvironment.Run(injectExe,
                ["--process", Path.GetFileName(hostExe), dllPath], work);

            Assert.True(result.ExitCode == 0, $"inject.exe --process exited {result.ExitCode}:\n{result.Combined}");
            Assert.True(WaitForMarker(markerPath, TimeSpan.FromSeconds(10)),
                $"marker file '{markerPath}' never appeared after injection:\n{result.Combined}");
        }
        finally
        {
            if (host is not null)
            {
                KillQuietly(host);
            }

            TryDelete(work);
        }
    }

    [SkippableFact]
    public void Inject_NonexistentProcessName_FailsWithNamedCause()
    {
        SkipIfZigMissing();
        var zig = IntegrationTestEnvironment.PinnedZigPath!;
        var work = NewTempDir();
        try
        {
            var injectExe = InjectorFixtures.BuildInjector(zig, work);

            var result = IntegrationTestEnvironment.Run(injectExe,
                ["--process", "this-process-does-not-exist-il2zig-test.exe", "whatever.dll"], work);

            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("process not found", result.Combined, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("this-process-does-not-exist-il2zig-test.exe", result.Combined, StringComparison.Ordinal);
        }
        finally
        {
            TryDelete(work);
        }
    }

    [SkippableFact]
    public void Inject_AmbiguousProcessName_RefusesAndNamesEveryMatchingPid()
    {
        // Coordinator review: the exact bug the original testhost.exe/VSTest collision was an
        // instance of. `--process` matches by executable name; when two unrelated processes
        // happen to share one, silently picking the first hit (Process32FirstW's own order) can
        // inject into the wrong target with no indication anything went wrong. Both hosts here are
        // spawned BY this test — the injector's job is to refuse the ambiguity, not this test's.
        SkipIfZigMissing();
        var zig = IntegrationTestEnvironment.PinnedZigPath!;
        var work = NewTempDir();
        Process? hostA = null;
        Process? hostB = null;
        try
        {
            var injectExe = InjectorFixtures.BuildInjector(zig, work);
            var hostExe = InjectorFixtures.BuildHost(zig, work);
            var dllPath = InjectorFixtures.BuildTestDll(zig, work);

            // Two separate process instances of the SAME exe file — Process32NextW matches by
            // base filename only, so this is a genuine name collision, not a path difference.
            (hostA, var markerA) = SpawnHost(hostExe, work);
            (hostB, var markerB) = SpawnHost(hostExe, work);
            Assert.NotEqual(hostA.Id, hostB.Id);

            var result = IntegrationTestEnvironment.Run(injectExe,
                ["--process", Path.GetFileName(hostExe), dllPath], work);

            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("ambiguous process name", result.Combined, StringComparison.OrdinalIgnoreCase);
            Assert.Contains($"pid {hostA.Id}", result.Combined, StringComparison.Ordinal);
            Assert.Contains($"pid {hostB.Id}", result.Combined, StringComparison.Ordinal);
            Assert.Contains("--pid", result.Combined, StringComparison.Ordinal);

            // Nothing was injected into either process.
            Assert.False(File.Exists(markerA), "the ambiguous match must not have injected into host A");
            Assert.False(File.Exists(markerB), "the ambiguous match must not have injected into host B");
        }
        finally
        {
            if (hostA is not null)
            {
                KillQuietly(hostA);
            }

            if (hostB is not null)
            {
                KillQuietly(hostB);
            }

            TryDelete(work);
        }
    }

    [SkippableFact]
    public void Inject_NonexistentDllPath_FailsBecauseLoadLibraryReturnedNull()
    {
        SkipIfZigMissing();
        var zig = IntegrationTestEnvironment.PinnedZigPath!;
        var work = NewTempDir();
        Process? host = null;
        try
        {
            var injectExe = InjectorFixtures.BuildInjector(zig, work);
            var hostExe = InjectorFixtures.BuildHost(zig, work);
            (host, _) = SpawnHost(hostExe, work);

            var badDllPath = Path.Combine(work, "this-dll-does-not-exist.dll");
            var result = IntegrationTestEnvironment.Run(injectExe,
                ["--pid", host.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), badDllPath], work);

            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("LoadLibraryWReturnedNull", result.Combined, StringComparison.Ordinal);
        }
        finally
        {
            if (host is not null)
            {
                KillQuietly(host);
            }

            TryDelete(work);
        }
    }

    /// <summary>
    /// Windows can take a moment after `Process.Kill()` (and its `WaitForExit`) to actually
    /// release the file handles a terminated process held on its loaded DLLs — the process object
    /// signals exited before every mapped-file section is fully torn down. A single delete attempt
    /// right after killing the host flakes on exactly that window; retry briefly instead of
    /// swallowing the failure outright.
    /// </summary>
    private static void TryDelete(string dir)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, recursive: true);
                }

                return;
            }
            catch (IOException)
            {
                Thread.Sleep(200);
            }
            catch (UnauthorizedAccessException)
            {
                Thread.Sleep(200);
            }
        }
        // Final attempt's exception (if any) is deliberately swallowed — best-effort cleanup must
        // not fail an otherwise-passing test over a lingering OS-level file handle.
    }
}
