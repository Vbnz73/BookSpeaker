param(
    [Parameter(Mandatory = $true)]
    [string]$StageDirectory
)

$ErrorActionPreference = 'Stop'

function Assert-RequiredFile {
    param(
        [string]$Path,
        [string]$Description
    )

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "В комплекте сборки отсутствует $Description : $Path"
    }

    $item = Get-Item -LiteralPath $Path
    if ($item.Length -le 0) {
        throw "Файл $Description пустой: $Path"
    }
}

function Assert-RequiredDirectory {
    param(
        [string]$Path,
        [string]$Description
    )

    if (-not (Test-Path -LiteralPath $Path -PathType Container)) {
        throw "В комплекте сборки отсутствует папка $Description : $Path"
    }
}

$AppDirectory = Join-Path $StageDirectory 'app'
$RuntimeDirectory = Join-Path $StageDirectory 'piper-runtime'
$VoicesDirectory = Join-Path $StageDirectory 'piper-voices'
$SileroDirectory = Join-Path $AppDirectory 'Assets\Silero'
$EspeakDirectory = Join-Path $AppDirectory 'Assets\espeak-ng-data'
$LicensesDirectory = Join-Path $StageDirectory 'licenses'

# Проверяем не только каталоги, но и файлы, без которых worker не сможет запуститься.
$RequiredFiles = @(
    @{ Path = (Join-Path $AppDirectory 'BookSpeaker.exe'); Name = 'исполняемый файл BookSpeaker' },
    @{ Path = (Join-Path $AppDirectory 'Runtime\Python\piper_worker.py'); Name = 'Piper worker' },
    @{ Path = (Join-Path $AppDirectory 'Runtime\Python\silero_homosolver_onnx.py'); Name = 'ONNX-адаптер Silero' },
    @{ Path = (Join-Path $AppDirectory 'Runtime\Python\simple_bert_tokenizer.py'); Name = 'BERT-токенизатор' },
    @{ Path = (Join-Path $RuntimeDirectory 'python.exe'); Name = 'portable Python' },
    @{ Path = (Join-Path $RuntimeDirectory 'python312.dll'); Name = 'Python DLL' },
    @{ Path = (Join-Path $RuntimeDirectory 'python312.zip'); Name = 'стандартная библиотека Python' },
    @{ Path = (Join-Path $RuntimeDirectory 'python312._pth'); Name = 'настройка путей portable Python' },
    @{ Path = (Join-Path $RuntimeDirectory 'runtime-manifest.txt'); Name = 'манифест Python runtime' },
    @{ Path = (Join-Path $RuntimeDirectory 'Lib\site-packages\piper\__init__.py'); Name = 'пакет Piper' },
    @{ Path = (Join-Path $RuntimeDirectory 'Lib\site-packages\numpy\__init__.py'); Name = 'пакет NumPy' },
    @{ Path = (Join-Path $RuntimeDirectory 'Lib\site-packages\onnxruntime\__init__.py'); Name = 'пакет ONNX Runtime' },
    @{ Path = (Join-Path $RuntimeDirectory 'Lib\site-packages\flatbuffers\__init__.py'); Name = 'пакет FlatBuffers' },
    @{ Path = (Join-Path $RuntimeDirectory 'Lib\site-packages\packaging\__init__.py'); Name = 'пакет packaging' },
    @{ Path = (Join-Path $RuntimeDirectory 'Lib\site-packages\pathvalidate\__init__.py'); Name = 'пакет pathvalidate' },
    @{ Path = (Join-Path $RuntimeDirectory 'Lib\site-packages\google\protobuf\__init__.py'); Name = 'пакет protobuf' },
    @{ Path = (Join-Path $EspeakDirectory 'phondata'); Name = 'eSpeak phondata' },
    @{ Path = (Join-Path $EspeakDirectory 'phondata-manifest'); Name = 'eSpeak phondata-manifest' },
    @{ Path = (Join-Path $EspeakDirectory 'phonindex'); Name = 'eSpeak phonindex' },
    @{ Path = (Join-Path $EspeakDirectory 'phontab'); Name = 'eSpeak phontab' },
    @{ Path = (Join-Path $EspeakDirectory 'ru_dict'); Name = 'русский словарь eSpeak' },
    @{ Path = (Join-Path $EspeakDirectory 'intonations'); Name = 'eSpeak intonations' },
    @{ Path = (Join-Path $SileroDirectory 'homosolver.fp16.onnx'); Name = 'Silero ONNX-модель' },
    @{ Path = (Join-Path $SileroDirectory 'homosolver_config.json'); Name = 'конфигурация Silero' },
    @{ Path = (Join-Path $SileroDirectory 'homodict.json'); Name = 'словарь омографов Silero' },
    @{ Path = (Join-Path $SileroDirectory 'phrase_patterns.json'); Name = 'шаблоны фраз Silero' },
    @{ Path = (Join-Path $SileroDirectory 'tokenizer\vocab.txt'); Name = 'словарь BERT-токенизатора' },
    @{ Path = (Join-Path $SileroDirectory 'tokenizer\tokenizer_config.json'); Name = 'конфигурация BERT-токенизатора' },
    @{ Path = (Join-Path $SileroDirectory 'tokenizer\special_tokens_map.json'); Name = 'специальные токены BERT' },
    @{ Path = (Join-Path $SileroDirectory 'tokenizer\added_tokens.json'); Name = 'добавленные токены BERT' },
    @{ Path = (Join-Path $SileroDirectory 'LICENSE'); Name = 'лицензия Silero' },
    @{ Path = (Join-Path $VoicesDirectory 'voices.json'); Name = 'список Piper-голосов' },
    @{ Path = (Join-Path $StageDirectory 'piper-dictionaries\user.txt'); Name = 'шаблон личного словаря' },
    @{ Path = (Join-Path $LicensesDirectory 'THIRD_PARTY_NOTICES.md'); Name = 'реестр сторонних компонентов' },
    @{ Path = (Join-Path $LicensesDirectory 'NAudio-MIT.txt'); Name = 'лицензия NAudio' },
    @{ Path = (Join-Path $LicensesDirectory 'Python-3.12.10-LICENSE.txt'); Name = 'лицензия Python' },
    @{ Path = (Join-Path $LicensesDirectory 'Piper-GPL-3.0.txt'); Name = 'лицензия Piper' },
    @{ Path = (Join-Path $LicensesDirectory 'eSpeak-NG-GPL-3.0.txt'); Name = 'лицензия eSpeak NG' },
    @{ Path = (Join-Path $LicensesDirectory 'Silero-Stress-MIT.txt'); Name = 'лицензия Silero Stress' },
    @{ Path = (Join-Path $LicensesDirectory 'source\README-SOURCE.md'); Name = 'описание исходных архивов' },
    @{ Path = (Join-Path $LicensesDirectory 'source\SOURCE-MANIFEST.txt'); Name = 'манифест исходников с SHA-256' },
    @{ Path = (Join-Path $LicensesDirectory 'source\piper_tts-1.8.0.tar.gz'); Name = 'исходники Piper 1.8.0' },
    @{ Path = (Join-Path $LicensesDirectory 'source\silero_stress-1.5.tar.gz'); Name = 'исходники Silero Stress 1.5' },
    @{ Path = (Join-Path $LicensesDirectory 'source\espeak-ng-1.52.0-source.zip'); Name = 'исходники eSpeak NG 1.52.0' },
    @{ Path = (Join-Path $LicensesDirectory 'source\mitrokun-espeak-ng-data-source-snapshot.zip'); Name = 'исходники русских данных eSpeak' }
)

foreach ($required in $RequiredFiles) {
    Assert-RequiredFile -Path $required.Path -Description $required.Name
}

# В установке должны присутствовать оба согласованных русских голоса и их конфиги.
$VoicesJsonPath = Join-Path $VoicesDirectory 'voices.json'
$VoiceJson = Get-Content -LiteralPath $VoicesJsonPath -Raw -Encoding UTF8
$VoiceDefinitions = ConvertFrom-Json -InputObject $VoiceJson
$ExpectedVoiceIds = @(
    'piper:ru_RU-mari-medium_epoch5699',
    'piper:ru_RU-sushkov_v4-medium'
)

foreach ($expectedId in $ExpectedVoiceIds) {
    if (-not ($VoiceDefinitions | Where-Object { $_.id -eq $expectedId })) {
        throw "В voices.json отсутствует обязательный голос: $expectedId"
    }
}

foreach ($voice in $VoiceDefinitions) {
    if ([string]::IsNullOrWhiteSpace($voice.model) -or [string]::IsNullOrWhiteSpace($voice.config)) {
        throw "У голоса '$($voice.id)' не указаны model и config."
    }

    Assert-RequiredFile -Path (Join-Path $VoicesDirectory $voice.model) -Description "модель голоса $($voice.id)"
    Assert-RequiredFile -Path (Join-Path $VoicesDirectory $voice.config) -Description "конфигурация голоса $($voice.id)"
}

Assert-RequiredDirectory -Path (Join-Path $LicensesDirectory 'third-party') -Description 'лицензии Python-зависимостей'
Assert-RequiredDirectory -Path (Join-Path $LicensesDirectory 'python-packages') -Description 'лицензии установленных Python-пакетов'

# Проверяем, что скопированный runtime действительно импортирует все необходимые модули.
$Python = Join-Path $RuntimeDirectory 'python.exe'
$ImportCheck = 'import piper, numpy, onnxruntime, flatbuffers, packaging, pathvalidate, google.protobuf'
& $Python -c $ImportCheck
if ($LASTEXITCODE -ne 0) {
    throw 'Portable Python runtime не прошёл проверку импортов.'
}

Write-Host 'Проверка staging пройдена: приложение, Piper, Silero, eSpeak и лицензии на месте.'
