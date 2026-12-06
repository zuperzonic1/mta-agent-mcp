#Requires -Version 5.1
<#
.SYNOPSIS
    Read-only smoke test for the MTA Agent MCP server.

.DESCRIPTION
    Performs an MCP initialize/tools/list handshake, verifies the expected tool
    names and annotations, then calls read-only tools. RunCode is only called with
    a harmless expression and confirm=true, and is skipped in -ReadOnlyMode. It
    never starts, stops or restarts a resource and never sends mutating Lua.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\scripts\smoke-test.ps1

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\scripts\smoke-test.ps1 -ReadOnlyMode

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\scripts\smoke-test.ps1 -IncludeScreenshot
#>
[CmdletBinding()]
param(
    [string]$McpUrl = 'http://localhost:5277/',
    [switch]$IncludeScreenshot,
    [switch]$SkipServerLog,
    [switch]$ReadOnlyMode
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
        -Body $payload -TimeoutSec 60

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

function Invoke-ReadOnlyTool {
    param(
        [Parameter(Mandatory)][string]$Name,
        [hashtable]$Arguments = @{}
    )

    $response = Invoke-Mcp -Method 'tools/call' -Params @{
        name      = $Name
        arguments = $Arguments
    }

    if ($response.result.isError) {
        $text = (@($response.result.content) | ForEach-Object { $_.text }) -join "`n"
        throw "tool returned isError: $text"
    }

    $text = (@($response.result.content) | ForEach-Object { $_.text }) -join "`n"
    if ([string]::IsNullOrWhiteSpace($text)) {
        throw 'tool returned an empty response'
    }

    if ($text -match '^Error:') {
        throw $text.Trim()
    }

    return $text
}

Write-Host "MTA Agent MCP smoke test: $McpUrl" -ForegroundColor Cyan

try {
    $initialize = Invoke-Mcp -Method 'initialize' -Params @{
        protocolVersion = '2025-06-18'
        capabilities    = @{}
        clientInfo      = @{ name = 'mta-agent-smoke-test'; version = '1.0' }
    }
    $serverName = $initialize.result.serverInfo.name
    Write-Result $true 'initialize' "$serverName $($initialize.result.serverInfo.version)"
}
catch {
    Write-Result $false 'initialize' $_.Exception.Message
    exit 1
}

try {
    $list = Invoke-Mcp -Method 'tools/list'
    $toolNames = @($list.result.tools | ForEach-Object { $_.name })

    $readOnlyTools = @(
        'GetServerStatus', 'GetServerLog', 'GetLogs', 'Screenshot',
        'ListResources', 'GetResourceInfo',
        'ListPlayers', 'GetPlayerInfo',
        'GetTrackerSnapshot', 'GetTrackerHistory', 'GetTrackerEvents',
        'GetMcpHealth', 'GetServerMetrics',
        'GetElementTree', 'GetNearbyElements', 'GetElementData',
        'GetRecentChat', 'GetCommandOutput'
    )
    $writeAdminTools = @(
        'StartResource', 'RestartResource', 'StopResource', 'RunCode', 'GetAuditLog'
    )
    $required = if ($ReadOnlyMode) { $readOnlyTools } else { $readOnlyTools + $writeAdminTools }

    $missing = @($required | Where-Object { $_ -notin $toolNames })
    if ($missing.Count -eq 0) {
        Write-Result $true 'tools/list' "$($toolNames.Count) tools"
    }
    else {
        Write-Result $false 'tools/list' "missing: $($missing -join ', ')"
    }

    if ($ReadOnlyMode) {
        $visibleMutating = @($writeAdminTools | Where-Object { $_ -in $toolNames })
        if ($visibleMutating.Count -eq 0) {
            Write-Result $true 'tools/list read-only filtering' "$($writeAdminTools.Count) mutating tools hidden"
        }
        else {
            Write-Result $false 'tools/list read-only filtering' "visible: $($visibleMutating -join ', ')"
        }
    }

    $annotationProblems = @()
    foreach ($name in @('RunCode', 'RestartResource', 'StopResource')) {
        $tool = $list.result.tools | Where-Object { $_.name -eq $name } | Select-Object -First 1
        if ($null -ne $tool -and $tool.annotations.destructiveHint -ne $true) {
            $annotationProblems += "$name is not destructive"
        }
    }
    $statusTool = $list.result.tools | Where-Object { $_.name -eq 'GetServerStatus' } | Select-Object -First 1
    if ($null -ne $statusTool -and $statusTool.annotations.readOnlyHint -ne $true) {
        $annotationProblems += 'GetServerStatus is not read-only'
    }
    if ($annotationProblems.Count -eq 0) {
        Write-Result $true 'tool annotations' 'destructive/read-only hints present'
    }
    else {
        Write-Result $false 'tool annotations' ($annotationProblems -join '; ')
    }
}
catch {
    Write-Result $false 'tools/list' $_.Exception.Message
    exit 1
}

$checks = @(
    @{ Name = 'GetServerStatus'; Arguments = @{}; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return [bool]$json.serverName
        } },
    @{ Name = 'ListResources'; Arguments = @{ state = 'running' }; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return $null -ne $json.resources
        } },
    @{ Name = 'GetResourceInfo'; Arguments = @{ name = 'debugCompanion' }; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return $null -ne $json.found
        } },
    @{ Name = 'ListPlayers'; Arguments = @{}; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return $null -ne $json.count
        } },
    @{ Name = 'GetPlayerInfo'; Arguments = @{ player = '__smoke_test_missing_player__' }; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return ($json.found -eq $false)
        } },
    @{ Name = 'GetTrackerSnapshot'; Arguments = @{}; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return $null -ne $json.available
        } },
    @{ Name = 'GetTrackerHistory'; Arguments = @{ samples = 2 }; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return $null -ne $json.available
        } },
    @{ Name = 'GetTrackerEvents'; Arguments = @{ count = 3 }; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return $null -ne $json.available
        } },
    @{ Name = 'GetLogs'; Arguments = @{ lines = 3 }; Validate = {
            param($text)
            $parsed = $text | ConvertFrom-Json
            return ($parsed -is [array])
        } },
    @{ Name = 'GetMcpHealth'; Arguments = @{ checkMta = $true }; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return [bool]$json.status
        } },
    @{ Name = 'GetServerMetrics'; Arguments = @{}; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return ($null -ne $json.uptimeSeconds -and $null -ne $json.players)
        } },
    @{ Name = 'GetElementTree'; Arguments = @{ depth = 1; limit = 3 }; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return ($null -ne $json.elements -and $null -ne $json.scanned)
        } },
    @{ Name = 'GetNearbyElements'; Arguments = @{ x = 0; y = 0; z = 0; radius = 1; limit = 3 }; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return $null -ne $json.count
        } },
    @{ Name = 'GetElementData'; Arguments = @{ element = 'root'; limit = 5 }; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return $null -ne $json.data
        } },
    @{ Name = 'GetRecentChat'; Arguments = @{ count = 3 }; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return $null -ne $json.available
        } },
    @{ Name = 'GetCommandOutput'; Arguments = @{ lines = 3 }; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return $null -ne $json.lines
        } }
)

if (-not $ReadOnlyMode) {
    $checks += @{ Name = 'GetAuditLog'; Arguments = @{ lines = 3 }; Validate = {
            param($text)
            return (-not [string]::IsNullOrWhiteSpace($text))
        } }
    $checks += @{ Name = 'RunCode'; Arguments = @{ code = '(function() return getServerName() end)()'; confirm = $true }; Validate = {
            param($text)
            return (-not [string]::IsNullOrWhiteSpace($text))
        } }
}

if (-not $SkipServerLog) {
    $checks += @{ Name = 'GetServerLog'; Arguments = @{ lines = 5 }; Validate = {
            param($text)
            return (-not [string]::IsNullOrWhiteSpace($text))
        } }
}

foreach ($check in $checks) {
    try {
        $text = Invoke-ReadOnlyTool -Name $check.Name -Arguments $check.Arguments
        $valid = & $check.Validate $text
        if ($valid) {
            $preview = ($text -replace '\s+', ' ')
            if ($preview.Length -gt 80) { $preview = $preview.Substring(0, 80) + '…' }
            Write-Result $true $check.Name $preview
        }
        else {
            Write-Result $false $check.Name 'unexpected response shape'
        }
    }
    catch {
        Write-Result $false $check.Name $_.Exception.Message
    }
}

if ($ReadOnlyMode) {
    try {
        $response = Invoke-Mcp -Method 'tools/call' -Params @{
            name      = 'RunCode'
            arguments = @{ code = '(function() return getServerName() end)()'; confirm = $true }
        }
        $text = (@($response.result.content) | ForEach-Object { $_.text }) -join "`n"
        if ($response.result.isError -or $text -match 'unavailable|disabled|not found|unknown') {
            Write-Result $true 'readOnly enforcement' 'mutating tool rejected'
        }
        else {
            Write-Result $false 'readOnly enforcement' 'RunCode was callable in read-only mode'
        }
    }
    catch {
        Write-Result $true 'readOnly enforcement' 'mutating tool rejected'
    }
}

if ($IncludeScreenshot) {
    try {
        $text = Invoke-ReadOnlyTool -Name 'Screenshot'
        $match = [regex]::Match($text, '(?<path>[A-Za-z]:\\.+?\.png)')
        if (-not $match.Success) {
            throw "could not find PNG path in: $text"
        }

        $path = $match.Groups['path'].Value
        if (-not (Test-Path -LiteralPath $path)) {
            throw "PNG was not written: $path"
        }

        $size = (Get-Item -LiteralPath $path).Length
        if ($size -lt 100) {
            throw "PNG is unexpectedly small: $size bytes"
        }

        Write-Result $true 'Screenshot' "$path ($size bytes)"
    }
    catch {
        Write-Result $false 'Screenshot' $_.Exception.Message
    }
}

Write-Host ''
Write-Host ("Result: {0} passed, {1} failed" -f $script:Passes, $script:Failures) -ForegroundColor $(if ($script:Failures -eq 0) { 'Green' } else { 'Red' })
if ($script:Failures -gt 0) {
    exit 1
}
