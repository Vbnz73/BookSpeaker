param(
    [string]$RepositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path,
    [string]$Version = '2.1.0'
)

$ErrorActionPreference = 'Stop'

$BuildDirectory = Join-Path $RepositoryRoot 'build'
$StageDirectory = Join-Path $BuildDirectory 'stage'
$Compiler = Join-Path $BuildDirectory 'InnoSetup\ISCC.exe'
$InstallerScript = Join-Path $PSScriptRoot 'BookSpeaker.iss'
$VoiceClearanceMarker = Join-Path $StageDirectory 'licenses\VOICE_MODELS_CLEARED.txt'

if (-not (Test-Path $Compiler)) {
    throw "Inno Setup compiler not found: $Compiler"
}
if (-not (Test-Path (Join-Path $StageDirectory 'app\BookSpeaker.exe'))) {
    throw "Stage not found. Run prepare-stage.ps1 first."
}
if (-not (Test-Path (Join-Path $StageDirectory 'piper-runtime\python.exe'))) {
    throw "Portable Python runtime missing from stage."
}
if (-not (Test-Path (Join-Path $StageDirectory 'piper-voices\voices.json'))) {
    throw "Piper voices missing from stage."
}
if (-not (Test-Path $VoiceClearanceMarker)) {
    throw @'
Voice model redistribution is not cleared yet.
Before building the installer, add VOICE_MODELS_CLEARED.txt only after receiving
per-voice MODEL_CARD files or written permission for both Mari and Dedok models.
'@
}

$ClearanceNotes = Get-Content -LiteralPath $VoiceClearanceMarker -Raw -ErrorAction Stop
$RequiredVoiceIds = @('ru_RU-mari-medium_epoch5699', 'ru_RU-sushkov_v4-medium')
foreach ($voiceId in $RequiredVoiceIds) {
    if ($ClearanceNotes -notmatch [regex]::Escape($voiceId)) {
        throw "VOICE_MODELS_CLEARED.txt must document clearance evidence for $voiceId."
    }
}

# Перед компиляцией повторно проверяем staging и импорты portable Python.
& (Join-Path $PSScriptRoot 'Test-BookSpeakerStage.ps1') -StageDirectory $StageDirectory

# Не кладём в установщик предупреждение о незавершённой проверке после прохождения gate.
$PendingStatusFile = Join-Path $StageDirectory 'licenses\VOICE_MODELS_STATUS.txt'
if (Test-Path -LiteralPath $PendingStatusFile) {
    Remove-Item -LiteralPath $PendingStatusFile -Force
}

Write-Host 'Compiling BookSpeaker Windows x64 installer...'
& $Compiler "/DAppVersion=$Version" "/DStageDir=$StageDirectory" $InstallerScript
if ($LASTEXITCODE -ne 0) {
    throw "Inno Setup failed with exit code $LASTEXITCODE"
}
Write-Host "Installer output: $(Join-Path $BuildDirectory 'dist')"
