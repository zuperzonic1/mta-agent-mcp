#Requires -Version 5.1
<#
.SYNOPSIS
    Read-only-by-intent smoke test for the MTA Agent MCP server.

.DESCRIPTION
    Performs an MCP initialize/tools/list handshake, verifies the expected tool
    names, then calls every read-only tool. It does not start, stop or restart a
    resource and only sends non-mutating Lua expressions (for example
    getServerName()).

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\scripts\smoke-test.ps1

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\scripts\smoke-test.ps1 -IncludeScreenshot
#>
[CmdletBinding()]
param(
    [string]$McpUrl = 'http://localhost:5277/',
    [switch]$IncludeScreenshot,
    [switch]$SkipServerLog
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

    $required = @(
        'RunCode', 'GetLogs', 'Screenshot',
        'StartResource', 'StopResource',
        'GetServerStatus', 'GetServerLog', 'ListResources', 'GetResourceInfo',
        'ListPlayers', 'GetPlayerInfo',
        'RunClientCode', 'GetClientState', 'GetClientConsole', 'GetGuiTree', 'CompareScreenshots', 'SendKey', 'RunScenario',
        'WaitForLog', 'GetResourceErrors', 'GetConnectionDiagnostics',
        'ValidateResource', 'RestartResourceSafe', 'GetACLInfo',
        'ListResourceFiles', 'ReadResourceFile', 'SearchResourceFiles',
        'GetMcpHealth', 'GetServerMetrics', 'GetAuditLog', 'GetElementTree', 'GetNearbyElements',
        'GetElementData',
        'LintResource', 'ClickGuiElement', 'SetGuiText', 'ScrollGuiElement',
        'StartEventTrace', 'GetEventTrace', 'StopEventTrace',
        'CaptureState', 'DiffState', 'GetCrashReport', 'GetPerformanceStats',
        'GetAgentContext', 'WaitForPlayer', 'WaitForResourceState'
    )

    $missing = @($required | Where-Object { $_ -notin $toolNames })
    if ($missing.Count -eq 0) {
        Write-Result $true 'tools/list' "$($toolNames.Count) tools"
    }
    else {
        Write-Result $false 'tools/list' "missing: $($missing -join ', ')"
    }

    $byName = @{}
    foreach ($tool in $list.result.tools) { $byName[$tool.name] = $tool }
    $annotationChecks = @(
        @{ Name = 'GetConnectionDiagnostics'; ReadOnly = $true; Destructive = $false; Idempotent = $true },
        @{ Name = 'ValidateResource'; ReadOnly = $true; Destructive = $false; Idempotent = $true },
        @{ Name = 'RestartResourceSafe'; ReadOnly = $false; Destructive = $true; Idempotent = $false },
        @{ Name = 'GetAgentContext'; ReadOnly = $true; Destructive = $false; Idempotent = $true },
        @{ Name = 'WaitForPlayer'; ReadOnly = $true; Destructive = $false; Idempotent = $true },
        @{ Name = 'WaitForResourceState'; ReadOnly = $true; Destructive = $false; Idempotent = $true }
    )
    foreach ($expected in $annotationChecks) {
        $tool = $byName[$expected.Name]
        if ($null -eq $tool -or $null -eq $tool.annotations) {
            Write-Result $false "annotations/$($expected.Name)" 'missing annotations'
            continue
        }

        $ok = ($tool.annotations.readOnlyHint -eq $expected.ReadOnly) -and
              ($tool.annotations.destructiveHint -eq $expected.Destructive) -and
              ($tool.annotations.idempotentHint -eq $expected.Idempotent)
        Write-Result $ok "annotations/$($expected.Name)" "readOnly=$($tool.annotations.readOnlyHint) destructive=$($tool.annotations.destructiveHint) idempotent=$($tool.annotations.idempotentHint)"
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
    @{ Name = 'GetLogs'; Arguments = @{ lines = 3 }; Validate = {
            param($text)
            $parsed = $text | ConvertFrom-Json
            return ($parsed -is [array])
        } },
    @{ Name = 'GetConnectionDiagnostics'; Arguments = @{}; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return ($null -ne $json.http -and $null -ne $json.configuration)
        } },
    @{ Name = 'GetAgentContext'; Arguments = @{ includeRound = $false; errorLimit = 2; playerLimit = 2 }; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return (-not [string]::IsNullOrWhiteSpace($json.summary) -and $null -ne $json.server)
        } },
    @{ Name = 'WaitForPlayer'; Arguments = @{ player = '__smoke_test_missing_player__'; timeoutMs = 200 }; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return ($json.matched -eq $false -and $json.timedOut -eq $true)
        } },
    @{ Name = 'WaitForResourceState'; Arguments = @{ name = 'debugCompanion'; state = 'running'; timeoutMs = 0 }; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return ($json.matched -eq $true -and $json.state -eq 'running')
        } },
    @{ Name = 'WaitForLog'; Arguments = @{ pattern = '__smoke_test_unlikely_pattern__'; timeoutMs = 200; mode = 'text' }; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return ($json.matched -eq $false -and $json.timedOut -eq $true)
        } },
    @{ Name = 'GetResourceErrors'; Arguments = @{ name = 'debugCompanion'; lines = 5 }; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return ($null -ne $json.available -and $null -ne $json.counts)
        } },
    @{ Name = 'ValidateResource'; Arguments = @{ name = 'debugCompanion' }; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return ($null -ne $json.available -and $json.resource -eq 'debugCompanion')
        } },
    @{ Name = 'GetACLInfo'; Arguments = @{ subject = 'resource.debugCompanion' }; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return ($null -ne $json.available)
        } },
    @{ Name = 'ListResourceFiles'; Arguments = @{ name = 'debugCompanion' }; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return ($json.available -eq $true -and $json.count -gt 0)
        } },
    @{ Name = 'ReadResourceFile'; Arguments = @{ name = 'debugCompanion'; path = 'meta.xml'; maxChars = 5000 }; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return ($json.available -eq $true -and $json.content -match '<meta')
        } },
    @{ Name = 'SearchResourceFiles'; Arguments = @{ name = 'debugCompanion'; query = 'httpRun'; maxResults = 5 }; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return ($json.available -eq $true -and $json.count -gt 0)
        } },
    @{ Name = 'GetMcpHealth'; Arguments = @{}; Validate = {
            param($text)
            return (-not [string]::IsNullOrWhiteSpace($text))
        } },
    @{ Name = 'GetServerMetrics'; Arguments = @{}; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return ($null -ne $json.serverName -and $null -ne $json.entities)
        } },
    @{ Name = 'GetAuditLog'; Arguments = @{ lines = 2 }; Validate = {
            param($text)
            return (-not [string]::IsNullOrWhiteSpace($text))
        } },
    @{ Name = 'GetElementTree'; Arguments = @{ depth = 1; limit = 5 }; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return ($json.found -eq $true -and $null -ne $json.elements)
        } },
    @{ Name = 'LintResource'; Arguments = @{ name = 'debugCompanion' }; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return ($json.available -eq $true -and $null -ne $json.checks)
        } },
    @{ Name = 'GetCrashReport'; Arguments = @{ lines = 50 }; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return ($null -ne $json.scannedLines -and $null -ne $json.matched)
        } },
    @{ Name = 'GetPerformanceStats'; Arguments = @{ limit = 5 }; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return ($json.available -eq $true -and $null -ne $json.columns)
        } },
    @{ Name = 'CaptureState'; Arguments = @{}; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return ($json.ok -eq $true -and $null -ne $json.counts)
        } },
    @{ Name = 'DiffState'; Arguments = @{}; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return ($json.available -eq $true -and $null -ne $json.hasChanges)
        } },
    @{ Name = 'StartEventTrace'; Arguments = @{ maxEvents = 50 }; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return ($json.ok -eq $true -and $json.active -eq $true)
        } },
    @{ Name = 'GetEventTrace'; Arguments = @{ count = 5 }; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return ($json.available -eq $true -and $null -ne $json.events)
        } },
    @{ Name = 'StopEventTrace'; Arguments = @{}; Validate = {
            param($text)
            $json = $text | ConvertFrom-Json
            return ($json.ok -eq $true -and $json.active -eq $false)
        } },
    @{ Name = 'RunCode'; Arguments = @{ code = '(function() return getServerName() end)()'; confirm = $true }; Validate = {
            param($text)
            return (-not [string]::IsNullOrWhiteSpace($text))
        } }
)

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

if ($IncludeScreenshot) {
    try {
        $response = Invoke-Mcp -Method 'tools/call' -Params @{
            name      = 'Screenshot'
            arguments = @{}
        }

        if ($response.result.isError) {
            $text = (@($response.result.content) | ForEach-Object { $_.text }) -join "`n"
            throw "tool returned isError: $text"
        }

        $textBlock = @($response.result.content | Where-Object { $_.type -eq 'text' }) | Select-Object -First 1
        $imageBlock = @($response.result.content | Where-Object { $_.type -eq 'image' }) | Select-Object -First 1

        if ([string]::IsNullOrWhiteSpace($textBlock.text)) {
            throw 'Screenshot returned no text metadata block'
        }

        if (-not $imageBlock) {
            throw 'Screenshot returned no image content block'
        }

        if ($imageBlock.mimeType -ne 'image/png') {
            throw "unexpected image MIME type: $($imageBlock.mimeType)"
        }

        $pngBytes = [Convert]::FromBase64String($imageBlock.data)
        if ($pngBytes.Length -lt 100) {
            throw "PNG is unexpectedly small: $($pngBytes.Length) bytes"
        }

        $signature = [byte[]](0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A)
        for ($i = 0; $i -lt $signature.Length; $i++) {
            if ($pngBytes[$i] -ne $signature[$i]) {
                throw 'image block is not a PNG (bad signature)'
            }
        }

        $match = [regex]::Match($textBlock.text, '(?<path>[A-Za-z]:\\.+?\.png)')
        if (-not $match.Success) {
            throw "could not find PNG path in: $($textBlock.text)"
        }

        $path = $match.Groups['path'].Value
        if (-not (Test-Path -LiteralPath $path)) {
            throw "PNG was not written: $path"
        }

        $size = (Get-Item -LiteralPath $path).Length
        Write-Result $true 'Screenshot' "$path ($size bytes, image block $($pngBytes.Length) bytes)"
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






