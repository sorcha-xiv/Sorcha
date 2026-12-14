<#
.SYNOPSIS
Runs Sorcha's in-game checks unattended in the running game and reports their sanitized results.

.DESCRIPTION
Sends each allow-listed /sorcha command through Chat 2's loopback web interface, then reads the result from
Sorcha's own sanitized trace lines in dalamud.log ("[Sorcha] [Trace NNN] <step> PASS|FAIL: <detail>").
Chat 2's event stream is never opened, so no chat is read and its slow stream reconnects cannot block a run.
Exits non-zero when any check fails or times out.

.PARAMETER Test
doctor, presentation, recipe, pose, open, stage, browse, arrival, tryout, texture, dawntrail, outfit, or all (runs those in that
order and stops at the first failure). arrival installs a small generated mod with no files through Penumbra and deletes it again;
tryout does the same through an XIV Mod Archive card's one-click path (check, install, file under Sorcha tryouts,
preview). texture does it for a generated tattoo shared as a loose texture, which Sorcha builds into a mod for the
character's skin. dawntrail does it for a generated ear mod made before Dawntrail, which Sorcha updates and installs
again before showing it. ears previews an installed ear mod that reshapes the character's race's ears (it needs
one, so all leaves it out) and checks the ear shape it switches to and puts back. outfit puts a chest item on and
back on Tattoos while the outfit is hidden and requires the chest slot hidden again. tattoo does it for a real tattoo's texture from XIV Mod Archive, so all leaves it out like xma.
recolor previews the installed Happy Crimmas Sweaters over Yawn's Cropped Turtleneck, so all leaves it out.
animation installs a generated emote mod that swaps two of the game's dances, previews it, checks that the studio
plays the dance with the mod's animation, and deletes the mod again; it is not part of all yet. idle does the same for
an idle mod that swaps standing pose 1 for pose 2.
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
bust shows bust sizes 100 and 300, then heights 150, 100 and 200, on a female preset of the character, outfit hidden,
for about 30 seconds, for recordings.
demo previews a hair mod and a clothing mod from their cards at a readable pace, then leaves through Exit (about 20
seconds), for the README's recording; it refuses to start while a saved look is worn.
xma loads XIV Mod Archive mod pages and downloads a real mod through Sorcha's browser, so all leaves it out and it
gets at least 300 seconds (it may first wait for the browser and Cloudflare's check). heliosphere reads an XMA mod page
that links to Heliosphere, then builds its package and a named shared variant in the same browser. Both temporary
packages are removed after inspection. The all suite skips these downloads.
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
wear wears a test recipe (the tattoo fixture) on the real character, which Lightless pairs can see for about ten
seconds, so all leaves it out; it also reports how many times Lightless pushed character data during the test.
edit needs a saved look worn: it edits a copy of that look (Save as new, the discard question, Save to, Edit), which
sync pairs can see for about a minute, then wears the original again, so all leaves it out.
command needs a saved look worn: it checks that /sorcha wear refuses a name that fits no look, takes the look off
with /sorcha takeoff, then wears it again by its name in capitals; sync pairs see it go and come back, so all leaves
it out.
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
mod). With -Test couple, an XIV Mod Archive Pose mod id with at least two pose files.

.PARAMETER Options
With -Test couple and -ModId, what to try after the id (Sorcha's CoupleTestOptions):
[<actor pose number> <partner pose number>] [place <side> <up> <forward> <turn> <height>] [view <degrees>]
[hold <seconds>] [relook] (the partner comes back as a copy of the player after the hold, and is checked again).
For example '3 2 place 0 0 0.45 180 1 view 90 hold 20'. Sorcha refuses anything else, and the run then times out.

.PARAMETER WaitForReloadAfter
A dalamud.log length captured before a Release build. The harness first waits until the reloaded Sorcha logs
after that point that its code is compiled ([Warmup]), so the checks run against the new build and a test's
first frames are not spent compiling it.
#>
param(
    [ValidateSet('doctor', 'presentation', 'recipe', 'pose', 'open', 'stage', 'browse', 'arrival', 'tryout', 'texture', 'dawntrail', 'ears', 'outfit', 'tattoo', 'xma', 'heliosphere', 'mega', 'drive', 'patreon', 'hosts', 'files', 'clone', 'height', 'recolor', 'wear', 'edit', 'command', 'clothes', 'clothes2', 'emote', 'companions', 'animation', 'idle', 'pair', 'parts', 'duet', 'couple', 'bust', 'demo', 'share', 'shareon', 'shareoff', 'sharecheck', 'toggle', 'audit', 'all')]
    [string]$Test = 'doctor',
    [ValidateRange(10, 600)]
    [int]$TimeoutSeconds = 120,
    [ValidatePattern('^\d{1,9}$')]
    [string]$ModId,
    [ValidatePattern('^[a-z0-9 .\-]{1,160}$')]
    [string]$Options,
    [long]$WaitForReloadAfter = -1
)

$ErrorActionPreference = 'Stop'

$baseUri = [System.Uri]'http://127.0.0.1:9000/'
$logPath = Join-Path $env:APPDATA 'XIVLauncher\dalamud.log'
$commands = [ordered]@{
    doctor       = @{ Command = '/sorcha doctor'; Steps = 'doctor.'; Finish = 'doctor.summary' }
    presentation = @{ Command = '/sorcha test presentation'; Steps = 'test.presentation.'; Finish = 'test.presentation.finish' }
    recipe       = @{ Command = '/sorcha test recipe'; Steps = 'test.recipe.'; Finish = 'test.recipe.finish' }
    pose         = @{ Command = '/sorcha test pose'; Steps = 'test.pose.'; Finish = 'test.pose.finish' }
    open         = @{ Command = '/sorcha test open'; Steps = 'test.open.'; Finish = 'test.open.finish' }
    stage        = @{ Command = '/sorcha test stage'; Steps = 'test.stage.'; Finish = 'test.stage.finish' }
    browse       = @{ Command = '/sorcha test browse'; Steps = 'test.browse.'; Finish = 'test.browse.finish' }
    arrival      = @{ Command = '/sorcha test arrival'; Steps = 'test.arrival.'; Finish = 'test.arrival.finish' }
    tryout       = @{ Command = '/sorcha test tryout'; Steps = 'test.tryout.'; Finish = 'test.tryout.finish' }
    texture      = @{ Command = '/sorcha test texture'; Steps = 'test.texture.'; Finish = 'test.texture.finish' }
    dawntrail    = @{ Command = '/sorcha test dawntrail'; Steps = 'test.dawntrail.'; Finish = 'test.dawntrail.finish' }
    # Needs an installed ear mod for the character's race and gender, so it runs only by name.
    ears         = @{ Command = '/sorcha test ears'; Steps = 'test.ears.'; Finish = 'test.ears.finish' }
    outfit       = @{ Command = '/sorcha test outfit'; Steps = 'test.outfit.'; Finish = 'test.outfit.finish' }
    # Downloads a real tattoo's texture from XIV Mod Archive through Sorcha's browser, so it runs only by name.
    tattoo       = @{ Command = '/sorcha test tattoo'; Steps = 'test.tattoo.'; Finish = 'test.tattoo.finish'; MinimumTimeout = 300 }
    # Loads XIV Mod Archive mod pages and downloads a real mod through Sorcha's browser, so it runs only by name.
    xma          = @{ Command = '/sorcha test xma'; Steps = 'test.xma.'; Finish = 'test.xma.finish'; MinimumTimeout = 300 }
    # Reads an XIV Mod Archive mod page and builds a real mod's package from Heliosphere, so it runs only by name.
    heliosphere  = @{ Command = '/sorcha test heliosphere'; Steps = 'test.heliosphere.'; Finish = 'test.heliosphere.finish'; MinimumTimeout = 300 }
    # Reads an XIV Mod Archive mod page and downloads a real mod's files from Mega, so it runs only by name.
    mega         = @{ Command = '/sorcha test mega'; Steps = 'test.mega.'; Finish = 'test.mega.finish'; MinimumTimeout = 300 }
    # Reads an XIV Mod Archive mod page and downloads a real mod's file from Google Drive, so it runs only by name.
    drive        = @{ Command = '/sorcha test drive'; Steps = 'test.drive.'; Finish = 'test.drive.finish'; MinimumTimeout = 300 }
    patreon      = @{ Command = '/sorcha test patreon'; Steps = 'test.patreon.'; Finish = 'test.patreon.finish'; MinimumTimeout = 300 }
    # Reads up to 80 XIV Mod Archive mod pages, slowly, to count where mods are hosted, so it runs only by name.
    hosts        = @{ Command = '/sorcha test hosts'; Steps = 'test.hosts.'; Finish = 'test.hosts.finish'; MinimumTimeout = 600 }
    # Writes the files Penumbra serves the character to player-files.txt in Sorcha's config folder; a diagnostic, not a check.
    files        = @{ Command = '/sorcha test files'; Steps = 'test.files.'; Finish = 'test.files.finish' }
    # Reads what a partner clone could copy from the player's target; a survey, not a check.
    clone        = @{ Command = '/sorcha test clone'; Steps = 'test.clone.'; Finish = 'test.clone.finish' }
    # Reads the head height CharacterHeight measures for the player and nearby players; a survey, not a check.
    height       = @{ Command = '/sorcha test height'; Steps = 'test.height.'; Finish = 'test.height.finish' }
    # Needs Happy Crimmas Sweaters and [Yawn] Cropped Turtleneck, so it runs only by name.
    recolor      = @{ Command = '/sorcha test recolor'; Steps = 'test.recolor.'; Finish = 'test.recolor.finish' }
    # Waves first, which nearby players see, so it runs only by name: the studio must not loop the character's last emote.
    emote        = @{ Before = '/wave'; BeforeSeconds = 4; Command = '/sorcha test emote'; Steps = 'test.emote.'; Finish = 'test.emote.finish' }
    # Switches mount and minion, trying a local replacement when available. No web requests.
    companions   = @{ Command = '/sorcha test companions'; Steps = 'test.companions.'; Finish = 'test.companions.finish' }
    # Installs a generated emote mod (a swap between two of the game's dances) through Penumbra and deletes it again.
    animation    = @{ Command = '/sorcha test animation'; Steps = 'test.animation.'; Finish = 'test.animation.finish' }
    # The same for an idle mod (standing pose 1 swapped for pose 2), which Penumbra ties to no emote.
    idle         = @{ Command = '/sorcha test idle'; Steps = 'test.idle.'; Finish = 'test.idle.finish' }
    # Downloads XIV Mod Archive's Waltz Dance for Couples through Sorcha's browser and adds a partner, so it runs only by name.
    pair         = @{ Command = '/sorcha test pair'; Steps = 'test.pair.'; Finish = 'test.pair.finish'; MinimumTimeout = 300 }
    # The same with Making out (XMA 90691), its partner on the mod's other option; it traces under test.pair too.
    parts        = @{ Command = '/sorcha test parts'; Steps = 'test.pair.'; Finish = 'test.pair.finish'; MinimumTimeout = 300 }
    # Generated dance and pose, then a shared package after exit. Traces under test.pair too.
    duet         = @{ Command = '/sorcha test duet'; Steps = 'test.pair.'; Finish = 'test.pair.finish' }
    # Downloads a couple pose from XIV Mod Archive through Sorcha's browser and adds a partner, so it runs only by name.
    couple       = @{ Command = '/sorcha test couple'; Steps = 'test.couple.'; Finish = 'test.couple.finish'; MinimumTimeout = 300 }
    # Holds each bust size and height for a few seconds so a recording shows it; the female preset reaches the real character's state.
    bust         = @{ Command = '/sorcha test bust'; Steps = 'test.bust.'; Finish = 'test.bust.finish' }
    demo         = @{ Command = '/sorcha test demo'; Steps = 'test.demo.'; Finish = 'test.demo.finish' }
    wear         = @{ Command = '/sorcha test wear'; Steps = 'test.wear.'; Finish = 'test.wear.finish'; Observe = 'Pushing character data'; ObserveLabel = 'Lightless pushed character data' }
    # Wears a copy of the worn look on the real character for about a minute, so it runs only by name.
    edit         = @{ Command = '/sorcha test edit'; Steps = 'test.edit.'; Finish = 'test.edit.finish' }
    # Needs a saved look worn and wears it again by name (/sorcha wear), so it runs only by name.
    command      = @{ Command = '/sorcha test command'; Steps = 'test.command.'; Finish = 'test.command.finish' }
    # Wears every saved look on the real character and previews 20 installed clothing mods on each, so it runs only by name.
    clothes      = @{ Command = '/sorcha test clothes'; Steps = 'test.clothes.'; Finish = 'test.clothes.finish'; MinimumTimeout = 600 }
    clothes2     = @{ Command = '/sorcha test clothes 2'; Steps = 'test.clothes.'; Finish = 'test.clothes.finish'; MinimumTimeout = 600 }
    # Redraws the real character, which sync pairs see, so these run only by name.
    share        = @{ Command = '/sorcha test share'; Steps = 'test.share.'; Finish = 'test.share.finish' }
    shareon      = @{ Command = '/sorcha share on'; Steps = 'share.'; Finish = 'share.on' }
    shareoff     = @{ Command = '/sorcha share off'; Steps = 'share.'; Finish = 'share.off' }
    sharecheck   = @{ Command = '/sorcha share check'; Steps = 'share.'; Finish = 'share.check' }
    toggle       = @{ Command = '/sorcha'; Steps = 'session.'; Finish = @('session.open', 'session.close') }
    audit        = @{ Command = '/sorcha audit'; Steps = 'audit.'; Finish = 'audit.report' }
}
if ($ModId) {
    if ($Test -notin 'pair', 'couple') {
        throw '-ModId works only with -Test pair or -Test couple.'
    }
    $commands[$Test].Command = "/sorcha test $Test $ModId"
}
if ($Options) {
    if ($Test -ne 'couple' -or -not $ModId) {
        throw '-Options works only with -Test couple and -ModId.'
    }
    $commands[$Test].Command += " $Options"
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

$configPath = Join-Path $env:APPDATA 'XIVLauncher\pluginConfigs\ChatTwo.json'
$authcode = [string](Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json).WebinterfacePassword
if ([string]::IsNullOrWhiteSpace($authcode)) {
    throw 'Chat 2 web authentication is enabled but no auth code is configured.'
}
$webSession = [Microsoft.PowerShell.Commands.WebRequestSession]::new()

# Chat 2 answers a login with a 303 either way: to /chat with a session cookie, or back to / when the code is wrong
# or its per-address rate limit is active (one login per 10 s, counted from the last accepted one, so back-to-back
# harness runs hit it). Its unauthenticated /send also redirects, so following redirects would turn a refused login
# into a silently dropped command. Nothing here follows redirects.
function Invoke-ChatTwo([string]$Path, [hashtable]$Request) {
    # With -MaximumRedirection 0, PowerShell returns the 303 response and also reports "maximum redirection count
    # exceeded" as an error; ignore that report and treat only a missing response as an unreachable server.
    $response = Invoke-WebRequest -Uri ([System.Uri]::new($baseUri, $Path)) -Method Post -WebSession $webSession -TimeoutSec 10 -UseBasicParsing -MaximumRedirection 0 -SkipHttpErrorCheck -ErrorAction SilentlyContinue @Request
    if ($null -eq $response) {
        throw "Chat 2's web interface is not reachable on 127.0.0.1:9000. Enable and start it in Chat 2's settings."
    }
    $response
}

$loginDeadline = [datetime]::UtcNow.AddSeconds(30)
while ($true) {
    $response = Invoke-ChatTwo 'auth' @{ Body = @{ authcode = $authcode } }
    $location = [string]($response.Headers['Location'] | Select-Object -First 1)
    if ($location.StartsWith('/chat', [System.StringComparison]::Ordinal)) {
        break
    }
    if (-not $location.Contains('Rate', [System.StringComparison]::Ordinal)) {
        throw "Chat 2 refused the web interface auth code (HTTP $([int]$response.StatusCode))."
    }
    if ([datetime]::UtcNow -ge $loginDeadline) {
        throw "Chat 2's login rate limit did not clear within 30 seconds."
    }
    Start-Sleep -Seconds 2
}

function Send-Text([string]$Text) {
    $body = @{ message = $Text } | ConvertTo-Json -Compress
    $response = Invoke-ChatTwo 'send' @{ Body = $body; ContentType = 'application/json' }
    # 201 is the only status that means Chat 2 handed the command to the game.
    if ([int]$response.StatusCode -ne 201) {
        throw "Chat 2 did not accept $Text (HTTP $([int]$response.StatusCode))."
    }
}

# A test's Before command (a game command it needs first) is sent and given BeforeSeconds to finish.
function Send-Command($spec) {
    if ($spec.Before) {
        Send-Text $spec.Before
        Start-Sleep -Seconds $spec.BeforeSeconds
    }
    Send-Text $spec.Command
}

$selected = if ($Test -eq 'all') { $all } else { @($Test) }
foreach ($name in $selected) {
    $spec = $commands[$name]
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
        [Console]::WriteLine("[$name] $outcome $($match.Groups['step'].Value): $($match.Groups['detail'].Value)")
        if ($outcome -eq 'FAIL') {
            $script:failed = $true
        }
        return $spec.Finish -contains $match.Groups['step'].Value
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
