#Requires -Version 5.1
<#
.SYNOPSIS
    Print a redacted MTA debug companion health/doctor report.

.DESCRIPTION
    Thin wrapper around the server's --doctor mode. The report checks configuration,
    API-key presence, MTA connectivity, the server log, screenshot support, audit
    logging, permissions and the .NET runtime. Secrets are never printed.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\scripts\doctor.ps1

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\scripts\doctor.ps1 -SelfTest
#>
[CmdletBinding()]
param(
    [switch]$SelfTest,
    [string]$Configuration = 'Release',
    [string]$Dotnet = 'dotnet'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$cliArgs = @(if ($SelfTest) { '--self-test' } else { '--doctor' })

$published = Join-Path $root 'publish\MtaDebugCompanionMcp.Http.dll'
if (Test-Path -LiteralPath $published) {
    & $Dotnet $published @cliArgs
}
else {
    & $Dotnet run --project (Join-Path $root 'MtaDebugCompanionMcp.Http') -c $Configuration -- @cliArgs
}

exit $LASTEXITCODE
