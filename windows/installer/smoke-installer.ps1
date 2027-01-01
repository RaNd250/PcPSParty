# SPDX-License-Identifier: AGPL-3.0-or-later
param(
    [Parameter(Mandatory=$true)][string]$Installer,
    [Parameter(Mandatory=$true)][string]$PublishDirectory,
    [Parameter(Mandatory=$true)][string]$Version
)
$ErrorActionPreference = 'Stop'
$root = Join-Path $env:LOCALAPPDATA 'Programs\SquadDock'
if (Test-Path -LiteralPath $root) { throw 'Test requires a disposable runner without an existing install.' }
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'SquadDock\SquadDock.lnk'
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{8F9DAEA0-04C5-4A3F-9D1A-EE07D87A5A9A}_is1'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
function Invoke-Checked([string]$File, [string[]]$Arguments, [bool]$ExpectSuccess = $true) {
    $proc = Start-Process -FilePath $File -ArgumentList $Arguments -PassThru
    if (!$proc.WaitForExit(120000)) { Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue; throw "QA process timed out: $([IO.Path]::GetFileName($File))" }
    if ($ExpectSuccess -and $proc.ExitCode -ne 0) { throw "QA process failed with $($proc.ExitCode)" }
    if (!$ExpectSuccess -and $proc.ExitCode -eq 0) { throw 'Running-client guard did not refuse maintenance.' }
}
$opts = @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-')
# Preserve separate config, diagnostics and recording data through setup/uninstall.
$mark = [guid]::NewGuid().ToString('N')
$paths = @(
    (Join-Path $env:LOCALAPPDATA "SquadDock\qa-config-$mark"),
    (Join-Path $env:LOCALAPPDATA "SquadDock\Diagnostics\qa-log-$mark"),
    (Join-Path ([Environment]::GetFolderPath('MyDocuments')) "Sound recordings\qa-recording-$mark.wav")
)
try {
    foreach ($path in $paths) { New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path) | Out-Null; Set-Content -LiteralPath $path -Value $mark }
    $mutex = [System.Threading.Mutex]::new($false,'Local\SquadDock.Windows.Running')
    try { Invoke-Checked $Installer $opts $false } finally { $mutex.Dispose() }
    if (Test-Path -LiteralPath $root) { throw 'Blocked install unexpectedly created application directory.' }
    Invoke-Checked $Installer $opts
    if (!(Test-Path -LiteralPath $shortcut -PathType Leaf)) { throw 'Per-user Start Menu shortcut missing.' }
    if (!(Test-Path $uninstallKey)) { throw 'Per-user uninstall entry missing.' }
    if (Test-Path ('HKLM:' + $uninstallKey.Substring(5))) { throw 'Machine-wide uninstall entry unexpectedly created.' }
    if ((Get-ItemProperty -Path $runKey -ErrorAction SilentlyContinue).PSObject.Properties.Name -contains 'SquadDock') { throw 'Unexpected startup registration.' }
    if (Get-Process -Name 'SquadDock.Windows' -ErrorAction SilentlyContinue) { throw 'Installer unexpectedly launched application.' }
    $publish = (Resolve-Path -LiteralPath $PublishDirectory).Path.TrimEnd('\')
    foreach ($file in Get-ChildItem -LiteralPath $publish -File -Recurse) {
        $relative = $file.FullName.Substring($publish.Length + 1)
        $installed = Join-Path $root $relative
        if (!(Test-Path -LiteralPath $installed -PathType Leaf)) { throw "Installed closure missing: $relative" }
        if ((Get-FileHash -LiteralPath $file.FullName).Hash -cne (Get-FileHash -LiteralPath $installed).Hash) { throw "Installed content mismatch: $relative" }
    }
    $exe = Join-Path $root 'SquadDock.Windows.exe'
    if ((Get-Item -LiteralPath $exe).VersionInfo.FileVersion -cne $Version) { throw 'Installed version mismatch.' }
    Invoke-Checked $exe @('--self-test')
    Invoke-Checked $exe @('--self-test-native')
    # Reuse actual installed WinUI startup/navigation smoke; never sign in.
    Invoke-Checked 'powershell.exe' @('-NoProfile','-ExecutionPolicy','Bypass','-File',('"' + (Join-Path $PSScriptRoot '..\tests\smoke-desktop.ps1') + '"'),'-Executable',('"' + $exe + '"'),'-ExpectedVersion',$Version)
    $uninstaller = @(Get-ChildItem -LiteralPath $root -File -Filter 'unins*.exe')
    if ($uninstaller.Count -ne 1) { throw 'Expected one uninstaller.' }
    $mutex = [System.Threading.Mutex]::new($false,'Local\SquadDock.Windows.Running')
    try { Invoke-Checked $uninstaller[0].FullName $opts $false } finally { $mutex.Dispose() }
    if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Blocked uninstall removed running client.' }
    Invoke-Checked $uninstaller[0].FullName $opts
    $deadline = (Get-Date).AddSeconds(30)
    while ((Test-Path -LiteralPath $exe) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 250 }
    if (Test-Path -LiteralPath $exe) { throw 'Uninstall left installed executable.' }
    if (Test-Path -LiteralPath $shortcut) { throw 'Uninstall left shortcut.' }
    if (Test-Path $uninstallKey) { throw 'Uninstall left registration.' }
    foreach ($path in $paths) { if (!(Test-Path -LiteralPath $path) -or (Get-Content -LiteralPath $path -Raw).Trim() -ne $mark) { throw 'Uninstall modified user data.' } }
    Write-Host 'PASS: per-user setup, full exact installed closure, startup/self-tests, maintenance guards, uninstall and preserved user data.'
} finally {
    # Never remove real config/logs/recordings, only test-owned unique markers.
    foreach ($path in $paths) { Remove-Item -LiteralPath $path -ErrorAction SilentlyContinue }
}
