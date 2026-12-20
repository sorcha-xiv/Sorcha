<#
.SYNOPSIS
Updates the index of Glamour Dresser mods Sorcha installs in one click (read by Sorcha's GlamourDresserIndex).

.DESCRIPTION
Glamour Dresser's REST API cannot filter by category, race or slot, and most of its mods are sold or hosted where Sorcha
cannot install them, so players do not read the site: this script reads it once for all of them, and the
glamourdresser-index workflow publishes the result for the plugin to download.

The catalog is read newest first, 100 mods a request, one request at a time and at least a second apart, with a user
agent that names Sorcha. A run reads only the mods added since the last run (state.json), and the whole catalog again
every FullReadDays days or with -Full, which also drops mods the site removed. A mod is kept when its file is on the
site's download server, or when it is free and its download is a Mega, Google Drive or Patreon post link (the plugin
reads those links when a player looks at the mod). Its author and picture come from one more request per 100 kept mods.
The index keeps the site's own facts and terms; the plugin maps them onto its parts and checks every entry.

A failed request stops the run without writing anything, so the last index stays published.

.PARAMETER Folder
Holds index.json and state.json from the last run, both replaced in place.

.PARAMETER Full
Reads the whole catalog again.

.PARAMETER MaxPages
Stops after this many catalog pages, for a trial run: the index is written, state.json is not. 0 reads all.
#>
param(
    [Parameter(Mandatory)]
    [string] $Folder,
    [switch] $Full,
    [int] $MaxPages = 0
)

$ErrorActionPreference = 'Stop'

$Api = 'https://www.glamourdresser.com/wp-json/wp/v2/mods'
$UserAgent = 'SorchaIndex/1.0 (+https://github.com/sorcha-xiv/Sorcha; one daily read for the Sorcha Dalamud plugin)'
$PageSize = 100
$FullReadDays = 30
$Fields = 'id,modified,link,title,class_list,acf.mod_file,acf.mod_file_url,acf.mod_file_url_alt,acf.item_affected'
# A hosted package Sorcha installs (ModPackage.InstallableExtensions), and the links whose files the plugin reads itself
# (MegaLink, DriveLink, PatreonLink; it checks each again).
$HostedFile = '^https://armoire\.glamourdresser\.com/[^?#]+\.(pmp|ttmp2|zip|7z|rar)$'
$Link = '^https://(mega\.nz/(file|folder)/|drive\.google\.com/|(www\.)?patreon\.com/([A-Za-z0-9_]+/)?posts/)'

$script:lastRequest = [DateTime]::MinValue

function Get-Json([string] $Uri) {
    $wait = [DateTime]::UtcNow - $script:lastRequest
    if ($wait -lt [TimeSpan]::FromSeconds(1)) {
        Start-Sleep -Milliseconds ([int](1000 - $wait.TotalMilliseconds))
    }
    $script:lastRequest = [DateTime]::UtcNow
    $response = Invoke-WebRequest -Uri $Uri -UserAgent $UserAgent -SkipHttpErrorCheck -MaximumRedirection 0
    # WordPress answers a page past the last one with 400 rest_post_invalid_page_number.
    if ($response.StatusCode -eq 400 -and $response.Content -match 'rest_post_invalid_page_number') {
        return @()
    }
    if ($response.StatusCode -ne 200) {
        throw "Glamour Dresser answered $($response.StatusCode) to $Uri"
    }
    # Hashtables: an embedded author has both ID and id.
    return @($response.Content | ConvertFrom-Json -Depth 32 -AsHashtable)
}

# The slugs of one kind of term in a mod's class_list (mod_category-hair gives hair). The comma keeps a list of one or
# none a list when the function returns it.
function Get-Terms($Mod, [string] $Kind) {
    $prefix = "mod_$Kind-"
    return , @($Mod.class_list | Where-Object { $_.StartsWith($prefix) } | ForEach-Object { $_.Substring($prefix.Length) })
}

function Get-Download($Mod) {
    if ($Mod.acf.mod_file -is [string] -and $Mod.acf.mod_file -match $HostedFile) {
        return $Mod.acf.mod_file
    }
    if ($Mod.class_list -contains 'mod_content-premium') {
        return $null
    }
    return @($Mod.acf.mod_file_url, $Mod.acf.mod_file_url_alt) | Where-Object { $_ -is [string] -and $_ -match $Link } | Select-Object -First 1
}

function Read-Text($Value) {
    if ($Value -isnot [string]) {
        return ''
    }
    return [System.Net.WebUtility]::HtmlDecode($Value).Trim()
}

New-Item -ItemType Directory -Force $Folder | Out-Null
$indexPath = Join-Path $Folder 'index.json'
$statePath = Join-Path $Folder 'state.json'
$state = if (Test-Path $statePath) { Get-Content $statePath -Raw | ConvertFrom-Json } else { $null }
$today = [DateTime]::UtcNow.Date
$readAll = $Full -or -not $state -or -not (Test-Path $indexPath) `
    -or ($today - [DateTime]::ParseExact($state.fullReadOn, 'yyyy-MM-dd', $null)).TotalDays -ge $FullReadDays
$known = if ($readAll) { @() } else { @((Get-Content $indexPath -Raw | ConvertFrom-Json -Depth 8).mods) }
$readUntil = if ($readAll) { 0 } else { [long]$state.newestId }
$newestId = if ($readAll) { 0 } else { [long]$state.newestId }

$found = [System.Collections.Generic.List[object]]::new()
$page = 1
$done = $false
$cutShort = $false
while (-not $done) {
    $catalogPage = @(Get-Json "$Api`?per_page=$PageSize&orderby=id&order=desc&page=$page&_fields=$Fields")
    foreach ($mod in $catalogPage) {
        if ($mod.id -le $readUntil) {
            $done = $true
            break
        }
        $newestId = [Math]::Max($newestId, [long]$mod.id)
        $file = Get-Download $mod
        if ($file) {
            $found.Add([ordered]@{
                id = [long]$mod.id
                page = $mod.link
                name = Read-Text $mod.title.rendered
                author = ''
                updated = ([DateTime]$mod.modified).ToString('yyyy-MM-dd')
                file = $file
                image = ''
                affects = Read-Text $mod.acf.item_affected
                categories = Get-Terms $mod 'category'
                slots = Get-Terms $mod 'gear_slot'
                races = Get-Terms $mod 'race'
                genders = Get-Terms $mod 'gender'
                bodies = Get-Terms $mod 'body'
            })
        }
    }
    if ($catalogPage.Count -lt $PageSize) {
        $done = $true
    }
    elseif (-not $done -and $MaxPages -gt 0 -and $page -ge $MaxPages) {
        $done = $true
        $cutShort = $true
    }
    $page++
}

# Each kept mod's author and featured picture (the 768-pixel copy, else the original).
for ($start = 0; $start -lt $found.Count; $start += $PageSize) {
    $batch = $found[$start..([Math]::Min($start + $PageSize, $found.Count) - 1)]
    $ids = ($batch | ForEach-Object { $_.id }) -join ','
    $details = @(Get-Json "$Api`?include=$ids&per_page=$PageSize&_embed=author,wp:featuredmedia&_fields=id,_links,_embedded")
    foreach ($detail in $details) {
        $entry = $batch | Where-Object { $_.id -eq $detail.id } | Select-Object -First 1
        if (-not $entry) {
            continue
        }
        $entry.author = Read-Text (@($detail._embedded.author) | Select-Object -First 1).name
        $media = @($detail._embedded.'wp:featuredmedia') | Select-Object -First 1
        $picture = $media.media_details.sizes.medium_large.source_url
        $entry.image = if ($picture -is [string]) { $picture } elseif ($media.source_url -is [string]) { $media.source_url } else { '' }
    }
}

$foundIds = [System.Collections.Generic.HashSet[long]]::new()
foreach ($entry in $found) {
    [void]$foundIds.Add($entry.id)
}
$mods = @($found) + @($known | Where-Object { -not $foundIds.Contains([long]$_.id) }) | Sort-Object { [long]$_.id } -Descending
$index = [ordered]@{ version = 1; mods = @($mods) }
$fullReadOn = if ($readAll) { $today.ToString('yyyy-MM-dd') } else { $state.fullReadOn }
Set-Content -Path $indexPath -Value ($index | ConvertTo-Json -Depth 8 -Compress) -Encoding utf8NoBOM -NoNewline
if (-not $cutShort) {
    Set-Content -Path $statePath -Value ([ordered]@{ newestId = $newestId; fullReadOn = $fullReadOn } | ConvertTo-Json) -Encoding utf8NoBOM
}
Write-Host "Glamour Dresser index: $($mods.Count) mods ($($found.Count) read now, $($page - 1) catalog pages, full read: $readAll)."
