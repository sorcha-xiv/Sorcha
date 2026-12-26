<#
.SYNOPSIS
Joins the corpus runs of a random refit sample and counts, per body, how its mods fit and which faults they share.

.DESCRIPTION
Reads the sample New-RefitSample.ps1 drew and the runs of it (one folder per batch, as a worker leaves them), and writes
into the sample's folder:
  results.tsv  one line per fit: its body, whether its mod is new or installed, whether that body is the one the mod was
               drawn for, its result, and the pixels it shows past its author's model;
  groups.tsv   the faults by kind, place and body, those hitting the most mods first: how many mods and fits, the median and
               worst size past the author's, and the fit showing the most;
  tables.md    both as tables, with the same counts of a run on the installed library beside them.
A fit counted by several runs takes the newest. Only fits of the body a mod was drawn for count in the tables; those of a
mod's other bodies stay in results.tsv.
"Past the author's" is what the outfits gate adds up over every view and fault past its tolerance, and in the tops and
bottoms gates the fit's skin pixels less its author's. The two are not on one scale: an outfit's faults show in many views.
A fit is "refused" when its own garment is; a refused second piece of an outfit is a fault group of its own.
The gates give no count of the author's own creases and teeth, so a fit counts as creased or toothed when it has more than
nine in ten of the library's fits of that gate.

.PARAMETER Runs
The folder holding the batches' run folders.

.PARAMETER Fork
The fork checkout whose gates say which body a garment is of (Get-RefitGarments.ps1).

.PARAMETER Library
A run folder of the whole installed library, to compare with.

.PARAMETER ModDirectory
Penumbra's mod directory, for the bodies of the library's garments.

.PARAMETER SelfCheck
Checks the counting on made-up rows and writes nothing.

.EXAMPLE
.\tools\Get-RefitSampleReport.ps1 -Fork .tmp\proteus-fork-sample -Library .tmp\refit-corpus\20261224-225755-256f447a-full -ModDirectory E:\ff14\mods
#>
#Requires -Version 7.4
param(
    [string]$Sample,
    [string]$Runs,
    [string]$Fork,
    [string]$Library,
    [string]$ModDirectory = $env:PROTEUS_MODS,
    [switch]$SelfCheck
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$gates = [ordered]@{ Tops = 'corpus.tsv', 'chest'; Bottoms = 'bottoms.tsv', 'legs'; Outfits = 'outfits.tsv', 'chest' }
$bodies = 'Bibo+', 'YAB', 'Rue+', 'Tre', 'Gen3', 'Eve'

# The middle value, the lower of two.
function Get-Median([double[]]$Values) {
    if ($Values.Count) { ($Values | Sort-Object)[[Math]::Floor(($Values.Count - 1) / 2)] }
}

# A run's fits as one kind of row, whichever gate they come from.
function Read-Run([string]$Folder) {
    foreach ($gate in $gates.Keys) {
        $file, $size = $gates[$gate]
        $path = Join-Path $Folder $file
        if (-not (Test-Path -LiteralPath $path)) {
            continue
        }
        foreach ($row in Import-Csv -LiteralPath $path -Delimiter "`t") {
            $past = if ($row.result -eq 'refused') { $null } elseif ($gate -eq 'Outfits') { [int]$row.shown } else { [Math]::Max(0, [int]$row.shown - [int]$row.author) }
            [pscustomobject]@{
                Gate = $gate; Mod = $row.mod; File = $row.file; Size = $row.$size; Result = $row.result; Past = $past; Author = [int]$row.author
                Creases = $row.creases; Teeth = $row.teeth; Seconds = $row.seconds; Pose = "$($row.pose)"; Faults = "$($row.faults)"; Crumpled = $row.crumpled
                Message = $row.message; Hash = $row.hash; Run = Split-Path $Folder -Leaf
            }
        }
    }
}

# The faults of one fit, one per kind and place, with the most pixels past the author's that one view of it shows.
function Get-Faults($Row, $Limits) {
    if ($Row.Result -eq 'refused') {
        $kind = if ($Row.Message -match '^\w+Exception: ') { 'crash' } else { 'refused' }
        # Without the sizes it names, which differ from mod to mod.
        $why = ($Row.Message -split ' / Refitted')[0] -replace ' \(Ambiguous:.*?\)', ' (ambiguous)' -replace '\d+([.,]\d+)?', '#'
        return [pscustomobject]@{ Kind = $kind; Place = $why; Past = 0; Where = '' }
    }
    $found = [ordered]@{}
    if ($Row.Gate -eq 'Outfits') {
        # An outfit counts as fitted when its first piece is; another piece the refit refused is worn as made.
        $kept = switch -Regex ($Row.Message) {
            'Could not tell which (_\w+) size' { "another piece kept as made: its $($Matches[1]) size was not told"; break }
            'It carries no body skin' { 'another piece kept as made: no skin tells its legs'; break }
        }
        if ($kept) {
            $found['kept'] = [pscustomobject]@{ Kind = 'refused'; Place = $kept; Past = 0; Where = '' }
        }
        foreach ($fault in [regex]::Matches($Row.Faults, '(?<kind>[a-z ]+) (?<now>\d+)/(?<was>\d+) px, (?<place>[^,;]+), (?<side>[^,;]+)(?:, other skin)?, largest \d+ px at (?<at>-?\d+ -?\d+ -?\d+)')) {
            $kind, $place = $fault.Groups['kind'].Value.Trim(), $fault.Groups['place'].Value
            $more = [int]$fault.Groups['now'].Value - [int]$fault.Groups['was'].Value
            if (-not $found["$kind|$place"] -or $found["$kind|$place"].Past -lt $more) {
                $found["$kind|$place"] = [pscustomobject]@{ Kind = $kind; Place = $place; Past = $more; Where = "$($fault.Groups['side'].Value), at $($fault.Groups['at'].Value)" }
            }
        }
    }
    elseif ($Row.Result -eq 'FAIL') {
        $place = if ($Row.Gate -eq 'Tops') { 'nipples' } else { "crotch, $($Row.Pose)" }
        $found['skin'] = [pscustomobject]@{ Kind = 'skin through cloth'; Place = $place; Past = $Row.Past; Where = '' }
    }
    foreach ($bend in 'Creases', 'Teeth') {
        if ("$($Row.$bend)" -match '^\d+$' -and [int]$Row.$bend -gt $Limits["$($Row.Gate) $bend"]) {
            $found[$bend] = [pscustomobject]@{ Kind = $bend.ToLowerInvariant(); Place = "$($Row.Gate.ToLowerInvariant())"; Past = [int]$Row.$bend; Where = $Row.Crumpled }
        }
    }
    $found.Values
}

function Get-Groups($Rows, $Limits) {
    $all = foreach ($row in $Rows) {
        foreach ($fault in Get-Faults $row $Limits) {
            [pscustomobject]@{ Key = "$($fault.Kind)|$($fault.Place)|$($row.Body)"; Row = $row; Fault = $fault }
        }
    }
    $all | Group-Object Key | ForEach-Object {
        $worst = $_.Group | Sort-Object { $_.Fault.Past } -Descending | Select-Object -First 1
        [pscustomobject]@{
            Kind = $worst.Fault.Kind; Place = $worst.Fault.Place; Body = $worst.Row.Body
            Mods = @($_.Group.Row.Mod | Select-Object -Unique).Count; New = @(($_.Group.Row | Where-Object Source -eq 'new').Mod | Select-Object -Unique).Count; Fits = $_.Count
            Median = Get-Median $_.Group.Fault.Past; Worst = $worst.Fault.Past
            Example = "$($worst.Row.Mod) / $($worst.Row.File -replace '/chara/.*$') -> $($worst.Row.Size)"; Where = $worst.Fault.Where
        }
    } | Sort-Object @{ Expression = 'Mods'; Descending = $true }, @{ Expression = 'Median'; Descending = $true }, Kind, Place, Body
}

# One line per body and source: how many mods, fits and results, and how far past the author's.
function Get-Counts($Rows) {
    foreach ($body in $bodies) {
        foreach ($source in 'new', 'installed') {
            $of = @($Rows | Where-Object { $_.Body -eq $body -and $_.Source -eq $source })
            if ($of.Count -eq 0) {
                continue
            }
            $fitted = @($of | Where-Object Result -ne 'refused')
            $mods = @($of | Group-Object Mod)
            [pscustomobject]@{
                Body = $body; Source = $source; Mods = $mods.Count; Fits = $of.Count; Ok = @($of | Where-Object Result -eq 'ok').Count
                Failing = @($of | Where-Object Result -eq 'FAIL').Count; Refused = @($of | Where-Object Result -eq 'refused').Count
                Median = Get-Median $fitted.Past; Worst = ($fitted.Past | Measure-Object -Maximum).Maximum
                # Each mod by its middle fit, so a mod of fifty sizes weighs as much as one of two.
                MedianByMod = Get-Median @($mods | ForEach-Object { Get-Median @($_.Group | Where-Object Result -ne 'refused').Past } | Where-Object { $null -ne $_ })
                ModsAllOk = @($mods | Where-Object { -not ($_.Group | Where-Object Result -ne 'ok') }).Count
            }
        }
    }
}

function ConvertTo-Table($Rows, [string[]]$Columns) {
    "| $($Columns -join ' | ') |"
    "| $(($Columns | ForEach-Object { '---' }) -join ' | ') |"
    foreach ($row in $Rows) {
        "| $(($Columns | ForEach-Object { "$($row.$_)".Replace('|', '/') }) -join ' | ') |"
    }
}

if ($SelfCheck) {
    $row = { param($Body, $Source, $Mod, $Gate, $Result, $Past, $Faults = '', $Creases = 5, $Message = '') [pscustomobject]@{ Body = $Body; Source = $Source; Mod = $Mod; Gate = $Gate; File = 'a/chara/x'; Size = 'S'; Result = $Result; Past = $Past; Pose = 'sit'; Faults = $Faults; Creases = $Creases; Teeth = ''; Crumpled = ''; Message = $Message } }
    $hole = 'hole 100/10 px, waist, left behind, largest 9 px at 1 -2 3; hole 50/0 px, waist, front, other skin, largest 9 px at 1 2 3; skin through cloth 40/0 px, chest from below, back, largest 5 px at 0 0 0'
    $rows = @((& $row 'YAB' 'new' 'm' 'Outfits' 'FAIL' 170 $hole), (& $row 'YAB' 'new' 'm' 'Outfits' 'ok' 0), (& $row 'YAB' 'new' 'n' 'Outfits' 'FAIL' 30 'hole 30/0 px, waist, back, largest 9 px at 1 2 3' 50),
        (& $row 'Eve' 'new' 'q' 'Outfits' 'ok' 0 '' 5 'Refitted x. / It carries no body skin to read the legs it was made on from; name the size.'),
        (& $row 'YAB' 'installed' 'o' 'Outfits' 'refused' $null '' '' 'Could not tell which size (Ambiguous: A or B); name it. / Refitted x'), (& $row 'Rue+' 'new' 'p' 'Bottoms' 'FAIL' 25), (& $row 'Rue+' 'new' 'p' 'Bottoms' 'ok' 0))
    $limits = @{ 'Outfits Creases' = 20; 'Outfits Teeth' = 20; 'Bottoms Creases' = 20; 'Bottoms Teeth' = 20 }
    $got = (Get-Groups $rows $limits | ForEach-Object { "$($_.Kind)/$($_.Place)/$($_.Body)=$($_.Mods),$($_.Fits),$($_.Median),$($_.Worst)" }) -join '; '
    $want = 'hole/waist/YAB=2,2,30,90; creases/outfits/YAB=1,1,50,50; skin through cloth/chest from below/YAB=1,1,40,40; skin through cloth/crotch, sit/Rue+=1,1,25,25; refused/another piece kept as made: no skin tells its legs/Eve=1,1,0,0; refused/Could not tell which size (ambiguous); name it./YAB=1,1,0,0'
    if ($got -ne $want) {
        throw "The groups gave '$got' instead of '$want'."
    }
    $got = (Get-Counts $rows | ForEach-Object { "$($_.Body) $($_.Source) $($_.Mods) $($_.Fits) $($_.Ok) $($_.Failing) $($_.Refused) $($_.Median) $($_.Worst) $($_.MedianByMod) $($_.ModsAllOk)" }) -join '; '
    $want = 'YAB new 2 3 1 2 0 30 170 0 0; YAB installed 1 1 0 0 1    0; Rue+ new 1 2 1 1 0 0 25 0 0; Eve new 1 1 1 0 0 0 0 0 1'
    if ($got -ne $want) {
        throw "The counts gave '$got' instead of '$want'."
    }
    Write-Output 'The report self-check passed.'
    return
}

if (-not $Fork -or -not $Library -or -not $ModDirectory) {
    throw 'Pass -Fork, -Library and -ModDirectory.'
}
$Sample = if ($Sample) { (Resolve-Path -LiteralPath $Sample).Path } else { Join-Path $root '.tmp\refit-sample' }
$Runs = if ($Runs) { (Resolve-Path -LiteralPath $Runs).Path } else { Join-Path $root '.tmp\refit-corpus-sample' }
$manifest = Get-Content -LiteralPath (Join-Path $Sample 'manifest.json') -Raw | ConvertFrom-Json
$sampled = @{}
foreach ($mod in $manifest.mods | Where-Object state -eq 'sampled') {
    $sampled[$mod.folder] = $mod
}

# Which body each garment is of, as the gates read it.
function Get-BodyMap([string]$Folder, [string[]]$Mod) {
    $map = @{}
    foreach ($garment in & (Join-Path $PSScriptRoot 'Get-RefitGarments.ps1') -ModDirectory $Folder -Fork $Fork -Mod $Mod) {
        $map["$($garment.Gate)|$($garment.Mod)|$($garment.File)"] = $garment.Body
    }
    $map
}

$libraryFits = @(Read-Run $Library)
$map = Get-BodyMap $ModDirectory
foreach ($row in $libraryFits) {
    $row | Add-Member -NotePropertyMembers @{ Body = $map["$($row.Gate)|$($row.Mod)|$($row.File)"]; Source = 'installed'; Drawn = $true }
}
$limits = @{}
foreach ($gate in $gates.Keys) {
    foreach ($bend in 'Creases', 'Teeth') {
        $values = @($libraryFits | Where-Object { $_.Gate -eq $gate -and "$($_.$bend)" -match '^\d+$' } | ForEach-Object { [int]$_.$bend } | Sort-Object)
        $limits["$gate $bend"] = if ($values.Count) { $values[[Math]::Floor(($values.Count - 1) * 0.9)] } else { [int]::MaxValue }
    }
}

$map = Get-BodyMap (Join-Path $Sample 'mods') @($sampled.Keys)
$fits = [ordered]@{}
foreach ($run in Get-ChildItem -LiteralPath $Runs -Directory | Sort-Object Name) {
    foreach ($row in Read-Run $run.FullName | Where-Object { $sampled.ContainsKey($_.Mod) }) {
        $garment = "$($row.Gate)|$($row.Mod)|$($row.File)"
        $row | Add-Member -NotePropertyMembers @{ Body = $map[$garment]; Source = $sampled[$row.Mod].source; Drawn = $map[$garment] -eq $sampled[$row.Mod].body }
        $fits["$garment|$($row.Size)"] = $row
    }
}
$rows = @($fits.Values)
$drawn = @($rows | Where-Object Drawn)
$columns = 'Body', 'Source', 'Drawn', 'Gate', 'Mod', 'File', 'Size', 'Result', 'Past', 'Author', 'Creases', 'Teeth', 'Seconds', 'Pose', 'Faults', 'Crumpled', 'Message', 'Hash', 'Run'
$rows | Select-Object $columns | Export-Csv -LiteralPath (Join-Path $Sample 'results.tsv') -Delimiter "`t" -UseQuotes AsNeeded
$groups = @(Get-Groups $drawn $limits)
$groups | Export-Csv -LiteralPath (Join-Path $Sample 'groups.tsv') -Delimiter "`t" -UseQuotes AsNeeded
$shown = 'Body', 'Source', 'Mods', 'Fits', 'Ok', 'Failing', 'Refused', 'Median', 'Worst', 'MedianByMod', 'ModsAllOk'
$missing = @($sampled.Keys | Where-Object { $_ -notin $drawn.Mod } | Sort-Object)
@(
    '# Counts of the random refit sample', '', "Seed $($manifest.seed), index of $($manifest.index.date), fork $($manifest.fork.Substring(0, 8)).", '',
    '## The sample', ''; ConvertTo-Table (Get-Counts $drawn) $shown; ''
    "## The installed library ($(Split-Path $Library -Leaf))", ''; ConvertTo-Table (Get-Counts $libraryFits) $shown; ''
    '## Fault groups', '', "Creases and teeth count past the library's 90th percentile: $(($limits.Keys | Sort-Object | ForEach-Object { "$_ $($limits[$_])" }) -join ', ').", ''
    ConvertTo-Table ($groups | Select-Object -First 60) @('Kind', 'Place', 'Body', 'Mods', 'New', 'Fits', 'Median', 'Worst', 'Example', 'Where'); ''
    '## Sampled mods without a result', ''; $(if ($missing) { $missing | ForEach-Object { "- $_ ($($sampled[$_].body))" } } else { 'None.' })
) | Set-Content -LiteralPath (Join-Path $Sample 'tables.md')
"$($drawn.Count) fits of $(@($drawn.Mod | Select-Object -Unique).Count) of $($sampled.Count) sampled mods, and $($rows.Count - $drawn.Count) of their other bodies. $($groups.Count) fault groups."
if ($missing) {
    "No result yet: $($missing -join '; ')"
}
