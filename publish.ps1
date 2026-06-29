#!/usr/bin/env pwsh
# Builds the leanest possible self-contained nanosharp: a single NativeAOT native exe
# with no .NET runtime dependency, then UPX-compresses it (~16 MB -> ~4 MB).
# Handles the VS C++ toolchain setup automatically.
#
#   ./publish.ps1                 # win-x64 (default), compressed
#   ./publish.ps1 -Rid win-arm64  # other RID
#   ./publish.ps1 -NoPack         # skip UPX compression (avoids AV false-positives)
#
param(
    [string]$Rid = "win-x64",
    [string]$Configuration = "Release",
    [switch]$NoPack
)

$ErrorActionPreference = "Stop"
$proj = Join-Path $PSScriptRoot "NanoSharp.csproj"

# NativeAOT's link step shells out to vswhere.exe and link.exe, so we need the VS
# C++ build environment on PATH. Locate it via vswhere (the one stable location).
$vswhereDir = "C:\Program Files (x86)\Microsoft Visual Studio\Installer"
$vswhere = Join-Path $vswhereDir "vswhere.exe"
if (-not (Test-Path $vswhere)) {
    throw "vswhere.exe not found. Install the 'Desktop development with C++' workload in Visual Studio / Build Tools."
}

$vsRoot = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vsRoot) { throw "No VS install with the C++ tools (VC.Tools.x86.x64) was found." }
$vcvars = Join-Path $vsRoot "VC\Auxiliary\Build\vcvars64.bat"
if (-not (Test-Path $vcvars)) { throw "vcvars64.bat not found under $vsRoot." }

Write-Host "Using C++ toolchain: $vsRoot" -ForegroundColor Cyan
$env:PATH = "$vswhereDir;$env:PATH"

cmd /c "`"$vcvars`" >nul 2>&1 && dotnet publish `"$proj`" -c $Configuration -r $Rid -p:PublishAot=true --nologo"
if ($LASTEXITCODE -ne 0) { throw "publish failed ($LASTEXITCODE)" }

$pub = Join-Path $PSScriptRoot "bin\x64\$Configuration\net10.0\$Rid\publish"
if (-not (Test-Path $pub)) { $pub = Join-Path $PSScriptRoot "bin\$Configuration\net10.0\$Rid\publish" }

# The AOT toolchain drops a big .pdb (symbols, not shipped) into publish after the
# LeanCleanup target ran; sweep it here so the folder is just the exe.
Get-ChildItem $pub -Filter *.pdb -ErrorAction SilentlyContinue | Remove-Item -Force

$exe = Join-Path $pub "nanosharp.exe"
$before = (Get-Item $exe).Length / 1MB

# UPX self-extracting compression: the single biggest size win. The exe still runs
# natively (decompresses to memory in a few ms at startup).
function Resolve-Upx {
    $found = Get-ChildItem (Join-Path $PSScriptRoot "tools") -Recurse -Filter upx.exe -ErrorAction SilentlyContinue |
             Select-Object -First 1 -ExpandProperty FullName
    if ($found) { return $found }
    $cmd = (Get-Command upx -ErrorAction SilentlyContinue).Source
    if ($cmd) { return $cmd }
    # Not present: fetch a pinned UPX into ./tools
    $ver = "4.2.4"
    $tools = Join-Path $PSScriptRoot "tools"
    New-Item -ItemType Directory -Force -Path $tools | Out-Null
    $zip = Join-Path $tools "upx.zip"
    Write-Host "Downloading UPX $ver..." -ForegroundColor Cyan
    try {
        Invoke-WebRequest -Uri "https://github.com/upx/upx/releases/download/v$ver/upx-$ver-win64.zip" `
            -OutFile $zip -UseBasicParsing -TimeoutSec 120
        Expand-Archive -Path $zip -DestinationPath $tools -Force
        Remove-Item $zip -Force
        return (Get-ChildItem $tools -Recurse -Filter upx.exe | Select-Object -First 1 -ExpandProperty FullName)
    }
    catch { Write-Warning "Could not download UPX: $($_.Exception.Message)"; return $null }
}

if (-not $NoPack) {
    $upx = Resolve-Upx
    if ($upx) {
        Write-Host "Compressing with UPX..." -ForegroundColor Cyan
        & $upx --best --lzma $exe | Out-Null
        if ($LASTEXITCODE -ne 0) { Write-Warning "UPX failed; shipping the uncompressed exe." }
    }
    else {
        Write-Warning "upx unavailable; shipping uncompressed. Get it from https://upx.github.io/"
    }
}

$after = (Get-Item $exe).Length / 1MB
Write-Host "`nPublished to: $pub" -ForegroundColor Green
Get-ChildItem $pub | Sort-Object Length -Descending |
    Select-Object Name, @{n='MB'; e={ [math]::Round($_.Length / 1MB, 2) }} | Format-Table -AutoSize
if (-not $NoPack -and $after -lt $before) {
    Write-Host ("nanosharp.exe: {0:N2} MB -> {1:N2} MB compressed" -f $before, $after) -ForegroundColor Green
}
Write-Host ("Ship size: {0:N2} MB (single self-contained exe, no runtime needed)" -f $after) -ForegroundColor Green
