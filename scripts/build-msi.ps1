<#
.SYNOPSIS
    Publishes SerialWorkBench as a self-contained win-x64 app and builds a versioned Windows MSI installer.
.EXAMPLE
    .\scripts\build-msi.ps1
.EXAMPLE
    .\scripts\build-msi.ps1 -Version 1.0.1
#>
param(
    [string]$Version = ""
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot

try {
    if ([string]::IsNullOrWhiteSpace($Version)) {
        [xml]$props = Get-Content (Join-Path $repoRoot "Directory.Build.props")
        $Version = $props.Project.PropertyGroup.Version.Trim()
    }

    if ($Version -notmatch '^\d+\.\d+\.\d+(\.\d+)?$') {
        throw "Version '$Version' must be numeric (e.g. 1.0.0 or 1.0.1) for Windows MSI ProductVersion."
    }

    $asmVersion = if ($Version.Split('.').Count -eq 3) { "$Version.0" } else { $Version }
    $publishDir = Join-Path $repoRoot "src\SerialWorkBench.App\bin\Release\net10.0-windows\win-x64\publish"
    $installerProj = Join-Path $repoRoot "installer\SerialWorkBench.Installer\SerialWorkBench.Installer.wixproj"
    $distDir = Join-Path $repoRoot "dist"

    Write-Host "============================================================" -ForegroundColor Cyan
    Write-Host " Building SerialWorkBench v$Version MSI (win-x64 self-contained)" -ForegroundColor Cyan
    Write-Host "============================================================" -ForegroundColor Cyan

    if (Test-Path $publishDir) {
        Remove-Item -Recurse -Force $publishDir
    }

    Write-Host "`n[1/3] Publishing SerialWorkBench.App (self-contained single-file win-x64)..." -ForegroundColor Yellow
    dotnet publish "src/SerialWorkBench.App/SerialWorkBench.App.csproj" `
        -c Release `
        -r win-x64 `
        --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -p:PublishReadyToRun=false `
        -p:Version=$Version `
        -p:AssemblyVersion=$asmVersion `
        -p:FileVersion=$asmVersion `
        -p:DebugType=none `
        -p:DebugSymbols=false `
        -o $publishDir `
        --nologo

    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host "`n[2/3] Building WiX MSI installer..." -ForegroundColor Yellow
    dotnet build $installerProj `
        -c Release `
        -p:ProductVersion=$Version `
        -p:Version=$Version `
        -p:PublishDir="$publishDir" `
        --nologo

    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host "`n[3/3] Copying MSI to dist\..." -ForegroundColor Yellow
    New-Item -ItemType Directory -Force -Path $distDir | Out-Null

    $builtMsi = Get-ChildItem -Path (Join-Path $repoRoot "installer\SerialWorkBench.Installer\bin\Release") -Recurse -Filter "*.msi" |
        Sort-Object LastWriteTime -Descending |
        Select-Object -First 1

    if (-not $builtMsi) {
        throw "Could not locate built .msi file under installer\SerialWorkBench.Installer\bin\Release"
    }

    $targetMsi = Join-Path $distDir "SerialWorkBench-$Version-win-x64.msi"
    Copy-Item -Force $builtMsi.FullName $targetMsi

    $sizeMb = [Math]::Round((Get-Item $targetMsi).Length / 1MB, 2)
    Write-Host "`nSUCCESS: $targetMsi ($sizeMb MB)" -ForegroundColor Green
}
finally {
    Pop-Location
}
