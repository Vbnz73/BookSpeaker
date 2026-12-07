# Builds a portable x64 Python runtime for the bundled Piper worker.
$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
$Build = Join-Path $Root "build"
$Zip = Join-Path $Build "python-3.12.10-embed-amd64.zip"
$Runtime = Join-Path $Build "python-embed"
$Requirements = Join-Path $Root "requirements-piper-runtime.txt"

New-Item -ItemType Directory -Force -Path $Build | Out-Null

if (-not (Get-Command py.exe -ErrorAction SilentlyContinue)) {
    throw "Python Launcher (py.exe) is required only while building the installer. Install Python 3.12 on the build PC and rerun this script."
}
& py.exe -3.12 -c "import sys; assert sys.version_info[:2] == (3,12)"
if ($LASTEXITCODE -ne 0) {
    throw "Python 3.12 was not found. The finished BookSpeaker installer will not require Python to be installed."
}

if (-not (Test-Path $Zip)) {
    Write-Host "Downloading the official Python 3.12.10 embeddable x64 package..."
    Invoke-WebRequest -Uri "https://www.python.org/ftp/python/3.12.10/python-3.12.10-embed-amd64.zip" -OutFile $Zip
}

if (Test-Path $Runtime) {
    Remove-Item $Runtime -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $Runtime | Out-Null
Expand-Archive -LiteralPath $Zip -DestinationPath $Runtime -Force

# Enable site-packages in the official embeddable distribution.
$Pth = Join-Path $Runtime "python312._pth"
@"
python312.zip
.
Lib\site-packages
import site
"@ | Set-Content -LiteralPath $Pth -Encoding ascii

$SitePackages = Join-Path $Runtime "Lib\site-packages"
New-Item -ItemType Directory -Force -Path $SitePackages | Out-Null

Write-Host "Installing Piper and its pinned runtime dependencies..."
& py.exe -3.12 -m pip install --disable-pip-version-check --only-binary=:all: --target $SitePackages -r $Requirements
if ($LASTEXITCODE -ne 0) {
    throw "Piper runtime dependency installation failed."
}

$Verify = "import sys, piper, onnxruntime, numpy; print('Python', sys.version.split()[0]); print('Piper runtime OK:', onnxruntime.__version__, numpy.__version__); print('PyTorch loaded:', 'torch' in sys.modules)"
& (Join-Path $Runtime "python.exe") -c $Verify
if ($LASTEXITCODE -ne 0) {
    throw "The portable Piper runtime verification failed."
}
