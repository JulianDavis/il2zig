# Resolves the *pinned* Zig (doc 08 §7). Dot-source this; don't duplicate the version anywhere else.
#
# The pinned version is the one the generator's templates are written and tested against. Zig makes
# breaking changes to both the language and std.Build at every minor release, and a generated
# project that silently mis-compiles under a newer Zig is a bad day.

$script:PinnedZigVersion = '0.16.0'

# Candidates in priority order. $env:IL2ZIG_ZIG wins so a different machine needs no edits here.
$script:ZigCandidates = @(
    $env:IL2ZIG_ZIG
    'C:\zig-x86_64-windows-0.16.0\zig.exe'
    'zig'
) | Where-Object { $_ }

function Get-PinnedZig {
    foreach ($candidate in $script:ZigCandidates) {
        $exe = if (Test-Path -LiteralPath $candidate) {
            (Resolve-Path -LiteralPath $candidate).Path
        } else {
            $cmd = Get-Command $candidate -ErrorAction SilentlyContinue
            if ($cmd) { $cmd.Source } else { $null }
        }
        if (-not $exe) { continue }

        $reported = (& $exe version 2>$null)
        if ($LASTEXITCODE -ne 0) { continue }
        if ($reported.Trim() -eq $script:PinnedZigVersion) {
            return [pscustomobject]@{ Exe = $exe; Version = $reported.Trim() }
        }
        Write-Verbose "skipping $exe : reports $reported, want $script:PinnedZigVersion"
    }

    throw @"
Could not find Zig $script:PinnedZigVersion.
Tried: $($script:ZigCandidates -join ', ')
Set `$env:IL2ZIG_ZIG to the pinned zig.exe, or install it from https://ziglang.org/download/.
"@
}
