<#
.SYNOPSIS
Records the game's live animation objects from outside the game, and what a damaged one held before it went bad.

.DESCRIPTION
For crashes at ffxiv_dx11.exe+1886C89. The game keeps every live scheduler object (a timeline's sounds, props, effects
and characters) in linked lists owned by one ObjectManager, and calls each of them whenever a character's model is
hidden or removed. An object that was overwritten or freed while still linked crashes the game at that call, and
Dalamud's crash dump leaves out the memory it was in.

This only reads the game's memory (ReadProcessMemory): it writes nothing to the game, hooks nothing and sends no
command. Start it before the step under test. It writes to a folder under .tmp\captures:
  events.txt   every object added, removed or damaged, with its class (its vtable's offset in the exe), and Sorcha's
               and Penumbra's failed-load log lines from the same span
  damage.txt   for a damaged object, its bytes while healthy and its bytes now
  game.dmp     with -FullDump, all of the game's memory at the moment damage is found (as large as the game's memory,
               and the game stands still while it is written)

The offsets belong to one game version; on any other the script stops instead of reading the wrong memory. The dump
holds the player's names and chat: it stays on this PC and is deleted after use.

.PARAMETER Seconds
How long to watch. The watch ends early when the game closes or damage has been recorded.

.PARAMETER FullDump
Also write all of the game's memory when a damaged object is found.
#>
param(
    [ValidateRange(1, 7200)]
    [int]$Seconds = 300,
    [switch]$FullDump
)

$ErrorActionPreference = 'Stop'

$supportedVersion = '2026.11.25.0000.0000'

$game = Get-Process ffxiv_dx11 -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $game) {
    throw 'The game is not running.'
}
$version = (Get-Content -LiteralPath (Join-Path (Split-Path $game.MainModule.FileName) 'ffxivgame.ver') -Raw).Trim()
if ($version -ne $supportedVersion) {
    throw "The offsets are for game version $supportedVersion and the game is $version. Find them again first."
}

if (-not ('Sorcha.Tools.AnimationWatch' -as [type])) {
    Add-Type -Path (Join-Path $PSScriptRoot 'AnimationWatch.cs')
}

$started = Get-Date
$folder = Join-Path (Split-Path $PSScriptRoot) ".tmp\captures\animations-$($started.ToString('yyyyMMdd-HHmmss'))"
New-Item -ItemType Directory -Path $folder | Out-Null

$result = [Sorcha.Tools.AnimationWatch]::Run($game.Id, $folder, $Seconds, $FullDump.IsPresent)

# The log lines of the same span, beside the events. Only Sorcha's own lines (sanitized) and the names of game files that
# failed to load; other plugins' lines can hold player names.
$stream = [System.IO.FileStream]::new((Join-Path $env:APPDATA 'XIVLauncher\dalamud.log'), 'Open', 'Read', 'ReadWrite, Delete')
try {
    $lines = [System.IO.StreamReader]::new($stream).ReadToEnd() -split "`r?`n"
}
finally {
    $stream.Dispose()
}
$from = $started.ToString('yyyy-MM-dd HH:mm:ss')
$logLines = foreach ($line in $lines) {
    if ($line.Length -lt 24 -or [string]::CompareOrdinal($line.Substring(0, 19), $from) -lt 0) {
        continue
    }
    if ($line.Contains('[Sorcha]')) {
        $line.Substring(11)
    }
    elseif ($line -match '\[Penumbra\] Failed to \w+ load resource .*original path: (?<file>[^,]+)') {
        "$($line.Substring(11, 12)) [Penumbra] failed to load $($Matches.file)"
    }
}
Add-Content -LiteralPath (Join-Path $folder 'events.txt') -Value (@('', 'Log lines of the same span:') + $logLines)

$result
"Written to $folder"
