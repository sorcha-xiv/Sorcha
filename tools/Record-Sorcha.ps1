<#
.SYNOPSIS
Records the FFXIV window while a Sorcha live test runs, and turns the recording into a timeline and frame images for review.

.DESCRIPTION
Uses ffmpeg's Windows Graphics Capture source (gfxcapture, ffmpeg 8+), which reads the game window itself, so it
works while other windows cover the game and never brings it to the foreground. While recording, it drives
Sorcha through tools\Invoke-SorchaHarness.ps1:
  -Test open|presentation|recipe|pose|stage|browse|arrival|tryout|texture|tattoo|wear   runs that /sorcha test
                (arrival opens an installed card's details panel; tryout installs and previews a generated mod from an
                XIV Mod Archive card; texture and tattoo build a tattoo's loose texture onto the character's skin, a
                generated one and a real one from XIV Mod Archive; wear shows a test tattoo to nearby sync pairs);
  -Test fit     fits a clothing mod of the worn look to the character's body through Sorcha Refit and holds it from
                the front, both sides, from below in front and behind, and whole from all four sides, then the original in the same views (with
                -Options, the installed mod so named); compare\ gets one picture per view, the original on the left and
                the fit on the right;
  -Test skinfit fits the installed Tattoos mod named in -Options to the character's skin and holds the upper body;
  -Test covered takes the clothes that cover the worn piercings off and puts them back on, then closes the studio;
  -Test demo    previews hairstyles, outfits and emotes at a readable pace, for the README's recording;
  -Test toggle  sends a plain /sorcha, waits -HoldSeconds, sends /sorcha again; works with any loaded build.
Writes .tmp\captures\<time>\ containing:
  capture.mkv     the full recording at up to 60 fps (Motion JPEG, intra-only, so every frame is kept as captured);
  timeline.txt    Sorcha's trace, [Slow] and Dalamud [HITCH] lines and every visible change, on the video clock,
                  so each change can be matched to the step that caused it;
  changes\*.png   one frame per visible change (a flash of even one frame shows up here), named by video time;
  sheets\*.png    every frame in order, 8 x 6 per sheet (0.8 s at 60 fps), for drift and timing;
  compare\*.png   with -Test fit, the original beside its fit, one picture per view.
tools\Export-CaptureFrames.ps1 then pulls every frame of any time window from the timeline.
Delete a capture once its findings are read (each is about 0.3 to 1 GB); every run also deletes captures older than a day.
The game must be running and not minimized; the studio must be closed, outside GPose, like the live tests.

.EXAMPLE
.\tools\Record-Sorcha.ps1
.\tools\Record-Sorcha.ps1 -Test pose
.\tools\Record-Sorcha.ps1 -Test toggle -HoldSeconds 3
.\tools\Record-Sorcha.ps1 -Test couple -ModId 16704
.\tools\Record-Sorcha.ps1 -Test couple -ModId 16704 -Options '3 2 place 0 0 0.45 180 1 view 90'
.\tools\Record-Sorcha.ps1 -Test fit -Options 'laced in leather'
.\tools\Record-Sorcha.ps1 -Test skinfit -Options 'love womb'
#>
#Requires -Version 7.0
param(
    [ValidateSet('open', 'presentation', 'recipe', 'pose', 'stage', 'browse', 'arrival', 'tryout', 'texture', 'tattoo', 'fit', 'skinfit', 'covered', 'recolor', 'wear', 'edit', 'emote', 'animation', 'idle', 'effect', 'pair', 'parts', 'duet', 'couple', 'bust', 'demo', 'toggle')]
    [string]$Test = 'open',
    [ValidateRange(1, 30)]
    [int]$HoldSeconds = 3,
    # With -Test pair or couple, the XIV Mod Archive mod to try (Invoke-SorchaHarness.ps1's -ModId).
    [ValidatePattern('^\d+$')]
    [string]$ModId,
    # With -Test couple and -ModId, what to try; with -Test fit or skinfit, the mod to fit (Invoke-SorchaHarness.ps1's -Options).
    [string]$Options,
    # Scene-change score (0-1) above which a frame counts as a visible change.
    [ValidateRange(0.001, 1)]
    [double]$ChangeThreshold = 0.01,
    [string]$FFmpeg
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$harness = Join-Path $PSScriptRoot 'Invoke-SorchaHarness.ps1'
$logPath = Join-Path $env:APPDATA 'XIVLauncher\dalamud.log'

if (-not $FFmpeg) {
    $FFmpeg = @(
        (Join-Path $env:LOCALAPPDATA 'Janus Desktop\runtime\media\ffmpeg.exe'),
        (Get-Command ffmpeg -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -First 1)
    ) | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
}
if (-not $FFmpeg) {
    throw 'No ffmpeg found. Pass -FFmpeg with an ffmpeg 8+ build that has the gfxcapture filter.'
}
if (-not (Get-Process -Name ffxiv_dx11 -ErrorAction SilentlyContinue)) {
    throw 'FFXIV is not running.'
}

$captures = Join-Path $root '.tmp\captures'
# A day leaves another session time to read its own recent capture.
Get-ChildItem -LiteralPath $captures -Directory -ErrorAction SilentlyContinue |
    Where-Object LastWriteTime -lt (Get-Date).AddDays(-1) |
    Remove-Item -Recurse -Force
$output = Join-Path $captures (Get-Date -Format 'yyyyMMdd-HHmmss')
$changes = Join-Path $output 'changes'
$sheets = Join-Path $output 'sheets'
$null = New-Item -ItemType Directory -Path $changes, $sheets -Force
$video = Join-Path $output 'capture.mkv'
$logOffset = (Get-Item -LiteralPath $logPath).Length

$start = [System.Diagnostics.ProcessStartInfo]::new($FFmpeg)
foreach ($argument in @(
        '-hide_banner', '-loglevel', 'error', '-y',
        # Progress lines carry the output time of the latest frame; with the time each line arrives they give the
        # wall clock of video time 0, which places dalamud.log lines on the video clock.
        '-progress', 'pipe:1', '-stats_period', '0.1',
        # The game owns other top-level windows too (Dalamud popups, detached ImGui viewports); a class match picks
        # the main game window rather than whichever one Windows lists first.
        '-filter_complex', 'gfxcapture=window_class=^FFXIVGAME$:window_exe=ffxiv_dx11\.exe:capture_cursor=0:max_framerate=60,hwdownload,format=bgra',
        '-c:v', 'mjpeg', '-q:v', '3', '-pix_fmt', 'yuvj420p', $video)) {
    $start.ArgumentList.Add($argument)
}
$start.RedirectStandardInput = $true
$start.RedirectStandardOutput = $true
$start.UseShellExecute = $false
$recorder = [System.Diagnostics.Process]::new()
$recorder.StartInfo = $start
# Event.TimeGenerated is stamped when each progress line arrives, even though the events are read only at the end.
$progressSource = "sorcha-capture-$PID"
$null = Register-ObjectEvent -InputObject $recorder -EventName OutputDataReceived -SourceIdentifier $progressSource
$null = $recorder.Start()
$recorder.BeginOutputReadLine()
$failure = $null
try {
    # Let the capture session start before Sorcha does anything.
    Start-Sleep -Milliseconds 1500
    if ($recorder.HasExited) {
        throw 'ffmpeg stopped before recording; is the game window minimized?'
    }
    # Windows Graphics Capture delivers no frames from a minimized window, and ffmpeg then waits without error.
    # The first frame can take several seconds on a busy PC.
    $waited = [System.Diagnostics.Stopwatch]::StartNew()
    do {
        $capturing = @(Get-Event -SourceIdentifier $progressSource -ErrorAction SilentlyContinue |
                Where-Object { $_.SourceEventArgs.Data -match '^frame=(?<n>\d+)$' -and [int]$Matches.n -gt 0 }).Count -gt 0
        if (-not $capturing) { Start-Sleep -Milliseconds 250 }
    } while (-not $capturing -and $waited.Elapsed.TotalSeconds -lt 15)
    if (-not $capturing) {
        throw 'The capture received no frames from the game window. It is minimized, or the PC is locked or its display asleep; restore the window (it can stay behind other windows) or unlock the PC and retry.'
    }
    try {
        if ($Test -eq 'toggle') {
            & $harness -Test toggle
            Start-Sleep -Seconds $HoldSeconds
            & $harness -Test toggle
        }
        else {
            $run = @{ Test = $Test }
            if ($ModId) { $run.ModId = $ModId }
            if ($Options) { $run.Options = $Options }
            & $harness @run
        }
    }
    catch {
        # Keep the recording: a failed run is exactly what it is for.
        $failure = $_
    }
    Start-Sleep -Milliseconds 1500
}
finally {
    $endedEarly = $recorder.HasExited
    if (-not $endedEarly) {
        $recorder.StandardInput.Write('q')
        $recorder.StandardInput.Flush()
        if (-not $recorder.WaitForExit(15000)) {
            $recorder.Kill()
        }
    }
    $progress = @(Get-Event -SourceIdentifier $progressSource -ErrorAction SilentlyContinue)
    Unregister-Event -SourceIdentifier $progressSource
    $progress | Remove-Event
}
if (-not (Test-Path -LiteralPath $video)) {
    throw 'ffmpeg produced no recording.'
}

# The earliest arrival minus output time is the closest estimate of when video time 0 was captured (each line
# arrives a little after its frame, never before).
$videoZero = $null
foreach ($event in $progress) {
    if ($event.SourceEventArgs.Data -match '^out_time_us=(?<us>\d+)$' -and [long]$Matches.us -gt 0) {
        $candidate = ([System.DateTimeOffset]$event.TimeGenerated).AddTicks(-10 * [long]$Matches.us)
        if ($null -eq $videoZero -or $candidate -lt $videoZero) {
            $videoZero = $candidate
        }
    }
}

# One frame per visible change; metadata=print reports each kept frame's time and scene score.
Push-Location -LiteralPath $output
try {
    & $FFmpeg -hide_banner -loglevel error -i $video -vf "select='eq(n\,0)+gt(scene\,$ChangeThreshold)',metadata=print:file=changes.txt,scale=1280:-1" -fps_mode vfr (Join-Path $changes '%03d.png')
}
finally {
    Pop-Location
}
$changeEntries = [System.Collections.Generic.List[object]]::new()
$changeTime = $null
foreach ($line in Get-Content -LiteralPath (Join-Path $output 'changes.txt')) {
    if ($line -match 'pts_time:(?<t>[\d.]+)') {
        $changeTime = [double]$Matches.t
    }
    elseif ($line -match '^lavfi\.scene_score=(?<s>[\d.]+)') {
        $changeEntries.Add([pscustomobject]@{ Time = $changeTime; Score = [double]$Matches.s })
    }
}
Remove-Item -LiteralPath (Join-Path $output 'changes.txt')
# Frame 0 is kept unconditionally and may carry no score line.
if ($changeEntries.Count -eq 0 -or $changeEntries[0].Time -ne 0) {
    $changeEntries.Insert(0, [pscustomobject]@{ Time = 0.0; Score = 0.0 })
}
$timeline = [System.Collections.Generic.List[object]]::new()
$index = 0
foreach ($file in Get-ChildItem -LiteralPath $changes -Filter '*.png' | Sort-Object Name) {
    if ($index -lt $changeEntries.Count) {
        $entry = $changeEntries[$index]
        $name = '{0:000}-t{1:00.000}s.png' -f ($index + 1), $entry.Time
        Rename-Item -LiteralPath $file.FullName -NewName $name
        $timeline.Add([pscustomobject]@{ Time = $entry.Time; Text = ('change  score {0:0.000}  changes\{1}' -f $entry.Score, $name) })
    }
    $index++
}

& $FFmpeg -hide_banner -loglevel error -i $video -vf 'scale=320:-1,tile=8x6:padding=2' -fps_mode vfr (Join-Path $sheets '%02d.png')

# Sorcha's own lines are sanitized; other plugins' lines (such as sync pushes naming pairs) are never copied.
$stream = [System.IO.FileStream]::new($logPath, 'Open', 'Read', 'ReadWrite, Delete')
try {
    $null = $stream.Seek($logOffset, 'Begin')
    $logLines = [System.IO.StreamReader]::new($stream).ReadToEnd() -split "`r?`n"
}
finally {
    $stream.Dispose()
}
if ($videoZero) {
    foreach ($line in $logLines) {
        if ($line -notmatch '^(?<at>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3} [+-]\d{2}:\d{2}) \[\w+\] (?<text>(\[Sorcha\]|\[HITCH\].*Sorcha).*)$') {
            continue
        }
        $at = [System.DateTimeOffset]::ParseExact($Matches.at, 'yyyy-MM-dd HH:mm:ss.fff zzz', [cultureinfo]::InvariantCulture)
        $timeline.Add([pscustomobject]@{ Time = ($at - $videoZero).TotalSeconds; Text = 'log     ' + ($Matches.text -replace '^\[Sorcha\] ', '') })
    }
}
$timelinePath = Join-Path $output 'timeline.txt'
$header = if ($videoZero) {
    "Video time 0 = $($videoZero.ToLocalTime().ToString('HH:mm:ss.fff')) local. Log lines are placed to within about 0.1 s; a change caused by a step follows its log line."
}
else {
    'ffmpeg reported no progress, so only visible changes are listed.'
}
@($header) + @($timeline | Sort-Object Time | ForEach-Object { '{0,8:0.000}  {1}' -f $_.Time, $_.Text }) | Set-Content -LiteralPath $timelinePath

if ($Test -eq 'fit') {
    # Each trace ends a two-second view; half a second before it the picture is still.
    $views = @{}
    foreach ($entry in $timeline) {
        if ($entry.Text -match "test\.fit\.view PASS: The (?<shown>fit|original) was held \d+ s (?<view>[\w ]+)\.") {
            $views["$($Matches.shown)|$($Matches.view)"] = ($entry.Time - 0.5).ToString('0.000', [cultureinfo]::InvariantCulture)
        }
    }
    $compare = Join-Path $output 'compare'
    foreach ($key in @($views.Keys) -like 'original|*') {
        $view = $key.Split('|')[1]
        $null = New-Item -ItemType Directory -Path $compare -Force
        # The stage alone, between the studio's panels, with no chat in the picture.
        & $FFmpeg -hide_banner -loglevel error -ss $views[$key] -i $video -ss $views["fit|$view"] -i $video -filter_complex '[0:v]crop=iw*0.32:ih:iw*0.17:0[a];[1:v]crop=iw*0.32:ih:iw*0.17:0[b];[a][b]hstack' -frames:v 1 (Join-Path $compare "$view.png")
    }
    if (Test-Path -LiteralPath $compare) {
        Write-Output "The original (left) beside its fit (right), one picture per view, in $compare"
    }
}

$duration = [double](& (Join-Path (Split-Path $FFmpeg) 'ffprobe.exe') -v error -show_entries format=duration -of csv=p=0 $video)
Write-Output ("Recorded {0:0.0} s to {1}" -f $duration, $output)
Write-Output ("{0} visible changes; the timeline is {1}" -f $changeEntries.Count, $timelinePath)
Write-Output "Frame sheets (8 x 6 consecutive frames each) in $sheets; tools\Export-CaptureFrames.ps1 extracts any window."
if ($failure) {
    throw $failure
}
if ($endedEarly) {
    throw 'The capture stopped before the run ended (the game window closed or changed); the files cover only its start.'
}
