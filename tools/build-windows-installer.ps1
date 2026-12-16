# Совместимая точка входа: вся сборка установщика выполняется единым проверенным сценарием.
param(
    [string]$Version = "2.1.0"
)

$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
$Stage = Join-Path $Root "build\stage"
$CanonicalBuilder = Join-Path $Root "packaging\windows\build-installer.ps1"

# Не создаём собственный staging: иначе можно обойти общий лицензионный запрет.
if (-not (Test-Path (Join-Path $Stage "app\BookSpeaker.exe"))) {
    throw "Сначала выполните packaging\windows\prepare-stage.ps1. После проверки прав на голоса добавьте VOICE_MODELS_CLEARED.txt в build\stage\licenses, затем повторите сборку."
}

& $CanonicalBuilder -RepositoryRoot $Root -Version $Version
if ($LASTEXITCODE -ne 0) {
    throw "Сборка установщика завершилась с ошибкой."
}
