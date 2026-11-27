param([string]$DataDirectory)
$ErrorActionPreference = 'Stop'
$pinnedCommit = '86f18268117dde73bb274401c610e639e4a8fae1'
$root = & (Join-Path $PSScriptRoot 'Resolve-EzAudioData.ps1') $DataDirectory
New-Item -ItemType Directory -Force -Path $root | Out-Null
$env:TEMP = New-Item -ItemType Directory -Force -Path (Join-Path $root 'tmp')
$env:TMP = $env:TEMP
$env:PIP_CACHE_DIR = Join-Path $root 'pip'
$env:HF_HOME = Join-Path $root 'hf'

function Run([string]$Executable, [string[]]$Arguments) {
    & $Executable @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Executable failed with exit code $LASTEXITCODE" }
}
$source = Join-Path $root 'EzAudio'
if (!(Test-Path -LiteralPath $source)) {
    Run git @('clone', 'https://github.com/haidog-yaqub/EzAudio.git', $source)
    Run git @('-C', $source, 'checkout', '--detach', $pinnedCommit)
}
$head = git -C $source rev-parse HEAD
if ($head -ne $pinnedCommit) { throw "Expected EzAudio commit $pinnedCommit at $source" }
$venv = Join-Path $root 'venv'
$python = Join-Path $venv 'Scripts/python.exe'
if (!(Test-Path -LiteralPath $python)) {
    if (Get-Command py -ErrorAction SilentlyContinue) { Run py @('-3.12', '-m', 'venv', $venv) }
    else { Run python @('-m', 'venv', $venv) }
}
& $python -c 'import sys; sys.exit((sys.version_info[:2], sys.maxsize.bit_length()) != ((3, 12), 63))'
if ($LASTEXITCODE -ne 0) { throw 'Install 64-bit Python 3.12 for this Windows build.' }
$wheelDir = Join-Path $root 'wheels'
$wheel = Join-Path $wheelDir 'torch-2.7.0+cu128-cp312-cp312-win_amd64.whl'
Run $python @((Join-Path $PSScriptRoot 'fetch_weights.py'), $root, '--asset', 'torch')
Run $python @('-m', 'pip', 'install', $wheel, 'torchaudio==2.7.0+cu128', '--extra-index-url', 'https://download.pytorch.org/whl/cu128')
Run $python @('-m', 'pip', 'install', '-r', (Join-Path $PSScriptRoot 'requirements.txt'))
Run $python @((Join-Path $PSScriptRoot 'fetch_weights.py'), $root)
