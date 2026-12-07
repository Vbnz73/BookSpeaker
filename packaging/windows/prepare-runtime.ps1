param(
    [string]$RepositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
)

$ErrorActionPreference = 'Stop'

# All generated files stay under build. The system Python installation is never modified.
$BuildDirectory = Join-Path $RepositoryRoot 'build'
$DownloadDirectory = Join-Path $BuildDirectory 'downloads'
$StagingDirectory = Join-Path $BuildDirectory 'piper-runtime-staging'
$OutputDirectory = Join-Path $BuildDirectory 'piper-runtime-minimal'
$RequirementsFile = Join-Path $PSScriptRoot 'requirements-piper-runtime.txt'

$PythonArchiveName = 'python-3.12.10-embed-amd64.zip'
$PythonArchive = Join-Path $DownloadDirectory $PythonArchiveName
$GetPipScript = Join-Path $DownloadDirectory 'get-pip.py'

$PythonArchiveUrl = 'https://www.python.org/ftp/python/3.12.10/python-3.12.10-embed-amd64.zip'
$GetPipUrl = 'https://bootstrap.pypa.io/get-pip.py'

$ExpectedPythonSha256 = '4ACBED6DD1C744B0376E3B1CF57CE906F9DC9E95E68824584C8099A63025A3C3'
$ExpectedGetPipSha256 = '356E0D0DE21CDC348C3394084D90939B85E4246C4D14C76AEE6CA4F46646EA98'

New-Item -ItemType Directory -Force -Path $DownloadDirectory | Out-Null

if (-not (Test-Path $PythonArchive)) {
    Write-Host 'Downloading official Python 3.12.10 embeddable x64...'
    Invoke-WebRequest -Uri $PythonArchiveUrl -OutFile $PythonArchive
}

if (-not (Test-Path $GetPipScript)) {
    Write-Host 'Downloading pip bootstrap...'
    Invoke-WebRequest -Uri $GetPipUrl -OutFile $GetPipScript
}

# Verify SHA-256 so changed or unexpected downloads are not used silently.
$PythonHash = (Get-FileHash -LiteralPath $PythonArchive -Algorithm SHA256).Hash
if ($PythonHash -ne $ExpectedPythonSha256) {
    throw "Python archive SHA-256 mismatch: $PythonHash"
}

$GetPipHash = (Get-FileHash -LiteralPath $GetPipScript -Algorithm SHA256).Hash
if ($GetPipHash -ne $ExpectedGetPipSha256) {
    throw "get-pip.py SHA-256 mismatch: $GetPipHash"
}

if (Test-Path $StagingDirectory) {
    Remove-Item -LiteralPath $StagingDirectory -Recurse -Force
}
if (Test-Path $OutputDirectory) {
    Remove-Item -LiteralPath $OutputDirectory -Recurse -Force
}

New-Item -ItemType Directory -Force -Path $StagingDirectory | Out-Null
Expand-Archive -LiteralPath $PythonArchive -DestinationPath $StagingDirectory -Force

$PythonExe = Join-Path $StagingDirectory 'python.exe'
$PythonPth = Join-Path $StagingDirectory 'python312._pth'
$SitePackages = Join-Path $StagingDirectory 'Lib\site-packages'

New-Item -ItemType Directory -Force -Path $SitePackages | Out-Null

# Enable the local site-packages directory in embeddable Python.
@(
    'python312.zip'
    '.'
    'Lib'
    'Lib\site-packages'
    'import site'
) | Set-Content -LiteralPath $PythonPth -Encoding ASCII

$StagingGetPip = Join-Path $StagingDirectory 'get-pip.py'
Copy-Item -LiteralPath $GetPipScript -Destination $StagingGetPip -Force
Write-Host 'Installing pip into the temporary portable runtime...'
& $PythonExe $StagingGetPip --no-warn-script-location
if ($LASTEXITCODE -ne 0) {
    throw "get-pip.py failed with exit code $LASTEXITCODE"
}

Write-Host 'Installing pinned Piper dependencies...'
& $PythonExe -m pip install --no-warn-script-location --no-deps --target $SitePackages -r $RequirementsFile
if ($LASTEXITCODE -ne 0) {
    throw "pip install failed with exit code $LASTEXITCODE"
}

# pip is a build-time tool and is not required on end-user computers.
$PipDirectory = Join-Path $SitePackages 'pip'
if (Test-Path $PipDirectory) {
    Remove-Item -LiteralPath $PipDirectory -Recurse -Force
}
Get-ChildItem $SitePackages -Directory -Filter 'pip-*.dist-info' | Remove-Item -Recurse -Force
$ScriptsDirectory = Join-Path $StagingDirectory 'Scripts'
if (Test-Path $ScriptsDirectory) {
    Remove-Item -LiteralPath $ScriptsDirectory -Recurse -Force
}
Remove-Item -LiteralPath $StagingGetPip -Force

# The worker always passes the modified eSpeak data directory explicitly.
# Do not duplicate the stock eSpeak data shipped inside the Piper wheel.
$DefaultEspeakData = Join-Path $SitePackages 'piper\espeak-ng-data'
if (Test-Path $DefaultEspeakData) {
    Remove-Item -LiteralPath $DefaultEspeakData -Recurse -Force
}

$CustomEspeakData = Join-Path $RepositoryRoot 'src\BookSpeaker.Speech\Assets\espeak-ng-data'
if (-not (Test-Path (Join-Path $CustomEspeakData 'phondata'))) {
    throw "Modified eSpeak data not found: $CustomEspeakData"
}

Write-Host 'Checking portable Python imports...'
& $PythonExe -c 'import piper, numpy, onnxruntime; print(numpy.__version__, onnxruntime.__version__)'
if ($LASTEXITCODE -ne 0) {
    throw "Python import check failed with exit code $LASTEXITCODE"
}

$Manifest = @(
    'Python: 3.12.10 embeddable x64'
    'piper-tts: 1.8.0'
    'numpy: 2.5.5'
    'onnxruntime: 1.32.0'
    'pathvalidate: 3.3.1'
    'flatbuffers: 25.12.19'
    'packaging: 26.4'
    'protobuf: 7.36.2'
    "Python archive SHA256: $PythonHash"
)
[System.IO.File]::WriteAllLines(
    (Join-Path $StagingDirectory 'runtime-manifest.txt'),
    $Manifest,
    [System.Text.UTF8Encoding]::new($false)
)

Move-Item -LiteralPath $StagingDirectory -Destination $OutputDirectory

$Files = Get-ChildItem $OutputDirectory -Recurse -File
$TotalBytes = ($Files | Measure-Object -Property Length -Sum).Sum
Write-Host ("Done: {0} files, {1:N1} MiB" -f $Files.Count, ($TotalBytes / 1MB))
Write-Host "Runtime: $OutputDirectory"
