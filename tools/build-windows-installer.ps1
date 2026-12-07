# Publishes BookSpeaker and compiles the per-user Windows x64 setup executable.
param(
    [string]$Version = "2.1.0"
)

$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
$Build = Join-Path $Root "build"
$Stage = Join-Path $Build "stage"
$Dist = Join-Path $Build "dist"
$Assets = Join-Path $Root "src\BookSpeaker.Speech\Assets"
$AppProject = Join-Path $Root "src\BookSpeaker.App\BookSpeaker.App.csproj"
$Iss = Join-Path $Root "packaging\windows\BookSpeaker.iss"
$Iscc = Join-Path $Build "InnoSetup\ISCC.exe"

if (-not (Test-Path (Join-Path $Build "python-embed\python.exe"))) {
    & (Join-Path $PSScriptRoot "build-piper-runtime.ps1")
}

$Required = @(
    (Join-Path $Assets "PiperVoices\voices.json"),
    (Join-Path $Assets "Silero\homosolver.fp16.onnx"),
    (Join-Path $Assets "espeak-ng-data\phontab"),
    (Join-Path $Build "python-embed\python.exe"),
    $Iss
)
foreach ($Path in $Required) {
    if (-not (Test-Path $Path)) {
        throw "Required installer input is missing: $Path"
    }
}

if (-not (Test-Path $Iscc)) {
    throw "Inno Setup compiler not found at $Iscc. Extract the official Inno Setup x64 installer into build\InnoSetup, then rerun this script."
}

if (Test-Path $Stage) { Remove-Item $Stage -Recurse -Force }
if (Test-Path $Dist) { Remove-Item $Dist -Recurse -Force }
New-Item -ItemType Directory -Force -Path $Stage,$Dist | Out-Null

Write-Host "Publishing BookSpeaker as a self-contained Windows x64 application..."
$PublishArgs = @(
    "publish", $AppProject, "-c", "Release", "-r", "win-x64",
    "--self-contained", "true",
    "-p:PublishSingleFile=false", "-p:PublishTrimmed=false",
    "-p:DebugSymbols=false", "-p:DebugType=None",
    "-o", (Join-Path $Stage "app")
)
& dotnet @PublishArgs
if ($LASTEXITCODE -ne 0) { throw "BookSpeaker publish failed." }

Write-Host "Staging the portable Python runtime and speech assets..."
New-Item -ItemType Directory -Force -Path (Join-Path $Stage "piper-runtime") | Out-Null
Copy-Item (Join-Path $Build "python-embed\*") (Join-Path $Stage "piper-runtime") -Recurse -Force
Copy-Item (Join-Path $Assets "espeak-ng-data") (Join-Path $Stage "piper-runtime\espeak-ng-data") -Recurse -Force
New-Item -ItemType Directory -Force -Path (Join-Path $Stage "piper-runtime\assets") | Out-Null
Copy-Item (Join-Path $Assets "Silero") (Join-Path $Stage "piper-runtime\assets\silero") -Recurse -Force
Copy-Item (Join-Path $Assets "PiperVoices") (Join-Path $Stage "piper-voices") -Recurse -Force

New-Item -ItemType Directory -Force -Path (Join-Path $Stage "piper-dictionaries"),(Join-Path $Stage "licenses") | Out-Null
Copy-Item (Join-Path $Root "packaging\windows\user.txt.template") (Join-Path $Stage "piper-dictionaries\user.txt") -Force

$LicenseRoot = Join-Path $Root "packaging\licenses"
Copy-Item (Join-Path $LicenseRoot "THIRD-PARTY-NOTICES.md") (Join-Path $Stage "licenses\THIRD-PARTY-NOTICES.md") -Force
Copy-Item (Join-Path $LicenseRoot "*.txt") (Join-Path $Stage "licenses") -Force
Copy-Item (Join-Path $LicenseRoot "third-party") (Join-Path $Stage "licenses\third-party") -Recurse -Force
$SourceStage = Join-Path $Stage "licenses\source"
New-Item -ItemType Directory -Force -Path $SourceStage | Out-Null
Get-ChildItem (Join-Path $LicenseRoot "source") -File | Where-Object Length -gt 0 | Copy-Item -Destination $SourceStage -Force

Write-Host "Compiling the BookSpeaker installer..."
& $Iscc "/DAppVersion=$Version" "/DStageDir=$Stage" $Iss
if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed." }

$Setup = Get-ChildItem $Dist -Filter "BookSpeaker-Setup-$Version.exe" | Select-Object -First 1
if ($null -eq $Setup) { throw "Setup executable was not created." }
Write-Host "Installer created: $($Setup.FullName)"
Write-Host ("Size: {0:N1} MB" -f ($Setup.Length / 1MB))

