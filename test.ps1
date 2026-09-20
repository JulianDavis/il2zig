<#
.SYNOPSIS
    Everything, in under two minutes (doc 11 §7).

.DESCRIPTION
    One script that does the lot, because a single script you actually run beats an elaborate CI
    matrix you stop looking at.

        ./test.ps1              T1-T3: dotnet test
        ./test.ps1 -Gate        + T4 over fixtures (needs `il2zig generate`, M4)
        ./test.ps1 -Samples     + T4 over sample games (slower)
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

Write-Host '== T1-T3  dotnet test ==' -ForegroundColor Cyan
& dotnet test (Join-Path $root 'il2zig.sln') --nologo -v quiet
if ($LASTEXITCODE -ne 0) { $failed = $true }

if ($Gate) {
    Write-Host '== T4  compile gate (fixtures) ==' -ForegroundColor Cyan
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
