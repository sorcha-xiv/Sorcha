<#
.SYNOPSIS
Prints Sorcha's sanitized dalamud.log lines from the current plugin load (or the last N matching lines).

.DESCRIPTION
Includes Sorcha's own lines, Dalamud's load/unload lines for Sorcha, and frame hitches Dalamud attributes to
Sorcha. Sorcha never logs character names, worlds, object indexes, recipe values, or mod paths, so the
output is safe to read and quote while debugging.

.PARAMETER Tail
Return only the last N matching lines instead of everything since the latest load.

.PARAMETER Filter
Optional regular expression; only matching lines are returned (for example 'test\.pose|cleanup').
#>
param(
    [int]$Tail = 0,
    [string]$Filter = ''
)

$ErrorActionPreference = 'Stop'
$logPath = Join-Path $env:APPDATA 'XIVLauncher\dalamud.log'
$stream = [System.IO.FileStream]::new($logPath, 'Open', 'Read', 'ReadWrite, Delete')
try {
    $lines = [System.IO.StreamReader]::new($stream).ReadToEnd() -split "`r?`n"
}
finally {
    $stream.Dispose()
}

$relevant = [regex]'\[Sorcha\]|\[LocalPlugin\] .*Sorcha|HITCH\] .*Sorcha'
$matching = [System.Collections.Generic.List[string]]::new()
foreach ($line in $lines) {
    if (-not $relevant.IsMatch($line)) {
        continue
    }
    if ($Tail -le 0 -and $line.Contains('[LocalPlugin] Loading Sorcha.dll', [System.StringComparison]::Ordinal)) {
        $matching.Clear()
    }
    if ($Filter -and $line -notmatch $Filter) {
        continue
    }
    # Drop the date; keep the time, level, and message.
    $matching.Add(($line -replace '^\d{4}-\d{2}-\d{2} ', ''))
}

if ($Tail -gt 0 -and $matching.Count -gt $Tail) {
    $matching.GetRange($matching.Count - $Tail, $Tail)
}
else {
    $matching
}
