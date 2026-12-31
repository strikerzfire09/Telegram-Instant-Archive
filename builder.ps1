[CmdletBinding()]
param(
    [ValidateSet("1", "2", "3")]
    [string]$Choice,
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"
$repositoryRoot = $PSScriptRoot
$project = Join-Path $repositoryRoot "src\TelegramInstantArchive\TelegramInstantArchive.csproj"
$tests = Join-Path $repositoryRoot "tests\TelegramInstantArchive.Tests\TelegramInstantArchive.Tests.csproj"
$runtimeIdentifier = "win-x64"
$framework = "net8.0-windows10.0.17763.0"
if ($env:OS -ne "Windows_NT") {
    throw "builder.ps1 is for Windows. Run builder.sh on Linux or macOS."
}

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw ".NET 8 SDK is required. Install it from https://dotnet.microsoft.com/download/dotnet/8.0"
}

if (-not $Choice) {
    Write-Host ""
    Write-Host "Telegram Instant Archive - Windows build"
    Write-Host "  1. System install (current user)"
    Write-Host "  2. Portable single-file EXE"
    Write-Host "  3. Binaries and EXE folder"
    $Choice = Read-Host "Choose 1, 2, or 3"
}

if ($Choice -notin @("1", "2", "3")) {
    throw "Choose 1, 2, or 3."
}

if (-not $SkipTests) {
    Write-Host "Running tests..."
    & dotnet test $tests --configuration Release
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }
}

$stamp = Get-Date -Format "yyyyMMdd-HHmmss-fff"
$output = Join-Path $repositoryRoot "publish\local\$runtimeIdentifier\$stamp"
$singleFile = $Choice -eq "2"
$publishArguments = @(
    "publish", $project,
    "--framework", $framework,
    "--configuration", "Release",
    "--runtime", $runtimeIdentifier,
    "--self-contained", "true",
    "-p:PublishSingleFile=$($singleFile.ToString().ToLowerInvariant())",
    "-p:IncludeNativeLibrariesForSelfExtract=true",
    "-p:DebugSymbols=false",
    "-p:DebugType=None",
    "--output", $output
)

Write-Host "Publishing self-contained $runtimeIdentifier application..."
& dotnet @publishArguments

if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

if ($Choice -eq "1") {
    $installDirectory = Join-Path $env:LOCALAPPDATA "Programs\TelegramInstantArchive"
    $runningApp = Get-Process -Name "TelegramInstantArchive" -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and $_.Path.StartsWith($installDirectory, [StringComparison]::OrdinalIgnoreCase) }
    if ($runningApp) {
        throw "Close Telegram Instant Archive before installing the update."
    }

    New-Item -ItemType Directory -Force -Path $installDirectory | Out-Null
    Get-ChildItem -LiteralPath $output -Force |
        Where-Object { $_.Name -ne "archived" } |
        Copy-Item -Destination $installDirectory -Recurse -Force

    $startMenu = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs"
    New-Item -ItemType Directory -Force -Path $startMenu | Out-Null
    $shortcutPath = Join-Path $startMenu "Telegram Instant Archive.lnk"
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($shortcutPath)
    $shortcut.TargetPath = (Join-Path $installDirectory "TelegramInstantArchive.exe")
    $shortcut.WorkingDirectory = $installDirectory
    $shortcut.Save()

    Write-Host ""
    Write-Host "Installed for the current Windows user:"
    Write-Host "  $installDirectory\TelegramInstantArchive.exe"
    Write-Host "  Start Menu: $shortcutPath"
    exit 0
}

Write-Host ""
Write-Host "Build complete:"
if ($Choice -eq "2") {
    Write-Host "  $output\TelegramInstantArchive.exe"
} else {
    Write-Host "  $output\TelegramInstantArchive.exe and bundled dependencies"
}
