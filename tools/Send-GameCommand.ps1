<#
.SYNOPSIS
Sends one slash command to the running game through Chat 2's loopback web interface.

.DESCRIPTION
For agent work on the game and plugins (AGENTS.md, "Agent work on the game and mods"), such as /proteus or /penumbra.
Only commands are sent: text without a leading slash, and commands that speak in a chat channel or to another player
(/say, /party, /tell, /echo and the like), are refused, so nothing reaches other players' chat. Prints nothing but
errors; read the result from dalamud.log (tools\Get-SorchaLog.ps1 shows only Sorcha's lines).

.PARAMETER Command
The command, starting with a slash, for example '/proteus'.
#>
param(
    [Parameter(Mandatory)]
    [string]$Command
)

$ErrorActionPreference = 'Stop'

$text = $Command.Trim()
if (-not $text.StartsWith('/', [System.StringComparison]::Ordinal) -or $text.Contains("`n")) {
    throw 'Only a single slash command is sent.'
}
# Chat channels, replies, emotes with text and echoes: commands whose text other players (or the chat log) would see.
$speaking = '^/(s|say|p|party|a|alliance|fc|freecompany|l[1-8]|linkshell[1-8]?|cwl[1-8]|cwlinkshell[1-8]?|t|tell|r|reply|y|yell|sh|shout|n|beginner|novice|e|em|emote|echo|pvpteam|pt)(\s|$)'
if ($text -match $speaking) {
    throw "$($text.Split(' ')[0]) speaks in a chat channel and is not sent."
}

. (Join-Path $PSScriptRoot 'ChatTwoWeb.ps1')
Connect-ChatTwo
Send-ChatTwoText $text
