# Chat 2's loopback web interface (127.0.0.1:9000), the one route tools use to send commands to the running game.
# Dot-source this file, call Connect-ChatTwo once, then Send-ChatTwoText. Nothing here prints the auth code or reads
# chat: Chat 2's event stream is never opened.

$script:chatTwoBase = [System.Uri]'http://127.0.0.1:9000/'
$script:chatTwoSession = $null

# Chat 2 answers a login with a 303 either way: to /chat with a session cookie, or back to / when the code is wrong
# or its per-address rate limit is active (one login per 10 s, counted from the last accepted one, so back-to-back
# tool runs hit it). Its unauthenticated /send also redirects, so following redirects would turn a refused login
# into a silently dropped command. Nothing here follows redirects.
function Invoke-ChatTwo([string]$Path, [hashtable]$Request) {
    # With -MaximumRedirection 0, PowerShell returns the 303 response and also reports "maximum redirection count
    # exceeded" as an error; ignore that report and treat only a missing response as an unreachable server.
    $response = Invoke-WebRequest -Uri ([System.Uri]::new($script:chatTwoBase, $Path)) -Method Post -WebSession $script:chatTwoSession -TimeoutSec 10 -UseBasicParsing -MaximumRedirection 0 -SkipHttpErrorCheck -ErrorAction SilentlyContinue @Request
    if ($null -eq $response) {
        throw "Chat 2's web interface is not reachable on 127.0.0.1:9000. Enable and start it in Chat 2's settings."
    }
    $response
}

function Connect-ChatTwo {
    $configPath = Join-Path $env:APPDATA 'XIVLauncher\pluginConfigs\ChatTwo.json'
    $authcode = [string](Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json).WebinterfacePassword
    if ([string]::IsNullOrWhiteSpace($authcode)) {
        throw 'Chat 2 web authentication is enabled but no auth code is configured.'
    }
    $script:chatTwoSession = [Microsoft.PowerShell.Commands.WebRequestSession]::new()
    $loginDeadline = [datetime]::UtcNow.AddSeconds(30)
    while ($true) {
        $response = Invoke-ChatTwo 'auth' @{ Body = @{ authcode = $authcode } }
        $location = [string]($response.Headers['Location'] | Select-Object -First 1)
        if ($location.StartsWith('/chat', [System.StringComparison]::Ordinal)) {
            return
        }
        if (-not $location.Contains('Rate', [System.StringComparison]::Ordinal)) {
            throw "Chat 2 refused the web interface auth code (HTTP $([int]$response.StatusCode))."
        }
        if ([datetime]::UtcNow -ge $loginDeadline) {
            throw "Chat 2's login rate limit did not clear within 30 seconds."
        }
        Start-Sleep -Seconds 2
    }
}

function Send-ChatTwoText([string]$Text) {
    $body = @{ message = $Text } | ConvertTo-Json -Compress
    $response = Invoke-ChatTwo 'send' @{ Body = $body; ContentType = 'application/json' }
    # 201 is the only status that means Chat 2 handed the command to the game.
    if ([int]$response.StatusCode -ne 201) {
        throw "Chat 2 did not accept $Text (HTTP $([int]$response.StatusCode))."
    }
}
