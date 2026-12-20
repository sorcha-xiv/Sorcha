<#
.SYNOPSIS
Runs the Proteus fork's corpus gates for Rue+ tops and bottoms and says what changed since an earlier run.

.DESCRIPTION
The gates (in .tmp\proteus-fork) refit the installed Rue+ garments onto RueXB+ and count the skin showing through the
cloth against the author's own model on Rue+:
  Tops     RueTopsCorpusLocalTests: onto Small, Puffy and Puffy+Buff, near the nipples;
  Bottoms  RueBottomsCorpusLocalTests: onto Gen A, Gen B and Gen C, near the crotch, standing and with the thighs
           turned (a stride, the legs spread, seated). A fit fails on the pose that shows the most past its author's.
This builds the fork's tests into bin\refit-qa, so the Proteus build the game has loaded stays untouched, runs the
gates one after the other, and leaves in .tmp\refit-corpus\<time>-<fork commit>-<full|quick|some>\:
  corpus.tsv   the tops, one line per fit: result (ok, FAIL or refused), mod, file, chest, skin pixels shown, the
               author's, and the seconds the refit took, a hash of the fitted model and the seconds of each stage;
  bottoms.tsv  the bottoms, the same with legs for chest, then the pose the counts are of and every pose's count
               beside the author's;
  *.png        one sheet per garment: its author's model on Rue+, then its fit onto each size (skin pink, cloth
               blue). A top's row is its chest from three angles; a bottom's is its crotch from the front, from
               underneath and from behind, pose after pose, the counted skin in red. A failing garment's name starts
               with FAIL-. Read these for what a count cannot tell: a nipple pressed into a pit, or a breast the
               cloth leaves bare;
  test.log     the test run's own output.
The whole corpus leaves about 300 MB of sheets, so every run deletes the sheets of runs over a week old; their result
files stay to compare with.
It then compares each gate with the newest earlier run that holds every fit of this one, and lists the fits that
newly fail, are fixed, are now refused or no longer are, or show over 20 px more or less skin, and says how many fitted
models differ: none, for a change meant to leave every fit as it was. Without such a run it lists the failing fits. The
exit code is 1 when a fit newly fails, got worse or is now refused.

.PARAMETER ModDirectory
Penumbra's mod directory, where the garments and both body mods are installed. Defaults to PROTEUS_MODS.

.PARAMETER Quick
Only the reference garments below (60 fits of tops and 27 of bottoms, about 2 minutes instead of 8): run it after
every change to the refit, and the whole corpus before a push.

.PARAMETER Only
Only the garments whose "<mod>/<path inside it>" contains one of these parts, split at '|' (the gates'
PROTEUS_CORPUS_MODS): 'lotus dust' or 'confession|sloppy fiend/top/rue m/'. Also -Tops.

.PARAMETER Gate
Only Tops or only Bottoms, instead of both.

.PARAMETER Against
The earlier run to compare with (a folder of .tmp\refit-corpus, by name or path) instead of the newest that fits.

.PARAMETER Fork
Another checkout of the fork to test, such as a worktree, instead of .tmp\proteus-fork. Its runs go to
.tmp\refit-corpus-<its folder's name>, so a run of the fork itself never takes one of them to compare with; name a run of
the fork with -Against and its full path.

.PARAMETER AtOnce
How many fits run at once (the gate's PROTEUS_CORPUS_PARALLEL) instead of three quarters of the processors.

.PARAMETER SelfCheck
Checks the comparison on made-up rows and runs nothing.

.EXAMPLE
.\tools\Invoke-RefitCorpus.ps1 -ModDirectory D:\mods -Quick
.\tools\Invoke-RefitCorpus.ps1 -ModDirectory D:\mods
.\tools\Invoke-RefitCorpus.ps1 -ModDirectory D:\mods -Only 'lotus dust'
.\tools\Invoke-RefitCorpus.ps1 -ModDirectory D:\mods -Only 'ivette' -Gate Bottoms
#>
#Requires -Version 7.0
param(
    [string]$ModDirectory = $env:PROTEUS_MODS,
    [switch]$Quick,
    [Alias('Tops')]
    [string]$Only,
    [ValidateSet('Tops', 'Bottoms')]
    [string[]]$Gate = @('Tops', 'Bottoms'),
    [string]$Against,
    [string]$Fork,
    [int]$AtOnce,
    [switch]$SelfCheck
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$fork = if ($Fork) { (Resolve-Path -LiteralPath $Fork).Path } else { Join-Path $root '.tmp\proteus-fork' }
$runs = Join-Path $root ('.tmp\refit-corpus' + $(if ($Fork) { '-' + (Split-Path $fork -Leaf) }))
# The gates' own tolerance: a fit fails more than this many skin pixels past its author's model.
$tolerance = 20
# Each gate's test class, its result file and that file's size column.
$gates = @{
    Tops    = @{ Test = 'RueTopsCorpusLocalTests'; File = 'corpus.tsv'; Size = 'chest' }
    Bottoms = @{ Test = 'RueBottomsCorpusLocalTests'; File = 'bottoms.tsv'; Size = 'legs' }
}

# One garment per kind of outcome seen on the whole corpus, so a change to the refit shows within minutes. Each part ends
# at the option's folder, which keeps "rue m" from also taking "rue m - no fishnet". Tops first, then bottoms.
$reference = @(
    # Passing since the press reads the areola's rim; the report that started the gate (two tops).
    'Justice - Lotus Dust/'
    # Its body named only in its description; passing since the press reads skin past a fold of its coarse dress.
    '[Pocky] Laced in Leather/install/dress/'
    # Tops made for a flat chest, passing since the press redoes a nipple left through the cloth.
    'Rising Star/files/top - underkeep surcoat of fending/masc - rue - flat/'
    "Virgin Slayer for YAS/files/dress - taoist's shirt/masc flat rue/"
    # Never failed: must stay so.
    "Lith's Hellbound - Rue, LaRue/top size/rue medium/"
    # Got worse onto Puffy+Buff when the others were fixed.
    'Sloppy Fiend- Rue SML/top/rue m/'
    # Already failing, and got worse once the press read skin past a fold (the fix for Laced in Leather).
    "Cultist - Confession/p1/top - valentione emissary's ruffled dress/large rue/"
    "Cultist - Confession/p1/top - valentione emissary's ruffled dress/large rue buff/"
    "Cultist - Confession/p1/top - valentione emissary's ruffled dress/medium rue buff/"
    '/p2/top options/rue m/'
    # Failing onto Puffy and Puffy+Buff, the largest of each mod.
    'Sloppy Fiend- Rue SML/top/rue s - no pasty/'
    "Cultist - Confession/p1/top - valentione emissary's ruffled dress/small rue/"
    'Rising Star/files/top - underkeep surcoat of fending/rue - small/'
    '/p2/top options/rue l/'
    'Edin/size/rue s/'
    "Koneko's Spring Ribbon Rue+ YAS/files/rue sizes with yas (og mod required)/smol mcgriddle/"
    'Industrial Shift for YAB & Rue v1.0/top size/rue medium/'
    'Belaya Academia __ Outfit/top/rue s/'
    # Passes by its count, yet the cloth leaves Puffy's breast bare and the nipple pressed into a pit: read its sheet.
    "Cultist - Confession/p1/top - valentione emissary's ruffled dress/masc flat rue/"
    # Panties whose skin came over the front of the gusset once the legs moved; the report that started the bottoms gate.
    "Ivette Bra & Panties/p1/emperor's set - bottom shape/yiggle - rue wc/"
    # Never failed, in any pose: must stay so.
    'Frankie V2/bottom sizes/lavarue/'
    'Industrial Shift for YAB & Rue v1.0/shorts model/rue skull crushers/'
    # The author's own model shows far more than any fit.
    'Rising Star/files/legs - underkeep trousers of fending/plump - rue/'
    # Passing onto Gen A; Gen B and Gen C stand past the gusset with the legs spread.
    'Dark Romance - HD textures/Legs - Thavnairian Tights/Skull Rue/'
    # Failing standing (thigh straps sunk into the other thigh), seated, and with the legs spread.
    'Hanzo Dojo - xICanFixThatx Panties/Body Type/Rue wc/'
    "Virgin Slayer for YAS/files/legs - taoist's slops/masc rue/"
    'Corvette, Outfit/panties/rue wc/'
    'Sloppy Fiend- Rue SML/bottoms/rue wc - no fishnet/'
)

function Get-RowKey($Row, [string]$Size) {
    "$($Row.mod)`t$($Row.file)`t$($Row.$Size)"
}

# A fit as the lists name it; a bottom's with the pose its counts are of.
function Get-FitName($Row, [string]$Size) {
    '{0} / {1} -> {2}{3}' -f $Row.mod, ($Row.file -replace '/chara/.*$'), $Row.$Size, $(if ($Row.pose) { ", $($Row.pose)" })
}

# What happened to each fit both runs hold; fits that stayed within the tolerance are left out.
function Compare-RefitRuns([object[]]$Before, [object[]]$After, [string]$Size) {
    $earlier = @{}
    foreach ($row in $Before) {
        $earlier[(Get-RowKey $row $Size)] = $row
    }
    foreach ($row in $After) {
        $was = $earlier[(Get-RowKey $row $Size)]
        if (-not $was) {
            continue
        }
        $change = if ($row.result -eq $was.result) {
            if ($row.result -eq 'refused') { $null }
            elseif ([int]$row.shown - [int]$was.shown -gt $tolerance) { 'worse' }
            elseif ([int]$was.shown - [int]$row.shown -gt $tolerance) { 'better' }
        }
        elseif ($row.result -eq 'FAIL') { 'newly failing' }
        elseif ($row.result -eq 'refused') { 'now refused' }
        elseif ($was.result -eq 'FAIL') { 'fixed' }
        else { 'no longer refused' }
        if ($change) {
            [pscustomobject]@{
                Change = $change
                Before = $was.shown
                After  = $row.shown
                Fit    = Get-FitName $row $Size
            }
        }
    }
}

if ($SelfCheck) {
    $row = { param($result, $file, $shown) [pscustomobject]@{ result = $result; mod = 'm'; file = "$file/chara/x.mdl"; chest = 'Puffy'; shown = $shown; author = 0 } }
    $before = @((& $row 'ok' 'a' 0), (& $row 'FAIL' 'b' 100), (& $row 'FAIL' 'c' 100), (& $row 'ok' 'd' 5), (& $row 'FAIL' 'e' 90), (& $row 'refused' 'f' ''), (& $row 'FAIL' 'g' 90), (& $row 'ok' 'h' 0))
    $after = @((& $row 'FAIL' 'a' 40), (& $row 'ok' 'b' 3), (& $row 'FAIL' 'c' 130), (& $row 'ok' 'd' 9), (& $row 'refused' 'e' ''), (& $row 'ok' 'f' 2), (& $row 'FAIL' 'g' 60), (& $row 'ok' 'i' 0))
    $got = (Compare-RefitRuns $before $after 'chest' | ForEach-Object { '{0}={1}' -f ($_.Fit -replace '^m / | -> Puffy$'), $_.Change }) -join ', '
    $want = 'a=newly failing, b=fixed, c=worse, e=now refused, f=no longer refused, g=better'
    if ($got -ne $want) {
        throw "Compare-RefitRuns gave '$got' instead of '$want'."
    }
    Write-Output 'The comparison self-check passed.'
    return
}

if ($Quick -and $Only) {
    throw 'Use -Quick or -Only, not both.'
}
if (-not (Test-Path -LiteralPath (Join-Path $fork '.git'))) {
    throw "No Proteus fork checkout at $fork."
}
if (-not $ModDirectory -or -not (Test-Path -LiteralPath $ModDirectory)) {
    throw "Pass Penumbra's mod directory as -ModDirectory, or set PROTEUS_MODS to it."
}

$filter = if ($Quick) { $reference -join '|' } else { $Only }
$scope = if ($Quick) { 'quick' } elseif ($Only) { 'some' } else { 'full' }
$commit = & git -C $fork rev-parse --short=8 HEAD
$changed = if (& git -C $fork status --porcelain) { '+changes' } else { '' }
$run = Join-Path $runs ('{0}-{1}{2}-{3}' -f (Get-Date -Format 'yyyyMMdd-HHmmss'), $commit, $changed, $scope)
$null = New-Item -ItemType Directory -Path $run -Force
Get-ChildItem -LiteralPath $runs -Directory | Where-Object LastWriteTime -lt (Get-Date).AddDays(-7) |
    ForEach-Object { Get-ChildItem -LiteralPath $_.FullName -Filter '*.png' | Remove-Item -Force }
$log = Join-Path $run 'test.log'
$started = Get-Date
$saved = $env:PROTEUS_MODS, $env:PROTEUS_RENDERS, $env:PROTEUS_CORPUS_MODS, $env:PROTEUS_CORPUS_PARALLEL, $env:DOTNET_gcServer
try {
    # Many refits at once allocate into one heap: with the default collector they spent over a third of their time
    # stopped for each other's collections (45 fits, 12 at once: 1099 s of refits, 671 s with the server collector).
    $env:DOTNET_gcServer = '1'
    $env:PROTEUS_MODS = $ModDirectory
    $env:PROTEUS_RENDERS = $run
    $env:PROTEUS_CORPUS_MODS = $filter
    if ($AtOnce -gt 0) {
        $env:PROTEUS_CORPUS_PARALLEL = $AtOnce
    }
    Push-Location -LiteralPath $fork
    try {
        # A gate fails while any fit fails, so the outcome is read from its result file, not from the exit code.
        $tests = ($Gate | ForEach-Object { "FullyQualifiedName~$($gates[$_].Test)" }) -join '|'
        & dotnet test Proteus.Tests/Proteus.Tests.csproj -c Release '-p:BaseOutputPath=bin\refit-qa\' --filter $tests *> $log
    }
    finally {
        Pop-Location
    }
}
finally {
    $env:PROTEUS_MODS, $env:PROTEUS_RENDERS, $env:PROTEUS_CORPUS_MODS, $env:PROTEUS_CORPUS_PARALLEL, $env:DOTNET_gcServer = $saved
}

Write-Output ('The run took {0:0.0} min. Sheets and results are in {1}' -f ((Get-Date) - $started).TotalMinutes, $run)
$regressed = $false
foreach ($name in $Gate) {
    $file = $gates[$name].File
    $size = $gates[$name].Size
    $result = Join-Path $run $file
    if (-not (Test-Path -LiteralPath $result)) {
        Get-Content -LiteralPath $log -Tail 30
        throw "The $name gate left no result: the build failed. Its output is $log."
    }
    $rows = @(Import-Csv -LiteralPath $result -Delimiter "`t")
    if ($rows.Count -eq 0) {
        Write-Output "${name}: no garment matched."
        continue
    }
    $failing = @($rows | Where-Object result -eq 'FAIL')
    Write-Output ('{0}: {1} fits of {2} garments, {3} failing, {4} refused.' -f $name, $rows.Count,
        @($rows | ForEach-Object { "$($_.mod)`t$($_.file)" } | Select-Object -Unique).Count, $failing.Count,
        @($rows | Where-Object result -eq 'refused').Count)

    $baseline = if ($Against) {
        Get-Item -LiteralPath ($(if ([IO.Path]::IsPathRooted($Against)) { $Against } else { Join-Path $runs $Against }))
    }
    else {
        $keys = @($rows | ForEach-Object { Get-RowKey $_ $size })
        Get-ChildItem -LiteralPath $runs -Directory | Where-Object FullName -ne $run | Sort-Object Name -Descending | Where-Object {
            $earlier = Join-Path $_.FullName $file
            if (-not (Test-Path -LiteralPath $earlier)) {
                return $false
            }
            $held = [System.Collections.Generic.HashSet[string]]::new([string[]]@(Import-Csv -LiteralPath $earlier -Delimiter "`t" | ForEach-Object { Get-RowKey $_ $size }))
            -not ($keys | Where-Object { -not $held.Contains($_) })
        } | Select-Object -First 1
    }
    if (-not $baseline -or -not (Test-Path -LiteralPath (Join-Path $baseline.FullName $file))) {
        Write-Output '  No earlier run holds these fits, so nothing is compared; the failing fits follow.'
        $failing | ForEach-Object { '  {0}: {1} px [author {2} px]' -f (Get-FitName $_ $size), $_.shown, $_.author }
        continue
    }
    $before = @(Import-Csv -LiteralPath (Join-Path $baseline.FullName $file) -Delimiter "`t")
    # A change meant to leave every fit as it was (a faster refit) is checked by the fitted models themselves.
    $hashes = @{}
    foreach ($row in $before) {
        if ($row.hash) {
            $hashes[(Get-RowKey $row $size)] = $row.hash
        }
    }
    $hashed = @($rows | Where-Object { $_.hash -and $hashes[(Get-RowKey $_ $size)] })
    $differ = if ($hashed.Count -gt 0) {
        ' {0} of {1} fitted models differ.' -f @($hashed | Where-Object { $_.hash -ne $hashes[(Get-RowKey $_ $size)] }).Count, $hashed.Count
    }
    $changes = @(Compare-RefitRuns $before $rows $size)
    if ($changes.Count -eq 0) {
        Write-Output "  Against $($baseline.Name): no fit changed its result or moved by more than $tolerance px.$differ"
        continue
    }
    Write-Output "  Against $($baseline.Name):$differ"
    $changes | Sort-Object Change, Fit | ForEach-Object { '  {0,-17} {1,4} -> {2,4} px  {3}' -f $_.Change, $_.Before, $_.After, $_.Fit }
    if ($changes | Where-Object Change -in 'newly failing', 'worse', 'now refused') {
        $regressed = $true
    }
}
# Every way out sets the exit code, which would otherwise stay the gates' own.
exit [int]$regressed
