<#
.SYNOPSIS
Runs the refit corpus on a worker PC from what Export-RefitCorpusInputs.ps1 staged on the player's PC.

.DESCRIPTION
Runs on the worker, in its checkout of this repository, with the tools the build needs under -Tools: .NET in dotnet\
and Dalamud's dev files in appdata\XIVLauncher\addon\Hooks\dev. It brings the fork at <Tools>\corpus\proteus-fork to
the bundle's commit (its submodules fetched from their public origins, its Git LFS files left as pointers) and runs
Invoke-RefitCorpus.ps1 on it with the sent mods. The run lands beside the fork in <Tools>\corpus\refit-corpus\, in the
folder its last line names. Copy that folder into .tmp\refit-corpus on the player's PC and compare it there with
Invoke-RefitCorpus.ps1 -Compare, since the earlier runs live there; the shares of a run split over several workers with
-Share are joined and compared there with Merge-RefitCorpusShares.ps1.
The worker keeps one run: each run first deletes the earlier ones (already copied back) and any other mods folder in
<Tools>\corpus, and deletes the bundle once fetched.

.PARAMETER ModDirectory
The mods folder Export-RefitCorpusInputs.ps1 staged, as copied to the worker.

.PARAMETER Bundle
The fork bundle Export-RefitCorpusInputs.ps1 made, as copied to the worker. Without it the fork stays at its commit.

.PARAMETER Quick
.PARAMETER Only
.PARAMETER Gate
.PARAMETER AtOnce
.PARAMETER Share
As for Invoke-RefitCorpus.ps1.

.PARAMETER Tools
The worker's tools folder. Defaults to JanusTools in the user's home.

.EXAMPLE
.\tools\Invoke-RefitCorpusWorker.ps1 -ModDirectory C:\Users\me\JanusTools\corpus\mods-0123456789ab -Bundle C:\Users\me\JanusTools\corpus\fork-23fcfc6a0000.bundle -Quick
#>
#Requires -Version 7.0
param(
    [Parameter(Mandatory)]
    [string]$ModDirectory,
    [string]$Bundle,
    [switch]$Quick,
    [Alias('Tops')]
    [string]$Only,
    [ValidateSet('Tops', 'Bottoms')]
    [string[]]$Gate = @('Tops', 'Bottoms'),
    [int]$AtOnce,
    [string]$Share,
    [string]$Tools = (Join-Path $HOME 'JanusTools')
)

$ErrorActionPreference = 'Stop'
$corpus = Join-Path $Tools 'corpus'
$fork = Join-Path $corpus 'proteus-fork'
$runs = Join-Path $corpus 'refit-corpus'
$mods = [IO.Path]::TrimEndingDirectorySeparator((Resolve-Path -LiteralPath $ModDirectory).Path)

function Invoke-Git {
    & git -C $fork @args
    if ($LASTEXITCODE -ne 0) {
        throw "git $($args -join ' ') failed."
    }
}

if ($Bundle) {
    if (-not (Test-Path -LiteralPath (Join-Path $fork '.git'))) {
        & git init --quiet $fork
    }
    # The bundle has no LFS objects to give, and the gates never read the texture maps kept there.
    $env:GIT_LFS_SKIP_SMUDGE = '1'
    Invoke-Git fetch --quiet $Bundle HEAD
    Invoke-Git checkout --quiet --force --detach FETCH_HEAD
    # Nested submodules name GitHub by SSH, and the worker has no key there: their public HTTPS address serves the same.
    Invoke-Git -c 'url.https://github.com/.insteadOf=git@github.com:' submodule update --init --recursive --quiet
    Remove-Item -LiteralPath $Bundle
}
elseif (-not (Test-Path -LiteralPath (Join-Path $fork '.git'))) {
    throw 'This worker has no fork yet: send a whole bundle (Export-RefitCorpusInputs.ps1 without -Since).'
}
if (Test-Path -LiteralPath $runs) {
    Get-ChildItem -LiteralPath $runs -Directory | Remove-Item -Recurse -Force
}
Get-ChildItem -LiteralPath $corpus -Directory -Filter 'mods-*' | Where-Object FullName -ne $mods | Remove-Item -Recurse -Force

$env:DOTNET_ROOT = Join-Path $Tools 'dotnet'
$env:PATH = $env:DOTNET_ROOT + [IO.Path]::PathSeparator + $env:PATH
$env:DALAMUD_HOME = Join-Path $Tools 'appdata\XIVLauncher\addon\Hooks\dev'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$pass = @{ Fork = $fork; ModDirectory = $mods; Gate = $Gate }
if ($Quick) {
    $pass.Quick = $true
}
if ($Only) {
    $pass.Only = $Only
}
if ($AtOnce -gt 0) {
    $pass.AtOnce = $AtOnce
}
if ($Share) {
    $pass.Share = $Share
}
# Without earlier runs here the runner lists every failing fit; only its summary lines matter until -Compare.
& (Join-Path $PSScriptRoot 'Invoke-RefitCorpus.ps1') @pass | Where-Object { $_ -notmatch '^  ' }
$run = Get-ChildItem -LiteralPath $runs -Directory | Sort-Object Name | Select-Object -Last 1
Write-Output "Run: $($run.FullName)"
