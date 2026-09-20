# Measures one `zig build` invocation: wall time and peak RSS.
#
# Method: launches the build as a child process, then polls every 200ms for the duration of the
# build, reading .PeakWorkingSet64 (the OS-tracked peak working set, exposed by Windows via
# GetProcessMemoryInfo) from every live process named `zig` or `build` -- `zig build` launches a
# short-lived `build.exe` (the cached, project-specific build-runner binary Zig compiles from
# build.zig) which in turn shells out to `zig.exe` to do the actual compiling. We report the
# single largest peak working set observed among any one process in that tree during the run,
# which is `zig.exe` itself performing the compile -- not a sum across the tree, and not the
# parent driver process (which stays small).

param(
    [Parameter(Mandatory=$true)][string]$Dir,
    [Parameter(Mandatory=$true)][string]$Label,
    [string[]]$BuildArgs = @("build"),
    [switch]$Cold
)

$zig = "C:\zig-x86_64-windows-0.16.0\zig.exe"

if ($Cold) {
    Remove-Item -Recurse -Force (Join-Path $Dir ".zig-cache") -ErrorAction SilentlyContinue
    Remove-Item -Recurse -Force (Join-Path $Dir "zig-out") -ErrorAction SilentlyContinue
}

$sw = [System.Diagnostics.Stopwatch]::StartNew()
$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = $zig
$psi.Arguments = ($BuildArgs -join " ")
$psi.WorkingDirectory = $Dir
$psi.UseShellExecute = $false
$psi.RedirectStandardOutput = $true
$psi.RedirectStandardError = $true

$proc = [System.Diagnostics.Process]::Start($psi)
$stdout = $proc.StandardOutput.ReadToEndAsync()
$stderr = $proc.StandardError.ReadToEndAsync()

$peakWs = 0L
$peakWsProcName = ""
while (-not $proc.HasExited) {
    Start-Sleep -Milliseconds 200
    foreach ($p in (Get-Process -Name "zig", "build" -ErrorAction SilentlyContinue)) {
        try {
            if ($p.PeakWorkingSet64 -gt $peakWs) {
                $peakWs = $p.PeakWorkingSet64
                $peakWsProcName = "$($p.ProcessName):$($p.Id)"
            }
        } catch {}
    }
}
$proc.WaitForExit()
$sw.Stop()

# Final sweep in case the peak happened between our last poll and exit.
foreach ($p in (Get-Process -Name "zig", "build" -ErrorAction SilentlyContinue)) {
    try {
        if ($p.PeakWorkingSet64 -gt $peakWs) {
            $peakWs = $p.PeakWorkingSet64
            $peakWsProcName = "$($p.ProcessName):$($p.Id)"
        }
    } catch {}
}

$exitCode = $proc.ExitCode
$stdoutText = $stdout.Result
$stderrText = $stderr.Result

[PSCustomObject]@{
    Label          = $Label
    Dir            = $Dir
    Cold           = [bool]$Cold
    Args           = ($BuildArgs -join " ")
    ExitCode       = $exitCode
    WallSeconds    = [Math]::Round($sw.Elapsed.TotalSeconds, 2)
    PeakWorkingSetMB = [Math]::Round($peakWs / 1MB, 1)
    PeakProc       = $peakWsProcName
    StdoutTail     = ($stdoutText -split "`n" | Select-Object -Last 15) -join "`n"
    StderrTail     = ($stderrText -split "`n" | Select-Object -Last 25) -join "`n"
} | Format-List
