param(
    [string]$DataDirectory,
    [int]$Port = 8766
)
$ErrorActionPreference = 'Stop'
$DataDirectory = & (Join-Path $PSScriptRoot 'Resolve-EzAudioData.ps1') $DataDirectory
$python = Join-Path $DataDirectory 'venv/Scripts/python.exe'
if (-not (Test-Path -LiteralPath $python)) { throw "EzAudio Python environment missing: $python" }
$env:HF_HOME = Join-Path $DataDirectory 'hf'
$env:PYTHONUNBUFFERED = '1'
& $python (Join-Path $PSScriptRoot 'server.py') --root $DataDirectory --port $Port
exit $LASTEXITCODE
