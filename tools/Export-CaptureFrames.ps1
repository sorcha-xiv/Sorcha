<#
.SYNOPSIS
Extracts every frame of one time window from a tools\Record-Sorcha.ps1 capture as numbered frame sheets.

.DESCRIPTION
Pick the window from the capture's timeline.txt (for example a [Slow] line or a change right after a step).
Writes <capture>\window-<from>s\NN.png: 8 x 6 consecutive frames per sheet, left to right then top to bottom,
starting at -From. At 60 fps one sheet covers 0.8 s, so a one-frame flash or snap is visible between neighbours.

.EXAMPLE
.\tools\Export-CaptureFrames.ps1 -From 12.4 -To 13.2
.\tools\Export-CaptureFrames.ps1 -Capture .tmp\captures\20261203-162400 -From 3 -To 5 -Width 480
#>
#Requires -Version 7.0
param(
    [Parameter(Mandatory)]
    [double]$From,
    [Parameter(Mandatory)]
    [double]$To,
    # Capture folder; defaults to the newest one under .tmp\captures.
    [string]$Capture,
    # Width of each frame in the sheet; 320 shows layout, 480 or more shows faces and hair.
    [ValidateRange(160, 1280)]
    [int]$Width = 320,
    [string]$FFmpeg
)

$ErrorActionPreference = 'Stop'
if ($To -le $From) {
    throw '-To must be later than -From.'
}
if (-not $Capture) {
    $Capture = Get-ChildItem -LiteralPath (Join-Path (Split-Path $PSScriptRoot -Parent) '.tmp\captures') -Directory |
        Sort-Object Name | Select-Object -Last 1 -ExpandProperty FullName
}
$video = Join-Path $Capture 'capture.mkv'
if (-not (Test-Path -LiteralPath $video)) {
    throw "No capture.mkv in '$Capture'."
}
if (-not $FFmpeg) {
    $FFmpeg = @(
        (Join-Path $env:LOCALAPPDATA 'Janus Desktop\runtime\media\ffmpeg.exe'),
        (Get-Command ffmpeg -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -First 1)
    ) | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
}
if (-not $FFmpeg) {
    throw 'No ffmpeg found. Pass -FFmpeg.'
}

$invariant = [cultureinfo]::InvariantCulture
$target = Join-Path $Capture ('window-{0}s' -f $From.ToString('0.000', $invariant))
$null = New-Item -ItemType Directory -Path $target -Force
Get-ChildItem -LiteralPath $target -Filter '*.png' | Remove-Item
$filter = 'trim=start={0}:end={1},setpts=PTS-STARTPTS,scale={2}:-1,tile=8x6:padding=2' -f $From.ToString($invariant), $To.ToString($invariant), $Width
& $FFmpeg -hide_banner -loglevel error -i $video -vf $filter -fps_mode vfr (Join-Path $target '%02d.png')
$count = @(Get-ChildItem -LiteralPath $target -Filter '*.png').Count
Write-Output "$count sheet(s) of 8 x 6 frames from $From s in $target"
