<#
.SYNOPSIS
    Publishes AutoUpdater self-contained and builds the standalone Inno Setup installer(s).

.EXAMPLE
    ./installer/build-installer.ps1                       # x64 + arm64, version 0.1.0
    ./installer/build-installer.ps1 -Arch x64 -Version 1.2.0
    ./installer/build-installer.ps1 -IncludeVCRedist      # also bundle installer/redist/vc_redist.<arch>.exe

.NOTES
    Optional code signing (never hardcode secrets — use environment variables, see .env.example):
      SIGNING_CERT_PATH       path to a .pfx file
      SIGNING_CERT_PASSWORD   its password
      SIGNING_TIMESTAMP_URL   RFC 3161 timestamp server of your certificate authority
    When SIGNING_CERT_PATH is not set, nothing is signed.
#>
[CmdletBinding()]
param(
    [ValidateSet('x64', 'arm64')]
    [string[]] $Arch = @('x64', 'arm64'),
    [string] $Version = '0.1.0',
    [switch] $IncludeVCRedist,
    [switch] $SkipTests
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src/App.UI/App.UI.csproj'

function Find-Iscc {
    if ($env:ISCC -and (Test-Path $env:ISCC)) { return $env:ISCC }
    $cmd = Get-Command iscc.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    foreach ($base in @(${env:ProgramFiles(x86)}, $env:ProgramFiles)) {
        foreach ($dir in Get-ChildItem -Path $base -Directory -Filter 'Inno Setup*' -ErrorAction SilentlyContinue | Sort-Object Name -Descending) {
            $candidate = Join-Path $dir.FullName 'ISCC.exe'
            if (Test-Path $candidate) { return $candidate }
        }
    }
    throw 'Inno Setup compiler (ISCC.exe) not found. Install Inno Setup or set the ISCC environment variable.'
}

function Invoke-Sign([string] $file) {
    if (-not $env:SIGNING_CERT_PATH) { return }
    if (-not $env:SIGNING_TIMESTAMP_URL) { throw 'SIGNING_TIMESTAMP_URL must be set when signing.' }
    $signtool = Get-ChildItem "$env:USERPROFILE\.nuget\packages\microsoft.windows.sdk.buildtools" -Recurse -Filter signtool.exe |
        Where-Object FullName -match '\\x64\\' | Select-Object -First 1
    if (-not $signtool) { throw 'signtool.exe not found (restore the solution first).' }
    & $signtool.FullName sign /fd SHA256 /f $env:SIGNING_CERT_PATH /p $env:SIGNING_CERT_PASSWORD /tr $env:SIGNING_TIMESTAMP_URL /td SHA256 $file
    if ($LASTEXITCODE -ne 0) { throw "Signing failed for $file" }
}

if (-not $SkipTests) {
    dotnet test (Join-Path $root 'src/App.Tests/App.Tests.csproj') -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Unit tests failed.' }
}

$iscc = Find-Iscc
foreach ($a in $Arch) {
    $platform = if ($a -eq 'arm64') { 'ARM64' } else { 'x64' }
    Write-Host "== Publishing win-$a (self-contained) ==" -ForegroundColor Cyan
    dotnet publish $project -c Release -p:Platform=$platform -p:PublishProfile=win-$a -p:Version=$Version
    if ($LASTEXITCODE -ne 0) { throw "Publish failed for $a" }

    $publishDir = Join-Path $root "artifacts/publish/win-$a"
    Invoke-Sign (Join-Path $publishDir 'AutoUpdater.exe')

    Write-Host "== Building installer for $a ==" -ForegroundColor Cyan
    $isccArgs = @("/DAppVersion=$Version", "/DArch=$a")
    if ($IncludeVCRedist) {
        if (-not (Test-Path (Join-Path $PSScriptRoot "redist/vc_redist.$a.exe"))) { throw "Missing installer/redist/vc_redist.$a.exe" }
        $isccArgs += '/DIncludeVCRedist'
    }
    & $iscc @isccArgs (Join-Path $PSScriptRoot 'AutoUpdater.iss')
    if ($LASTEXITCODE -ne 0) { throw "ISCC failed for $a" }

    $setup = Join-Path $root "artifacts/installer/AutoUpdater-Setup-$Version-$a.exe"
    Invoke-Sign $setup
    $hash = (Get-FileHash $setup -Algorithm SHA256).Hash
    "$hash  $(Split-Path $setup -Leaf)" | Out-File -Append -Encoding ascii (Join-Path $root 'artifacts/installer/SHA256SUMS.txt')
    Write-Host "Built $setup" -ForegroundColor Green
}
