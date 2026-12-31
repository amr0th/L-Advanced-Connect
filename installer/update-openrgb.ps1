# Changes the OpenRGB that goes into the installer, on GitHub (ci.yml and openrgb.sha256) and on this computer (vendor\OpenRGB).
#   installer\update-openrgb.ps1              the newest release of amr0th/OpenRGB
#   installer\update-openrgb.ps1 -Release X   that release, for example to go back
# It commits nothing. The folder that was in use stays in vendor, with the date in its name.
param([string]$Release)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue' # the bar makes Windows PowerShell download very slowly
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
$root = Split-Path $PSScriptRoot
$workflow = "$root\.github\workflows\ci.yml"
$hashFile = "$PSScriptRoot\openrgb.sha256"
$vendor = "$root\vendor\OpenRGB"
$file = 'OpenRGB.win.amd64.zip'

function Get-FolderSums([string]$Folder) {
    if (-not (Test-Path $Folder)) { return '' }
    $start = (Resolve-Path $Folder).Path.Length
    (Get-ChildItem $Folder -Recurse -File | Sort-Object FullName | ForEach-Object { $_.FullName.Substring($start) + ' ' + (Get-FileHash $_.FullName).Hash }) -join "`n"
}

$path = if ($Release) { 'tags/' + [Uri]::EscapeDataString($Release) } else { 'latest' }
try { $found = Invoke-RestMethod "https://api.github.com/repos/amr0th/OpenRGB/releases/$path" -Headers @{ 'User-Agent' = 'update-openrgb' } }
catch { throw "The release could not be read from GitHub: $($_.Exception.Message)" }
$tag = $found.tag_name
if ($tag -notmatch '^[A-Za-z0-9._-]+$') { throw "Unexpected release name: $tag" }
$asset = $found.assets | Where-Object name -eq $file
if (-not $asset) { throw "The release $tag has no $file" }
if ($asset.digest -notmatch '^sha256:([0-9a-f]{64})$') { throw "GitHub gave no SHA-256 for $file" }
$expected = $Matches[1]

$text = [IO.File]::ReadAllText($workflow)
$pattern = '(?m)(?<=^\s*OPENRGB_RELEASE: )[^\s#]+'
$places = [regex]::Matches($text, $pattern)
if ($places.Count -ne 1) { throw 'OPENRGB_RELEASE was not found once in ci.yml' }
$before = $places[0].Value

$work = "$root\vendor\update-$([Guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory $work | Out-Null
try {
    "Downloading $file of $tag..."
    Invoke-WebRequest $asset.browser_download_url -OutFile "$work\$file" -UseBasicParsing
    $hash = (Get-FileHash "$work\$file").Hash
    if ($hash -ne $expected) { throw 'The download is damaged; nothing was changed' }
    Expand-Archive "$work\$file" "$work\new"
    if (-not (Test-Path "$work\new\OpenRGB-HyperX.exe")) { throw "OpenRGB-HyperX.exe is not in $file; nothing was changed" }

    # The folder first: it is the step that fails when OpenRGB is open.
    if ((Get-FolderSums "$work\new") -eq (Get-FolderSums $vendor)) { 'vendor\OpenRGB: has these files already' }
    else {
        if (Test-Path $vendor) {
            $kept = "OpenRGB-$(Get-Date -Format yyyyMMdd-HHmmss)"
            try { Rename-Item $vendor $kept } catch { throw "vendor\OpenRGB is in use; close the program that was opened from there. Nothing was changed" }
            "vendor\OpenRGB: replaced; the previous one is in vendor\$kept"
        }
        else { 'vendor\OpenRGB: created' }
        Move-Item "$work\new" $vendor
    }
    [IO.File]::WriteAllText($workflow, [regex]::Replace($text, $pattern, $tag))
    [IO.File]::WriteAllText($hashFile, "$hash`r`n")
}
finally { Remove-Item $work -Recurse -Force }
if ($before -eq $tag) { "Release: $tag, as before" } else { "Release: $before -> $tag" }
'Next: try the lights, raise <Version>, commit, and push the tag.'
