param([string]$DataDirectory)

if ([string]::IsNullOrWhiteSpace($DataDirectory)) {
    $DataDirectory = $env:AFFECTROUTE_EZAUDIO_HOME
}
if ([string]::IsNullOrWhiteSpace($DataDirectory)) {
    # Keep the original install location on workstations with a local D: disk.
    $d = [IO.DriveInfo]::GetDrives() | Where-Object { $_.Name -eq 'D:\' -and $_.DriveType -eq 'Fixed' -and $_.IsReady }
    $DataDirectory = if ($d) { 'D:/AffectToolkitData/ez-route' } else {
        Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'AffectToolkitData/ez-route'
    }
}
[IO.Path]::GetFullPath($DataDirectory)
