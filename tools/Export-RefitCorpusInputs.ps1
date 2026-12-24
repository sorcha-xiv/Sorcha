<#
.SYNOPSIS
Stages what a worker PC needs to run the refit corpus: the mod files the gates read and the fork's commits it lacks.

.DESCRIPTION
The corpus gates read only the body mods the garments were made on and RUEXB+ (their models and option files), every other
mod's top, legs and shoe models with its meta.json, and the fork's two texture-layout maps, about 2 GB. This copies those into
.tmp\corpus-worker\mods-<hash>\, the hash covering every staged file's path, size and time: a worker holding a folder
of that name holds the same files, and the copy is made again only after the library changed. A map counts by its size
alone, since each checkout writes its own copy.
The files go to the worker as .tmp\corpus-worker\mods-<hash>.zip, which holds only those the folder of -Held lacks.
It also bundles the fork's commits the worker lacks into .tmp\corpus-worker\fork-<commit>.bundle: those after -Since,
the worker's fork commit, or the whole history for a first run. Git LFS files go as pointers, since the gates never
read them, and submodules go as commits the worker fetches from their public origins.
It prints the fork commit, the zip and the bundle (each only when the worker lacks something), and removes earlier
staged folders, zips and bundles. Invoke-RefitCorpusWorker.ps1 unpacks them and runs the corpus on the worker.

.PARAMETER ModDirectory
Penumbra's mod directory. Defaults to PROTEUS_MODS.

.PARAMETER Since
The fork commit the worker holds, so the bundle carries only the later commits.

.PARAMETER Held
The name of the mods-<hash> folder the worker holds; both names for two workers holding different ones. The zip then
holds only what one of them lacks. One this PC did not stage counts as empty, so the zip holds every file.

.PARAMETER Fork
Another checkout of the fork, such as a worktree, instead of .tmp\proteus-fork. It must be clean: a worker runs
commits only, so commit a change (locally is enough) before sending it.

.EXAMPLE
.\tools\Export-RefitCorpusInputs.ps1 -ModDirectory E:\ff14\mods -Since 23fcfc6a -Held mods-0123456789ab
#>
#Requires -Version 7.0
param(
    [string]$ModDirectory = $env:PROTEUS_MODS,
    [string]$Since,
    [string[]]$Held,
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

# What RefitCorpus.Garments, ModOutfits and the gates read. It skips mods Sorcha installed from fits (" on RueXB+"), and
# the models Proteus keeps inside a mod (Proteus\, meshvolume-backup), whose deep paths pass Windows' 260 characters on a
# worker. A model whose file name says nothing ("Top\top.mdl") is told by the game path meta.json serves it at.
$bodies = 'Rue+', 'RUEXB+', 'Eve', 'Tre', 'Tight&Firm-Gen3Body-Installer'
$servedModel = [regex]'"chara/equipment/e\d{4}/model/c0201e\d{4}_(?:top|dwn|sho)\.mdl"\s*:\s*("(?:[^"\\]|\\.)*")'
$mods = (Resolve-Path -LiteralPath $ModDirectory).Path
$files = foreach ($dir in Get-ChildItem -LiteralPath $mods -Directory) {
    if ($dir.Name -in $bodies) {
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
            foreach ($served in $servedModel.Matches([IO.File]::ReadAllText($meta))) {
                $path = Join-Path $dir.FullName ($served.Groups[1].Value | ConvertFrom-Json)
                if ([IO.File]::Exists($path)) {
                    Get-Item -LiteralPath $path
                }
            }
        }
    }
}
$taken = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$entries = @($files | Where-Object { $taken.Add($_.FullName) } | ForEach-Object {
        [pscustomobject]@{ Rel = [IO.Path]::GetRelativePath($mods, $_.FullName); File = $_; Stamp = $_.LastWriteTimeUtc.Ticks }
    })
# Where Invoke-RefitCorpus.ps1 looks for them. A checkout without Git LFS holds pointers of a few hundred bytes.
$entries += @('bibo_to_gen3_transfer.tif', 'gen3_to_bibo_transfer.tif' | ForEach-Object { Get-Item -LiteralPath (Join-Path $fork "Proteus\uvmaps\$_") } |
        ForEach-Object {
            if ($_.Length -lt 1MB) {
                throw "$($_.FullName) is a Git LFS pointer: run git lfs pull in that checkout."
            }
            [pscustomobject]@{ Rel = ".uvmaps\uvmaps\$($_.Name)"; File = $_; Stamp = '' }
        })
[string[]]$lines = $entries | ForEach-Object { "$($_.Rel)`t$($_.File.Length)`t$($_.Stamp)" }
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
# Kept after the folder is gone, to tell later what a worker holding it lacks.
[IO.File]::WriteAllLines("$staged.txt", $lines)

$zip = "$staged.zip"
if ([IO.File]::Exists($zip)) {
    [IO.File]::Delete($zip)
}
if (@($Held) -contains "mods-$hash" -and @($Held).Count -eq 1) {
    $zip = $null
}
else {
    # How many of the held folders have each file; without one, or with one not staged here, no file counts as held.
    $holding = @{}
    foreach ($list in $Held | Where-Object { $_ } | ForEach-Object { Join-Path $out "$_.txt" } | Where-Object { [IO.File]::Exists($_) }) {
        foreach ($line in [IO.File]::ReadAllLines($list)) {
            $holding[$line]++
        }
    }
    $lacks = @($lines | Where-Object { -not $Held -or $holding[$_] -ne $Held.Count })
    $archive = [IO.Compression.ZipFile]::Open($zip, 'Create')
    try {
        $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, "$staged.txt", 'files.txt', 'Fastest')
        foreach ($line in $lacks) {
            $rel = $line.Split("`t")[0]
            $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, (Join-Path $staged $rel), $rel.Replace('\', '/'), 'Fastest')
        }
    }
    finally {
        $archive.Dispose()
    }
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

Get-ChildItem -LiteralPath $out | Where-Object { $_.FullName -notin $staged, $zip, $bundle -and $_.Name -notlike 'mods-*.txt' } |
    ForEach-Object { if ($_.PSIsContainer) { [IO.Directory]::Delete($_.FullName, $true) } else { [IO.File]::Delete($_.FullName) } }

[pscustomobject]@{
    Commit     = $head
    Mods       = "mods-$hash"
    Zip        = $zip
    ZipSize    = if ($zip) { '{0:0} MB, {1} of {2} files' -f ((Get-Item -LiteralPath $zip).Length / 1MB), $lacks.Count, $entries.Count }
    Bundle     = $bundle
    BundleSize = if ($bundle) { '{0:0.0} MB' -f ((Get-Item -LiteralPath $bundle).Length / 1MB) }
} | Format-List
