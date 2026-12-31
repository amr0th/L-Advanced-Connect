# Makes installer\output\L-Advanced-Connect-Setup.exe. Needs the .NET SDK and Inno Setup 6.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$publish = Join-Path $root 'publish'
$dotnet = "$env:ProgramFiles\dotnet\dotnet.exe"
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
& $dotnet publish "$root\src\LAdvancedConnect" -c Release -r win-x64 --self-contained -o $publish --nologo -v q
if ($LASTEXITCODE) { throw 'dotnet publish failed' }
$iscc = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 was not found' }
& $iscc /Qp "$PSScriptRoot\setup.iss"
if ($LASTEXITCODE) { throw 'Inno Setup failed' }
