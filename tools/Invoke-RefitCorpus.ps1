<#
.SYNOPSIS
Runs the Proteus fork's corpus gates and says what changed since an earlier run; with -Inspect, lists one mod's faults.

.DESCRIPTION
The gates (in .tmp\proteus-fork) refit the installed garments onto RueXB+ and count what shows wrong against the
author's own model:
  Tops     RueTopsCorpusLocalTests: onto Small, Puffy and Puffy+Buff, near the nipples;
  Bottoms  RueBottomsCorpusLocalTests: onto Gen A, Gen B and Gen C, near the crotch, standing and with the thighs
           turned (a stride, the legs spread, seated). A fit fails on the pose that shows the most past its author's;
  Outfits  OutfitsCorpusLocalTests: the tops, legs and shoes of mods made on Eve, Gen3, Tre, Bibo+ or YAB, worn together, onto
           Small and Puffy+Buff, all round and from below. Counts holes, skin through the cloth and cloth under the
           skin; a fit fails on any view showing more of one than the author's.
Tops and Bottoms take Rue+ garments. This builds the fork's tests into bin\refit-qa, so the Proteus build the game has
loaded stays untouched, runs the gates one after the other, and leaves in .tmp\refit-corpus\<time>-<fork commit>-<full|quick|some>\:
  corpus.tsv   the tops, one line per fit: result (ok, FAIL or refused), mod, file, chest, skin pixels shown, the
               author's, and the seconds the refit took, a hash of the fitted model, its creases and teeth (below),
               where the creases lie closest together (mm, as below) and the seconds of each stage;
  bottoms.tsv  the bottoms, the same with legs for chest, then the pose the counts are of and every pose's count
               beside the author's;
  outfits.tsv  the outfits, the same, then each fault past the author's: its pixels, its view, and where its largest
               spot lies on the body in mm (x to the wearer's left, y up from the floor, z forward);
  *.png        one sheet per garment, with the author's model on Rue+ above its fit onto each size. The body is
               grey, cloth blue and the body's own hair and piercings, which a fit onto another body mod leaves
               off, tan. Yellow through red marks increasing overlap depth, and red also marks enclosed
               spots without a depth reading. Tops show three angles and highlight the whole view. Only the area
               near the tips counts toward the tops gate. Bottoms show the counted pixels from the front, below
               and behind in each pose. Names starting with FAIL- flag failures. Check the sheets for dents and
               openings too wide for the pixel count to catch. Each top has a second sheet, <name>-below.png, from
               behind at three quarters on each side of the front, all from below, with the skin's inside in
               magenta: a hole, or the open waist, neck and sleeves, which the author's row shows too. No count
               covers these views. Outfits have five, <name>.png, <name>-low.png, <name>-below.png, <name>-worn.png and <name>-worn-low.png
               (as worn, on a Viera standing idle with the largest bust), with holes in
               magenta, and every view of them is counted;
  test.log     the test run's own output.
The whole corpus leaves about 400 MB of sheets, so every run deletes the sheets of any checkout's runs over a week old;
their result files stay to compare with.
The skin count misses a panel the refit crumpled over skin it still covers, so each fit also counts its creases (cloth
edges bent over 45 degrees more than as authored) and its teeth (hem corners sharpened over 45 degrees).
It then compares each gate with the newest earlier run sharing the most fits with this one (every fit while the
library is unchanged), and lists the fits that newly fail, are fixed, are now refused or no longer are, show over 20 px
more or less skin, or gained over 10 creases or teeth and over 5% (more creased, more teeth: read their sheets), and
the garments installed since that fail; it says how many fitted models differ: none, for a change meant to leave every
fit as it was. An earlier run without the crease columns compares the skin alone. Without such a run it lists the
failing fits. The exit code is 1 when a fit newly fails, got worse, is now refused, or is more
creased or toothed.
A worker PC runs the corpus through Invoke-RefitCorpusWorker.ps1; its run, copied into .tmp\refit-corpus here, is
compared with -Compare, since the earlier runs live on this PC. Several PCs share one run with -Share, joined and
compared by Merge-RefitCorpusShares.ps1.
A run takes every processor the game needs, so without -Here only -Inspect of one mod, -Compare and -SelfCheck work.

.PARAMETER ModDirectory
Penumbra's mod directory, where the garments and both body mods are installed. Defaults to PROTEUS_MODS.

.PARAMETER Inspect
Looks into one mod: the mods and garments these parts name, as for -Only, as whole outfits, whichever body they were made
on, Rue+ among them. It lists every fault of every fit instead of what changed alone, and leaves the fitted models beside
the sheets as <name>-<1 Small, 2 Puffy+Buff>_<slot>.mdl. One mod runs on this PC at any time, in about a minute; several,
split at '|', go to the worker PCs.

.PARAMETER Onto
With -Inspect, the body the outfits are fitted onto instead of RueXB+ Small and Puffy+Buff, Gen A: its mod's folder, one
or more chest options and its legs option, split at '|', as a fit's name gives them.

.PARAMETER Quick
Only the reference garments below: run it after every change to the refit, and the whole corpus before a push.

.PARAMETER Only
Only the garments whose "<mod>/<path inside it>" contains one of these parts, split at '|' (the gates'
PROTEUS_CORPUS_MODS): 'lotus dust' or 'confession|sloppy fiend/top/rue m/'. Also -Tops.

.PARAMETER Gate
Only these of Tops, Bottoms and Outfits, instead of all three.

.PARAMETER Against
The earlier run to compare with (a folder of .tmp\refit-corpus, by name or path) instead of the newest that fits.

.PARAMETER Fork
Another checkout of the fork to test, such as a worktree, instead of .tmp\proteus-fork. Its runs go to
.tmp\refit-corpus-<its folder's name>, so a run of the fork itself never takes one of them to compare with; name a run of
the fork with -Against and its full path. Naming .tmp\proteus-fork itself is the same as leaving -Fork out. A checkout
outside .tmp keeps its runs beside it, in refit-corpus.

.PARAMETER AtOnce
How many fits run at once (the gate's PROTEUS_CORPUS_PARALLEL) instead of three quarters of the processors.

.PARAMETER Share
This PC's share of the garments (the gate's PROTEUS_CORPUS_SHARE), as first-last/of: '0-5/10' takes the first six of
every ten and '6-9/10' the rest. Every PC must run the same fork commit on the same staged mods folder.

.PARAMETER Here
Runs the gates on the PC this is started on. Invoke-RefitCorpusWorker.ps1 passes it; on the player's PC it is for when no
worker PC can take the run.

.PARAMETER Compare
A run made elsewhere and copied into .tmp\refit-corpus, by name or path: runs nothing and compares that run with the
earlier ones as if it had just run here.

.PARAMETER SelfCheck
Checks the comparison on made-up rows and runs nothing.

.EXAMPLE
.\tools\Invoke-RefitCorpus.ps1 -ModDirectory D:\mods -Inspect 'cowkini'
.\tools\Invoke-RefitCorpus.ps1 -ModDirectory D:\mods -Inspect 'cowkini' -Onto 'Rue+|Yiggle - Large|Skull Crushers - A'
.\tools\Invoke-RefitCorpus.ps1 -ModDirectory D:\mods -Here -Quick
.\tools\Invoke-RefitCorpus.ps1 -ModDirectory D:\mods -Here
.\tools\Invoke-RefitCorpus.ps1 -ModDirectory D:\mods -Here -Only 'lotus dust'
.\tools\Invoke-RefitCorpus.ps1 -ModDirectory D:\mods -Here -Only 'ivette' -Gate Bottoms
.\tools\Invoke-RefitCorpus.ps1 -Compare 20261221-150000-23fcfc6a-full
#>
#Requires -Version 7.0
param(
    [string]$ModDirectory = $env:PROTEUS_MODS,
    [switch]$Quick,
    [Alias('Tops')]
    [string]$Only,
    [string]$Inspect,
    [string]$Onto,
    [ValidateSet('Tops', 'Bottoms', 'Outfits')]
    [string[]]$Gate = @('Tops', 'Bottoms', 'Outfits'),
    [string]$Against,
    [string]$Fork,
    [int]$AtOnce,
    [ValidatePattern('^\d+-\d+/\d+$')]
    [string]$Share,
    [switch]$Here,
    [string]$Compare,
    [switch]$SelfCheck
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$ownFork = Join-Path $root '.tmp\proteus-fork'
$fork = if ($Fork) { [IO.Path]::TrimEndingDirectorySeparator((Resolve-Path -LiteralPath $Fork).Path) } else { $ownFork }
# A fork outside this checkout (a worker PC's) keeps its runs beside it: a worker runs this script from a deep folder,
# where the sheets' paths would pass Windows' 260 characters.
$runs = if ($fork -eq $ownFork) { Join-Path $root '.tmp\refit-corpus' }
elseif ($fork.StartsWith((Join-Path $root '.tmp\'), [StringComparison]::OrdinalIgnoreCase)) { Join-Path $root ('.tmp\refit-corpus-' + (Split-Path $fork -Leaf)) }
else { Join-Path (Split-Path $fork -Parent) 'refit-corpus' }
# The gates' own tolerance: a fit fails more than this many skin pixels past its author's model.
$tolerance = 20
# A fit's creases or teeth count as risen past both of these: a crumpled panel adds tens, and a change to the refit
# moves a smooth fit's count by a few.
$creaseTolerance = 10
$creaseShare = 0.05
# Each gate's test class, its result file and that file's size column.
$gates = @{
    Tops    = @{ Test = 'RueTopsCorpusLocalTests'; File = 'corpus.tsv'; Size = 'chest' }
    Bottoms = @{ Test = 'RueBottomsCorpusLocalTests'; File = 'bottoms.tsv'; Size = 'legs' }
    Outfits = @{ Test = 'OutfitsCorpusLocalTests'; File = 'outfits.tsv'; Size = 'chest' }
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
    # Outfits made on other bodies, each reported by a player: two versions of itself in one top; a see-through waist,
    # unfitted boots and a slit under the breasts; a torn underbust band; panties rigged to the hips; a nipple's shape standing in the cloth.
    'Cowkini/top/top.mdl'
    'Dragon Princess/robe/top.mdl'
    'Sadist/harness/top.mdl'
    'Tight&Firm-Lingerie-HighCut/'
    'Bnuuy Suit/bnuuy suit/top.mdl'
    # Fur in many small loose tufts, on Bibo+; crumpled by the layer order.
    'Frostfang Shirtless Edit/options/bibo m/'
    # Legs and bare feet in one skin mesh; the old belly came through the top.
    'Isabella/items/'
    # Drawn in faces 100 mm across that sank into the hips, a scarf over it; a top and bottoms made on two bodies.
    'Wintertide Sweater/items/'
    'Frilly Bikini/top size options/tf3/'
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
            # A garment installed since the earlier run has nothing to compare with, but its failure still shows.
            if ($row.result -eq 'FAIL') {
                [pscustomobject]@{ Change = 'new and failing'; Before = ''; After = $row.shown; Unit = 'px'; Fit = Get-FitName $row $Size }
            }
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
                Unit   = 'px'
                Fit    = Get-FitName $row $Size
            }
        }
        # Runs from before the crease columns hold none to compare.
        foreach ($count in @(@{ Column = 'creases'; Change = 'more creased'; Unit = 'edges' }, @{ Column = 'teeth'; Change = 'more teeth'; Unit = 'corners' })) {
            $then = $was.($count.Column)
            $now = $row.($count.Column)
            if ($then -match '^\d+$' -and $now -match '^\d+$' -and [int]$now - [int]$then -gt $creaseTolerance -and
                [int]$now - [int]$then -gt [int]$then * $creaseShare) {
                [pscustomobject]@{
                    Change = $count.Change
                    Before = $then
                    After  = $now
                    Unit   = $count.Unit
                    Fit    = Get-FitName $row $Size
                }
            }
        }
    }
}

if ($SelfCheck) {
    $row = { param($result, $file, $shown, $creases = '', $teeth = '') [pscustomobject]@{ result = $result; mod = 'm'; file = "$file/chara/x.mdl"; chest = 'Puffy'; shown = $shown; author = 0; creases = $creases; teeth = $teeth } }
    $before = @((& $row 'ok' 'a' 0), (& $row 'FAIL' 'b' 100), (& $row 'FAIL' 'c' 100), (& $row 'ok' 'd' 5), (& $row 'FAIL' 'e' 90), (& $row 'refused' 'f' ''), (& $row 'FAIL' 'g' 90), (& $row 'ok' 'h' 0),
        (& $row 'ok' 'j' 0 391 68), (& $row 'ok' 'k' 0 100 10), (& $row 'ok' 'l' 0 400 70), (& $row 'ok' 'n' 0 '' ''))
    $after = @((& $row 'FAIL' 'a' 40), (& $row 'ok' 'b' 3), (& $row 'FAIL' 'c' 130), (& $row 'ok' 'd' 9), (& $row 'refused' 'e' ''), (& $row 'ok' 'f' 2), (& $row 'FAIL' 'g' 60), (& $row 'ok' 'i' 0),
        (& $row 'ok' 'j' 0 419 73), (& $row 'ok' 'k' 0 105 22), (& $row 'ok' 'l' 0 415 75), (& $row 'ok' 'n' 0 500 90), (& $row 'FAIL' 'o' 50))
    $got = (Compare-RefitRuns $before $after 'chest' | ForEach-Object { '{0}={1}' -f ($_.Fit -replace '^m / | -> Puffy$'), $_.Change }) -join ', '
    $want = 'a=newly failing, b=fixed, c=worse, e=now refused, f=no longer refused, g=better, j=more creased, k=more teeth, o=new and failing'
    if ($got -ne $want) {
        throw "Compare-RefitRuns gave '$got' instead of '$want'."
    }
    Write-Output 'The comparison self-check passed.'
    return
}

if ($Compare) {
    $run = [IO.Path]::TrimEndingDirectorySeparator((Get-Item -LiteralPath ($(if ([IO.Path]::IsPathRooted($Compare)) { $Compare } else { Join-Path $runs $Compare }))).FullName)
    $log = Join-Path $run 'test.log'
    # A run of one gate holds only that gate's result file.
    $Gate = @($Gate | Where-Object { Test-Path -LiteralPath (Join-Path $run $gates[$_].File) })
    if ($Gate.Count -eq 0) {
        throw "$run holds no result file."
    }
}
else {
    if (@($Quick, [bool]$Only, [bool]$Inspect | Where-Object { $_ }).Count -gt 1) {
        throw 'Use one of -Quick, -Only and -Inspect.'
    }
    if ($Onto -and -not $Inspect) {
        throw 'Use -Onto with -Inspect.'
    }
    if ($Inspect -and -not $Here -and @($Inspect -split '\|' | Where-Object { $_.Trim() }).Count -gt 1) {
        throw 'Inspecting several mods goes to the worker PCs, which leaves this one to the game and to other chats: commit the fork change locally and follow "Run the refit corpus" in agent.procedures.md with -Inspect, giving each idle worker different mods. Pass -Here only when that procedure sends the run back to this PC.'
    }
    if (-not $Inspect -and -not $Here) {
        throw 'Corpus runs go to the worker PCs, so this one stays free for the game: follow "Run the refit corpus" in agent.procedures.md, which takes -Quick, -Only and the whole corpus. Pass -Here only when that procedure sends the run back to this PC.'
    }
    if ($Inspect) {
        $Gate = @('Outfits')
    }
    # A fork commit from before a gate runs the others.
    $Gate = @($Gate | Where-Object { Test-Path -LiteralPath (Join-Path $fork "Proteus.Tests\$($gates[$_].Test).cs") })
    if ($Gate.Count -eq 0) {
        throw "The fork at $fork has none of these gates."
    }
    if (-not (Test-Path -LiteralPath (Join-Path $fork '.git'))) {
        throw "No Proteus fork checkout at $fork."
    }
    if (-not $ModDirectory -or -not (Test-Path -LiteralPath $ModDirectory)) {
        throw "Pass Penumbra's mod directory as -ModDirectory, or set PROTEUS_MODS to it."
    }

    $filter = if ($Quick) { $reference -join '|' } else { "$Only$Inspect" }
    $scope = if ($Quick) { 'quick' } elseif ($filter) { 'some' } else { 'full' }
    $commit = & git -C $fork rev-parse --short=8 HEAD
    $changed = if (& git -C $fork status --porcelain) { '+changes' } else { '' }
    $run = Join-Path $runs ('{0}-{1}{2}-{3}{4}' -f (Get-Date -Format 'yyyyMMdd-HHmmss'), $commit, $changed, $scope, $(if ($Share) { '-share' + $Share.Replace('/', 'of') }))
    $null = New-Item -ItemType Directory -Path $run -Force
    if ($Share) {
        # What Merge-RefitCorpusShares.ps1 checks before it joins the shares.
        [int[]]$part = $Share -split '[-/]'
        [ordered]@{
            commit   = "$commit$changed"
            mods     = Split-Path $ModDirectory -Leaf
            scope    = $scope
            garments = "$filter"
            gates    = ($Gate | ForEach-Object { $gates[$_].File }) -join ','
            first    = $part[0]
            last     = $part[1]
            of       = $part[2]
        } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $run 'share.json')
    }
    # Every checkout's runs, since a removed worktree's folder never gets another run to clean it. A worker's checkout
    # has no .tmp, and its runs are copied back.
    Get-ChildItem -LiteralPath (Join-Path $root '.tmp') -Directory -Filter 'refit-corpus*' -ErrorAction Ignore | Get-ChildItem -Directory |
        Where-Object LastWriteTime -lt (Get-Date).AddDays(-7) |
        ForEach-Object { Get-ChildItem -LiteralPath $_.FullName -Filter '*.png' | Remove-Item -Force }
    $log = Join-Path $run 'test.log'
    $started = Get-Date
    $saved = $env:PROTEUS_MODS, $env:PROTEUS_RENDERS, $env:PROTEUS_CORPUS_MODS, $env:PROTEUS_CORPUS_SHARE, $env:PROTEUS_CORPUS_PARALLEL, $env:DOTNET_gcServer, $env:PROTEUS_OUTFIT_INSPECT, $env:PROTEUS_UVMAPS, $env:PROTEUS_OUTFIT_ONTO
    try {
        # Many refits at once allocate into one heap: with the default collector they spent over a third of their time
        # stopped for each other's collections (45 fits, 12 at once: 1099 s of refits, 671 s with the server collector).
        $env:DOTNET_gcServer = '1'
        $env:PROTEUS_MODS = $ModDirectory
        $env:PROTEUS_RENDERS = $run
        $env:PROTEUS_CORPUS_MODS = $filter
        $env:PROTEUS_CORPUS_SHARE = $Share
        $env:PROTEUS_OUTFIT_INSPECT = $Inspect
        $env:PROTEUS_OUTFIT_ONTO = $Onto
        # A worker's fork holds only pointers to the texture-layout maps, so they come with the staged mods.
        $maps = Join-Path $ModDirectory '.uvmaps'
        if (Test-Path -LiteralPath $maps) {
            $env:PROTEUS_UVMAPS = $maps
        }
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
        $env:PROTEUS_MODS, $env:PROTEUS_RENDERS, $env:PROTEUS_CORPUS_MODS, $env:PROTEUS_CORPUS_SHARE, $env:PROTEUS_CORPUS_PARALLEL, $env:DOTNET_gcServer, $env:PROTEUS_OUTFIT_INSPECT, $env:PROTEUS_UVMAPS, $env:PROTEUS_OUTFIT_ONTO = $saved
    }

    Write-Output ('The run took {0:0.0} min. Sheets and results are in {1}' -f ((Get-Date) - $started).TotalMinutes, $run)
}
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
    if ($Inspect) {
        foreach ($row in $rows) {
            '  {0}: {1}, {2} creases, {3} teeth' -f (Get-FitName $row $size), $row.result, $row.creases, $row.teeth
            if ($row.crumpled) {
                "    crumpled: $($row.crumpled)"
            }
            "    $($row.message)"
            $row.faults -split '; ' | Where-Object { $_ } | ForEach-Object { "    $_" }
        }
    }

    $baseline = if ($Against) {
        Get-Item -LiteralPath ($(if ([IO.Path]::IsPathRooted($Against)) { $Against } else { Join-Path $runs $Against }))
    }
    else {
        # Sharing the most fits rather than all of them: a garment installed since every earlier run would otherwise leave
        # the rest uncompared. A quick or partial run shares fewer, so a whole run wins over a newer partial one.
        $keys = @($rows | ForEach-Object { Get-RowKey $_ $size })
        Get-ChildItem -LiteralPath $runs -Directory | Where-Object { $_.FullName -ne $run -and (Test-Path -LiteralPath (Join-Path $_.FullName $file)) } |
            ForEach-Object {
                $held = [System.Collections.Generic.HashSet[string]]::new([string[]]@(Import-Csv -LiteralPath (Join-Path $_.FullName $file) -Delimiter "`t" | ForEach-Object { Get-RowKey $_ $size }))
                [pscustomobject]@{ Run = $_; Shared = @($keys | Where-Object { $held.Contains($_) }).Count }
            } |
            Where-Object Shared -gt 0 |
            Sort-Object -Property @{ Expression = 'Shared'; Descending = $true }, @{ Expression = { $_.Run.Name }; Descending = $true } |
            Select-Object -First 1 -ExpandProperty Run
    }
    if (-not $baseline -or -not (Test-Path -LiteralPath (Join-Path $baseline.FullName $file))) {
        if ($Inspect) {
            continue
        }
        Write-Output '  No earlier run shares a fit with this one, so nothing is compared; the failing fits follow.'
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
        Write-Output "  Against $($baseline.Name): no fit changed its result, moved by more than $tolerance px or gained creases.$differ"
        continue
    }
    Write-Output "  Against $($baseline.Name):$differ"
    $changes | Sort-Object Change, Fit | ForEach-Object { '  {0,-17} {1,4} -> {2,4} {3,-7}  {4}' -f $_.Change, $_.Before, $_.After, $_.Unit, $_.Fit }
    if ($changes | Where-Object Change -in 'newly failing', 'worse', 'now refused', 'more creased', 'more teeth') {
        $regressed = $true
    }
}
# Every way out sets the exit code, which would otherwise stay the gates' own.
exit [int]$regressed
