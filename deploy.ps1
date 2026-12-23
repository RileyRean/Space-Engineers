<#
.SYNOPSIS
  Copies every script in .\scripts to the Space Engineers local scripts folder.
.DESCRIPTION
  Only touches folders with the same name as one in .\scripts, and never deletes anything.
  A different Script.cs already there is kept as Script.cs.<date>.bak.
.EXAMPLE
  .\deploy.ps1 -WhatIf
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$Target = (Join-Path $env:APPDATA 'SpaceEngineers\IngameScripts\local')
)

$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot 'scripts'

foreach ($dir in Get-ChildItem -LiteralPath $source -Directory) {
    $from = Join-Path $dir.FullName 'Script.cs'
    if (-not (Test-Path -LiteralPath $from)) { continue }

    $toDir = Join-Path $Target $dir.Name
    $to = Join-Path $toDir 'Script.cs'
    $exists = Test-Path -LiteralPath $to

    if ($exists -and (Get-FileHash -LiteralPath $from).Hash -eq (Get-FileHash -LiteralPath $to).Hash) {
        Write-Host "Unchanged  $($dir.Name)"
        continue
    }

    if ($PSCmdlet.ShouldProcess($to, 'Copy script')) {
        New-Item -ItemType Directory -Path $toDir -Force | Out-Null
        if ($exists) { Copy-Item -LiteralPath $to -Destination "$to.$(Get-Date -Format 'yyyyMMdd-HHmmss-fff').bak" }
        Copy-Item -LiteralPath $from -Destination $to -Force
        Write-Host "Copied     $($dir.Name)"
    }
}
