<#
.SYNOPSIS
Runs Sorcha's in-game checks unattended in the running game and reports their sanitized results.

.DESCRIPTION
Sends each allow-listed /sorcha command through Chat 2's loopback web interface, then reads the result from
Sorcha's own sanitized trace lines in dalamud.log ("[Sorcha] [Trace NNN] <step> PASS|FAIL: <detail>").
Chat 2's event stream is never opened, so no chat is read and its slow stream reconnects cannot block a run.
Exits non-zero when any check fails or times out.

.PARAMETER Summary
Print failures and each test's final result only.

.PARAMETER Test
doctor, presentation, recipe, pose, open, stage, browse, arrival, tryout, texture, dawntrail, outfit, or all (runs those in that
order and stops at the first failure). arrival installs a small generated mod with no files through Penumbra and deletes it again;
tryout does the same through an XIV Mod Archive card's one-click path (check, install, file under Sorcha tryouts,
preview). texture does it for a generated tattoo shared as a loose texture, which Sorcha builds into a mod for the
character's skin. dawntrail does it for a generated ear and gear mod made before Dawntrail, which Sorcha updates and installs
again before showing it. ears previews an installed ear mod that reshapes the character's race's ears (it needs
one, so all leaves it out) and checks the ear shape it switches to and puts back. outfit puts a chest item on and
back on Tattoos while the outfit is hidden and requires the chest slot hidden again. covered needs a worn look whose
solid clothes cover a mod's piercing, so all leaves it out: the piercing must hide, show without the outfit and hide again. tattoo does it for a real tattoo's texture from XIV Mod Archive, so all leaves it out like xma.
recolor previews the installed Happy Crimmas Sweaters over Yawn's Cropped Turtleneck, so all leaves it out.
animation installs a generated emote mod that swaps two of the game's dances, previews it, checks that the studio
plays the dance with the mod's animation, and deletes the mod again; it is not part of all yet. idle does the same for
an idle mod that swaps standing pose 1 for pose 2, and effect for a mod that only swaps /dote's effect for another.
pair downloads XIV Mod Archive's Waltz Dance for Couples, previews it with Add partner and holds both dancers for
about 12 seconds, then adds the partner again as a copy of the player with its mods (and of the player's target, if
there is one) and requires each copy to load every mod file the copied character loads, to dance the other gender's
part when it has the actor's gender, and to keep looping for 6 seconds, then deletes the mod if it installed it; it downloads a real mod, so all leaves it out. parts does the
same with XIV Mod Archive's Making out, whose two parts are options of one group: the partner gets the other option.
duet installs generated mods with the game's own files. The partner holds the second mod's pose beside the actor
dancing from the first. A third package arrives after exit to check that the shared download updates the saved copy.
couple downloads a couple pose from XIV Mod Archive's Poses (Seraya's Duo Pose Pack 1 unless -ModId names another),
poses the actor with its first file and a partner with its second where the files place it, holds both for about 10
seconds and checks that leaving Poses brings the standing idle back; it downloads a real mod, so all leaves it out.
bust shows bust sizes 100 and 300, then heights 150, 100, 101 and 200, on a female preset of the character, outfit hidden,
for about 30 seconds, for recordings.
demo previews a hair mod and a clothing mod from their cards at a readable pace, then leaves through Exit (about 20
seconds), for the README's recording; it refuses to start while a saved look is worn.
xma loads XIV Mod Archive mod pages and downloads a real mod through Sorcha's browser, so all leaves it out and it
gets at least 300 seconds (it may first wait for the browser and Cloudflare's check). heliosphere reads an XMA mod page
that links to Heliosphere, then builds its package and a named shared variant in the same browser. Both temporary
packages are removed after inspection. The all suite skips these downloads.
required reads an XIV Mod Archive mod page (Happy Crimmas Sweaters unless -ModId names another) and the pages it links
to through Sorcha's browser, and traces which links Sorcha reads as required mods; it installs nothing, and all leaves
it out.
mega reads an XMA mod page whose download is a Mega folder, lists the folder through Mega's API and downloads and
decrypts its modpacks into a test folder, so all leaves it out too. drive reads an XMA mod page whose download is a
Google Drive folder, lists the folder and downloads its modpack (about 27 MB) into a test folder; all leaves it out.
patreon reads an XMA mod page whose download is a public Patreon post, reads the post and downloads its modpack (about
7 MB) into a test folder; all leaves it out.
hosts is a survey, not a check: it reads up to 80 XIV Mod Archive mod pages, one every 3 s or more (about four
minutes), and counts where mods without a one-click file keep their downloads; all leaves it out.
files writes every file Penumbra serves the real character, with the mod each comes from, to player-files.txt in
Sorcha's config folder (what Penumbra's On-Screen tab shows); a diagnostic, so all leaves it out.
clone is a survey for a partner cloned from a character on screen: for the player's target (or the player) it traces
what Penumbra, Glamourer and Customize+ let Sorcha read, and whether the target is a Lightless pair, as counts and
result codes only; all leaves it out.
wear wears a test recipe (a tattoo that fits the body, the tattoo fixture when it does) on the real character, which Lightless pairs can see for about ten
seconds, so all leaves it out; it also reports how many times Lightless pushed character data during the test.
edit needs a saved look worn: it edits a copy of that look (Save as new, the discard question, Save to, Edit), which
sync pairs can see for about a minute, then wears the original again, so all leaves it out.
command needs a saved look worn: it checks that /sorcha wear refuses a name that fits no look, takes the look off
with /sorcha takeoff, then wears it again by its name in capitals; sync pairs see it go and come back, so all leaves
it out.
firstfit puts on every installed clothing mod by its card's icon and requires each fit to start on its own, or the card
to say why none is needed (about four seconds a mod); all leaves it out.
clothes wears each saved look on the real character in the studio and previews 20 installed clothing mods on each,
tracing why any shows nothing (about five minutes), then wears the look worn before again; all leaves it out.
clothes2 does the same with 20 other mods.
shareon and shareoff send /sorcha share on or off, the player's choice to share looks with every sync pair; share
checks the shared look on the character (needs sharing on and the studio closed). It redraws the character, which
sync pairs see, so all leaves them out. sharecheck sends /sorcha share check, which reads what the target shares (the
player's own character without a target).
toggle sends a plain /sorcha (open or close, like the player) and returns once the session traces it; it works
with any loaded build, so tools\Record-Sorcha.ps1 uses it for before/after recordings.
audit sends /sorcha audit, which logs the frame costs since the last report or session change and starts counting
again; tools\Invoke-SorchaAudit.ps1 uses it to measure the closed studio.

.PARAMETER TimeoutSeconds
How long each check may take to report its final result; a check that needs longer (xma) gets its own minimum.

.PARAMETER ModId
With -Test pair, an XIV Mod Archive mod id to run the pair test on instead of the waltz (any couple emote or pose
mod). With -Test couple, an XIV Mod Archive Pose mod id with at least two pose files. With -Test required, any XIV
Mod Archive mod id whose description links other mods.

.PARAMETER Options
With -Test couple and -ModId, what to try after the id (Sorcha's CoupleTestOptions):
[<actor pose number> <partner pose number>] [place <side> <up> <forward> <turn> <height>] [view <degrees>]
[hold <seconds>] [relook] (the partner comes back as a copy of the player after the hold, and is checked again).
For example '3 2 place 0 0 0.45 180 1 view 90 hold 20'. Sorcha refuses anything else, and the run then times out.
With -Test pair and no -ModId, words of two installed emote mods' names ('bull stepdance with bull harvestdance'): the
actor previews the first, the partner plays from the second, and nothing is installed or deleted.
With -Test fit, part of an installed clothing mod's name ('laced in leather'): the studio previews that mod over
the worn look and fits it alone. With -Test firstfit, parts of two such names ('mini dress then slacks'): both are put
on one right after the other, and both must get their fits. With -Test skinfit (run only this way), part of an installed Tattoos mod's name
('love womb'): the studio previews it over the worn look and fits it to the character's skin.

.PARAMETER WaitForReloadAfter
A dalamud.log length captured before a Release build. The harness first waits until the reloaded Sorcha logs
after that point that its code is compiled ([Warmup]), so the checks run against the new build and a test's
first frames are not spent compiling it.
#>
param(
    [ValidateSet('doctor', 'presentation', 'recipe', 'pose', 'open', 'stage', 'browse', 'arrival', 'tryout', 'texture', 'dawntrail', 'ears', 'outfit', 'covered', 'tattoo', 'xma', 'required', 'heliosphere', 'mega', 'drive', 'patreon', 'hosts', 'files', 'clone', 'height', 'fit', 'firstfit', 'skinfit', 'recolor', 'wear', 'edit', 'command', 'clothes', 'clothes2', 'emote', 'companions', 'animation', 'idle', 'effect', 'pair', 'parts', 'duet', 'couple', 'bust', 'demo', 'share', 'shareon', 'shareoff', 'sharecheck', 'toggle', 'audit', 'all')]
    [string]$Test = 'doctor',
    [ValidateRange(10, 600)]
    [int]$TimeoutSeconds = 120,
    [ValidatePattern('^\d{1,9}$')]
    [string]$ModId,
    [ValidatePattern('^[a-z0-9 .\-]{1,160}$')]
    [string]$Options,
    [long]$WaitForReloadAfter = -1,
    [switch]$Summary
)

$ErrorActionPreference = 'Stop'

$logPath = Join-Path $env:APPDATA 'XIVLauncher\dalamud.log'
# ValidateSet is the command allow-list. Ordinary tests use their name for both the command and the
# trace. The explicit all suite below excludes tests that need special fixtures, downloads or a visible action.
function Get-SorchaTestSpec([string]$Name) {
    switch ($Name) {
        'doctor'      { return @{ Command = '/sorcha doctor'; Steps = 'doctor.'; Finish = 'doctor.summary' } }
        'shareon'     { return @{ Command = '/sorcha share on'; Steps = 'share.'; Finish = 'share.on' } }
        'shareoff'    { return @{ Command = '/sorcha share off'; Steps = 'share.'; Finish = 'share.off' } }
        'sharecheck'  { return @{ Command = '/sorcha share check'; Steps = 'share.'; Finish = 'share.check' } }
        'toggle'      { return @{ Command = '/sorcha'; Steps = 'session.'; Finish = @('session.open', 'session.close') } }
        'audit'       { return @{ Command = '/sorcha audit'; Steps = 'audit.'; Finish = 'audit.report' } }
    }

    $command = if ($Name -eq 'clothes2') { 'clothes 2' } else { $Name }
    $trace = switch ($Name) {
        'clothes2' { 'clothes' }
        'parts'    { 'pair' }
        'duet'     { 'pair' }
        default    { $Name }
    }
    $spec = @{ Command = "/sorcha test $command"; Steps = "test.$trace."; Finish = "test.$trace.finish" }
    if ($Name -in 'tattoo', 'xma', 'heliosphere', 'mega', 'drive', 'patreon', 'pair', 'parts', 'couple') {
        $spec.MinimumTimeout = 300
    }
    elseif ($Name -in 'hosts', 'clothes', 'clothes2') {
        $spec.MinimumTimeout = 600
    }
    elseif ($Name -eq 'required') {
        $spec.MinimumTimeout = 240
    }
    elseif ($Name -eq 'fit') {
        $spec.MinimumTimeout = 720
    }
    elseif ($Name -eq 'firstfit') {
        # Every installed clothing mod in turn, about four seconds each.
        $spec.MinimumTimeout = 1860
    }
    elseif ($Name -eq 'dawntrail') {
        # It ends by building the update of every installed mod that needs one.
        $spec.MinimumTimeout = 1260
    }
    elseif ($Name -eq 'skinfit') {
        $spec.MinimumTimeout = 420
    }
    elseif ($Name -eq 'emote') {
        # Nearby players see the wave. The studio must not loop it.
        $spec.Before = '/wave'
        $spec.BeforeSeconds = 4
    }
    elseif ($Name -eq 'wear') {
        $spec.Observe = 'Pushing character data'
        $spec.ObserveLabel = 'Lightless pushed character data'
    }
    return $spec
}

if ($ModId -and $Test -notin 'pair', 'couple', 'required') {
    throw '-ModId works only with -Test pair, couple or required.'
}
if ($Options -and $Test -notin 'fit', 'firstfit', 'skinfit' -and -not ($Test -eq 'couple' -and $ModId) -and -not ($Test -eq 'pair' -and -not $ModId)) {
    throw '-Options works only with -Test couple and -ModId, with -Test pair without it, or with -Test fit, firstfit or skinfit.'
}
if ($Test -eq 'skinfit' -and -not $Options) {
    throw '-Test skinfit needs -Options with part of a Tattoos mod''s name.'
}
$all = @('doctor', 'presentation', 'recipe', 'pose', 'open', 'stage', 'browse', 'arrival', 'tryout', 'texture', 'dawntrail', 'outfit')
$traceLine = [regex]'\[Sorcha\] \[Trace \d+\] (?<step>.+?) (?<outcome>PASS|FAIL): (?<detail>.*)$'

function Get-LogLength {
    (Get-Item -LiteralPath $logPath).Length
}

# Yields complete lines appended to dalamud.log after $Offset until $Until returns true or the deadline passes.
function Read-LogLines([long]$Offset, [datetime]$Deadline, [scriptblock]$Until) {
    $stream = [System.IO.FileStream]::new($logPath, 'Open', 'Read', 'ReadWrite, Delete')
    try {
        $null = $stream.Seek($Offset, 'Begin')
        $reader = [System.IO.StreamReader]::new($stream)
        $pending = ''
        while ([datetime]::UtcNow -lt $Deadline) {
            $chunk = $reader.ReadToEnd()
            if ($chunk.Length -eq 0) {
                Start-Sleep -Milliseconds 200
                continue
            }
            $lines = ($pending + $chunk) -split "`r?`n"
            $pending = $lines[-1]
            foreach ($line in $lines[0..($lines.Length - 2)]) {
                if (& $Until $line) {
                    return $true
                }
            }
        }
        return $false
    }
    finally {
        $stream.Dispose()
    }
}

if ($WaitForReloadAfter -ge 0) {
    $reloaded = Read-LogLines $WaitForReloadAfter ([datetime]::UtcNow.AddSeconds(60)) {
        param($line) $line.Contains('[Sorcha] [Warmup] Compiled', [System.StringComparison]::Ordinal)
    }
    if (-not $reloaded) {
        throw 'Dalamud did not reload Sorcha, or Sorcha did not finish compiling, within 60 seconds of the build.'
    }
}

. (Join-Path $PSScriptRoot 'ChatTwoWeb.ps1')
Connect-ChatTwo

# A test's Before command (a game command it needs first) is sent and given BeforeSeconds to finish.
function Send-Command($spec) {
    if ($spec.Before) {
        Send-ChatTwoText $spec.Before
        Start-Sleep -Seconds $spec.BeforeSeconds
    }
    Send-ChatTwoText $spec.Command
}

$selected = if ($Test -eq 'all') { $all } else { @($Test) }
foreach ($name in $selected) {
    $spec = Get-SorchaTestSpec ($name.ToLowerInvariant())
    if ($ModId) { $spec.Command += " $ModId" }
    if ($Options) { $spec.Command += " $Options" }
    $timeout = [Math]::Max($TimeoutSeconds, [int]$spec.MinimumTimeout)
    $offset = Get-LogLength
    Send-Command $spec

    $script:failed = $false
    $script:finishLine = $null
    $script:observed = 0
    $finished = Read-LogLines $offset ([datetime]::UtcNow.AddSeconds($timeout)) {
        param($line)
        # Counted only; the line itself carries pair identifiers and is never printed.
        if ($spec.Observe -and $line.Contains($spec.Observe, [System.StringComparison]::Ordinal)) {
            $script:observed++
        }
        $match = $traceLine.Match($line)
        if (-not $match.Success -or -not $match.Groups['step'].Value.StartsWith($spec.Steps, [System.StringComparison]::Ordinal)) {
            return $false
        }
        $outcome = $match.Groups['outcome'].Value
        # Console output, not Write-Output: this block's return value must stay a single boolean.
        $final = $spec.Finish -contains $match.Groups['step'].Value
        if (-not $Summary -or $final -or $outcome -eq 'FAIL') {
            [Console]::WriteLine("[$name] $outcome $($match.Groups['step'].Value): $($match.Groups['detail'].Value)")
        }
        if ($outcome -eq 'FAIL') {
            $script:failed = $true
        }
        return $final
    }

    if (-not $finished) {
        throw "$($spec.Command) did not report a final result within $timeout seconds. Run tools\Get-SorchaLog.ps1 for the trace."
    }
    if ($spec.Observe) {
        Write-Output "[$name] $($spec.ObserveLabel) $script:observed time(s) during the test (0 can also mean no pair was online)."
    }
    if ($script:failed) {
        throw "$($spec.Command) reported a failure."
    }
}
