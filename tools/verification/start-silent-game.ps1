#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{32}$')][string]$RunId,
    [switch]$ValidateOnly,
    [switch]$AllowStartupExposure
)

# Developer entry for a single prepared run. The verifier retains the launch
# lock, selects the approved game files, and observes normal process exit.
$ErrorActionPreference = 'Stop'
if (!$ValidateOnly -and !$AllowStartupExposure) {
    throw 'This verification entry can expose the game window during startup. Use -ValidateOnly for preflight or -AllowStartupExposure for an explicitly authorized trial.'
}
$gitDirectory = & git -C $PSScriptRoot rev-parse --path-format=absolute --git-common-dir
if ($LASTEXITCODE -ne 0 -or ![IO.Path]::IsPathFullyQualified($gitDirectory)) {
    throw 'The SkylinesLink development workspace is unavailable.'
}
$workspace = [IO.Path]::GetDirectoryName($gitDirectory)
$runPath = Join-Path $workspace ".local/integration/$RunId/run.json"
$file = Get-Item -LiteralPath $runPath
if ($file.Length -lt 1 -or $file.Length -gt 65536) { throw 'The prepared run record is invalid.' }
$run = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json -DateKind String
if ($run.runId -cne $RunId -or $run.gameStarted -cne $false) {
    throw 'The prepared run is unavailable or already started.'
}
$arguments = @{ RunId = $RunId; Experiment = $run.experiment; ValidateOnly = $ValidateOnly }
& (Join-Path $workspace '.local/integration/launch-normal-settings-probe.ps1') @arguments
