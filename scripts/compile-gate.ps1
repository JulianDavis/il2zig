<#
.SYNOPSIS
    The compile gate (doc 11 §3) — the single most valuable test in the project.

.DESCRIPTION
    For each generated project under test:

        zig fmt --check <proj>/gen     emitter must produce formatted output
        zig build                      must compile clean, ZERO WARNINGS (not "no errors")
        zig build verify               @offsetOf assertions (doc 07 §7)

    -Fixtures builds every fixture in tests/Il2Zig.Fixtures/GateFixtures.cs, runs the real
    `il2zig generate` over each into a temp directory, and gates the result. Generated projects
    are deleted on success and kept (path printed) on failure.

.PARAMETER Projects
    Explicit project directories to gate. Used by the spikes before the generator exists.

.PARAMETER Fixtures
    Gate the generated output of every fixture (GateFixtures.cs). Needs a zhook checkout:
    $env:IL2ZIG_ZHOOK, else C:\Users\Julian\git\zhook.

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
    Run a native executable and capture stdout+stderr+exit code reliably.

.DESCRIPTION
    Deliberately NOT `& $exe @args 2>&1`. Windows PowerShell 5.1 wraps each stderr line from a
    native executable in a NativeCommandError ErrorRecord and sets $? to $false even when the
    process exited 0 — which both mangles real compiler output and invents failures on clean
    builds. Redirecting to files is the only reliable way to do this here.
#>
function Invoke-Native {
    param([string] $Exe, [string[]] $ArgList, [string] $WorkingDirectory)

    $outFile = [System.IO.Path]::GetTempFileName()
    $errFile = [System.IO.Path]::GetTempFileName()
    try {
        # Start-Process joins -ArgumentList with spaces and does no quoting of its own.
        $quoted = @($ArgList | ForEach-Object { if ("$_" -match '[\s"]') { '"' + ("$_" -replace '"', '\"') + '"' } else { "$_" } })
        $proc = Start-Process -FilePath $Exe -ArgumentList $quoted `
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
    $r = Invoke-Native $zig.Exe $ZigArgs $Dir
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

$failed = [System.Collections.Generic.List[string]]::new()
$fixtureRoot = $null

if ($Fixtures) {
    # Doc 11 §3: `il2zig generate --out <tmp>` for each fixture, then the same three steps as any
    # other project. The fixtures themselves live in tests/Il2Zig.Fixtures/GateFixtures.cs; the
    # forge writes each as a game directory and prints its path.
    $repo = Split-Path -Parent $PSScriptRoot
    $zhook = if ($env:IL2ZIG_ZHOOK) { $env:IL2ZIG_ZHOOK } else { 'C:\Users\Julian\git\zhook' }
    if (-not (Test-Path -LiteralPath (Join-Path $zhook 'build.zig.zon'))) {
        throw "compile-gate: -Fixtures needs a zhook checkout; none at '$zhook'. Set `$env:IL2ZIG_ZHOOK."
    }

    $forgeProj = Join-Path $repo 'tests\Il2Zig.FixtureForge\Il2Zig.FixtureForge.csproj'
    $cliProj = Join-Path $repo 'src\Il2Zig.Cli\Il2Zig.Cli.csproj'
    foreach ($proj in @($forgeProj, $cliProj)) {
        & dotnet build $proj --nologo -v quiet | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "compile-gate: dotnet build $proj failed" }
    }

    $fixtureRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('il2zig-gate-fixtures-' + [guid]::NewGuid().ToString('N'))
    $forge = Invoke-Native 'dotnet' @('run', '--no-build', '--project', $forgeProj, '--',
        (Join-Path $fixtureRoot 'games'), (Join-Path $repo 'tests\data\nasty-names.txt')) $repo
    if ($forge.ExitCode -ne 0) {
        $forge.Lines | ForEach-Object { Write-Host "  $_" }
        throw 'compile-gate: the fixture forge failed'
    }

    $cli = Join-Path $repo 'src\Il2Zig.Cli\bin\Debug\net9.0\Il2Zig.Cli.exe'
    foreach ($game in @($forge.Lines | Where-Object { "$_".Trim() })) {
        $name = Split-Path -Leaf $game
        $out = Join-Path $fixtureRoot "proj\$name"
        Write-Host "generate $name" -ForegroundColor Cyan
        $gen = Invoke-Native $cli @('generate', '--game', $game, '--out', $out, '--zhook', $zhook) $repo
        # 3 = written with degraded diagnostics (doc 10 §6); some fixtures degrade on purpose.
        if ($gen.ExitCode -notin 0, 3) {
            $gen.Lines | ForEach-Object { Write-Host "    $_" }
            $failed.Add("fixture $name :: il2zig generate exited $($gen.ExitCode)")
            continue
        }
        $targets.Add($out)
    }
}
if ($Samples) {
    Write-Warning 'compile-gate: -Samples needs `il2zig generate` (M4) and samples.local.json. Nothing to gate yet.'
}

if ($targets.Count -eq 0 -and $failed.Count -eq 0) {
    Write-Host 'compile-gate: no projects to gate.' -ForegroundColor DarkGray
    exit 0
}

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
    $help = Invoke-Native $zig.Exe @('build', '--help') $dir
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
    if ($fixtureRoot) { Write-Host "fixture projects kept for inspection: $fixtureRoot" -ForegroundColor DarkGray }
    exit 1
}

if ($fixtureRoot) { Remove-Item -LiteralPath $fixtureRoot -Recurse -Force -ErrorAction SilentlyContinue }

Write-Host "compile gate passed ($($targets.Count) project(s))" -ForegroundColor Green
exit 0
