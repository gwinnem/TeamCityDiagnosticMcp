<#
.SYNOPSIS
    Installs TeamCity Diagnostic MCP for the current Windows user.

.DESCRIPTION
    - Copies a published build into %LOCALAPPDATA%\TeamCityDiagnosticMcp\versions\<version> and points a
      "current" junction at it (atomic switch, previous version kept for rollback).
    - Verifies the SHA256 checksum of the package before anything is copied.
    - Registers the server for Claude Code (~/.claude.json) and Claude Desktop
      (%APPDATA%\Claude\claude_desktop_config.json). Existing files are backed up first, unrelated entries are
      preserved, and the TeamCity token is NEVER written to any JSON file.
    - Creates a sample config.json only if none exists and restricts it to the current user.
    - Idempotent: running it again with the same version changes nothing that matters.
    Never touches the TEAMCITY_TOKEN environment variable and never installs machine-wide.

.PARAMETER PackagePath
    Directory containing the published files (default: ..\artifacts\publish\win-x64 relative to this script).

.PARAMETER ChecksumFile
    SHA256SUMS-style file next to the package (default: <PackagePath>\..\SHA256SUMS.txt). Use -SkipChecksum only for local builds.

.PARAMETER SkipClaudeCode
    Do not register with Claude Code.

.PARAMETER SkipClaudeDesktop
    Do not register with Claude Desktop.

.PARAMETER WhatIf
    Shows what would happen.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$PackagePath,
    [string]$ChecksumFile,
    [switch]$SkipChecksum,
    [switch]$SkipClaudeCode,
    [switch]$SkipClaudeDesktop,
    [string]$ServerName = 'teamcity-diagnostic'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$exeName = 'TeamCityDiagnosticMcp.Host.exe'
$root = Join-Path $env:LOCALAPPDATA 'TeamCityDiagnosticMcp'
$versions = Join-Path $root 'versions'
$current = Join-Path $root 'current'
$configPath = Join-Path $root 'config.json'

if (-not $PackagePath) { $PackagePath = Join-Path $PSScriptRoot '..\artifacts\publish\win-x64' }
$PackagePath = (Resolve-Path -LiteralPath $PackagePath).Path
if (-not (Test-Path -LiteralPath (Join-Path $PackagePath $exeName))) { throw "Package does not contain $exeName : $PackagePath" }

$rollback = New-Object System.Collections.Generic.List[scriptblock]
function Invoke-Rollback {
    for ($i = $rollback.Count - 1; $i -ge 0; $i--) { try { & $rollback[$i] } catch { Write-Warning "Rollback step failed: $($_.Exception.Message)" } }
}

function Get-PackageVersion([string]$path) {
    $info = (Get-Item -LiteralPath (Join-Path $path $exeName)).VersionInfo
    $v = if ($info.ProductVersion) { $info.ProductVersion } else { $info.FileVersion }
    if (-not $v) { throw 'Cannot determine package version.' }
    return ($v -split '[+\s]')[0]
}

function Test-Checksum([string]$path, [string]$sumsFile) {
    if (-not (Test-Path -LiteralPath $sumsFile)) { throw "Checksum file not found: $sumsFile (use -SkipChecksum for local builds)." }
    $lines = Get-Content -LiteralPath $sumsFile | Where-Object { $_ -match '^[0-9a-fA-F]{64}\s+\*?(.+)$' }
    if (-not $lines) { throw 'Checksum file contains no entries.' }
    foreach ($line in $lines) {
        if ($line -notmatch '^([0-9a-fA-F]{64})\s+\*?(.+)$') { continue }
        $expected = $Matches[1].ToLowerInvariant(); $relative = $Matches[2].Trim()
        $file = Join-Path $path $relative
        if (-not (Test-Path -LiteralPath $file)) { throw "Checksummed file missing: $relative" }
        $actual = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actual -ne $expected) { throw "Checksum mismatch: $relative" }
    }
}

function Write-JsonAtomic([string]$path, $object) {
    $temp = "$path.tmp-$([guid]::NewGuid().ToString('N'))"
    $json = $object | ConvertTo-Json -Depth 32
    [System.IO.File]::WriteAllText($temp, $json, (New-Object System.Text.UTF8Encoding($false)))
    Move-Item -LiteralPath $temp -Destination $path -Force
}

function Register-Server([string]$file, [string]$label, [string]$command) {
    $dir = Split-Path -Parent $file
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $existed = Test-Path -LiteralPath $file
    $backup = $null
    if ($existed) {
        $backup = "$file.teamcity-mcp.bak"
        if (-not (Test-Path -LiteralPath $backup)) { Copy-Item -LiteralPath $file -Destination $backup }
        $text = Get-Content -LiteralPath $file -Raw
        try { $doc = if ([string]::IsNullOrWhiteSpace($text)) { [pscustomobject]@{} } else { $text | ConvertFrom-Json } }
        catch { throw "$label configuration is not valid JSON; refusing to modify it: $file" }
    } else {
        $doc = [pscustomobject]@{}
    }

    if (-not ($doc.PSObject.Properties.Name -contains 'mcpServers')) { $doc | Add-Member -NotePropertyName mcpServers -NotePropertyValue ([pscustomobject]@{}) }
    $entry = [pscustomobject]@{ command = $command; args = @('--config', $configPath) }
    if ($doc.mcpServers.PSObject.Properties.Name -contains $ServerName) { $doc.mcpServers.$ServerName = $entry }
    else { $doc.mcpServers | Add-Member -NotePropertyName $ServerName -NotePropertyValue $entry }

    if ($PSCmdlet.ShouldProcess($file, "Register $ServerName for $label")) {
        Write-JsonAtomic $file $doc
        $rollback.Add({ if ($backup -and (Test-Path -LiteralPath $backup)) { Copy-Item -LiteralPath $backup -Destination $file -Force } elseif (-not $existed) { Remove-Item -LiteralPath $file -Force -ErrorAction SilentlyContinue } }.GetNewClosure())
        Write-Host "Registered with $label."
    }
}

try {
    if (-not $SkipChecksum) {
        if (-not $ChecksumFile) { $ChecksumFile = Join-Path (Split-Path -Parent $PackagePath) 'SHA256SUMS.txt' }
        Test-Checksum $PackagePath $ChecksumFile
        Write-Host 'Checksum verified.'
    } else { Write-Warning 'Checksum verification skipped.' }

    $version = Get-PackageVersion $PackagePath
    if ($version -notmatch '^[0-9A-Za-z][0-9A-Za-z.\-]{0,63}$') { throw "Unsafe version string: $version" }
    $target = Join-Path $versions $version

    foreach ($d in @($root, $versions)) { if (-not (Test-Path -LiteralPath $d)) { New-Item -ItemType Directory -Path $d -Force | Out-Null } }

    if (-not (Test-Path -LiteralPath $target)) {
        $staging = "$target.staging-$([guid]::NewGuid().ToString('N'))"
        if ($PSCmdlet.ShouldProcess($target, 'Copy package')) {
            Copy-Item -LiteralPath $PackagePath -Destination $staging -Recurse
            Move-Item -LiteralPath $staging -Destination $target
            $rollback.Add({ Remove-Item -LiteralPath $target -Recurse -Force -ErrorAction SilentlyContinue }.GetNewClosure())
        }
    } else { Write-Host "Version $version already installed." }

    $previousTarget = $null
    if (Test-Path -LiteralPath $current) { $previousTarget = (Get-Item -LiteralPath $current).Target }
    if ($PSCmdlet.ShouldProcess($current, "Point current at $version")) {
        if (Test-Path -LiteralPath $current) { (Get-Item -LiteralPath $current).Delete() }
        New-Item -ItemType Junction -Path $current -Target $target | Out-Null
        $rollback.Add({
            if (Test-Path -LiteralPath $current) { (Get-Item -LiteralPath $current).Delete() }
            if ($previousTarget) { New-Item -ItemType Junction -Path $current -Target ([string]($previousTarget | Select-Object -First 1)) | Out-Null }
        }.GetNewClosure())
    }

    if (-not (Test-Path -LiteralPath $configPath)) {
        $sample = Join-Path $PSScriptRoot '..\examples\config.sample.json'
        if ((Test-Path -LiteralPath $sample) -and $PSCmdlet.ShouldProcess($configPath, 'Create sample configuration')) {
            Copy-Item -LiteralPath $sample -Destination $configPath
            Write-Host "Created sample configuration: $configPath (edit it before use)."
        }
    }
    if ((Test-Path -LiteralPath $configPath) -and $PSCmdlet.ShouldProcess($configPath, 'Restrict access to current user')) {
        & icacls.exe $configPath /inheritance:r /grant:r "$($env:USERNAME):(R,W)" | Out-Null
        if ($LASTEXITCODE -ne 0) { Write-Warning 'Could not restrict the configuration file permissions; do it manually (SEC-038).' }
    }

    $command = Join-Path $current $exeName
    if (-not $SkipClaudeCode) { Register-Server (Join-Path $env:USERPROFILE '.claude.json') 'Claude Code' $command }
    if (-not $SkipClaudeDesktop) { Register-Server (Join-Path $env:APPDATA 'Claude\claude_desktop_config.json') 'Claude Desktop' $command }

    Write-Host ''
    Write-Host "Installed TeamCity Diagnostic MCP $version."
    Write-Host 'Next: set the TEAMCITY_TOKEN user environment variable (read-only token), edit config.json, restart the Claude client.'
}
catch {
    Write-Error $_.Exception.Message
    Invoke-Rollback
    exit 1
}
