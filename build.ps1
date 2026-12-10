<#
.SYNOPSIS
    Builds PowerShell 7 ISE and its installer, and optionally publishes a GitHub release.

.EXAMPLE
    ./build.ps1                 # build dist\PS7ISE-Setup-<version>.exe and dist\PS7ISE-Portable-<version>-win-x64.zip

.EXAMPLE
    ./build.ps1 -Release -Notes "Added X and fixed Y"
    # also tags v<version>, pushes, and creates a GitHub release with the installer attached.
    # Bump <Version> in src\PS7ISE\PS7ISE.csproj first.
#>
[CmdletBinding()]
param(
    [switch] $Release,
    [string] $Notes = ''
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$csproj = 'src\PS7ISE\PS7ISE.csproj'
$version = ([xml](Get-Content -Raw $csproj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw "No <Version> found in $csproj" }
Write-Host "Building PowerShell 7 ISE $version" -ForegroundColor Cyan

$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) { $dotnet = 'C:\Program Files\dotnet\dotnet.exe' }

Remove-Item publish, publish-portable, dist -Recurse -Force -ErrorAction Ignore
& $dotnet publish $csproj -c Release -r win-x64 --self-contained false `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o publish -nologo
if ($LASTEXITCODE) { throw 'dotnet publish failed' }

$iscc = @(
    (Get-Command iscc -ErrorAction SilentlyContinue).Source
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 (ISCC.exe) not found. Install it with: winget install JRSoftware.InnoSetup' }

& $iscc "/DAppVersion=$version" /Qp installer\PS7ISE.iss
if ($LASTEXITCODE) { throw 'Inno Setup failed' }
$setup = "dist\PS7ISE-Setup-$version.exe"
Write-Host "Installer: $setup" -ForegroundColor Green

# Portable build: self-contained (includes .NET), so it runs without installing anything or admin rights.
Remove-Item publish-portable -Recurse -Force -ErrorAction Ignore
& $dotnet publish $csproj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none -o publish-portable -nologo
if ($LASTEXITCODE) { throw 'dotnet publish (portable) failed' }
New-Item -ItemType File -Force 'publish-portable\PS7ISE.portable' | Out-Null
Copy-Item 'installer\README-Portable.txt' 'publish-portable\README.txt'
$portable = "dist\PS7ISE-Portable-$version-win-x64.zip"
Compress-Archive -Path 'publish-portable\*' -DestinationPath $portable -CompressionLevel Optimal -Force
Write-Host "Portable:  $portable ($([math]::Round((Get-Item $portable).Length / 1MB, 1)) MB)" -ForegroundColor Green

if ($Release) {
    $tag = "v$version"
    if (git tag --list $tag) { throw "Tag $tag already exists. Bump <Version> in $csproj first." }
    if (git status --porcelain) { throw 'Commit your changes before releasing.' }
    git tag $tag
    git push origin HEAD $tag
    if (-not $Notes) { $Notes = "PowerShell 7 ISE $version" }
    gh release create $tag $setup $portable --title "PowerShell 7 ISE $version" --notes $Notes
    if ($LASTEXITCODE) { throw 'gh release create failed' }
    Write-Host "Released $tag" -ForegroundColor Green
}
