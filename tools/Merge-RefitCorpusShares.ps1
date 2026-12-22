<#
.SYNOPSIS
Joins a refit corpus run split over several PCs into one run and compares it with the earlier ones.

.DESCRIPTION
Each PC runs Invoke-RefitCorpus.ps1 -Share on its part of the garments and leaves a run folder holding share.json, which
says what it ran. Once every share is copied into .tmp\refit-corpus, this checks that they are shares of the same run
(the same fork commit, mods folder, garments and gates), that together they hold every garment once, and moves their
results and sheets into one run folder, named as if one PC had run it all. It then deletes the share folders and hands
the run to Invoke-RefitCorpus.ps1 -Compare, whose exit code it returns. Shares that do not fit are left as they are.

.PARAMETER Runs
The share folders, by name in .tmp\refit-corpus or by path, split at commas.

.PARAMETER SelfCheck
Checks the joining on made-up shares in the temporary folder and touches no run.

.EXAMPLE
.\tools\Merge-RefitCorpusShares.ps1 20261222-150000-23fcfc6a-full-share0-5of10,20261222-150002-23fcfc6a-full-share6-9of10
#>
#Requires -Version 7.0
param(
    [Parameter(Position = 0)]
    [string[]]$Runs,
    [switch]$SelfCheck
)

$ErrorActionPreference = 'Stop'

# Joins the share folders and returns the joined run's folder; throws before touching any when they do not fit.
function Join-Shares([string[]]$Folders) {
    $shares = @(foreach ($folder in $Folders) {
            $info = Join-Path $folder 'share.json'
            if (-not (Test-Path -LiteralPath $info)) {
                throw "$folder is no share of a run: it holds no share.json."
            }
            Get-Content -LiteralPath $info -Raw | ConvertFrom-Json | Add-Member -NotePropertyName Folder -NotePropertyValue $folder -PassThru
        })
    foreach ($same in 'commit', 'mods', 'scope', 'garments', 'gates', 'of') {
        $values = @($shares.$same | Select-Object -Unique)
        if ($values.Count -ne 1) {
            throw "The shares are not of one run: their $same differ ($($values -join ', '))."
        }
    }
    $places = @($shares | ForEach-Object { $_.first..$_.last } | Sort-Object) -join ','
    $whole = (0..($shares[0].of - 1)) -join ','
    if ($places -ne $whole) {
        throw "The shares hold places $places of every $($shares[0].of) garments instead of each once."
    }

    $joined = @{}
    foreach ($file in $shares[0].gates -split ',') {
        $held = [System.Collections.Generic.HashSet[string]]::new()
        $lines = [System.Collections.Generic.List[string]]::new()
        foreach ($share in $shares) {
            $result = Join-Path $share.Folder $file
            if (-not (Test-Path -LiteralPath $result)) {
                throw "$($share.Folder) holds no ${file}: its run did not finish."
            }
            $header, $rows = [IO.File]::ReadAllLines($result)
            if ($lines.Count -eq 0) {
                $lines.Add($header)
            }
            foreach ($row in $rows) {
                # Mod, file and size name a fit.
                if (-not $held.Add(($row -split "`t")[1..3] -join "`t")) {
                    throw "Two shares hold the same fit in ${file}: the fork's commit does not know PROTEUS_CORPUS_SHARE, so each PC ran them all."
                }
                $lines.Add($row)
            }
        }
        $joined[$file] = $lines
    }

    $run = ($Folders | Sort-Object { Split-Path $_ -Leaf } | Select-Object -Last 1) -replace '-share[\dof-]+$'
    if (Test-Path -LiteralPath $run) {
        throw "$run is already there."
    }
    $null = New-Item -ItemType Directory -Path $run
    foreach ($file in $joined.Keys) {
        [IO.File]::WriteAllLines((Join-Path $run $file), $joined[$file])
    }
    foreach ($share in $shares) {
        Get-ChildItem -LiteralPath $share.Folder -Filter '*.png' | Move-Item -Destination $run -Force
        $log = Join-Path $share.Folder 'test.log'
        if (Test-Path -LiteralPath $log) {
            Move-Item -LiteralPath $log -Destination (Join-Path $run "test-$($share.first)-$($share.last).log")
        }
        Remove-Item -LiteralPath $share.Folder -Recurse -Force
    }
    $run
}

if ($SelfCheck) {
    $temp = Join-Path ([IO.Path]::GetTempPath()) "refit-shares-$([guid]::NewGuid().ToString('N'))"
    $make = {
        param([int]$First, [int]$Last, [string[]]$Fits, [string]$Mods = 'mods-a')
        $folder = Join-Path $temp "20260101-00000$First-abc-full-share$First-${Last}of3"
        $null = New-Item -ItemType Directory -Path $folder -Force
        @{ commit = 'abc'; mods = $Mods; scope = 'full'; garments = ''; gates = 'corpus.tsv'; first = $First; last = $Last; of = 3 } |
            ConvertTo-Json | Set-Content -LiteralPath (Join-Path $folder 'share.json')
        [IO.File]::WriteAllLines((Join-Path $folder 'corpus.tsv'), [string[]](@("result`tmod`tfile`tchest") + @($Fits | ForEach-Object { "ok`tm`t$_`tPuffy" })))
        Set-Content -LiteralPath (Join-Path $folder "$First.png") -Value ''
        $folder
    }
    $refuses = {
        param([string]$Because, [string[]]$Folders)
        $message = try { "joined into $(Join-Shares $Folders)" } catch { $_.Exception.Message }
        if ($message -notlike "*$Because*") {
            throw "Join-Shares should refuse with '$Because': $message"
        }
    }
    try {
        $one = & $make 0 1 'a', 'b'
        & $refuses 'instead of each once' $one
        & $refuses 'their mods differ' $one, (& $make 2 2 'c' 'mods-b')
        & $refuses 'the same fit' $one, (& $make 2 2 'b')
        $run = Join-Shares $one, (& $make 2 2 'c')
        $got = "$(Split-Path $run -Leaf): $((Import-Csv -LiteralPath (Join-Path $run 'corpus.tsv') -Delimiter "`t").file -join ''), $((Get-ChildItem -LiteralPath $temp -Recurse -Filter '*.png').Count) sheets, $((Get-ChildItem -LiteralPath $temp).Count) folder"
        $want = '20260101-000002-abc-full: abc, 2 sheets, 1 folder'
        if ($got -ne $want) {
            throw "Join-Shares gave '$got' instead of '$want'."
        }
    }
    finally {
        Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction Ignore
    }
    Write-Output 'The joining self-check passed.'
    return
}

$stored = Join-Path (Split-Path $PSScriptRoot -Parent) '.tmp\refit-corpus'
# pwsh -File hands a list over as one text.
$folders = @($Runs -split ',' | Where-Object { $_ } | ForEach-Object { (Get-Item -LiteralPath ($(if ([IO.Path]::IsPathRooted($_)) { $_ } else { Join-Path $stored $_ }))).FullName })
if ($folders.Count -lt 2) {
    throw 'Pass every share of the run.'
}
& (Join-Path $PSScriptRoot 'Invoke-RefitCorpus.ps1') -Compare (Join-Shares $folders)
exit $LASTEXITCODE
