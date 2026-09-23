<#
.SYNOPSIS
    Everything, in under two minutes (doc 11 §7).

.DESCRIPTION
    One script that does the lot, because a single script you actually run beats an elaborate CI
    matrix you stop looking at.

        ./test.ps1              T1-T3: dotnet test (fast projects only)
        ./test.ps1 -Gate        + T4/T-5: the real zig-build compile gate, and the injector e2e test
        ./test.ps1 -Samples     + T4 over sample games (slower)

    Il2Zig.Tests.Integration (T-5, doc 11 §3 / doc 08's compile gate) is deliberately EXCLUDED from
    the default `dotnet test` call above and run separately under -Gate: its tests shell out to the
    real pinned `zig build` (multi-second, hundreds of MB RSS per docs/spikes/S-6-build-template.md's
    own measurements) and spawn real Windows processes for the injector e2e test, which blows the
    "under two minutes" default budget doc 11 §7 sets. Everything in it still uses SkippableFact —
    it skips (never silently passes) when the pinned Zig isn't present — so running it costs nothing
    on a machine without Zig installed; it's excluded from the default run purely for speed.
#>
[CmdletBinding()]
param(
    [switch] $Gate,
    [switch] $Samples
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = $PSScriptRoot
$failed = $false

Write-Host '== T1-T3  dotnet test (fast projects) ==' -ForegroundColor Cyan
& dotnet test (Join-Path $root 'tests\Il2Zig.Tests.Unit\Il2Zig.Tests.Unit.csproj') --nologo -v quiet
if ($LASTEXITCODE -ne 0) { $failed = $true }

if ($Gate) {
    Write-Host '== T-5  compile gate + injector e2e (Il2Zig.Tests.Integration) ==' -ForegroundColor Cyan
    & dotnet test (Join-Path $root 'tests\Il2Zig.Tests.Integration\Il2Zig.Tests.Integration.csproj') --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { $failed = $true }

    Write-Host '== T4  compile gate (fixtures, spikes) ==' -ForegroundColor Cyan
    & (Join-Path $root 'scripts\compile-gate.ps1') -Fixtures
    if ($LASTEXITCODE -ne 0) { $failed = $true }
}

if ($Samples) {
    Write-Host '== T4  compile gate (sample games) ==' -ForegroundColor Cyan
    & (Join-Path $root 'scripts\compile-gate.ps1') -Samples
    if ($LASTEXITCODE -ne 0) { $failed = $true }
}

if ($failed) {
    Write-Host 'FAILED' -ForegroundColor Red
    exit 1
}

Write-Host 'OK' -ForegroundColor Green
exit 0
