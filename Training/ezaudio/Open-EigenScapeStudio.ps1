param(
    [ValidateSet('coast','forest','street','station')][string]$Scene = 'coast',
    [ValidateSet('grounded','eigenscape','pretrained','solo')][string]$Model = 'grounded',
    [string]$DataDirectory,
    [switch]$VR
)
$ErrorActionPreference = 'Stop'
$data = & (Join-Path $PSScriptRoot 'Resolve-EzAudioData.ps1') $DataDirectory
$unity = if ($VR) { 'AffectRoute-PCVR' } else { 'AffectRoute-Desktop' }
$project = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$player = Join-Path $project "Builds/$unity/AffectRoute.exe"
if (!(Test-Path -LiteralPath $player)) { $player = Join-Path $project "$unity/AffectRoute.exe" }
if (!(Test-Path -LiteralPath $player)) { throw "Unity player missing: $player" }
$statusUrl = 'http://127.0.0.1:8766/v1/status'
function Get-ModelStatus {
    try { Invoke-RestMethod -Uri $statusUrl -TimeoutSec 3 } catch { $null }
}
$status = Get-ModelStatus
if (!$status) {
    $python = Join-Path $data 'venv/Scripts/python.exe'
    if (!(Test-Path -LiteralPath $python)) { throw "Python environment missing: $python" }
    $env:HF_HOME = Join-Path $data 'hf'
    $serverScript = Join-Path $PSScriptRoot 'server.py'
    $arguments = @('-u', ('"{0}"' -f $serverScript), '--root', ('"{0}"' -f $data))
    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss-fff'
    $outLog = Join-Path $data "studio-$stamp.log"
    $errLog = Join-Path $data "studio-$stamp.err"
    $service = Start-Process -FilePath $python -ArgumentList $arguments -WindowStyle Hidden -PassThru -RedirectStandardOutput $outLog -RedirectStandardError $errLog
    Write-Output "Loading EzAudio. Service log: $errLog"
}
$deadline = (Get-Date).AddMinutes(5)
while (!$status.ready -and (Get-Date) -lt $deadline) {
    if ($status.error) { throw $status.error }
    if ($service -and $service.HasExited) { throw "Model service exited. See $errLog" }
    Start-Sleep -Seconds 2
    $status = Get-ModelStatus
}
if (!$status.ready -or !$status.$Model) { throw "The requested model is unavailable. Check $statusUrl" }
Start-Process -FilePath $player -WorkingDirectory (Split-Path -Parent $player) -ArgumentList @('-route-model',$Model,'-route-theme',$Scene,'-route-seconds','20')
