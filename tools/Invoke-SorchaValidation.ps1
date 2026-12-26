<#
.SYNOPSIS
The one validation command: formatting, offline checks, the Release build, and optionally the live checks.

.DESCRIPTION
Stops at the first failure, and refuses to start, or to build Release, while the studio is open in the game. With -Live, a Release build that changed Sorcha.dll hot-reloads it in the running
game (Dalamud's dev-plugin auto-reload); the script waits for that reload, then runs tools\Invoke-SorchaHarness.ps1.
An up-to-date build reloads nothing, so the checks then run against the already loaded DLL.
Live checks need FFXIV running, logged in, outside GPose, with Chat 2's web interface on 127.0.0.1:9000.

.EXAMPLE
.\tools\Invoke-SorchaValidation.ps1
.\tools\Invoke-SorchaValidation.ps1 -Live
.\tools\Invoke-SorchaValidation.ps1 -Live -LiveTest pose
#>
param(
    [switch]$Live,
    [ValidateSet('doctor', 'presentation', 'recipe', 'pose', 'open', 'stage', 'browse', 'arrival', 'tryout', 'texture', 'dawntrail', 'ears', 'outfit', 'covered', 'tattoo', 'xma', 'recolor', 'wear', 'edit', 'command', 'emote', 'companions', 'all')]
    [string]$LiveTest = 'all'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$solution = Join-Path $root 'Sorcha.slnx'

function Invoke-Step([string]$Name, [scriptblock]$Command) {
    Write-Output "== $Name"
    & $Command
    if ($LASTEXITCODE -ne 0) {
        throw "$Name failed."
    }
}

# The Release build reloads Sorcha in the running game, which would end the player's studio session. A failed live test
# closes the studio in one frame (RestoreAndStop) without session.close, so the Closed view counts as closed too.
# Asked again right before that build, since the player can open the studio during the checks before it.
function Assert-StudioClosed {
    if (Get-Process -Name ffxiv_dx11 -ErrorAction SilentlyContinue) {
        $session = & (Join-Path $PSScriptRoot 'Get-SorchaLog.ps1') -Filter 'session\.(open|close) |\] view PASS: Closed ' | Select-Object -Last 1
        if ($session -match 'session\.open ') {
            throw 'The studio is open in the game. Close Sorcha first.'
        }
    }
}

Assert-StudioClosed

Invoke-Step 'Formatting' { dotnet format $solution --verify-no-changes --no-restore }
# The working standard (StudioTheme.Working.cs): a wait shows the working mark, never a label ending in "...". A word or
# an interpolation right before the dots marks such a label; FitText's cut appends a bare "..." and is not caught.
Write-Output '== Working labels'
$dotted = Get-ChildItem -LiteralPath (Join-Path $root 'Sorcha') -Filter *.cs -Recurse |
    Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' } |
    Select-String -Pattern '[\w}]\.\.\."' |
    Where-Object { -not $_.Line.TrimStart().StartsWith('//') }
if ($dotted) {
    $dotted | ForEach-Object { Write-Output "$($_.Path):$($_.LineNumber): $($_.Line.Trim())" }
    throw 'A label ends in "...". Show the working mark instead (StudioTheme.Working.cs).'
}
Invoke-Step 'Offline checks' { & (Join-Path $PSScriptRoot 'Invoke-SorchaOfflineChecks.ps1') }
$logOffset = (Get-Item -LiteralPath (Join-Path $env:APPDATA 'XIVLauncher\dalamud.log')).Length
$dll = Join-Path $root 'Sorcha\bin\x64\Release\Sorcha.dll'
$dllBefore = if (Test-Path -LiteralPath $dll) { (Get-Item -LiteralPath $dll).LastWriteTimeUtc } else { [datetime]::MinValue }
Assert-StudioClosed
Invoke-Step 'Release build' { dotnet build $solution --configuration Release --no-restore -nologo -v q }
if ($Live) {
    $reloadOffset = if ((Get-Item -LiteralPath $dll).LastWriteTimeUtc -ne $dllBefore) { $logOffset } else { -1 }
    # Each check's time limit lives in the harness (xma gets longer).
    Invoke-Step "Live checks ($LiveTest)" { & (Join-Path $PSScriptRoot 'Invoke-SorchaHarness.ps1') -Test $LiveTest -WaitForReloadAfter $reloadOffset }
}
Write-Output 'Sorcha validation passed.'
