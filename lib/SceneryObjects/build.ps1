# Rebuilds SceneryObjects.dll (with its XML documentation) next to this script: the engine of the Packages page's
# "Build own packages" tab, whose world objects are buildings, forests, roads and the rest from OpenStreetMap as overlay packages
# (src\OrthoStreamXP\Gui\Building\WorldObjectsPart.cs). Needs the .NET 10 SDK and the OrthoLifeXP sources, by
# default beside this repository.
#
#   .\lib\SceneryObjects\build.ps1 [-Source C:\path\to\OrthoLifeXP]
param(
    [string]$Source = (Join-Path $PSScriptRoot '..\..\..\OrthoLifeXP')
)
$ErrorActionPreference = 'Stop'

$project = Join-Path $Source 'src\OrthoLifeXP.Core\OrthoLifeXP.Core.csproj'
if (-not (Test-Path $project)) { throw "OrthoLifeXP.Core not found at $project (pass -Source)" }

$out = Join-Path ([IO.Path]::GetTempPath()) "sceneryobjects-$PID"
try {
    # CS1591, CS1573: the engine documents its public surface, not every member or parameter of it.
    dotnet build $project -c Release -nologo -o $out -p:GenerateDocumentationFile=true '-p:NoWarn=CS1591%3BCS1573'
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }
    foreach ($file in 'SceneryObjects.dll', 'SceneryObjects.xml') {
        Copy-Item (Join-Path $out $file) $PSScriptRoot -Force
    }
    # Its one package dependency must match Clipper2's version in src\OrthoStreamXP\OrthoStreamXP.csproj.
    $clipper = Select-Xml -Path $project -XPath "//PackageReference[@Include='Clipper2']" | ForEach-Object { $_.Node.Version }
    Write-Host "SceneryObjects.dll updated (it references Clipper2 $clipper)."
}
finally {
    Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
}
