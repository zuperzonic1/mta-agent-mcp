#Requires -Version 5.1
<#
.SYNOPSIS
    Smoke test for the MCP client-debugging tools.

.DESCRIPTION
    Verifies the four client tools are exposed with the expected argument
    schemas, runs always-safe negative checks (missing / unknown player and the
    documented ClickUI limitation), and optionally exercises a real online
    player's client.

    Without -Player this test needs no connected player and does not mutate
    gameplay. It does require the updated debugCompanion resource to be
    deployed for the unknown-player check to reach the new HTTP exports.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\scripts\client-smoke-test.ps1

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\scripts\client-smoke-test.ps1 -Player Alice

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\scripts\client-smoke-test.ps1 -Player Alice -IncludeKeyPress
#>
[CmdletBinding()]
param(
    [string]$McpUrl = 'http://localhost:5277/',
    [string]$Player = '',
    [switch]$IncludeKeyPress
)

$ErrorActionPreference = 'Stop'
$script:RequestId = 0
$script:Failures = 0
$script:Passes = 0

function Write-Result {
    param([bool]$Ok, [string]$Name, [string]$Detail = '')

    if ($Ok) {
        $script:Passes++
        Write-Host ("PASS  {0}{1}" -f $Name, $(if ($Detail) { "  ($Detail)" } else { '' })) -ForegroundColor Green
    }
    else {
        $script:Failures++
        Write-Host ("FAIL  {0}{1}" -f $Name, $(if ($Detail) { "  ($Detail)" } else { '' })) -ForegroundColor Red
    }
}

function Invoke-Mcp {
    param(
        [Parameter(Mandatory)][string]$Method,
        [hashtable]$Params = @{}
    )

    $script:RequestId++
    $payload = @{
        jsonrpc = '2.0'
        id      = $script:RequestId
        method  = $Method
        params  = $Params
    } | ConvertTo-Json -Depth 30 -Compress

    $response = Invoke-WebRequest -UseBasicParsing -Uri $McpUrl -Method Post `
        -ContentType 'application/json' `
        -Headers @{ Accept = 'application/json, text/event-stream' } `
        -Body $payload -TimeoutSec 90

    $content = $response.Content
    $dataMatches = [regex]::Matches($content, '(?m)^data: (.+)$')
    if ($dataMatches.Count -gt 0) {
        $json = $dataMatches[$dataMatches.Count - 1].Groups[1].Value
    }
    else {
        $json = $content
    }

    $message = $json | ConvertFrom-Json
    if ($null -ne $message.error) {
        throw "JSON-RPC error $($message.error.code): $($message.error.message)"
    }

    return $message
}

function Invoke-ToolText {
    param(
        [Parameter(Mandatory)][string]$Name,
        [hashtable]$Arguments = @{}
    )

    $response = Invoke-Mcp -Method 'tools/call' -Params @{
        name      = $Name
        arguments = $Arguments
    }

    $text = (@($response.result.content) | ForEach-Object { $_.text }) -join "`n"
    if ($response.result.isError) {
        throw "tool returned isError: $text"
    }
    if ([string]::IsNullOrWhiteSpace($text)) {
        throw 'tool returned an empty response'
    }

    return $text.Trim()
}

function Get-SchemaPropertyNames {
    param([Parameter(Mandatory)]$Tool)

    if ($null -eq $Tool.inputSchema -or $null -eq $Tool.inputSchema.properties) {
        return @()
    }

    return @($Tool.inputSchema.properties.PSObject.Properties | ForEach-Object { $_.Name })
}

Write-Host "MTA Agent MCP client-debug smoke test: $McpUrl" -ForegroundColor Cyan

try {
    $initialize = Invoke-Mcp -Method 'initialize' -Params @{
        protocolVersion = '2025-06-18'
        capabilities    = @{}
        clientInfo      = @{ name = 'mta-client-smoke-test'; version = '1.0' }
    }
    Write-Result $true 'initialize' "$($initialize.result.serverInfo.name) $($initialize.result.serverInfo.version)"
}
catch {
    Write-Result $false 'initialize' $_.Exception.Message
    exit 1
}

try {
    $list = Invoke-Mcp -Method 'tools/list'
    $tools = @{}
    foreach ($tool in @($list.result.tools)) {
        $tools[$tool.name] = $tool
    }

    $expected = @{
        RunClientCode  = @('player', 'code', 'timeoutMs')
        GetClientState = @('player')
        SendKey        = @('player', 'key', 'downMs')
        ClickUI        = @('player', 'screenX', 'screenY')
    }

    foreach ($name in $expected.Keys) {
        if (-not $tools.ContainsKey($name)) {
            Write-Result $false "schema:$name" 'tool is missing from tools/list'
            continue
        }

        $actual = @(Get-SchemaPropertyNames -Tool $tools[$name])
        $missing = @($expected[$name] | Where-Object { $_ -notin $actual })
        if ($missing.Count -eq 0) {
            Write-Result $true "schema:$name" ($actual -join ', ')
        }
        else {
            Write-Result $false "schema:$name" "missing arguments: $($missing -join ', ')"
        }
    }
}
catch {
    Write-Result $false 'tools/list' $_.Exception.Message
    exit 1
}

function Test-TextPattern {
    param(
        [string]$Name,
        [string]$Text,
        [string]$Pattern,
        [string]$Detail = ''
    )

    if ($Text -match $Pattern) {
        Write-Result $true $Name $Detail
    }
    else {
        $preview = if ($Text.Length -gt 300) { $Text.Substring(0, 300) + '...' } else { $Text }
        Write-Result $false $Name "unexpected response: $preview"
    }
}

Write-Host ''
Write-Host 'Safe negative checks (no player required)' -ForegroundColor Cyan

try {
    $text = Invoke-ToolText -Name 'RunClientCode' -Arguments @{ code = 'return 1' }
    Test-TextPattern 'RunClientCode:missing-player' $text 'player is required' 'rejected before client RPC'
}
catch {
    Write-Result $false 'RunClientCode:missing-player' $_.Exception.Message
}

try {
    $text = Invoke-ToolText -Name 'GetClientState' -Arguments @{}
    Test-TextPattern 'GetClientState:missing-player' $text 'player is required' 'rejected before client RPC'
}
catch {
    Write-Result $false 'GetClientState:missing-player' $_.Exception.Message
}

try {
    $text = Invoke-ToolText -Name 'SendKey' -Arguments @{ key = 'w' }
    Test-TextPattern 'SendKey:missing-player' $text 'player is required' 'rejected before client RPC'
}
catch {
    Write-Result $false 'SendKey:missing-player' $_.Exception.Message
}

try {
    $text = Invoke-ToolText -Name 'RunClientCode' -Arguments @{
        player = '__smoke_test_missing_player__'
        code   = 'return 1'
        timeoutMs = 1000
    }
    Test-TextPattern 'RunClientCode:unknown-player' $text 'is not online' 'debugCompanion client export answered'
}
catch {
    Write-Result $false 'RunClientCode:unknown-player' $_.Exception.Message
}

try {
    $text = Invoke-ToolText -Name 'SendKey' -Arguments @{
        player = '__smoke_test_missing_player__'
        key    = 'w'
        downMs = 100
    }
    Test-TextPattern 'SendKey:unknown-player' $text 'is not online' 'debugCompanion client export answered'
}
catch {
    Write-Result $false 'SendKey:unknown-player' $_.Exception.Message
}

try {
    $text = Invoke-ToolText -Name 'ClickUI' -Arguments @{ screenX = 10; screenY = 20 }
    Test-TextPattern 'ClickUI:unavailable' $text '^Unavailable:' 'documented limitation returned'
}
catch {
    Write-Result $false 'ClickUI:unavailable' $_.Exception.Message
}

if ([string]::IsNullOrWhiteSpace($Player)) {
    Write-Host ''
    Write-Host 'No -Player supplied: skipping live client checks.' -ForegroundColor Yellow
}
else {
    Write-Host ''
    Write-Host "Live client checks for '$Player'" -ForegroundColor Cyan

    try {
        $text = Invoke-ToolText -Name 'GetClientState' -Arguments @{ player = $Player }
        $json = $text | ConvertFrom-Json
        $ok = ($null -ne $json.player) -and ($null -ne $json.screen) -and
              ($null -ne $json.hud) -and ($null -ne $json.controls) -and
              ([int]$json.screen.width -gt 0)
        if ($ok) {
            Write-Result $true 'GetClientState:live' "player=$($json.player), screen=$($json.screen.width)x$($json.screen.height)"
        }
        else {
            Write-Result $false 'GetClientState:live' 'response lacks player/screen/hud/controls'
        }
    }
    catch {
        Write-Result $false 'GetClientState:live' $_.Exception.Message
    }

    try {
        $code = '(function() return toJSON({ marker = "mcp-client-smoke", player = getPlayerName(localPlayer), tick = getTickCount() }) end)()'
        $text = Invoke-ToolText -Name 'RunClientCode' -Arguments @{
            player = $Player
            code   = $code
            timeoutMs = 5000
        }
        $json = $text | ConvertFrom-Json
        if ($json.marker -eq 'mcp-client-smoke') {
            Write-Result $true 'RunClientCode:live' "player=$($json.player)"
        }
        else {
            Write-Result $false 'RunClientCode:live' "unexpected response: $text"
        }
    }
    catch {
        Write-Result $false 'RunClientCode:live' $_.Exception.Message
    }

    if ($IncludeKeyPress) {
        try {
            $text = Invoke-ToolText -Name 'SendKey' -Arguments @{
                player = $Player
                key    = 'w'
                downMs = 100
            }
            $json = $text | ConvertFrom-Json
            if ($json.ok -eq $true -and $json.control -eq 'forwards' -and $json.releaseScheduled -eq $true) {
                Write-Result $true 'SendKey:live' "control=$($json.control), downMs=$($json.downMs)"
            }
            else {
                Write-Result $false 'SendKey:live' "unexpected response: $text"
            }
        }
        catch {
            Write-Result $false 'SendKey:live' $_.Exception.Message
        }
    }
}

Write-Host ''
Write-Host ("Result: {0} passed, {1} failed" -f $script:Passes, $script:Failures) -ForegroundColor $(if ($script:Failures -eq 0) { 'Green' } else { 'Red' })

if ($script:Failures -gt 0) {
    exit 1
}
