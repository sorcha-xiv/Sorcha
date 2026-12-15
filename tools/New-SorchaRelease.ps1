<#
.SYNOPSIS
Checks the current Release build's latest.zip and writes repo.json for it and for Proteus (Sorcha build).

.DESCRIPTION
tools\Publish-Sorcha.ps1 runs it after tools\Invoke-SorchaValidation.ps1 -Live. This script does not build, so it
never hot-reloads the game. It refuses a package older than the source, and a package holding any file that is neither Sorcha's own nor a
library listed in Sorcha\THIRD-PARTY-NOTICES.md (the libraries come from the installed plugins, so a Penumbra or
Glamourer update can add one).

repo.json is what players add in Dalamud (Settings, Experimental, Custom Plugin Repositories). It points at
<RepoUrl>/releases/download/v<version>/latest.zip and at the icon on the repository's main branch, so publishing
means a GitHub release tagged v<version> holding latest.zip, and repo.json at the repository root, where this
script writes it to be committed with the version change. <version> is <Version> in Sorcha.csproj; Dalamud
offers an update only when it goes up.

The same repo.json lists the Proteus fork's published package (-Proteus, from Publish-ProteusFork in
tools\ProteusFork.ps1), so players add one address for both. Its listing names the build and says that the Proteus Licence 2.0, including Part 1,
section B, covers it, as the licence requires of a shared fork.

.EXAMPLE
.\tools\New-SorchaRelease.ps1 -RepoUrl https://github.com/owner/Sorcha -Proteus (Publish-ProteusFork)
#>
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^https://github\.com/[\w.-]+/[\w.-]+$')]
    [string]$RepoUrl,
    # Repo, Tag, Download and Manifest of the fork's published package.
    [Parameter(Mandatory)]
    [pscustomobject]$Proteus
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'Sorcha'
$build = Join-Path $project 'bin\x64\Release\Sorcha'
$zip = Join-Path $build 'latest.zip'

if (-not (Test-Path -LiteralPath $zip)) {
    throw "No Release package at $zip. Run tools\Invoke-SorchaValidation.ps1 first."
}
$built = (Get-Item -LiteralPath $zip).LastWriteTimeUtc
$newer = Get-ChildItem -LiteralPath $project -Recurse -File |
    Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' -and $_.LastWriteTimeUtc -gt $built } |
    Select-Object -First 1
if ($newer) {
    throw "$($newer.Name) changed after the package was built. Run tools\Invoke-SorchaValidation.ps1 first."
}

$own = @('Sorcha.dll', 'Sorcha.deps.json', 'Sorcha.json', 'LICENSE', 'THIRD-PARTY-NOTICES.md')
$notices = Get-Content -LiteralPath (Join-Path $project 'THIRD-PARTY-NOTICES.md') -Raw
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    $entries = @($archive.Entries | ForEach-Object FullName)
}
finally {
    $archive.Dispose()
}
foreach ($entry in $entries) {
    if ($own -notcontains $entry -and ($entry -notmatch '^[^/\\]+\.dll$' -or -not $notices.Contains("``$entry``"))) {
        throw "latest.zip holds $entry, which Sorcha\THIRD-PARTY-NOTICES.md does not list. Add its license there first."
    }
}
foreach ($file in $own) {
    if ($entries -notcontains $file) {
        throw "latest.zip is missing $file."
    }
}

function New-Listing($Manifest, [string]$Name, [string]$Description, [string]$Repo, [string]$Icon, [string]$Download) {
    [ordered]@{
        Author              = $Manifest.Author
        Name                = $Name
        InternalName        = $Manifest.InternalName
        AssemblyVersion     = $Manifest.AssemblyVersion
        Punchline           = $Manifest.Punchline
        Description         = $Description
        Tags                = @($Manifest.Tags)
        ApplicableVersion   = $Manifest.ApplicableVersion
        DalamudApiLevel     = $Manifest.DalamudApiLevel
        RepoUrl             = $Repo
        IconUrl             = $Icon
        DownloadLinkInstall = $Download
        DownloadLinkUpdate  = $Download
        IsHide              = $false
        IsTestingExclusive  = $false
        # Dalamud's feedback button only reaches plugins in its official repository.
        AcceptsFeedback     = $false
        LastUpdate          = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
    }
}

$manifest = Get-Content -LiteralPath (Join-Path $build 'Sorcha.json') -Raw | ConvertFrom-Json
$version = $manifest.AssemblyVersion
# Dalamud's manifest pads <Version> to four parts; the release tag keeps the project's own three.
$release = $version -replace '^(\d+\.\d+\.\d+)\.0$', '$1'
$download = "$RepoUrl/releases/download/v$release/latest.zip"
$sorcha = New-Listing $manifest $manifest.Name $manifest.Description $RepoUrl "$RepoUrl/raw/main/Sorcha/images/icon.png" $download

# The fork keeps Proteus's internal name, so Dalamud treats it as Proteus: an installed official Proteus must go first.
$proteusTag = $Proteus.Tag
if ($Proteus.Manifest.InternalName -ne 'Proteus' -or -not $Proteus.Download.EndsWith("/v$($Proteus.Manifest.AssemblyVersion)/latest.zip")) {
    throw "The Proteus package does not match its manifest: $($Proteus.Download)."
}
$proteusDescription = "Sorcha's build of Proteus by Solona, with the body refit behind Sorcha's Fit to my body. It replaces Proteus, so " +
    "uninstall Proteus first if you have it. Covered by the Proteus Licence 2.0, including Part 1, section B: " +
    "$($Proteus.Repo)/blob/$proteusTag/LICENSE`n`n$($Proteus.Manifest.Description)"
$proteusListing = New-Listing $Proteus.Manifest 'Proteus (Sorcha build)' $proteusDescription $Proteus.Repo `
    "$($Proteus.Repo)/raw/$proteusTag/Proteus/images/icon.png" $Proteus.Download

ConvertTo-Json -InputObject @($sorcha, $proteusListing) -Depth 4 | Set-Content -LiteralPath (Join-Path $root 'repo.json') -Encoding utf8NoBOM

$size = (Get-Item -LiteralPath $zip).Length / 1MB
Write-Output ("Sorcha {0}: latest.zip ({1:N1} MB, {2} files) checked, repo.json for v{3} and Proteus {4} at the repository root" -f $version, $size, $entries.Count, $release, $Proteus.Manifest.AssemblyVersion)
