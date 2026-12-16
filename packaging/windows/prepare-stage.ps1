param(
    [string]$RepositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
)

$ErrorActionPreference = 'Stop'

$BuildDirectory = Join-Path $RepositoryRoot 'build'
$PublishDirectory = Join-Path $BuildDirectory 'publish\win-x64'
$RuntimeDirectory = Join-Path $BuildDirectory 'piper-runtime-minimal'
$StageDirectory = Join-Path $BuildDirectory 'stage'
$AssetsDirectory = Join-Path $RepositoryRoot 'src\BookSpeaker.Speech\Assets'
$AppProject = Join-Path $RepositoryRoot 'src\BookSpeaker.App\BookSpeaker.App.csproj'

if (-not (Test-Path (Join-Path $RuntimeDirectory 'python.exe'))) {
    throw "Portable Python runtime not found. Run prepare-runtime.ps1 first."
}
if (-not (Test-Path (Join-Path $AssetsDirectory 'PiperVoices\voices.json'))) {
    throw "Piper voice definitions not found."
}
if (-not (Test-Path (Join-Path $AssetsDirectory 'espeak-ng-data\phondata'))) {
    throw "Modified eSpeak data not found."
}
if (-not (Test-Path (Join-Path $AssetsDirectory 'Silero\homosolver.fp16.onnx'))) {
    throw "Silero Homosolver model not found."
}

# Recreate only generated build output. No user profile data is touched.
foreach ($directory in @($PublishDirectory, $StageDirectory)) {
    if (Test-Path $directory) {
        Remove-Item -LiteralPath $directory -Recurse -Force
    }
}

Write-Host 'Restoring NuGet packages...'
dotnet restore $AppProject
if ($LASTEXITCODE -ne 0) {
    throw "dotnet restore failed with exit code $LASTEXITCODE"
}

Write-Host 'Publishing self-contained Windows x64 app...'
dotnet publish $AppProject -c Release -r win-x64 --self-contained true --no-restore -p:PublishSingleFile=false -p:PublishTrimmed=false -o $PublishDirectory
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

$AppStage = Join-Path $StageDirectory 'app'
$RuntimeStage = Join-Path $StageDirectory 'piper-runtime'
$VoicesStage = Join-Path $StageDirectory 'piper-voices'
$DictionariesStage = Join-Path $StageDirectory 'piper-dictionaries'
$LicensesStage = Join-Path $StageDirectory 'licenses'

foreach ($directory in @($AppStage, $RuntimeStage, $VoicesStage, $DictionariesStage, $LicensesStage)) {
    New-Item -ItemType Directory -Force -Path $directory | Out-Null
}

# Main application payload.
Copy-Item -Path (Join-Path $PublishDirectory '*') -Destination $AppStage -Recurse -Force

# The speech project deliberately keeps its large assets out of dotnet publish.
# Stage the two runtime data folders beside the application executable.
$AppAssetsStage = Join-Path $AppStage 'Assets'
New-Item -ItemType Directory -Force -Path $AppAssetsStage | Out-Null
Copy-Item -Path (Join-Path $AssetsDirectory 'espeak-ng-data') -Destination $AppAssetsStage -Recurse -Force
Copy-Item -Path (Join-Path $AssetsDirectory 'Silero') -Destination $AppAssetsStage -Recurse -Force

# Voice models are stored in the user's local data directory by the installer.
Copy-Item -Path (Join-Path $AssetsDirectory 'PiperVoices\*') -Destination $VoicesStage -Recurse -Force
Copy-Item -Path (Join-Path $RuntimeDirectory '*') -Destination $RuntimeStage -Recurse -Force

# Install an empty UTF-8 dictionary only when the user does not already have one.
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'user.txt.template') -Destination (Join-Path $DictionariesStage 'user.txt') -Force

# Лицензии: единый реестр из docs и полные тексты из packaging/licenses.
Copy-Item -LiteralPath (Join-Path $RepositoryRoot 'docs\THIRD_PARTY_NOTICES.md') -Destination (Join-Path $LicensesStage 'THIRD_PARTY_NOTICES.md') -Force
$StaticLicenseDirectory = Join-Path $RepositoryRoot 'packaging\licenses'
Copy-Item -Path (Join-Path $StaticLicenseDirectory '*.txt') -Destination $LicensesStage -Force
Copy-Item -Path (Join-Path $StaticLicenseDirectory 'third-party') -Destination (Join-Path $LicensesStage 'third-party') -Recurse -Force
Copy-Item -LiteralPath (Join-Path $RuntimeStage 'LICENSE.txt') -Destination (Join-Path $LicensesStage 'Python-LICENSE.txt') -Force
Copy-Item -LiteralPath (Join-Path $RuntimeStage 'Lib\site-packages\piper_tts-1.8.0.dist-info\licenses\COPYING') -Destination (Join-Path $LicensesStage 'Piper-GPL-3.0.txt') -Force
Copy-Item -LiteralPath (Join-Path $RuntimeStage 'Lib\site-packages\piper_tts-1.8.0.dist-info\licenses\licenses\LICENSE.g2pW-Apache-2.0') -Destination (Join-Path $LicensesStage 'Piper-g2pW-Apache-2.0.txt') -Force
Copy-Item -LiteralPath (Join-Path $AssetsDirectory 'Silero\LICENSE') -Destination (Join-Path $LicensesStage 'Silero-LICENSE.txt') -Force

# Preserve package-specific license files from the exact wheels in the runtime.
$PackageLicenses = Join-Path $LicensesStage 'python-packages'
New-Item -ItemType Directory -Force -Path $PackageLicenses | Out-Null
Get-ChildItem (Join-Path $RuntimeStage 'Lib\site-packages') -Directory -Filter '*.dist-info' | ForEach-Object {
    $licenseDirectory = Join-Path $_.FullName 'licenses'
    if (Test-Path $licenseDirectory) {
        $destination = Join-Path $PackageLicenses $_.Name
        Copy-Item -Path $licenseDirectory -Destination $destination -Recurse -Force
    }
}

# Carry any source archives that have been downloaded for GPL compliance.
$SourceDirectory = Join-Path $RepositoryRoot 'packaging\licenses\source'
if (Test-Path $SourceDirectory) {
    $sourceFiles = Get-ChildItem $SourceDirectory -File
    if ($sourceFiles.Count -gt 0) {
        $SourceStage = Join-Path $LicensesStage 'source'
        New-Item -ItemType Directory -Force -Path $SourceStage | Out-Null
        Copy-Item -Path (Join-Path $SourceDirectory '*') -Destination $SourceStage -Recurse -Force
    }
}

$StatusFile = Join-Path $LicensesStage 'VOICE_MODELS_STATUS.txt'
@(
    'Voice model redistribution review is pending.'
    'Do not build or share the installer until per-voice MODEL_CARD files or written permission are present.'
) | Set-Content -LiteralPath $StatusFile -Encoding UTF8

$required = @(
    (Join-Path $AppStage 'BookSpeaker.exe'),
    (Join-Path $RuntimeStage 'python.exe'),
    (Join-Path $VoicesStage 'voices.json'),
    (Join-Path $AppStage 'Assets\espeak-ng-data\phondata'),
    (Join-Path $AppStage 'Assets\Silero\homosolver.fp16.onnx')
)
foreach ($file in $required) {
    if (-not (Test-Path $file)) {
        throw "Staging verification failed; missing: $file"
    }
}

$allFiles = Get-ChildItem $StageDirectory -Recurse -File
$totalBytes = ($allFiles | Measure-Object Length -Sum).Sum
Write-Host ("Stage ready: {0} files, {1:N1} MiB" -f $allFiles.Count, ($totalBytes / 1MB))
Write-Host "Stage directory: $StageDirectory"

# Общая проверка обязательных компонентов перед тем, как staging можно будет использовать.
& (Join-Path $PSScriptRoot 'Test-BookSpeakerStage.ps1') -StageDirectory $StageDirectory
