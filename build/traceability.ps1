<#
.SYNOPSIS
    Builds a traceability matrix (requirement ID -> tests -> outcome) from TRX files.
    Requirement IDs are read from test display names such as "SEC-012: ...".
    Usage: pwsh build/traceability.ps1 -TrxPath <dir with .trx files>
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$TrxPath,
    [string]$Output = (Join-Path $PSScriptRoot '..\artifacts\traceability.csv')
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$rows = New-Object System.Collections.Generic.List[object]
foreach ($trx in Get-ChildItem -LiteralPath $TrxPath -Filter *.trx -Recurse) {
    [xml]$doc = Get-Content -LiteralPath $trx.FullName -Raw
    $ns = New-Object System.Xml.XmlNamespaceManager($doc.NameTable)
    $ns.AddNamespace('t', 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010')
    foreach ($result in $doc.SelectNodes('//t:UnitTestResult', $ns)) {
        $name = $result.testName
        if ($name -match '^(?<id>(?:R|SEC|AC-[A-Z]+)-?\d*):\s*(?<text>.*)$') {
            $rows.Add([pscustomobject]@{ Requirement = $Matches['id']; Test = $name; Outcome = $result.outcome; Project = $trx.BaseName })
        }
    }
}

New-Item -ItemType Directory -Path (Split-Path -Parent $Output) -Force | Out-Null
$rows | Sort-Object Requirement, Test | Export-Csv -LiteralPath $Output -NoTypeInformation -Encoding utf8
Write-Host "Wrote $($rows.Count) rows to $Output"
