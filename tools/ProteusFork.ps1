# Sorcha's Proteus fork (sorcha-xiv/proteus): the body refit IPC kept as a few commits over Solona's test branch, where
# its pull requests go, and Sorcha Refit (the fork's SorchaRefit project), that refit alone as its own plugin. Dot-source
# this file. tools\Publish-Sorcha.ps1 calls Sync-ProteusFork before its live checks and Publish-ProteusFork after them,
# so every Sorcha release lists Sorcha Refit built from upstream's newest code. The fork is checked out at
# .tmp\proteus-fork on its branch, and Dalamud loads that checkout's SorchaRefit Release build as a dev plugin with
# automatic reloading, so building there replaces the running Sorcha Refit. Everything runs on this PC with git:
# no GitHub Actions (a fork's workflows stay off until a person enables them) and no GitHub release. Progress goes to the
# host: these functions return only their result.

$script:proteusFork = Join-Path (Split-Path $PSScriptRoot -Parent) '.tmp\proteus-fork'
$script:proteusBranch = 'sorcha/refit-ipc'
$script:proteusRepo = 'https://github.com/sorcha-xiv/proteus'
$script:proteusPackages = 'https://raw.githubusercontent.com/sorcha-xiv/proteus/packages'
$script:refitBuild = Join-Path $script:proteusFork 'SorchaRefit\bin\Release\win-x64'

function Invoke-Fork {
    $output = & git -C $script:proteusFork @args
    if ($LASTEXITCODE -ne 0) {
        throw "git $args failed in the Proteus fork."
    }
    $output
}

# Refuses a fork that is not clean on its branch (a rebase in progress has no branch), or one that lacks a commit pushed
# to origin from elsewhere. A trial merge of origin's branch compares content, so commits an earlier run rebased without
# pushing still count as held, even when upstream changed the lines around them (git cherry's patch ids differ then).
# A conflict counts as lacking.
function Assert-ProteusForkReady {
    if (-not (Test-Path -LiteralPath (Join-Path $script:proteusFork '.git'))) {
        throw "No Proteus fork checkout at $script:proteusFork."
    }
    if ((Invoke-Fork branch --show-current) -ne $script:proteusBranch) {
        throw "Check out $script:proteusBranch in $script:proteusFork first."
    }
    if (Invoke-Fork status --porcelain) {
        throw 'The Proteus fork has local changes. Commit them or wait for them to be committed first.'
    }
    $null = Invoke-Fork fetch -q --no-tags origin $script:proteusBranch
    $merged = & git -C $script:proteusFork merge-tree --write-tree HEAD "origin/$script:proteusBranch" | Select-Object -First 1
    if ($LASTEXITCODE -ne 0 -or $merged -ne (Invoke-Fork rev-parse 'HEAD^{tree}')) {
        throw "origin/$script:proteusBranch has fork commits this checkout lacks. Pull them first."
    }
}

function Read-ZipManifest([string]$Zip) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($Zip)
    try {
        $entry = $archive.GetEntry('SorchaRefit.json')
        if (-not $entry) {
            throw "$Zip has no SorchaRefit.json."
        }
        $reader = [IO.StreamReader]::new($entry.Open())
        try {
            $reader.ReadToEnd() | ConvertFrom-Json
        }
        finally {
            $reader.Dispose()
        }
    }
    finally {
        $archive.Dispose()
    }
}

# Proteus's QA test harness is a local control port, compiled out by ProteusTestHarness=false; the fork's own release
# workflow checks the same two markers: the harness's namespace and a harness-only member. Sorcha Refit ships Proteus.dll.
function Assert-NoTestHarness([string]$Zip) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($Zip)
    try {
        $entry = $archive.GetEntry('Proteus.dll')
        if (-not $entry) {
            throw "$Zip has no Proteus.dll."
        }
        $bytes = [IO.MemoryStream]::new()
        $stream = $entry.Open()
        try {
            $stream.CopyTo($bytes)
        }
        finally {
            $stream.Dispose()
        }
    }
    finally {
        $archive.Dispose()
    }
    $text = [Text.Encoding]::Latin1.GetString($bytes.ToArray())
    foreach ($marker in 'Proteus.TestHarness', 'HarnessSuppressApplySignals') {
        if ($text.Contains($marker)) {
            throw "Proteus.dll in $Zip contains the QA test harness ($marker)."
        }
    }
}

# Dalamud reloads a changed dev plugin on its own, and its log says when the new build runs.
function Wait-RefitLoaded([string]$Log, [long]$Offset) {
    $deadline = [datetime]::UtcNow.AddSeconds(90)
    while ([datetime]::UtcNow -lt $deadline) {
        Start-Sleep -Seconds 1
        $stream = [IO.FileStream]::new($Log, 'Open', 'Read', 'ReadWrite, Delete')
        try {
            $null = $stream.Seek($Offset, 'Begin')
            if ([IO.StreamReader]::new($stream).ReadToEnd().Contains('[LocalPlugin] Finished loading SorchaRefit', [StringComparison]::Ordinal)) {
                return
            }
        }
        finally {
            $stream.Dispose()
        }
    }
    throw "Dalamud did not reload Sorcha Refit within 90 seconds of its build. The game must load $script:refitBuild\SorchaRefit.dll as a dev plugin."
}

# Rebases the fork onto upstream's test branch, builds Sorcha Refit in Release without the test harness, and waits until
# the game runs the new build, so the live checks run the very package Publish-ProteusFork ships. The build also
# rebuilds the fork's Proteus without the harness, until its next ordinary build. A conflict aborts the rebase and leaves
# the branch as it was. Returns the built version: the fork stamps yyMM.<commit count>, padded to four parts.
function Sync-ProteusFork {
    Assert-ProteusForkReady
    $null = Invoke-Fork fetch -q --no-tags upstream test
    & git -C $script:proteusFork rebase -q upstream/test | Out-Host
    if ($LASTEXITCODE -ne 0) {
        & git -C $script:proteusFork rebase --abort | Out-Host
        throw "The Proteus fork does not rebase cleanly onto upstream test. Resolve it in $script:proteusFork, then run the release again."
    }
    # Some submodules name GitHub by SSH, which this PC has no key for.
    $null = Invoke-Fork -c url.https://github.com/.insteadOf=git@github.com: submodule update -q --init --recursive

    $dll = Join-Path $script:refitBuild 'SorchaRefit.dll'
    $before = if (Test-Path -LiteralPath $dll) { (Get-Item -LiteralPath $dll).LastWriteTimeUtc } else { [datetime]::MinValue }
    $log = Join-Path $env:APPDATA 'XIVLauncher\dalamud.log'
    $offset = (Get-Item -LiteralPath $log).Length
    & dotnet build (Join-Path $script:proteusFork 'SorchaRefit\SorchaRefit.csproj') -c Release -p:ProteusTestHarness=false -nologo -v q | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw 'Sorcha Refit did not build.'
    }
    if ((Get-Item -LiteralPath $dll).LastWriteTimeUtc -ne $before) {
        Wait-RefitLoaded $log $offset
    }
    (Read-ZipManifest (Join-Path $script:refitBuild 'SorchaRefit\latest.zip')).AssemblyVersion
}

# Publishes the Sorcha Refit package Sync-ProteusFork built and the live checks ran. It goes on the fork's packages
# branch as sorcha-refit/v<version>/latest.zip (the branch has its own history, is built in a separate index and never
# checked out), which raw.githubusercontent.com serves to Dalamud, and the fork commit is tagged sorcha-refit-v<version>,
# apart from Solona's own v<version> tags and the sorcha-v<version> tags of the Proteus builds published before. Branch, packages commit and tag go in one atomic push, the branch with a lease
# since the rebase rewrote it. A tag already on this commit means an earlier run published it, and that package is kept.
# Returns the tag, the package's address and its manifest, for repo.json.
function Publish-ProteusFork {
    Assert-ProteusForkReady
    $zip = Join-Path $script:refitBuild 'SorchaRefit\latest.zip'
    $manifest = Read-ZipManifest $zip
    $version = $manifest.AssemblyVersion
    Assert-NoTestHarness $zip
    $tag = "sorcha-refit-v$version"
    $path = "sorcha-refit/v$version/latest.zip"
    $download = "$script:proteusPackages/$path"
    $head = Invoke-Fork rev-parse HEAD
    # The * also lists the tag's ^{} line, which names the commit the annotated tag marks.
    $released = Invoke-Fork ls-remote --tags origin "$tag*" | Where-Object { $_.EndsWith("refs/tags/$tag^{}") }
    if ($released -and -not $released.StartsWith($head)) {
        throw "$tag already marks another commit on sorcha-xiv/proteus. Rebuild the fork (Sync-ProteusFork) first."
    }
    if (-not $released) {
        if (Invoke-Fork tag --list $tag) {
            if ((Invoke-Fork rev-parse "$tag^{commit}") -ne $head) {
                throw "The fork's local tag $tag marks another commit. Delete it first."
            }
        }
        else {
            $base = Invoke-Fork rev-parse --short upstream/test
            $null = Invoke-Fork tag -a $tag -m "Sorcha Refit ${version}: Solona's test branch at $base with the body refit IPC."
        }

        $hasPackages = [bool](Invoke-Fork ls-remote origin refs/heads/packages)
        if ($hasPackages) {
            $null = Invoke-Fork fetch -q --no-tags origin packages
        }
        $index = Join-Path ([IO.Path]::GetTempPath()) "proteus-packages-$PID.index"
        $env:GIT_INDEX_FILE = $index
        try {
            if ($hasPackages) {
                $null = Invoke-Fork read-tree origin/packages
            }
            else {
                $null = Invoke-Fork read-tree --empty
            }
            $blob = Invoke-Fork hash-object -w -- $zip
            $null = Invoke-Fork update-index --add --cacheinfo "100644,$blob,$path"
            $tree = Invoke-Fork write-tree
        }
        finally {
            Remove-Item Env:GIT_INDEX_FILE
            Remove-Item -LiteralPath $index -ErrorAction SilentlyContinue
        }
        $parent = if ($hasPackages) { @('-p', 'origin/packages') } else { @() }
        $package = Invoke-Fork commit-tree $tree @parent -m "Sorcha Refit $version package"

        $lease = Invoke-Fork rev-parse "origin/$script:proteusBranch"
        $null = Invoke-Fork push -q --atomic "--force-with-lease=refs/heads/${script:proteusBranch}:$lease" origin `
            "HEAD:refs/heads/$script:proteusBranch" "${package}:refs/heads/packages" "refs/tags/${tag}:refs/tags/$tag"
        Write-Host "Pushed Sorcha Refit $version to the fork's packages branch, tagged $tag."
    }

    # raw.githubusercontent.com can lag a push by a moment. A fresh push must serve these very bytes; a reused one, the
    # same version.
    $served = Join-Path ([IO.Path]::GetTempPath()) "sorcha-refit-served-$PID.zip"
    $deadline = (Get-Date).AddMinutes(5)
    try {
        while ($true) {
            try {
                Invoke-WebRequest -Uri $download -OutFile $served
                if (-not $released -and (Get-FileHash -LiteralPath $served).Hash -ne (Get-FileHash -LiteralPath $zip).Hash) {
                    throw [System.Net.Http.HttpRequestException]::new('Another package is served.')
                }
                break
            }
            catch [System.Net.Http.HttpRequestException] {
                if ((Get-Date) -gt $deadline) {
                    throw "$download does not serve Sorcha Refit $version after 5 minutes."
                }
                Start-Sleep -Seconds 10
            }
        }
        $servedManifest = Read-ZipManifest $served
    }
    finally {
        Remove-Item -LiteralPath $served -ErrorAction SilentlyContinue
    }
    if ($servedManifest.AssemblyVersion -ne $version) {
        throw "$download holds Sorcha Refit $($servedManifest.AssemblyVersion)."
    }
    [pscustomobject]@{ Repo = $script:proteusRepo; Tag = $tag; Download = $download; Manifest = $servedManifest }
}
