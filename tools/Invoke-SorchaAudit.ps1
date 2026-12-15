<#
.SYNOPSIS
Audits Sorcha's speed and smoothness: what each frame costs, where the time goes, and how long the player waits.

.DESCRIPTION
Sorcha times every frame (Sorcha\FrameAudit.cs). It logs a summary when a studio session ends, another for the time
between sessions, and a line for each frame on which its own code takes 8 ms or more, naming the part that took most
of it. This script turns those lines, with Sorcha's [Slow] and [Redraw] lines and Dalamud's [HITCH] lines, into a
report:
  by default   it measures the closed studio for -IdleSeconds, then runs each -Test through
               tools\Invoke-SorchaHarness.ps1 and reports that test's session;
  -History     runs nothing and reports every session dalamud.old.log and dalamud.log hold, the player's own
               included (no game needed).
  -Summary     prints totals and test outcomes while keeping the complete report on disk.
The report is saved under .tmp\audits even if a live test fails. A failed run exits nonzero after reporting.
A row starting with "!" has a frame of 8 ms or more in Sorcha.

How to read it. "frame" is the game's whole frame time, whatever caused it, and "stutters" counts frames at least
1.5 times the median (with vertical sync, a missed refresh). "update" and "draw" are Sorcha's own time on a frame;
"parts" split it by the names Update and DrawFrame give their calls (mean per frame / largest frame, in ms), and
"allocations" give what each part allocates per frame, which sets how often the garbage collector pauses a frame.
"speeds" measures open through the end of its fade (open.reveal starts when the actor connects), close through HUD
restoration (close.to-reveal ends when the game starts showing), and preview operations. Each preview.<method>
breaks down the preview total by caller. Older logs have only the total. "slowest" lists the frames with the most time in Sorcha and
"longest" the longest frames whatever caused them, each with the last action or trace step before it.
Tests drive the studio from Update, so a test's clicks are under the "tests" part; a player's clicks are under the
panel that drew the button. Tests never search XIV Mod Archive, so the Online list's cost shows only in the player's
own sessions (-History).
Live runs need what the live tests need: the game running and logged in, the studio closed, outside GPose, and Chat 2's
web interface.

.EXAMPLE
.\tools\Invoke-SorchaAudit.ps1
.\tools\Invoke-SorchaAudit.ps1 -Test browse, tryout
.\tools\Invoke-SorchaAudit.ps1 -History -Summary
#>
#Requires -Version 7.0
param(
    [ValidateSet('open', 'browse', 'presentation', 'pose', 'stage', 'recipe', 'arrival', 'tryout', 'texture', 'dawntrail', 'outfit', 'emote', 'companions', 'animation', 'idle', 'duet', 'bust', 'demo')]
    [string[]]$Test = @('open', 'browse', 'presentation', 'pose', 'stage', 'arrival', 'tryout', 'outfit'),
    [switch]$History,
    [switch]$Summary,
    # How long the closed studio is measured before the tests; 0 skips it.
    [ValidateRange(0, 120)]
    [int]$IdleSeconds = 10
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$harness = Join-Path $PSScriptRoot 'Invoke-SorchaHarness.ps1'
$logFolder = Join-Path $env:APPDATA 'XIVLauncher'
$logPath = Join-Path $logFolder 'dalamud.log'
$invariant = [cultureinfo]::InvariantCulture

# Sorcha's own lines are sanitized; other plugins' lines are never read into the report.
$lineFormat = [regex]'^(?<at>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3}) [+-]\d{2}:\d{2} \[\w+\] (?<text>\[Sorcha\] .*|\[HITCH\] Long .*Sorcha.*)$'
# The formats FrameAudit.SelfCheck holds.
$headFormat = [regex]'^\[Audit\] (?<window>\w+): (?<frames>\d+) frames in (?<seconds>[\d.]+) s; frame p50 (?<f50>[\d.]+) p95 [\d.]+ p99 (?<f99>[\d.]+) max (?<fmax>[\d.]+) ms, (?<stutters>\d+) over [\d.]+ times the median; update p50 [\d.]+ p95 [\d.]+ p99 (?<u99>[\d.]+) max (?<umax>[\d.]+) ms; draw p50 (?<d50>[\d.]+) p95 [\d.]+ p99 (?<d99>[\d.]+) max (?<dmax>[\d.]+) ms; (?<slow>\d+) at \d+ ms or more in Sorcha; (?<kb>[\d.]+) KB allocated per frame; collections (?<gc>[\d/]+)\.$'
$detailFormat = [regex]'^\[Audit\] (?<window>\w+) (?<kind>parts|allocations|speeds|slowest|longest)[^:]*: (?<text>.*)$'
$eventFormat = [regex]'^\[(Frame|Slow|HITCH|Redraw)\] '

function Get-LogLength {
    (Get-Item -LiteralPath $logPath).Length
}

function Read-SorchaLines([string]$Path, [long]$Offset = 0) {
    if (-not (Test-Path -LiteralPath $Path)) {
        return
    }
    $stream = [System.IO.FileStream]::new($Path, 'Open', 'Read', 'ReadWrite, Delete')
    try {
        $null = $stream.Seek($Offset, 'Begin')
        $text = [System.IO.StreamReader]::new($stream).ReadToEnd()
    }
    finally {
        $stream.Dispose()
    }
    foreach ($line in $text -split "`r?`n") {
        if (-not $line.Contains('Sorcha', [System.StringComparison]::Ordinal)) {
            continue
        }
        $match = $lineFormat.Match($line)
        if ($match.Success) {
            [pscustomobject]@{
                At   = [datetime]::ParseExact($match.Groups['at'].Value, 'yyyy-MM-dd HH:mm:ss.fff', $invariant)
                Text = $match.Groups['text'].Value -replace '^\[Sorcha\] ', ''
            }
        }
    }
}

# One object per reported window, with the detail lines that follow its summary.
function Get-Windows([object[]]$Lines) {
    $latest = @{}
    foreach ($line in $Lines) {
        $match = $headFormat.Match($line.Text)
        if ($match.Success) {
            $window = [pscustomobject]@{
                At       = $line.At
                Name     = $match.Groups['window'].Value
                Frames   = [long]$match.Groups['frames'].Value
                Seconds  = [double]$match.Groups['seconds'].Value
                Frame    = '{0}/{1}/{2}' -f $match.Groups['f50'].Value, $match.Groups['f99'].Value, $match.Groups['fmax'].Value
                Stutters = [long]$match.Groups['stutters'].Value
                Update   = '{0}/{1}' -f $match.Groups['u99'].Value, $match.Groups['umax'].Value
                Draw     = '{0}/{1}/{2}' -f $match.Groups['d50'].Value, $match.Groups['d99'].Value, $match.Groups['dmax'].Value
                Slow     = [long]$match.Groups['slow'].Value
                Kilobytes = $match.Groups['kb'].Value
                Collections = $match.Groups['gc'].Value
                Details  = [ordered]@{}
            }
            $latest[$window.Name] = $window
            $window
            continue
        }
        $match = $detailFormat.Match($line.Text)
        if ($match.Success -and $latest.ContainsKey($match.Groups['window'].Value)) {
            $latest[$match.Groups['window'].Value].Details[$match.Groups['kind'].Value] = $match.Groups['text'].Value
        }
    }
}

$windowRow = '{0} {1,-14} {2,-6} {3,7} {4,4}  {5,-17} {6,8}  {7,-14} {8,-16} {9,4} {10,8}  {11}'

function Format-Windows([object[]]$Windows, [switch]$Details) {
    if (-not $Windows) {
        return
    }
    $windowRow -f ' ', 'ended', 'window', 'frames', 'fps', 'frame p50/p99/max', 'stutters', 'update p99/max', 'draw p50/p99/max', 'slow', 'KB/frame', 'collections'
    foreach ($window in $Windows) {
        $fps = if ($window.Seconds -gt 0) { [int][math]::Round($window.Frames / $window.Seconds) } else { 0 }
        $windowRow -f $(if ($window.Slow -gt 0) { '!' } else { ' ' }), $window.At.ToString('MM-dd HH:mm:ss', $invariant), $window.Name, $window.Frames, $fps,
            $window.Frame, $window.Stutters, $window.Update, $window.Draw, $window.Slow, $window.Kilobytes, $window.Collections
        if ($Details) {
            foreach ($kind in $window.Details.Keys) {
                '    {0}: {1}' -f $kind, $window.Details[$kind]
            }
        }
    }
}

function Add-Sample([hashtable]$Table, [string]$Name, [double]$Value) {
    if (-not $Table.ContainsKey($Name)) {
        $Table[$Name] = [System.Collections.Generic.List[double]]::new()
    }
    $Table[$Name].Add($Value)
}

function Format-Samples([string]$Title, [hashtable]$Table) {
    if ($Table.Count -eq 0) {
        return
    }
    ''
    $Title
    '  {0,-36} {1,6} {2,9} {3,9}' -f 'name', 'times', 'median', 'max'
    $rows = foreach ($name in $Table.Keys) {
        $sorted = @($Table[$name] | Sort-Object)
        [pscustomobject]@{ Name = $name; Count = $sorted.Count; Median = $sorted[[int][math]::Floor(($sorted.Count - 1) / 2)]; Max = $sorted[-1] }
    }
    foreach ($row in $rows | Sort-Object Max -Descending) {
        '  {0,-36} {1,6} {2,9} {3,9}' -f $row.Name, $row.Count, $row.Median.ToString('0.0', $invariant), $row.Max.ToString('0.0', $invariant)
    }
}

# What the lines add up to: slow frames by their costliest part, slow steps, Dalamud's hitches, redraws, and the
# studio windows' waits and parts weighted by their frames.
function Format-Totals([object[]]$Lines, [object[]]$Windows) {
    $frames = @{}
    $steps = @{}
    $hitches = @{}
    $redraws = @{}
    foreach ($line in $Lines) {
        if ($line.Text -match '^\[Frame\] (?<ms>[\d.]+) ms in Sorcha \(update [\d.]+, draw [\d.]+(, mostly (?<part>.+?) [\d.]+)?\)') {
            Add-Sample $frames $(if ($Matches.part) { $Matches.part } else { 'unnamed' }) $Matches.ms
        }
        elseif ($line.Text -match '^\[Slow\] (?<step>.+) took (?<ms>[\d.]+) ms') {
            Add-Sample $steps $Matches.step $Matches.ms
        }
        elseif ($line.Text -match '^\[HITCH\] Long (?<what>.+?) detected, (?<ms>[\d.]+)ms') {
            Add-Sample $hitches $Matches.what $Matches.ms
        }
        elseif ($line.Text -match '^\[Redraw\] Model drawn again after (?<ms>\d+) ms') {
            Add-Sample $redraws 'model hidden by a redraw' $Matches.ms
        }
    }
    Format-Samples 'Frames of 8 ms or more in Sorcha, by costliest part (ms)' $frames
    Format-Samples 'Slow steps, 8 ms or more (ms)' $steps
    Format-Samples "Dalamud's hitches (ms; Update over 50, UiBuilder over 100)" $hitches
    Format-Samples 'Redraws (ms)' $redraws

    $studio = @($Windows | Where-Object Name -eq 'studio')
    $waits = [ordered]@{}
    $parts = @{}
    $studioFrames = 0
    foreach ($window in $studio) {
        $studioFrames += $window.Frames
        foreach ($entry in ([string]$window.Details['speeds'] -split ', ')) {
            if ($entry -match '^(?<name>\S+) (?<count>\d+)x (?<mean>[\d.]+)/(?<max>[\d.]+)$') {
                if (-not $waits.Contains($Matches.name)) {
                    $waits[$Matches.name] = [pscustomobject]@{ Count = 0; Total = 0.0; Max = 0.0 }
                }
                $wait = $waits[$Matches.name]
                $wait.Count += [int]$Matches.count
                $wait.Total += [double]$Matches.mean * [int]$Matches.count
                $wait.Max = [math]::Max($wait.Max, [double]$Matches.max)
            }
        }
        foreach ($entry in @([string]$window.Details['parts'] -split ', ') + @([string]$window.Details['allocations'] -split ', ')) {
            if ($entry -notmatch '^(?<name>.+) (?<mean>[\d.]+)(/(?<max>[\d.]+))?$') {
                continue
            }
            if (-not $parts.ContainsKey($Matches.name)) {
                $parts[$Matches.name] = [pscustomobject]@{ Name = $Matches.name; Total = 0.0; Max = 0.0; Kilobytes = 0.0 }
            }
            $part = $parts[$Matches.name]
            # A time entry is mean/max; an allocation entry is one number.
            if ($Matches.max) {
                $part.Total += [double]$Matches.mean * $window.Frames
                $part.Max = [math]::Max($part.Max, [double]$Matches.max)
            }
            else {
                $part.Kilobytes += [double]$Matches.mean * $window.Frames
            }
        }
    }
    if ($waits.Count -gt 0) {
        ''
        "Waits over $($studio.Count) studio session(s) (ms)"
        '  {0,-36} {1,6} {2,9} {3,9}' -f 'name', 'times', 'mean', 'max'
        foreach ($name in $waits.Keys | Sort-Object) {
            $wait = $waits[$name]
            '  {0,-36} {1,6} {2,9} {3,9}' -f $name, $wait.Count, ($wait.Total / $wait.Count).ToString('0.0', $invariant), $wait.Max.ToString('0.0', $invariant)
        }
    }
    if ($parts.Count -gt 0) {
        ''
        "Parts over $studioFrames studio frames"
        '  {0,-36} {1,17} {2,16} {3,13}' -f 'name', 'mean ms per frame', 'largest frame ms', 'KB per frame'
        foreach ($part in $parts.Values | Sort-Object Total -Descending) {
            '  {0,-36} {1,17} {2,16} {3,13}' -f $part.Name, ($part.Total / $studioFrames).ToString('0.000', $invariant), $part.Max.ToString('0.00', $invariant), ($part.Kilobytes / $studioFrames).ToString('0.0', $invariant)
        }
    }
}

$failedTests = [System.Collections.Generic.List[string]]::new()
$report = [System.Collections.Generic.List[string]]::new()
function Add-Report([object[]]$Text) {
    foreach ($line in $Text) {
        $report.Add([string]$line)
    }
}

if ($History) {
    $lines = @(Read-SorchaLines (Join-Path $logFolder 'dalamud.old.log')) + @(Read-SorchaLines $logPath)
    if ($lines.Count -eq 0) {
        throw 'dalamud.log and dalamud.old.log hold no Sorcha lines.'
    }
    $windows = @(Get-Windows $lines)
    Add-Report ('Sorcha audit of the log, {0} to {1}' -f $lines[0].At.ToString('yyyy-MM-dd HH:mm', $invariant), $lines[-1].At.ToString('yyyy-MM-dd HH:mm', $invariant))
    Add-Report ''
    if ($windows.Count -eq 0) {
        Add-Report 'No session of a build with the frame audit yet; only slow steps, hitches and redraws are listed.'
    }
    Add-Report @(Format-Windows $windows)
}
else {
    if (-not (Get-Process -Name ffxiv_dx11 -ErrorAction SilentlyContinue)) {
        throw 'FFXIV is not running. -History audits the log alone.'
    }
    $session = & (Join-Path $PSScriptRoot 'Get-SorchaLog.ps1') -Filter 'session\.(open|close) |\] view PASS: Closed ' | Select-Object -Last 1
    if ($session -match 'session\.open ') {
        throw 'The studio is open in the game. Close Sorcha first.'
    }

    $runOffset = Get-LogLength
    Add-Report ('Sorcha audit, {0}' -f (Get-Date).ToString('yyyy-MM-dd HH:mm', $invariant))
    if ($IdleSeconds -gt 0) {
        # The first report ends whatever came before; the second holds only the wait between them.
        & $harness -Test audit -Summary:$Summary | Out-Host
        $offset = Get-LogLength
        Start-Sleep -Seconds $IdleSeconds
        & $harness -Test audit -Summary:$Summary | Out-Host
        Add-Report ''
        Add-Report '== closed studio'
        Add-Report @(Format-Windows @(Get-Windows @(Read-SorchaLines $logPath $offset) | Where-Object Name -eq 'closed' | Select-Object -Last 1) -Details)
    }
    foreach ($name in $Test) {
        $offset = Get-LogLength
        $outcome = 'passed'
        try {
            & $harness -Test $name -Summary:$Summary | Out-Host
        }
        catch {
            # A failed test still ran frames worth reading.
            $failedTests.Add($name)
            $outcome = "FAILED: $($_.Exception.Message)"
        }
        # The session's summary is logged on the first frame after it ends, which may follow the test's last trace.
        $deadline = [datetime]::UtcNow.AddSeconds(15)
        do {
            Start-Sleep -Milliseconds 500
            $lines = @(Read-SorchaLines $logPath $offset)
            $windows = @(Get-Windows $lines | Where-Object Name -eq 'studio')
            # A refusal or timeout before Open produces no studio summary.
            if ($outcome -ne 'passed' -and -not ($lines.Text -match 'session\.open PASS')) {
                break
            }
        } until ($windows.Count -gt 0 -or [datetime]::UtcNow -ge $deadline)
        Add-Report ''
        Add-Report "== $name ($outcome)"
        Add-Report @(Format-Windows $windows -Details)
        Add-Report @($lines | Where-Object { $eventFormat.IsMatch($_.Text) } | ForEach-Object { '    {0} {1}' -f $_.At.ToString('HH:mm:ss.fff', $invariant), $_.Text })
    }
    $lines = @(Read-SorchaLines $logPath $runOffset)
    Add-Report ''
    Add-Report '== totals'
    $windows = @(Get-Windows $lines)
}
$totals = @(Format-Totals $lines $windows)
Add-Report $totals

$folder = Join-Path $root '.tmp\audits'
$null = New-Item -ItemType Directory -Path $folder -Force
$file = Join-Path $folder ((Get-Date -Format 'yyyyMMdd-HHmmss') + '.txt')
$report | Set-Content -LiteralPath $file
if ($Summary -and $windows.Count -gt 0) {
    $report[0]
    $report | Where-Object { $_.StartsWith('== ') }
    $totals
}
else {
    $report
}
"Saved to $file"
if ($failedTests.Count -gt 0) {
    throw "Sorcha audit failed for $($failedTests -join ', ')."
}
