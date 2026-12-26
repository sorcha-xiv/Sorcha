<#
.SYNOPSIS
Draws a random sample of clothing mods for each body mod and lays them out for the refit corpus gates.

.DESCRIPTION
The usual refit corpus is the installed library, which the refit was tuned on. This draws mods it has never seen: hosted
Glamour Dresser listings from the published index, in an order fixed by -Seed, until the gates find a garment of the body
in -Count mods of each. The body with the fewest listings goes first, listings naming one body before the others, and a
mod counts for one body. A body whose listings run out is filled at random from the installed mods made on it, marked
"installed"; what is still missing is its shortfall.
Left out: mods that look installed or were in an earlier corpus run (by name before the download, by the garments' models
after it), and packs that do not convert, hold no garment of the body or repeat a sampled mod's garments. A mod naming no
body, listed for exactly one, gets that body's name added to its description, as does one naming it where its gate does
not look; the manifest records it.
Downloads come only from the index's armoire.glamourdresser.com addresses, one at a time, at least 5 s apart, never twice,
up to -MaxFiles files, 1 GB each and 30 GB in all. A 403, a 429 or a web page in a file's place ends them for good; the
packs already here are still used. A run also stops after 12 fetched packs in a row gave nothing, before a broken chain
spends the files on nothing.
Everything lies under -Sample, by default .tmp\refit-sample:
  manifest.json  the seed, the index's date, every download and every mod drawn, with why one was dropped. Saved after each
                 mod: starting again goes on where the last run stopped;
  mods\          the sample and the body mods, models and meta.json alone: the -ModDirectory of a corpus run;
  downloads\     the packs as fetched, no longer needed once the sample is complete.

.PARAMETER Count
How many mods each body gets. A later run with a higher count adds to the same sample.

.PARAMETER Fork
The fork checkout whose built gates say which garments a mod holds (Get-RefitGarments.ps1).

.PARAMETER ModDirectory
Penumbra's mod directory: read only, for the body mods, the installed mods and what counts as seen.

.PARAMETER SelfCheck
Checks the draw on made-up listings and touches nothing.

.EXAMPLE
.\tools\New-RefitSample.ps1 -Count 20 -Fork .tmp\proteus-fork-sample -ModDirectory E:\ff14\mods
#>
#Requires -Version 7.4
param(
    [int]$Count = 20,
    [string]$Fork,
    [string]$ModDirectory = $env:PROTEUS_MODS,
    [string]$Seed = '20261224',
    [string]$Sample,
    [int]$MaxFiles = 120,
    [switch]$SelfCheck
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$indexAddress = 'https://raw.githubusercontent.com/sorcha-xiv/Sorcha/glamourdresser-index/index.json'
$fileHost = 'https://armoire.glamourdresser.com/'
$agent = 'Sorcha-refit-sample/1.0 (+https://github.com/sorcha-xiv/Sorcha)'
$maxFileBytes = 1GB
$maxTotalBytes = 30GB
# What names each body, in a listing's title and in the file names of an archive's packs.
$bodies = [ordered]@{
    'Bibo+' = '(?i)\bbibo'
    'YAB'   = '(?i)\byab\b'
    'Rue+'  = '(?i)\brue\b(?! ?xb)'
    'Tre'   = '(?i)\btre\b'
    'Gen3'  = '(?i)\bgen ?3|\btight ?(?:&|and) ?firm'
    'Eve'   = "(?i)(?<!christmas |year'?s )\beve\b"
}
# The body mods the gates read, by folder.
$bodyMods = 'Rue+', 'RUEXB+', 'Eve', 'Tre', 'Tight&Firm-Gen3Body-Installer', '[HS] Bibo+ (Bibo+ Base Install)', 'The Basics _ Rue+ & YAB+'

# The body a site term stands for, as BodyFor in Sorcha\GlamourDresserIndex.cs reads it; the term itself for another body.
function Get-ListedBody([string]$Slug) {
    switch -Regex ($Slug) {
        '^bibo-tre$' { return 'Tre' }
        '^rue$' { return 'Rue+' }
        '^yab$' { return 'YAB' }
        '^tight-firm-gen-3$' { return 'Gen3' }
        '^bibo(-|$)' { return 'Bibo+' }
        default { return $Slug }
    }
}

# The bodies a listing names. The site has no term for Eve and files Gen3 under "other", so those two are read in the title.
function Get-ListedBodies($Listing) {
    $named = @('Gen3', 'Eve' | Where-Object { $Listing.name -match $bodies[$_] })
    $terms = @($Listing.bodies | Where-Object { $_ -and -not ($named -and $_ -eq 'other') } | ForEach-Object { Get-ListedBody $_ })
    @($terms + $named | Select-Object -Unique)
}

function Get-DrawKey([string]$Body, [string]$Id) {
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes("$Seed|$Body|$Id")))
}

# A body's listings in the order they are drawn.
function Get-Draw($Listings, [string]$Body) {
    $Listings | Where-Object { $_.file.StartsWith($fileHost) -and 'gear' -in $_.categories -and 'female' -in $_.genders -and ('chest' -in $_.slots -or 'legs' -in $_.slots) } |
        ForEach-Object { [pscustomobject]@{ Listing = $_; Bodies = @(Get-ListedBodies $_) } } |
        Where-Object { $Body -in $_.Bodies } |
        Sort-Object @{ Expression = { $_.Bodies.Count -gt 1 } }, @{ Expression = { Get-DrawKey $Body $_.Listing.id } }
}

function Get-PlainName([string]$Text) {
    ($Text -replace '[^\p{L}\p{N}]').ToLowerInvariant()
}

# The known mod a listing's name is or holds, or is held by; short names only when they are the same.
function Find-Known([string]$Name, [string[]]$Known) {
    $plain = Get-PlainName $Name
    foreach ($other in $Known) {
        $theirs = Get-PlainName $other
        if ($theirs -and ($theirs -eq $plain -or ($theirs.Length -ge 10 -and $plain.Length -ge 10 -and ($theirs.Contains($plain) -or $plain.Contains($theirs))))) {
            return $other
        }
    }
}

if ($SelfCheck) {
    $listing = { param($Id, $Name, $Terms, $File = "${fileHost}x.pmp", $Genders = @('female'), $Slots = @('chest')) [pscustomobject]@{ id = $Id; name = $Name; bodies = $Terms; file = $File; genders = $Genders; slots = $Slots; categories = @('gear') } }
    $all = @((& $listing 1 'a' @('bibo', 'bibo-nymph')), (& $listing 2 'b' @('bibo', 'yab')), (& $listing 3 'c' @('bibo-tre')), (& $listing 4 'Gen3 Flat' @('other')),
        (& $listing 5 'Christmas Eve' @('bibo')), (& $listing 6 'far' @('bibo') 'https://mega.nz/x'), (& $listing 7 'men' @('bibo') "${fileHost}x.pmp" @('male')), (& $listing 8 'hat' @('bibo') "${fileHost}x.pmp" @('female') @('head')),
        (& $listing 9 'Set [YAB, Eve]' @('yab', 'other')))
    $got = ($bodies.Keys | ForEach-Object { $body = $_; "${body}: $((Get-Draw $all $body).Listing.id -join ' ')" }) -join ', '
    $order = if ((Get-DrawKey 'Bibo+' 1) -lt (Get-DrawKey 'Bibo+' 5)) { '1 5' } else { '5 1' }
    $yab = if ((Get-DrawKey 'YAB' 2) -lt (Get-DrawKey 'YAB' 9)) { '2 9' } else { '9 2' }
    $want = "Bibo+: $order 2, YAB: $yab, Rue+: , Tre: 3, Gen3: 4, Eve: 9"
    if ($got -ne $want) {
        throw "The draw gave '$got' instead of '$want'."
    }
    $got = 'Frostfang: Shirtless (v2)', 'Rose', 'Rose Dress Deluxe' | ForEach-Object { "$(Find-Known $_ @('Frostfang Shirtless', 'Dress'))" }
    if (($got -join '|') -ne 'Frostfang Shirtless||') {
        throw "The known names gave '$($got -join '|')'."
    }
    Write-Output 'The sample self-check passed.'
    return
}

if (-not $Fork -or -not $ModDirectory) {
    throw 'Pass -Fork and -ModDirectory.'
}
$Sample = if ($Sample) { [IO.Path]::GetFullPath($Sample, $PWD.Path) } else { Join-Path $root '.tmp\refit-sample' }
$installedMods = (Resolve-Path -LiteralPath $ModDirectory).Path
$mods = Join-Path $Sample 'mods'
$downloads = Join-Path $Sample 'downloads'
$incoming = Join-Path $Sample 'incoming'
$manifestPath = Join-Path $Sample 'manifest.json'
$indexPath = Join-Path $Sample 'index.json'
if ([IO.Directory]::Exists($incoming)) {
    [IO.Directory]::Delete($incoming, $true)
}
foreach ($folder in $mods, $downloads) {
    $null = [IO.Directory]::CreateDirectory($folder)
}
# One index for the whole sample, so a later run draws from the same listings.
if (-not [IO.File]::Exists($indexPath)) {
    Invoke-WebRequest $indexAddress -OutFile $indexPath -UserAgent $agent
}
$listings = (Get-Content -LiteralPath $indexPath -Raw | ConvertFrom-Json).mods

if ([IO.File]::Exists($manifestPath)) {
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json -AsHashtable -DateKind String
    if ($manifest.seed -ne $Seed) {
        throw "This sample was drawn with seed $($manifest.seed)."
    }
}
else {
    $manifest = [ordered]@{
        seed = $Seed; index = [ordered]@{ date = ($listings.updated | Measure-Object -Maximum).Maximum; sha256 = (Get-FileHash -LiteralPath $indexPath).Hash }
        fork = & git -C $Fork rev-parse HEAD; stopped = ''; bodies = [ordered]@{}; downloads = @(); mods = @()
    }
}

function Save-Manifest {
    $part = "$manifestPath.part"
    [IO.File]::WriteAllText($part, ($manifest | ConvertTo-Json -Depth 8))
    [IO.File]::Move($part, $manifestPath, $true)
}

function Copy-Mod([string]$Name) {
    $from = Join-Path $installedMods $Name
    foreach ($file in Get-ChildItem -LiteralPath $from -Recurse -File | Where-Object { $_.Extension -in '.mdl', '.json' }) {
        $relative = [IO.Path]::GetRelativePath($from, $file.FullName)
        if ($relative -like 'Proteus\*' -or $relative -like '*meshvolume-backup*') {
            continue
        }
        $to = Join-Path $mods $Name $relative
        $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($to))
        [IO.File]::Copy($file.FullName, $to, $true)
    }
}

foreach ($name in $bodyMods) {
    if (-not [IO.Directory]::Exists((Join-Path $mods $name))) {
        Copy-Mod $name
    }
}

# What the refit has seen: the installed mods' names and garments, and the mods of earlier corpus runs.
$installed = @(& (Join-Path $PSScriptRoot 'Get-RefitGarments.ps1') -ModDirectory $installedMods -Fork $Fork | Where-Object Mod -notin $bodyMods)
$installedModels = @{}
foreach ($garment in $installed) {
    $installedModels[$garment.Hash] = $garment.Mod
}
$known = @(
    foreach ($folder in Get-ChildItem -LiteralPath $installedMods -Directory) {
        $folder.Name
        $meta = Join-Path $folder.FullName 'meta.json'
        if ([IO.File]::Exists($meta)) {
            "$((Get-Content -LiteralPath $meta -Raw | ConvertFrom-Json -AsHashtable).Name)"
        }
    }
    Get-ChildItem -Path (Join-Path $root '.tmp\refit-corpus*\*') -Recurse -File -Include 'corpus.tsv', 'bottoms.tsv', 'outfits.tsv' |
        Where-Object { $_.FullName -notlike '*\refit-corpus-sample*' } | ForEach-Object { (Import-Csv -LiteralPath $_.FullName -Delimiter "`t").mod }
) | Where-Object { $_ } | Select-Object -Unique
$sampledModels = [Collections.Generic.HashSet[string]]::new()
foreach ($mod in $manifest.mods | Where-Object state -eq 'sampled') {
    foreach ($hash in $mod.models) {
        $null = $sampledModels.Add($hash)
    }
}

$http = [Net.Http.HttpClient]::new([Net.Http.SocketsHttpHandler]@{ AllowAutoRedirect = $false })
$http.Timeout = [timespan]::FromMinutes(30)
$http.DefaultRequestHeaders.UserAgent.ParseAdd($agent)
$script:lastFetch = [datetime]::MinValue

# Measure-Object -Property reads no hashtable's keys.
function Get-FetchedBytes {
    [long]($manifest.downloads | ForEach-Object { $_.bytes } | Measure-Object -Sum).Sum
}

# The listing's file on disk, fetched once; throws with why it cannot be had.
function Get-Download($Listing) {
    $id = "$($Listing.id)"
    $path = Join-Path $downloads ($id + [IO.Path]::GetExtension($Listing.file).ToLowerInvariant())
    $record = $manifest.downloads | Where-Object { $_.id -eq $id } | Select-Object -First 1
    if ($record) {
        if ($record.error -or -not [IO.File]::Exists($path)) {
            throw "Its file was fetched before and is not here$(if ($record.error) { ": $($record.error)" })."
        }
        return $path
    }
    $total = Get-FetchedBytes
    if (-not $manifest.stopped -and $manifest.downloads.Count -ge $MaxFiles) {
        $manifest.stopped = "the limit of $MaxFiles files"
    }
    if (-not $manifest.stopped -and $total -ge $maxTotalBytes) {
        $manifest.stopped = 'the limit of 30 GB'
    }
    if ($manifest.stopped) {
        throw "Downloads ended: $($manifest.stopped)."
    }
    $wait = 6 - ([datetime]::UtcNow - $script:lastFetch).TotalSeconds
    if ($wait -gt 0) {
        Start-Sleep -Milliseconds ([int]($wait * 1000))
    }
    $record = [ordered]@{ id = $id; url = $Listing.file; at = [datetime]::UtcNow.ToString('s') + 'Z'; bytes = 0; sha256 = ''; error = '' }
    # Recorded before the request, so an interrupted one is never sent again.
    $manifest.downloads = @($manifest.downloads) + $record
    $record.error = 'interrupted'
    Save-Manifest
    try {
        $answer = $http.GetAsync($Listing.file, [Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
        $status = [int]$answer.StatusCode
        $type = "$($answer.Content.Headers.ContentType.MediaType)"
        if ($status -in 403, 429, 503 -or $type -like 'text/html*' -and $status -ne 404) {
            $manifest.stopped = "the site answered $status $type"
            throw "Downloads ended: $($manifest.stopped)."
        }
        if ($status -ne 200) {
            throw "The site answered $status."
        }
        $length = $answer.Content.Headers.ContentLength ?? 0
        if ($length -gt $maxFileBytes -or $total + $length -gt $maxTotalBytes) {
            throw 'The file is over the size limit.'
        }
        $from = $answer.Content.ReadAsStream()
        $to = [IO.File]::Create("$path.part")
        try {
            $buffer = [byte[]]::new(1MB)
            while (($read = $from.Read($buffer, 0, $buffer.Length)) -gt 0) {
                $record.bytes += $read
                if ($record.bytes -gt $maxFileBytes) {
                    throw 'The file is over the size limit.'
                }
                $to.Write($buffer, 0, $read)
            }
        }
        finally {
            $to.Dispose()
            $from.Dispose()
        }
        [IO.File]::Move("$path.part", $path, $true)
        $record.sha256 = (Get-FileHash -LiteralPath $path).Hash
        $record.error = ''
        $path
    }
    catch {
        $record.error = $_.Exception.InnerException.Message ?? $_.Exception.Message
        throw $record.error
    }
    finally {
        $script:lastFetch = [datetime]::UtcNow
        [IO.File]::Delete("$path.part")
        Save-Manifest
    }
}

# Whether a converted mod holds garments of the body; one naming no body gets the only one its listing, or its pack's file
# name, gives. It runs inside the converter, whose own variables hide this script's of the same name, so what it is asked
# and what it finds pass through $sampleDraw.
$sampleDraw = @{ Body = ''; Only = $false; Verdict = $null }
function Test-Converted($Made) {
    $Body, $OnlyBody = $sampleDraw.Body, $sampleDraw.Only
    $list = { @(& (Join-Path $PSScriptRoot 'Get-RefitGarments.ps1') -ModDirectory $incoming -Fork $Fork -Mod $Made.Folder) }
    $found = & $list
    $metaPath = Join-Path $incoming $Made.Folder 'meta.json'
    $meta = [Text.Json.Nodes.JsonNode]::Parse([IO.File]::ReadAllText($metaPath))
    $texts = @($Made.Folder, "$($meta['Description'])") + @(foreach ($group in $meta['Groups']) { "$($group['Name'])"; foreach ($option in $group['Options']) { "$($option['Name'])" } })
    $named = @(& (Join-Path $PSScriptRoot 'Get-RefitGarments.ps1') -Fork $Fork -Text ($texts | Where-Object { $_ }))
    $added = $false
    # The Rue+ gates read the option folders and the description, not the mod's name, where Sorcha reads body and size too.
    $inName = $named.Count -eq 1 -and $named[0] -eq $Body -and $Made.Folder -match $bodies[$Body]
    if ($Body -notin $found.Body -and $Made.Models -gt 0 -and ($inName -or $named.Count -eq 0 -and ($OnlyBody -or $Made.PackNamesBody))) {
        $size = if ($inName -and $Made.Folder -match '(?i)\brue\+?[\s_-]*(xxs|xs|s|m|l|xl|xxl|small|medium|large)(?![\p{L}\p{N}])') { " $($Matches[1])" }
        $meta['Description'] = "$($meta['Description']) Made for $Body$size.".Trim()
        [IO.File]::WriteAllText($metaPath, $meta.ToJsonString())
        $found = & $list
        $added = $true
    }
    $sampleDraw.Verdict = [pscustomobject]@{ Garments = @($found | Where-Object Body -eq $Body); All = $found; Named = $named; Added = $added }
    $sampleDraw.Verdict.Garments.Count -gt 0
}

function Add-Result([string]$Body, $Entry) {
    $Entry.body = $Body
    $manifest.mods = @($manifest.mods) + $Entry
    Save-Manifest
    '{0,-5} {1,-9} {2}{3}' -f $Body, $Entry.state, $Entry.name, $(if ($Entry.reason) { ": $($Entry.reason)" } else { " ($($Entry.source), $($Entry.garments) garments)" })
}

function Get-SampledCount([string]$Body) {
    @($manifest.mods | Where-Object { $_.body -eq $Body -and $_.state -eq 'sampled' }).Count
}

$fruitless = 0
$draws = [ordered]@{}
foreach ($body in $bodies.Keys) {
    $draws[$body] = @(Get-Draw $listings $body)
}
foreach ($body in $bodies.Keys | Sort-Object { $draws[$_].Count }, { @($installed | Where-Object Body -eq $_ | Select-Object -ExpandProperty Mod -Unique).Count }) {
    $pool = @($installed | Where-Object Body -eq $body | Select-Object -ExpandProperty Mod -Unique | Sort-Object { Get-DrawKey $body $_ })
    $unfetched = 0
    foreach ($candidate in $draws[$body]) {
        if ((Get-SampledCount $body) -ge $Count) {
            break
        }
        $listing = $candidate.Listing
        $id = "$($listing.id)"
        if ($manifest.mods | Where-Object { $_.id -eq $id -and ($_.body -eq $body -or $_.state -eq 'sampled') }) {
            continue
        }
        $entry = [ordered]@{
            body = $body; name = $listing.name; id = $id; page = $listing.page; file = $listing.file; sha256 = ''; source = 'new'; state = 'dropped'; reason = ''
            folder = ''; pack = ''; listed = $candidate.Bodies; bodyAdded = $false; version5 = 0; undecoded = @(); garments = 0; models = @()
        }
        $twin = Find-Known $listing.name $known
        if ($twin) {
            $entry.reason = "its name is that of a mod installed or tested before ($twin)"
            Add-Result $body $entry
            continue
        }
        try {
            $path = Get-Download $listing
            $entry.sha256 = ($manifest.downloads | Where-Object id -eq $id | Select-Object -First 1).sha256
        }
        catch {
            if ($manifest.stopped) {
                # A pack fetched for another body may still follow.
                Save-Manifest
                $unfetched++
                continue
            }
            $entry.reason = "not downloaded: $_"
            Add-Result $body $entry
            continue
        }
        try {
            $sampleDraw.Body, $sampleDraw.Only, $sampleDraw.Verdict = $body, ($candidate.Bodies.Count -eq 1), $null
            $made = & (Join-Path $PSScriptRoot 'Convert-ModPack.ps1') -Pack $path -Destination $incoming -Name $listing.name -Body $bodies[$body] -Accept { param($Result) Test-Converted $Result }
            $entry.pack = $made.Pack
            $entry.version5 = $made.Version5
            $entry.undecoded = $made.Failed
            $verdict = $sampleDraw.Verdict
            $entry.garments = $verdict.Garments.Count
            $entry.models = @($verdict.Garments.Hash | Select-Object -Unique)
            $entry.bodyAdded = $verdict.Added
            $seen = @($entry.models | Where-Object { $installedModels[$_] })
            if ($verdict.Garments.Count -eq 0) {
                $entry.reason = if ($made.Models -eq 0 -and $made.Failed) { "conversion: $($made.Failed[0])" }
                elseif ($made.Models -eq 0) { 'no Midlander woman''s top, legs or shoe model in it' }
                elseif ('RueXB+' -in $verdict.Named) { 'it has a version for RueXB+, so no fit is offered' }
                elseif ($verdict.All) { "its garments read as $(($verdict.All.Body | Select-Object -Unique) -join ', ')" }
                elseif ($verdict.Named) { "no garment of the body: its texts name $($verdict.Named -join ', ')" }
                else { "its texts name no body and the listing names $($candidate.Bodies -join ', ')" }
            }
            elseif ($seen) {
                $entry.reason = "it holds models of the installed $($installedModels[$seen[0]])"
            }
            elseif (-not ($entry.models | Where-Object { -not $sampledModels.Contains($_) })) {
                $entry.reason = 'every garment of it is in a mod already sampled'
            }
            else {
                $folder = $made.Folder
                for ($i = 2; [IO.Directory]::Exists((Join-Path $mods $folder)) -or [IO.Directory]::Exists((Join-Path $installedMods $folder)); $i++) {
                    $folder = "$($made.Folder) ($i)"
                }
                [IO.Directory]::Move((Join-Path $incoming $made.Folder), (Join-Path $mods $folder))
                $entry.folder = $folder
                $entry.state = 'sampled'
                foreach ($hash in $entry.models) {
                    $null = $sampledModels.Add($hash)
                }
            }
        }
        catch {
            $entry.reason = "conversion: $($_.Exception.Message)"
        }
        finally {
            if ([IO.Directory]::Exists($incoming)) {
                [IO.Directory]::Delete($incoming, $true)
            }
        }
        Add-Result $body $entry
        $fruitless = if ($entry.state -eq 'sampled') { 0 } else { $fruitless + 1 }
        if ($fruitless -ge 12 -and -not $manifest.stopped) {
            throw "$fruitless packs in a row gave no mod: check the reasons above, then start again to go on."
        }
    }
    if ($unfetched) {
        "$body $unfetched listings left out: downloads ended by $($manifest.stopped)"
    }
    foreach ($name in $pool) {
        if ((Get-SampledCount $body) -ge $Count) {
            break
        }
        if ($manifest.mods | Where-Object { $_.folder -eq $name -and $_.state -eq 'sampled' }) {
            continue
        }
        Copy-Mod $name
        $garments = @($installed | Where-Object { $_.Mod -eq $name -and $_.Body -eq $body })
        Add-Result $body ([ordered]@{
                body = $body; name = $name; id = ''; page = ''; file = ''; sha256 = ''; source = 'installed'; state = 'sampled'; reason = ''
                folder = $name; pack = ''; listed = @(); bodyAdded = $false; version5 = 0; undecoded = @(); garments = $garments.Count; models = @($garments.Hash | Select-Object -Unique)
            })
    }
    $manifest.bodies[$body] = [ordered]@{ listed = $draws[$body].Count; installed = $pool.Count; sampled = Get-SampledCount $body; short = [Math]::Max(0, $Count - (Get-SampledCount $body)) }
    Save-Manifest
}
'{0} downloads, {1:0.0} GB{2}' -f $manifest.downloads.Count, ((Get-FetchedBytes) / 1GB), $(if ($manifest.stopped) { "; ended by $($manifest.stopped)" })
$manifest.bodies.GetEnumerator() | ForEach-Object { '{0,-5} {1} of {2} mods, from {3} listings and {4} installed' -f $_.Key, $_.Value.sampled, $Count, $_.Value.listed, $_.Value.installed }
