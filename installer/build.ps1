# Builds the self-contained Cbubble.exe and the Cbubble.msi installer.
# The version is read from Cbubble.csproj and stamped into the MSI (ProductVersion and the
# Details/Summary properties), so the installer always carries the right version.
#
#   powershell -ExecutionPolicy Bypass -File installer\build.ps1
#
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

[xml]$proj = Get-Content (Join-Path $root 'Cbubble.csproj')
$version = ($proj.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1).ToString().Trim()
if (-not $version) { throw "No <Version> found in Cbubble.csproj" }
Write-Host "Building Cbubble $version" -ForegroundColor Cyan

dotnet publish (Join-Path $root 'Cbubble.csproj') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:DebugType=none `
    -o (Join-Path $root 'publish')
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

# Run wix from the installer folder so the source paths (..\publish, License.rtf) resolve.
Push-Location $PSScriptRoot
try {
    wix build 'Package.wxs' -ext WixToolset.UI.wixext -ext WixToolset.Util.wixext `
        -arch x64 -d Version=$version -o 'Cbubble.msi'
    if ($LASTEXITCODE -ne 0) { throw "wix build failed ($LASTEXITCODE)" }
}
finally { Pop-Location }

Write-Host "-> $(Join-Path $PSScriptRoot 'Cbubble.msi') (version $version)" -ForegroundColor Green
