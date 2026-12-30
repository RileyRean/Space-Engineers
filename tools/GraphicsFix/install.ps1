<#
.SYNOPSIS
  Installs or removes GraphicsFix for Space Engineers 1. The same file works on NVIDIA, AMD and Intel cards.
.DESCRIPTION
  Copies d3d11.dll next to SpaceEngineers.exe. No game file is changed. It finds out itself which card the game uses.
  A d3d11.dll from something else (ReShade, DXVK, ...) is never overwritten or removed.
.EXAMPLE
  .\install.ps1
.EXAMPLE
  .\install.ps1 -GamePath 'D:\SteamLibrary\steamapps\common\SpaceEngineers'
.EXAMPLE
  .\install.ps1 -VramReserveMB 2500
  Keeps 2500 MB of video memory free instead of 10 %. 0 turns that part off, -1 is automatic again.
.EXAMPLE
  .\install.ps1 -Uninstall
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$GamePath,
    [ValidateRange(-1, 8192)][int]$VramReserveMB,
    [switch]$Uninstall
)

$ErrorActionPreference = 'Stop'

# The game folder: every Steam library is searched.
function Find-Game {
    $steam = @()
    foreach ($key in 'HKCU:\Software\Valve\Steam', 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam') {
        $reg = Get-ItemProperty -Path $key -ErrorAction SilentlyContinue
        if ($reg) { $steam += @($reg.PSObject.Properties | Where-Object { $_.Name -in 'SteamPath', 'InstallPath' } | ForEach-Object { $_.Value }) }
    }
    $libraries = @($steam)
    foreach ($s in $steam) {
        $vdf = [IO.Path]::Combine($s, 'steamapps', 'libraryfolders.vdf')
        if ([IO.File]::Exists($vdf)) {
            foreach ($m in [regex]::Matches((Get-Content -LiteralPath $vdf -Raw -Encoding UTF8), '"path"\s+"([^"]+)"')) {
                $libraries += $m.Groups[1].Value -replace '\\\\', '\'
            }
        }
    }
    foreach ($l in $libraries) {
        # Not Join-Path: it fails for a library on a drive that is not connected.
        $game = [IO.Path]::Combine($l, 'steamapps', 'common', 'SpaceEngineers')
        if ([IO.File]::Exists([IO.Path]::Combine($game, 'Bin64', 'SpaceEngineers.exe'))) { return $game }
    }
}

# Whether a d3d11.dll is ours: every version has one of these names inside, stored as UTF-16.
function Test-Ours([string]$File) {
    $bytes = [IO.File]::ReadAllBytes($File)
    foreach ($skip in 0, 1) {
        $text = [Text.Encoding]::Unicode.GetString($bytes, $skip, $bytes.Length - $skip)
        if ($text.Contains('GraphicsFix') -or $text.Contains('SmoothMotionFix')) { return $true }
    }
    return $false
}

# Sets one line in the [fix] section of the settings and keeps the others.
function Set-Setting([string]$Name, [string]$Value) {
    $ini = [IO.Path]::Combine($env:APPDATA, 'SpaceEngineers', 'GraphicsFix.ini')
    $lines = @()
    if ([IO.File]::Exists($ini)) { $lines = @(Get-Content -LiteralPath $ini | Where-Object { $_ -notmatch "^\s*($Name\s*=|\[fix\])" -and $_.Trim() }) }
    if (-not $PSCmdlet.ShouldProcess($ini, "Set $Name=$Value")) { return }
    New-Item -ItemType Directory -Path (Split-Path $ini) -Force | Out-Null
    Set-Content -LiteralPath $ini -Value (@('[fix]', "$Name=$Value") + $lines) -Encoding ASCII
    Write-Host "Setting    $Name=$Value"
}

# What the fix does on this PC, by the names of its graphics cards.
function Show-Cards {
    $cards = @()
    try { $cards = @(Get-CimInstance -ClassName Win32_VideoController -ErrorAction Stop | ForEach-Object { $_.Name }) } catch { }
    foreach ($c in $cards) { Write-Host "Card       $c" }
    Write-Host 'Video memory fix: on for any card with 3 GB or more.'
    if ($cards -match 'NVIDIA') {
        Write-Host 'Smooth Motion fix: on when the game runs on the NVIDIA card. Turn on Smooth Motion in the NVIDIA App.'
    }
    elseif ($cards -match 'AMD|Radeon') {
        Write-Host 'Smooth Motion is NVIDIA only. AMD has its own, Fluid Motion Frames, in the Adrenalin app (not tested with this fix).'
    }
}

if (-not $GamePath) { $GamePath = Find-Game }
if (-not $GamePath) { throw "Space Engineers was not found. Run: .\install.ps1 -GamePath 'D:\...\SpaceEngineers'" }
$bin = Join-Path $GamePath 'Bin64'
if (-not (Test-Path -LiteralPath (Join-Path $bin 'SpaceEngineers.exe'))) { throw "There is no Bin64\SpaceEngineers.exe in $GamePath" }
Write-Host "Game       $GamePath"

if (Get-Process -Name 'SpaceEngineers' -ErrorAction SilentlyContinue) { throw 'Space Engineers is running. Close it and try again.' }

$to = Join-Path $bin 'd3d11.dll'
$exists = Test-Path -LiteralPath $to
if ($exists -and -not (Test-Ours $to)) {
    throw "$to belongs to something else, for example ReShade or DXVK. Nothing was changed. Only one d3d11.dll can be used at a time."
}

try {
    if ($Uninstall) {
        if (-not $exists) { Write-Host 'Not installed'; return }
        if ($PSCmdlet.ShouldProcess($to, 'Remove the fix')) {
            Remove-Item -LiteralPath $to -Force
            # The log and the settings, also what the test versions left behind.
            if ($env:APPDATA) {
                $data = Join-Path $env:APPDATA 'SpaceEngineers'
                foreach ($name in 'GraphicsFix', 'SmoothMotionFix') {
                    foreach ($n in 'log', 'ini', 'vram.csv', 'dmp', 'd3d11.bin') {
                        $f = Join-Path $data "$name.$n"
                        if (Test-Path -LiteralPath $f) { Remove-Item -LiteralPath $f -Force }
                    }
                }
            }
            Write-Host 'Removed    d3d11.dll'
        }
        return
    }

    $from = Join-Path $PSScriptRoot 'd3d11.dll'
    if (-not (Test-Path -LiteralPath $from)) { throw "d3d11.dll is missing next to install.ps1. Download the whole folder; antivirus may also have removed it." }
    $want = ((Get-Content -LiteralPath "$from.sha256" -Raw).Trim() -split '\s+')[0]
    $have = (Get-FileHash -LiteralPath $from -Algorithm SHA256).Hash
    if ($have -ne $want) { throw 'd3d11.dll does not match its checksum. Download the folder again.' }

    if ($exists -and (Get-FileHash -LiteralPath $to -Algorithm SHA256).Hash -eq $have) { Write-Host 'Unchanged  d3d11.dll' }
    elseif ($PSCmdlet.ShouldProcess($to, 'Install the fix')) {
        Copy-Item -LiteralPath $from -Destination $to -Force
        if ($exists) { Write-Host 'Updated    d3d11.dll' } else { Write-Host 'Installed  d3d11.dll' }
    }
    if ($PSBoundParameters.ContainsKey('VramReserveMB')) { Set-Setting 'vramReserveMB' $VramReserveMB }
    Show-Cards
}
catch [UnauthorizedAccessException] {
    throw "Windows did not allow changing $bin. Right-click the .cmd file and choose Run as administrator."
}
