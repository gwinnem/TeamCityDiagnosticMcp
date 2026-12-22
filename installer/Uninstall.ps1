<#
.SYNOPSIS
    Removes TeamCity Diagnostic MCP for the current Windows user.

.DESCRIPTION
    Removes only what Install.ps1 created: the registered mcpServers entry (by name) in the Claude Code and
    Claude Desktop configuration, the "current" junction and the versions folder. The user's config.json is kept
    unless -RemoveConfig is given. Unrelated MCP entries are preserved. The TEAMCITY_TOKEN variable is never touched.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [switch]$RemoveConfig,
    [string]$ServerName = 'teamcity-diagnostic'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = Join-Path $env:LOCALAPPDATA 'TeamCityDiagnosticMcp'
$versions = Join-Path $root 'versions'
$current = Join-Path $root 'current'
$configPath = Join-Path $root 'config.json'

function Unregister-Server([string]$file, [string]$label) {
    if (-not (Test-Path -LiteralPath $file)) { return }
    $text = Get-Content -LiteralPath $file -Raw
    try { $doc = $text | ConvertFrom-Json } catch { Write-Warning "$label configuration is not valid JSON; left untouched: $file"; return }
    if (-not ($doc.PSObject.Properties.Name -contains 'mcpServers')) { return }
    if (-not ($doc.mcpServers.PSObject.Properties.Name -contains $ServerName)) { return }
    if ($PSCmdlet.ShouldProcess($file, "Remove $ServerName from $label")) {
        $backup = "$file.teamcity-mcp.uninstall.bak"
        Copy-Item -LiteralPath $file -Destination $backup -Force
        $doc.mcpServers.PSObject.Properties.Remove($ServerName)
        $temp = "$file.tmp-$([guid]::NewGuid().ToString('N'))"
        [System.IO.File]::WriteAllText($temp, ($doc | ConvertTo-Json -Depth 32), (New-Object System.Text.UTF8Encoding($false)))
        Move-Item -LiteralPath $temp -Destination $file -Force
        Write-Host "Removed registration from $label."
    }
}

try {
    Unregister-Server (Join-Path $env:USERPROFILE '.claude.json') 'Claude Code'
    Unregister-Server (Join-Path $env:APPDATA 'Claude\claude_desktop_config.json') 'Claude Desktop'

    if (Test-Path -LiteralPath $current) {
        if ($PSCmdlet.ShouldProcess($current, 'Remove junction')) { (Get-Item -LiteralPath $current).Delete() }
    }
    if (Test-Path -LiteralPath $versions) {
        if ($PSCmdlet.ShouldProcess($versions, 'Remove installed versions')) { Remove-Item -LiteralPath $versions -Recurse -Force }
    }
    if ($RemoveConfig -and (Test-Path -LiteralPath $configPath)) {
        if ($PSCmdlet.ShouldProcess($configPath, 'Remove configuration')) { Remove-Item -LiteralPath $configPath -Force }
    } elseif (Test-Path -LiteralPath $configPath) {
        Write-Host "Configuration kept: $configPath (use -RemoveConfig to delete it)."
    }

    if ((Test-Path -LiteralPath $root) -and -not (Get-ChildItem -LiteralPath $root -Force)) { Remove-Item -LiteralPath $root -Force }
    Write-Host 'Uninstall complete.'
}
catch {
    Write-Error $_.Exception.Message
    exit 1
}
