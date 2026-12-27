# Builds the OrthoStreamXP installer: publishes the program, then packs it with Velopack.
# The result is in artifacts\releases\win-x64: OrthoStreamXP-Setup.msi (the installer people download: welcome, licence
# agreement to accept, just for me or all users, finish) and the files updates need later.
#
#   .\build-installer.ps1              the version in src\OrthoStreamXP\OrthoStreamXP.csproj
#   .\build-installer.ps1 -Version 0.1.0
param([string]$Version)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$project = 'src\OrthoStreamXP\OrthoStreamXP.csproj'
if (-not $Version) {
    $Version = dotnet msbuild $project -getProperty:Version
    if ($LASTEXITCODE -ne 0) { throw 'Reading the project version failed' }
    $Version = $Version.Trim()
}
$number = '(0|[1-9][0-9]*)'
$identifier = '(0|[1-9][0-9]*|[0-9]*[a-zA-Z-][0-9a-zA-Z-]*)'
if ($Version -cnotmatch "\A$number\.$number\.$number(-$identifier(\.$identifier)*)?\z") {
    throw "Invalid version: $Version"
}
Write-Host "OrthoStreamXP $Version"

$publish = 'artifacts\publish\win-x64'
$release = 'artifacts\releases\win-x64'
$licenseFile = 'artifacts\publish\license-win-x64.md'

dotnet tool restore
if ($LASTEXITCODE -ne 0) { throw 'Tool restore failed' }

foreach ($directory in @($publish, $release)) {
    if (Test-Path -LiteralPath $directory) { Remove-Item -LiteralPath $directory -Recurse -Force }
}
dotnet publish $project -c Release -r win-x64 --self-contained false -o $publish "-p:Version=$Version"
if ($LASTEXITCODE -ne 0) { throw 'Windows publish failed' }

foreach ($file in @('orthostreamxp.exe', 'winfsp-msil.dll', 'ispc_texcomp.dll', 'orthostreamxp.example.ini')) {
    if (-not (Test-Path -LiteralPath (Join-Path $publish $file) -PathType Leaf)) { throw "Missing Windows payload $file" }
}
if (Test-Path (Join-Path $publish 'liborthostreamxp_fuse.dylib')) { throw 'Unexpected macOS shim in Windows payload' }

# The licence page: the notice (beta, the imagery's terms), then the full GPL-3.0.
$license = (Get-Content installer\license-notice.md -Raw) + "`n`n---`n`n" + (Get-Content LICENSE -Raw)
Set-Content -LiteralPath $licenseFile -Value $license -Encoding utf8

# The release notes go into the update feed: the app shows them before it installs the update.
$notes = "release-notes\v$Version.md"
$notesArgs = if (Test-Path $notes) { @('--releaseNotes', $notes) } else { Write-Host "No $notes; the update has no notes"; @() }

# --framework: the installer installs the .NET desktop runtime first when the PC does not have it.
dotnet vpk pack @notesArgs `
    --packId OrthoStreamXP.App `
    --packVersion $Version `
    --packTitle OrthoStreamXP `
    --packAuthors OrthoStreamXP `
    --packDir $publish `
    --mainExe orthostreamxp.exe `
    --icon src\OrthoStreamXP\orthostreamxp.ico `
    --framework net10.0-x64-desktop `
    --runtime win-x64 `
    --channel win `
    --delta None `
    --msi `
    --instWelcome installer\welcome.txt `
    --instLicense $licenseFile `
    --instConclusion installer\conclusion.txt `
    --outputDir $release
if ($LASTEXITCODE -ne 0) { throw 'Windows pack failed' }

$msi = 'OrthoStreamXP.App-win.msi'
$package = "OrthoStreamXP.App-$Version-full.nupkg"
foreach ($file in @($msi, $package, 'releases.win.json')) {
    if (-not (Test-Path -LiteralPath (Join-Path $release $file) -PathType Leaf)) { throw "Missing Velopack output $file" }
}
if (-not (Test-Path "$release\RELEASES" -PathType Leaf)) {
    throw 'The Windows legacy update index is missing'
}
$feed = Get-Content -Raw "$release\releases.win.json" | ConvertFrom-Json
$asset = $feed.Assets[0]
$full = Get-Item -LiteralPath (Join-Path $release $package)
if ($feed.Assets.Count -ne 1 -or $asset.PackageId -cne 'OrthoStreamXP.App' -or
    $asset.Type -cne 'Full' -or $asset.Version -cne $Version -or $asset.FileName -cne $package -or
    $asset.Size -ne $full.Length -or
    $asset.SHA256 -ne (Get-FileHash -LiteralPath $full.FullName -Algorithm SHA256).Hash -or
    $asset.SHA1 -ne (Get-FileHash -LiteralPath $full.FullName -Algorithm SHA1).Hash) {
    throw 'The Windows feed does not match the full package'
}

# These files only serve vpk's alternative installation/upload paths.
foreach ($file in @('OrthoStreamXP.App-win-Setup.exe', 'OrthoStreamXP.App-win-Portable.zip', 'assets.win.json')) {
    $path = Join-Path $release $file
    if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
}
Rename-Item -LiteralPath (Join-Path $release $msi) -NewName 'OrthoStreamXP-Setup.msi'
Remove-Item -LiteralPath $licenseFile

Get-ChildItem $release | Format-Table Name, @{ Name = 'MB'; Expression = { [math]::Round($_.Length / 1MB, 1) } }
