<#
.SYNOPSIS
    Local release build: publishes win-x64, writes SHA256SUMS.txt and a version manifest, creates a zip.
    Publishing to any registry or store is manual and intentionally not part of this script.
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$Output = (Join-Path $PSScriptRoot '..\artifacts')
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repo = Resolve-Path (Join-Path $PSScriptRoot '..')
$publish = Join-Path $Output 'publish\win-x64'
if (Test-Path -LiteralPath $publish) { Remove-Item -LiteralPath $publish -Recurse -Force }
New-Item -ItemType Directory -Path $publish -Force | Out-Null

& dotnet publish (Join-Path $repo 'src\TeamCityDiagnosticMcp.Host\TeamCityDiagnosticMcp.Host.csproj') `
    -c $Configuration -r win-x64 --self-contained true -p:PublishSingleFile=false -o $publish
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }

$files = Get-ChildItem -LiteralPath $publish -File -Recurse
$sums = foreach ($f in $files) {
    $relative = $f.FullName.Substring($publish.Length).TrimStart('\')
    '{0}  {1}' -f (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $relative
}
$sumsFile = Join-Path $Output 'publish\SHA256SUMS.txt'
Set-Content -LiteralPath $sumsFile -Value $sums -Encoding ascii

$version = (Get-Item -LiteralPath (Join-Path $publish 'TeamCityDiagnosticMcp.Host.exe')).VersionInfo.ProductVersion
$manifest = [ordered]@{ product = 'TeamCity Diagnostic MCP'; version = $version; runtime = 'win-x64'; builtUtc = [DateTime]::UtcNow.ToString('o'); fileCount = $files.Count }
$manifest | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $Output 'publish\version.json') -Encoding utf8

$zip = Join-Path $Output ("TeamCityDiagnosticMcp-$version-win-x64.zip")
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
Compress-Archive -Path (Join-Path $Output 'publish\*') -DestinationPath $zip
Write-Host "Created $zip"
