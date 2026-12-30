# Unpacks OpenRGB.win.amd64.zip to vendor\OpenRGB, only when it is the file that openrgb.sha256 names.
param([Parameter(Mandatory)][string]$Zip)
$ErrorActionPreference = 'Stop'
$expected = (Get-Content "$PSScriptRoot\openrgb.sha256" -Raw).Trim()
if ((Get-FileHash $Zip -Algorithm SHA256).Hash -ne $expected) { throw 'OpenRGB.win.amd64.zip is not the file named in installer\openrgb.sha256' }
$target = Join-Path (Split-Path $PSScriptRoot) 'vendor\OpenRGB'
Expand-Archive $Zip $target -Force
if (-not (Test-Path "$target\OpenRGB-HyperX.exe")) { throw 'OpenRGB-HyperX.exe is not in OpenRGB.win.amd64.zip' }
