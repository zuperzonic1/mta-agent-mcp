#Requires -Version 5.1
<#
.SYNOPSIS
    Generate MtaDebugCompanionMcp.Http/appsettings.local.json for this machine.

.DESCRIPTION
    Thin wrapper around the server's --init-config mode. It auto-detects the MTA
    server root, HTTP port, server.log path and debugCompanion API key where it can.
    The existing file is only replaced with -Force.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\scripts\init-config.ps1

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\scripts\init-config.ps1 -ServerPath 'C:\MTA Server' -Force
#>
[CmdletBinding()]
param(
    [string]$ServerPath,
    [string]$Output,
    [switch]$Force,
    [string]$Configuration = 'Release',
    [string]$Dotnet = 'dotnet'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$cliArgs = @('--init-config')
if ($ServerPath) { $cliArgs += @('--server-path', $ServerPath) }
if ($Output) { $cliArgs += @('--output', $Output) }
if ($Force) { $cliArgs += '--force' }

$published = Join-Path $root 'publish\MtaDebugCompanionMcp.Http.dll'
if (Test-Path -LiteralPath $published) {
    & $Dotnet $published @cliArgs
}
else {
    & $Dotnet run --project (Join-Path $root 'MtaDebugCompanionMcp.Http') -c $Configuration -- @cliArgs
}

exit $LASTEXITCODE
