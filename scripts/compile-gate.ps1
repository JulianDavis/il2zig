<#
.SYNOPSIS
    The compile gate (doc 11 §3) — the single most valuable test in the project.

.DESCRIPTION
    For each generated project under test:

        zig fmt --check <proj>/gen     emitter must produce formatted output
        zig build                      must compile clean, ZERO WARNINGS (not "no errors")
        zig build verify               @offsetOf assertions (doc 07 §7)

    M0 status: this is the skeleton. It resolves and verifies the pinned Zig, and it runs the
    three steps correctly over any project directory it is handed. It finds nothing to hand them
    because `il2zig generate` does not exist yet (M4). The -Projects parameter lets the spikes and
    the templates be gated in the meantime.

.PARAMETER Projects
    Explicit project directories to gate. Used by the spikes before the generator exists.

.PARAMETER Fixtures
    Gate the generated output of every fixture. Requires `il2zig generate` (M4).

.PARAMETER Samples
    Gate the generated output of every sample game in samples.local.json (doc 11 §4). Slower.
#>
[CmdletBinding()]
param(
    [string[]] $Projects = @(),
    [switch] $Fixtures,
    [switch] $Samples
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

. "$PSScriptRoot\zig.ps1"

$zig = Get-PinnedZig
Write-Host "zig $($zig.Version) at $($zig.Exe)" -ForegroundColor DarkGray

<#
.SYNOPSIS
    Run zig and capture stdout+stderr+exit code reliably.

.DESCRIPTION
    Deliberately NOT `& $exe @args 2>&1`. Windows PowerShell 5.1 wraps each stderr line from a
    native executable in a NativeCommandError ErrorRecord and sets $? to $false even when the
    process exited 0 — which both mangles real compiler output and invents failures on clean
    builds. Redirecting to files is the only reliable way to do this here.
#>
function Invoke-Zig {
    param([string[]] $ZigArgs, [string] $WorkingDirectory)

    $outFile = [System.IO.Path]::GetTempFileName()
    $errFile = [System.IO.Path]::GetTempFileName()
    try {
        $proc = Start-Process -FilePath $zig.Exe -ArgumentList $ZigArgs `
            -WorkingDirectory $WorkingDirectory -NoNewWindow -Wait -PassThru `
            -RedirectStandardOutput $outFile -RedirectStandardError $errFile

        $lines = @()
        foreach ($f in @($outFile, $errFile)) {
            if ((Get-Item $f).Length -gt 0) { $lines += @(Get-Content -LiteralPath $f) }
        }
        return [pscustomobject]@{ ExitCode = $proc.ExitCode; Lines = $lines }
    }
    finally {
        Remove-Item -LiteralPath $outFile, $errFile -Force -ErrorAction SilentlyContinue
    }
}

function Invoke-Step {
    param([string] $Label, [string] $Dir, [string[]] $ZigArgs)

    Write-Host "  $Label" -ForegroundColor DarkGray
    $r = Invoke-Zig -ZigArgs $ZigArgs -WorkingDirectory $Dir
    if ($r.Lines) { $r.Lines | ForEach-Object { Write-Host "    $_" } }

    if ($r.ExitCode -ne 0) {
        return "$Label exited $($r.ExitCode)"
    }

    # Zero warnings, not "no errors". A generated project that warns trains you to ignore warnings.
    $warnings = @($r.Lines | Where-Object { "$_" -match '(?i)\bwarning\b' })
    if ($warnings.Count -gt 0) {
        return "$Label produced $($warnings.Count) warning(s)"
    }

    return $null
}

$targets = [System.Collections.Generic.List[string]]::new()
foreach ($p in $Projects) { $targets.Add((Resolve-Path -LiteralPath $p).Path) }

if ($Fixtures) {
    Write-Warning 'compile-gate: -Fixtures needs `il2zig generate` (M4). Nothing to gate yet.'
}
if ($Samples) {
    Write-Warning 'compile-gate: -Samples needs `il2zig generate` (M4) and samples.local.json. Nothing to gate yet.'
}

if ($targets.Count -eq 0) {
    Write-Host 'compile-gate: no projects to gate.' -ForegroundColor DarkGray
    exit 0
}

$failed = [System.Collections.Generic.List[string]]::new()

foreach ($dir in $targets) {
    Write-Host "gate $dir" -ForegroundColor Cyan

    # Only check formatting if there is generated Zig to check — an emitter that has not run yet
    # is not a formatting failure.
    $gen = Join-Path $dir 'gen'
    if ((Test-Path -LiteralPath $gen) -and @(Get-ChildItem -LiteralPath $gen -Recurse -Filter *.zig -ErrorAction SilentlyContinue).Count -gt 0) {
        $f = Invoke-Step 'zig fmt --check gen' $dir @('fmt', '--check', 'gen')
        if ($f) { $failed.Add("$dir :: $f") ; continue }
    }

    $f = Invoke-Step 'zig build' $dir @('build')
    if ($f) { $failed.Add("$dir :: $f") ; continue }

    # `verify` only exists once the emitter writes gen/verify.zig (E-9). Skip it if absent rather
    # than failing a project that legitimately has no generated types.
    $help = Invoke-Zig -ZigArgs @('build', '--help') -WorkingDirectory $dir
    if (($help.Lines -join "`n") -match '(?m)^\s+verify\b') {
        $f = Invoke-Step 'zig build verify' $dir @('build', 'verify')
        if ($f) { $failed.Add("$dir :: $f") ; continue }
    } else {
        Write-Host '  (no verify step)' -ForegroundColor DarkGray
    }
}

if ($failed.Count -gt 0) {
    Write-Host ''
    Write-Host "compile gate FAILED ($($failed.Count)):" -ForegroundColor Red
    $failed | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
    exit 1
}

Write-Host "compile gate passed ($($targets.Count) project(s))" -ForegroundColor Green
exit 0
