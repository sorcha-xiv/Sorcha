<#
.SYNOPSIS
Packages the current Release build for a custom Dalamud repository: latest.zip, icon.png and repo.json.

.DESCRIPTION
Run tools\Invoke-SorchaValidation.ps1 -Live first. This script does not build, so it never hot-reloads the game.
It refuses a package older than the source, and a package holding any file that is neither Sorcha's own nor a
library listed in Sorcha\THIRD-PARTY-NOTICES.md (the libraries come from the installed plugins, so a Penumbra or
Glamourer update can add one).

repo.json is what players add in Dalamud (Settings, Experimental, Custom Plugin Repositories). It points at
<RepoUrl>/releases/download/v<version>/latest.zip and at the icon on the repository's main branch, so publishing
means a GitHub release tagged v<version> holding latest.zip, and repo.json committed at the repository root.
Dalamud offers an update only when AssemblyVersion (<Version> in Sorcha.csproj) goes up.

.EXAMPLE
.\tools\New-SorchaRelease.ps1 -RepoUrl https://github.com/owner/Sorcha
#>
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^https://github\.com/[\w.-]+/[\w.-]+$')]
    [string]$RepoUrl,
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'Sorcha'
$build = Join-Path $project 'bin\x64\Release\Sorcha'
$zip = Join-Path $build 'latest.zip'
if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path $root '.tmp\release'
}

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

$manifest = Get-Content -LiteralPath (Join-Path $build 'Sorcha.json') -Raw | ConvertFrom-Json
$version = $manifest.AssemblyVersion
$download = "$RepoUrl/releases/download/v$version/latest.zip"
$listing = [ordered]@{
    Author              = $manifest.Author
    Name                = $manifest.Name
    InternalName        = $manifest.InternalName
    AssemblyVersion     = $version
    Punchline           = $manifest.Punchline
    Description         = $manifest.Description
    Tags                = @($manifest.Tags)
    ApplicableVersion   = $manifest.ApplicableVersion
    DalamudApiLevel     = $manifest.DalamudApiLevel
    RepoUrl             = $RepoUrl
    IconUrl             = "$RepoUrl/raw/main/Sorcha/images/icon.png"
    DownloadLinkInstall = $download
    DownloadLinkUpdate  = $download
    IsHide              = $false
    IsTestingExclusive  = $false
    # Dalamud's feedback button only reaches plugins in its official repository.
    AcceptsFeedback     = $false
    LastUpdate          = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
}

New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
Copy-Item -LiteralPath $zip -Destination (Join-Path $OutputDirectory 'latest.zip') -Force
Copy-Item -LiteralPath (Join-Path $build 'images\icon.png') -Destination (Join-Path $OutputDirectory 'icon.png') -Force
ConvertTo-Json -InputObject @($listing) -Depth 4 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'repo.json') -Encoding utf8NoBOM

$size = (Get-Item -LiteralPath $zip).Length / 1MB
Write-Output ("Sorcha {0}: latest.zip ({1:N1} MB, {2} files), icon.png and repo.json in {3}" -f $version, $size, $entries.Count, $OutputDirectory)
