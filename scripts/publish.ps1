param(
    [string]$Output = (Join-Path $PSScriptRoot "..\publish"),
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "..")
$outputPath = [System.IO.Path]::GetFullPath($Output)

dotnet publish (Join-Path $root "MtaDebugCompanionMcp.Http\MtaDebugCompanionMcp.Http.csproj") `
    -c $Configuration `
    -o $outputPath `
    --nologo

Write-Host "Published to $outputPath"
