<#
.SYNOPSIS
Stages what a worker PC needs to run the refit corpus: the mod files the gates read and the fork's commits it lacks.

.DESCRIPTION
The corpus gates read only the Rue+ and RUEXB+ body mods (their models and option files) and every other mod's top and
bottom models with its meta.json, about 1.5 GB of the library. This copies those into
.tmp\corpus-worker\mods-<hash>\, the hash covering every staged file's path, size and time: a worker holding a folder
of that name holds the same files, and the copy is made again only after the library changed.
It also bundles the fork's commits the worker lacks into .tmp\corpus-worker\fork-<commit>.bundle: those after -Since,
the worker's fork commit, or the whole history for a first run. Git LFS files go as pointers, since the gates never
read them, and submodules go as commits the worker fetches from their public origins.
It prints the fork commit, the staged mods folder and the bundle (none when the worker already holds the commit), and
removes earlier staged folders and bundles. Invoke-RefitCorpusWorker.ps1 runs the corpus from them on the worker.

.PARAMETER ModDirectory
Penumbra's mod directory. Defaults to PROTEUS_MODS.

.PARAMETER Since
The fork commit the worker holds, so the bundle carries only the later commits.

.PARAMETER Fork
Another checkout of the fork, such as a worktree, instead of .tmp\proteus-fork. It must be clean: a worker runs
commits only, so commit a change (locally is enough) before sending it.

.EXAMPLE
.\tools\Export-RefitCorpusInputs.ps1 -ModDirectory E:\ff14\mods -Since 23fcfc6a
#>
#Requires -Version 7.0
param(
    [string]$ModDirectory = $env:PROTEUS_MODS,
    [string]$Since,
    [string]$Fork
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$fork = if ($Fork) { (Resolve-Path -LiteralPath $Fork).Path } else { Join-Path $root '.tmp\proteus-fork' }
$out = Join-Path $root '.tmp\corpus-worker'
if (-not (Test-Path -LiteralPath (Join-Path $fork '.git'))) {
    throw "No Proteus fork checkout at $fork."
}
if (-not $ModDirectory -or -not (Test-Path -LiteralPath $ModDirectory)) {
    throw "Pass Penumbra's mod directory as -ModDirectory, or set PROTEUS_MODS to it."
}
if (& git -C $fork status --porcelain) {
    throw "The fork at $fork has uncommitted changes: commit them (locally is enough) so the worker runs the same code."
}
$head = & git -C $fork rev-parse HEAD
$null = [IO.Directory]::CreateDirectory($out)

# What RefitCorpus.Garments and the gates read. It skips mods Sorcha installed from fits (" on RueXB+"), and the models
# Proteus keeps inside a mod (Proteus\, meshvolume-backup), whose deep paths pass Windows' 260 characters on a worker.
$mods = (Resolve-Path -LiteralPath $ModDirectory).Path
$files = foreach ($dir in Get-ChildItem -LiteralPath $mods -Directory) {
    if ($dir.Name -in 'Rue+', 'RUEXB+') {
        Get-ChildItem -LiteralPath $dir.FullName -Recurse -File | Where-Object Extension -in '.mdl', '.json'
    }
    elseif ($dir.Name -notlike '* on RueXB+*') {
        Get-ChildItem -LiteralPath $dir.FullName -Recurse -File -Filter 'c0201e*.mdl' | Where-Object {
            $rel = [IO.Path]::GetRelativePath($dir.FullName, $_.FullName)
            $_.Name -match '_(top|dwn)\.mdl$' -and $rel -notlike 'Proteus\*' -and $rel -notlike '*meshvolume-backup*'
        }
        $meta = Join-Path $dir.FullName 'meta.json'
        if ([IO.File]::Exists($meta)) {
            Get-Item -LiteralPath $meta
        }
    }
}
$entries = @($files | ForEach-Object { [pscustomobject]@{ Rel = [IO.Path]::GetRelativePath($mods, $_.FullName); File = $_ } })
[string[]]$lines = $entries | ForEach-Object { "$($_.Rel)`t$($_.File.Length)`t$($_.File.LastWriteTimeUtc.Ticks)" }
[Array]::Sort($lines, [StringComparer]::Ordinal)
$hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($lines -join "`n"))).Substring(0, 12).ToLowerInvariant()
$staged = Join-Path $out "mods-$hash"
if (-not [IO.Directory]::Exists($staged)) {
    # Copied beside the final name first, so an interrupted copy is never taken for a whole one.
    $partial = "$staged.partial"
    if ([IO.Directory]::Exists($partial)) {
        [IO.Directory]::Delete($partial, $true)
    }
    foreach ($entry in $entries) {
        $to = Join-Path $partial $entry.Rel
        $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($to))
        [IO.File]::Copy($entry.File.FullName, $to)
    }
    [IO.Directory]::Move($partial, $staged)
}

$bundle = $null
$known = if ($Since) { & git -C $fork rev-parse --verify --quiet "$Since^{commit}" }
if ($known -ne $head) {
    $bundle = Join-Path $out ('fork-{0}.bundle' -f $head.Substring(0, 12))
    # A commit this checkout lacks (the worker's fork moved elsewhere) takes the whole history.
    $range = if ($known) { "$known..HEAD" } else { 'HEAD' }
    if ([IO.File]::Exists($bundle)) {
        [IO.File]::Delete($bundle)
    }
    & git -C $fork bundle create --quiet $bundle $range
    if ($LASTEXITCODE -ne 0) {
        throw "git bundle failed for $range."
    }
}

Get-ChildItem -LiteralPath $out | Where-Object { $_.FullName -ne $staged -and $_.FullName -ne $bundle } |
    ForEach-Object { if ($_.PSIsContainer) { [IO.Directory]::Delete($_.FullName, $true) } else { [IO.File]::Delete($_.FullName) } }

[pscustomobject]@{
    Commit   = $head
    Mods     = $staged
    ModsSize = '{0:0.00} GB in {1} files' -f (($entries.File | Measure-Object Length -Sum).Sum / 1GB), $entries.Count
    Bundle   = $bundle
    Size     = if ($bundle) { '{0:0} MB' -f ((Get-Item -LiteralPath $bundle).Length / 1MB) }
} | Format-List
