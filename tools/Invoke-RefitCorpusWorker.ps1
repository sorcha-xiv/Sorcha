<#
.SYNOPSIS
Runs the refit corpus on a worker PC from what Export-RefitCorpusInputs.ps1 staged on the player's PC.

.DESCRIPTION
Runs on the worker, Windows or Linux, in its checkout of this repository, with the tools the build needs under -Tools: .NET in dotnet\
and Dalamud's dev files in appdata\XIVLauncher\addon\Hooks\dev. It brings the fork at <Tools>\corpus\proteus-fork to
the bundle's commit (its submodules fetched from their public origins, its Git LFS files left as pointers) and runs
Invoke-RefitCorpus.ps1 on it with the sent mods. The run lands beside the fork in <Tools>\corpus\refit-corpus\, and in
the zip its last line names. Unpack that zip into .tmp\refit-corpus on the player's PC and compare the run there with
Invoke-RefitCorpus.ps1 -Compare, since the earlier runs live there; the shares of a run split over several workers with
-Share are joined and compared there with Merge-RefitCorpusShares.ps1.
With -Inspect the run also holds inspect.txt, the list of every fault, and the fitted models beside the sheets.
When a zip of the mods folder's name lies beside where it belongs, the folder is first made from the one the worker
holds and that zip, and checked against the zip's own list of files.
The worker keeps one run: each run first deletes the earlier ones (already copied back) and any other mods folder in
<Tools>\corpus, and deletes the zip and the bundle once used.

.PARAMETER ModDirectory
The mods folder on the worker, <Tools>\corpus\mods-<hash>, whether it is there or still to be made from its zip.

.PARAMETER Bundle
The fork bundle Export-RefitCorpusInputs.ps1 made, as copied to the worker. Without it the fork stays at its commit.

.PARAMETER Quick
.PARAMETER Only
.PARAMETER Inspect
.PARAMETER Onto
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
    [string]$Inspect,
    [string]$Onto,
    [ValidateSet('Tops', 'Bottoms', 'Outfits')]
    [string[]]$Gate = @('Tops', 'Bottoms', 'Outfits'),
    [int]$AtOnce,
    [string]$Share,
    [string]$Tools = (Join-Path $HOME 'JanusTools')
)

$ErrorActionPreference = 'Stop'
$corpus = Join-Path $Tools 'corpus'
$fork = Join-Path $corpus 'proteus-fork'
$runs = Join-Path $corpus 'refit-corpus'
$mods = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($ModDirectory))

function Invoke-Git {
    & git -C $fork @args
    if ($LASTEXITCODE -ne 0) {
        throw "git $($args -join ' ') failed."
    }
}

if ([IO.File]::Exists("$mods.zip")) {
    # Under another name until it is whole, so a failed unpacking is never taken for the folder.
    $partial = "$mods.partial"
    $holds = Get-ChildItem -LiteralPath $corpus -Directory -Filter 'mods-*' | Sort-Object LastWriteTime | Select-Object -Last 1
    if ($holds -and $holds.FullName -ne $partial) {
        [IO.Directory]::Move($holds.FullName, $partial)
    }
    [IO.Compression.ZipFile]::ExtractToDirectory("$mods.zip", $partial, $true)
    $list = Join-Path $partial 'files.txt'
    $wanted = [System.Collections.Generic.HashSet[string]]::new([string[]]([IO.File]::ReadAllLines($list) -replace '\t[^\t]*$'), [StringComparer]::OrdinalIgnoreCase)
    $found = 0
    # The list names files with Windows' separators; -Force lists .uvmaps, a hidden folder on Linux.
    foreach ($file in Get-ChildItem -LiteralPath $partial -Recurse -File -Force) {
        if ($wanted.Contains("$([IO.Path]::GetRelativePath($partial, $file.FullName).Replace('/', '\'))`t$($file.Length)")) {
            $found++
        }
        else {
            [IO.File]::Delete($file.FullName)
        }
    }
    [IO.File]::Delete("$mods.zip")
    if ($found -ne $wanted.Count) {
        throw "Only $found of $($wanted.Count) mod files are here: send a zip made without -Held."
    }
    [IO.Directory]::Move($partial, $mods)
}
if (-not [IO.Directory]::Exists($mods)) {
    throw "No mods folder $mods, nor its zip."
}

if ($Bundle) {
    if (-not (Test-Path -LiteralPath (Join-Path $fork '.git'))) {
        & git init --quiet $fork
    }
    # The bundle has no LFS objects to give; the texture-layout maps the outfits gate reads come with the mods.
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
    Get-ChildItem -LiteralPath $runs | Remove-Item -Recurse -Force
}
Get-ChildItem -LiteralPath $corpus -Directory -Filter 'mods-*' | Where-Object FullName -ne $mods | Remove-Item -Recurse -Force

$env:DOTNET_ROOT = Join-Path $Tools 'dotnet'
$env:PATH = $env:DOTNET_ROOT + [IO.Path]::PathSeparator + $env:PATH
$env:DALAMUD_HOME = Join-Path $Tools 'appdata\XIVLauncher\addon\Hooks\dev'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
if (-not $IsWindows) {
    # The fork targets Windows, and works out its version with a command that leaves a file named NUL in the checkout here.
    $env:EnableWindowsTargeting = 'true'
    $env:ProteusVersion = '1.0'
}
$pass = @{ Fork = $fork; ModDirectory = $mods; Gate = $Gate; Here = $true }
if ($Quick) {
    $pass.Quick = $true
}
if ($Only) {
    $pass.Only = $Only
}
if ($Inspect) {
    $pass.Inspect = $Inspect
}
if ($Onto) {
    $pass.Onto = $Onto
}
if ($AtOnce -gt 0) {
    $pass.AtOnce = $AtOnce
}
if ($Share) {
    $pass.Share = $Share
}
# Without earlier runs here the runner lists every failing fit; only its summary lines matter until -Compare.
$said = @(& (Join-Path $PSScriptRoot 'Invoke-RefitCorpus.ps1') @pass)
$said | Where-Object { $_ -notmatch '^  ' }
$run = Get-ChildItem -LiteralPath $runs -Directory | Sort-Object Name | Select-Object -Last 1
if ($Inspect) {
    Set-Content -LiteralPath (Join-Path $run.FullName 'inspect.txt') -Value $said
}
[IO.Compression.ZipFile]::CreateFromDirectory($run.FullName, "$($run.FullName).zip", 'Fastest', $true)
Write-Output "Run: $($run.FullName).zip"
