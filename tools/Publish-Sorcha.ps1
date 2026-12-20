<#
.SYNOPSIS
Releases a new Sorcha version to players, with Sorcha Refit built from the Proteus fork rebased on upstream: validates
both in the game, packages them, and starts the Publish workflow.

.DESCRIPTION
Run it on a clean main that holds origin/main, with the game running and logged in, the studio closed, and the Proteus
fork's checkout (tools\ProteusFork.ps1) clean on its branch.
1. Sets <Version> in Sorcha\Sorcha.csproj. It must be above the last release, since Dalamud offers only a higher
   version as an update.
2. Rebases the Proteus fork onto Solona's test branch and builds Sorcha Refit, which reloads it in the game
   (Sync-ProteusFork).
3. Runs tools\Invoke-SorchaValidation.ps1 -Live, whose Release build hot-reloads Sorcha in the game, then the fit
   test, which calls the rebased Sorcha Refit.
4. Publishes that Sorcha Refit build on the fork's packages branch with git alone, unless an earlier run published
   this fork commit (Publish-ProteusFork).
5. Runs tools\New-SorchaRelease.ps1, which checks latest.zip and writes repo.json listing Sorcha and Sorcha Refit.
6. Commits the version and repo.json on main, commits the zip as v<version>/latest.zip on the packages branch, tags
   the main commit v<version>, and pushes all three in one atomic push. The tag starts .github\workflows\publish.yml,
   which publishes the tagged tree to the public repository and creates the release as the Sorcha Publisher App.
7. Waits until the public release serves this latest.zip and the public repo.json lists it.
When a step before the push fails, nothing reaches Sorcha's repositories and Sorcha.csproj and repo.json are put back,
so the same command can run again once the cause is fixed. A Sorcha Refit package from step 4 stays and is reused then.

.EXAMPLE
.\tools\Publish-Sorcha.ps1 -Version 0.0.24
#>
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$publicRepo = 'https://github.com/sorcha-xiv/Sorcha'
$publicListing = 'https://raw.githubusercontent.com/sorcha-xiv/Sorcha/main/repo.json'
$tag = "v$Version"
$project = Join-Path $root 'Sorcha\Sorcha.csproj'
$zip = Join-Path $root 'Sorcha\bin\x64\Release\Sorcha\latest.zip'
# The only files a release changes on main.
$owned = @('Sorcha/Sorcha.csproj', 'repo.json')
. (Join-Path $PSScriptRoot 'ProteusFork.ps1')

function Invoke-Git {
    $output = & git -C $root @args
    if ($LASTEXITCODE -ne 0) {
        throw "git $args failed."
    }
    $output
}

if ((Invoke-Git branch --show-current) -ne 'main') {
    throw 'Check out main first.'
}
# The build takes the working tree, and only committed source is published.
if (Invoke-Git status --porcelain) {
    throw 'The checkout has local changes. Commit them or wait for them to be committed first.'
}
Invoke-Git fetch -q origin main packages
if ((Invoke-Git rev-list --count HEAD..origin/main) -ne '0') {
    throw 'origin/main has commits this checkout lacks. Pull first.'
}
# Each release adds its v<version> folder to the packages branch, so its highest folder is the last release.
$released = Invoke-Git ls-tree --name-only origin/packages |
    Where-Object { $_ -match '^v\d+\.\d+\.\d+$' } |
    ForEach-Object { [version]$_.Substring(1) } |
    Sort-Object |
    Select-Object -Last 1
if ($released -and [version]$Version -le $released) {
    throw "Sorcha $released is already released. Choose a higher version."
}

$start = Invoke-Git rev-parse HEAD
$tagged = $false
$pushed = $false
$refit = $null
try {
    $text = [IO.File]::ReadAllText($project)
    [IO.File]::WriteAllText($project, ($text -replace '<Version>[^<]*</Version>', "<Version>$Version</Version>"))
    $refitVersion = Sync-ProteusFork
    Write-Output "Sorcha Refit $refitVersion built from the rebased fork."
    & (Join-Path $PSScriptRoot 'Invoke-SorchaValidation.ps1') -Live
    # Not in the validation's all: it needs the fork, which only a release brings up to date.
    & (Join-Path $PSScriptRoot 'Invoke-SorchaHarness.ps1') -Test fit
    $refit = Publish-ProteusFork
    & (Join-Path $PSScriptRoot 'New-SorchaRelease.ps1') -RepoUrl $publicRepo -Refit $refit

    $stray = @(Invoke-Git status --porcelain | ForEach-Object { $_.Substring(3) } | Where-Object { $owned -notcontains $_ })
    if ($stray) {
        throw "$($stray -join ', ') changed during the release, so the package may hold source that would not be published."
    }
    Invoke-Git add -- @owned
    Invoke-Git commit -q -m "Release $Version"
    Invoke-Git tag $tag
    $tagged = $true

    # The packages branch has its own history and is never checked out: build its next commit in a separate index.
    $index = Join-Path ([IO.Path]::GetTempPath()) "sorcha-packages-$PID.index"
    $env:GIT_INDEX_FILE = $index
    try {
        Invoke-Git read-tree origin/packages
        $blob = Invoke-Git hash-object -w -- $zip
        Invoke-Git update-index --add --cacheinfo "100644,$blob,$tag/latest.zip"
        $tree = Invoke-Git write-tree
    }
    finally {
        Remove-Item Env:GIT_INDEX_FILE
        Remove-Item -LiteralPath $index -ErrorAction SilentlyContinue
    }
    $package = Invoke-Git commit-tree $tree -p origin/packages -m "Sorcha $Version package"

    # Atomic, so main never lists a version whose package or tag did not arrive.
    Invoke-Git push -q --atomic origin HEAD:refs/heads/main "${package}:refs/heads/packages" "refs/tags/${tag}:refs/tags/$tag"
    $pushed = $true
    Invoke-Git update-ref refs/heads/packages $package
}
catch {
    if (-not $pushed) {
        if ($tagged) {
            Invoke-Git tag -d $tag | Out-Null
        }
        Invoke-Git reset -q --keep $start
        Invoke-Git restore "--source=$start" -- @owned
        Write-Warning 'Nothing was pushed. Sorcha.csproj and repo.json are back as they were.'
        if ($refit) {
            Write-Warning "Sorcha Refit $($refit.Manifest.AssemblyVersion) stays published on sorcha-xiv/proteus; the next run reuses it."
        }
    }
    throw
}

Write-Output "Pushed $tag. Waiting for Actions > Publish in sorcha-xiv/Sorcha-dev to release it."
$download = "$publicRepo/releases/download/$tag/latest.zip"
$expected = (Get-FileHash -LiteralPath $zip).Hash
$copy = Join-Path ([IO.Path]::GetTempPath()) "sorcha-$tag.zip"
$zipServed = $false
$deadline = (Get-Date).AddMinutes(10)
while ($true) {
    if ((Get-Date) -gt $deadline) {
        throw "The public release was not complete after 10 minutes. Check the Publish run under Actions in sorcha-xiv/Sorcha-dev."
    }
    Start-Sleep -Seconds 20
    try {
        if (-not $zipServed) {
            Invoke-WebRequest -Uri $download -OutFile $copy
            if ((Get-FileHash -LiteralPath $copy).Hash -ne $expected) {
                throw "The public release serves another latest.zip than the one validated here."
            }
            $zipServed = $true
        }
        # raw.githubusercontent.com caches files for a few minutes, so the new listing can show up late.
        $listing = (Invoke-WebRequest -Uri $publicListing).Content | ConvertFrom-Json
        if (($listing | Where-Object InternalName -eq 'Sorcha').DownloadLinkInstall -eq $download) {
            break
        }
    }
    catch [System.Net.Http.HttpRequestException] {
        # 404 until the workflow has created the release; a dropped connection is tried again too.
    }
    finally {
        Remove-Item -LiteralPath $copy -ErrorAction SilentlyContinue
    }
}
Write-Output "Sorcha $Version is released: $publicRepo/releases/tag/$tag"
