<#
.SYNOPSIS
    Restores, publishes, and optionally packages Runic for Windows 11 (x64).

.DESCRIPTION
    Builds a self-contained single-file ReadyToRun Runic.App.exe with embedded Cyber Obsidian
    multi-resolution icon assets, preserves native SkiaSharp & CsWin32 interop, and copies
    companion assets into .\publish\. Pass -BuildInstaller to compile runic-installer.iss
    with Inno Setup (ISCC.exe), or -NoTrim if WPF partial trimming hits a reflection issue.

.EXAMPLE
    .\build-publish.ps1
    .\build-publish.ps1 -BuildInstaller
    .\build-publish.ps1 -NoTrim -BuildInstaller
#>
[CmdletBinding()]
param(
    [ValidateSet("Release", "Debug")]
    [string]$Configuration = "Release",

    [ValidateSet("win-x64", "win-arm64")]
    [string]$Runtime = "win-x64",

    [string]$OutputDir = ".\publish",

    [switch]$NoTrim,

    [switch]$SkipRestore,

    [switch]$BuildInstaller
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
Push-Location $repoRoot
try {
    $projectPath = Join-Path $repoRoot "Runic\Runic.App\Runic.App.csproj"
    $platform = if ($Runtime -eq "win-arm64") { "ARM64" } else { "x64" }
    $resolvedOut = [System.IO.Path]::GetFullPath((Join-Path $repoRoot $OutputDir))

    if (-not (Test-Path $projectPath)) {
        throw "Project file not found: $projectPath"
    }

    if (-not $SkipRestore) {
        Write-Host "==> Restoring Runic ($Runtime)..." -ForegroundColor Cyan
        & dotnet restore $projectPath -r $Runtime -p:Platform=$platform
        if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed with exit code $LASTEXITCODE." }
    }

    if (Test-Path $resolvedOut) {
        Write-Host "==> Cleaning output directory: $resolvedOut" -ForegroundColor DarkGray
        Remove-Item -Recurse -Force $resolvedOut
    }
    New-Item -ItemType Directory -Path $resolvedOut | Out-Null

    $publishArgs = @(
        "publish", $projectPath,
        "-c", $Configuration,
        "-r", $Runtime,
        "--self-contained", "true",
        "-p:PublishSingleFile=true",
        "-p:PublishReadyToRun=true",
        "-p:IncludeNativeLibrariesForSelfContained=true",
        "-p:Platform=$platform",
        "-p:TreatWarningsAsErrors=true",
        "-o", $resolvedOut
    )

    if ($NoTrim) {
        Write-Host "==> Publishing WITHOUT trimming (-NoTrim fallback)..." -ForegroundColor Yellow
        $publishArgs += "-p:PublishTrimmed=false"
    }
    else {
        Write-Host "==> Publishing WITH partial trimming (TrimmerRootAssembly preserved)..." -ForegroundColor Cyan
        $publishArgs += "-p:PublishTrimmed=true"
        $publishArgs += "-p:TrimMode=partial"
    }

    if ($SkipRestore) {
        $publishArgs += "--no-restore"
    }

    & dotnet @publishArgs
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }

    # Copy companion metadata / optional tray icon assets next to executable
    $nativeMethodsSrc = Join-Path $repoRoot "Runic\Runic.Platform.Win32\NativeMethods.txt"
    if (Test-Path $nativeMethodsSrc) {
        Copy-Item $nativeMethodsSrc -Destination (Join-Path $resolvedOut "NativeMethods.txt") -Force
    }

    $monoIconSrc = Join-Path $repoRoot "Runic\Runic.App\Assets\runic-mono.ico"
    $assetsOut = Join-Path $resolvedOut "Assets"
    if (Test-Path $monoIconSrc) {
        New-Item -ItemType Directory -Path $assetsOut -Force | Out-Null
        Copy-Item $monoIconSrc -Destination (Join-Path $assetsOut "runic-mono.ico") -Force
    }

    $exePath = Join-Path $resolvedOut "Runic.App.exe"
    if (-not (Test-Path $exePath)) {
        throw "Expected executable not found: $exePath"
    }

    $sizeMb = [Math]::Round((Get-Item $exePath).Length / 1MB, 2)
    Write-Host "==> Published: $exePath ($sizeMb MB)" -ForegroundColor Green

    if ($BuildInstaller) {
        $issPath = Join-Path $repoRoot "runic-installer.iss"
        if (-not (Test-Path $issPath)) {
            throw "Inno Setup script not found: $issPath"
        }

        $iscc = Get-Command "ISCC.exe" -ErrorAction SilentlyContinue
        if (-not $iscc) {
            $candidates = @(
                "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
                "${env:ProgramFiles}\Inno Setup 6\ISCC.exe",
                "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
            )
            foreach ($candidate in $candidates) {
                if (Test-Path $candidate) {
                    $iscc = Get-Item $candidate
                    break
                }
            }
        }

        if (-not $iscc) {
            throw "Inno Setup compiler (ISCC.exe) not found. Install Inno Setup 6 via 'winget install JRSoftware.InnoSetup' and rerun."
        }

        $isccPath = if ($iscc -is [System.Management.Automation.CommandInfo]) { $iscc.Source } else { $iscc.FullName }
        Write-Host "==> Building installer with $isccPath..." -ForegroundColor Cyan
        & $isccPath "/DSourceDir=$resolvedOut" $issPath
        if ($LASTEXITCODE -ne 0) { throw "ISCC.exe failed with exit code $LASTEXITCODE." }

        $installerPath = Join-Path $repoRoot "installer\Runic-Installer-$platform.exe"
        if (Test-Path $installerPath) {
            $instMb = [Math]::Round((Get-Item $installerPath).Length / 1MB, 2)
            Write-Host "==> Installer built: $installerPath ($instMb MB)" -ForegroundColor Green
        }
    }
}
finally {
    Pop-Location
}
