# Per-user offline source installer. No admin, package download or network call.
param([string]$PythonExe)
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'This installer is for Windows only.' }
$source = Split-Path -Parent $PSScriptRoot
# Retain the former internal directory and marker for in-place upgrades.
$install = Join-Path $env:LOCALAPPDATA 'PcPSParty'
$programs = [Environment]::GetFolderPath('Programs')
$shortcut = Join-Path $programs 'SquadDock.lnk'
$legacyShortcut = Join-Path $programs 'PcPSParty.lnk'
$marker = 'PcPSParty offline source install v1'
$files = @(
    'pcpsparty/presentation.py', 'pcpsparty/ui_widgets.py',
    'pcpsparty/__init__.py', 'pcpsparty/__main__.py', 'pcpsparty/gui.py',
    'pcpsparty/squadbridge.py', 'pcpsparty/overlay.py', 'pcpsparty/tray.py',
    'pcpsparty/mic_dialog.py', 'pcpsparty/mic_meter.py', 'pcpsparty/mic_smoke.py',
    'pcpsparty/speaker_test.py', 'pcpsparty/party_audio.py', 'pcpsparty/party_audio_smoke.py',
    'pcpsparty/party_qa.py',
    'assets/icons/squaddock.svg', 'assets/icons/squaddock-512.png',
    'assets/icons/squaddock.ico', 'README.md', 'LICENSE', 'LICENSES/MIT.txt',
    'THIRD_PARTY_NOTICES.md', 'scripts/uninstall.ps1'
)
if (Test-Path -LiteralPath $install) { throw 'SquadDock (legacy PcPSParty) installation folder already exists. Review and uninstall the previous source installation first.' }
if ((Test-Path -LiteralPath $shortcut) -or (Test-Path -LiteralPath $legacyShortcut)) { throw 'A SquadDock or legacy PcPSParty Start menu shortcut already exists. Review it before installing.' }
if (-not $PythonExe) {
    $cmd = Get-Command python.exe -CommandType Application -ErrorAction Stop | Select-Object -First 1
    $PythonExe = $cmd.Source
}
$PythonExe = (Get-Item -LiteralPath $PythonExe -ErrorAction Stop).FullName
# Validate actual runtime first; never install/modify it.
& $PythonExe -c "import sys, tkinter; assert sys.version_info >= (3, 11); print('Python', sys.version.split()[0], 'Tk', tkinter.TkVersion)"
if ($LASTEXITCODE -ne 0) { throw 'Python 3.11+ with Tkinter is required.' }
$pythonw = Join-Path (Split-Path -Parent $PythonExe) 'pythonw.exe'
$launcher = if (Test-Path -LiteralPath $pythonw -PathType Leaf) { $pythonw } else { $PythonExe }
foreach ($rel in $files) {
    if (-not (Test-Path -LiteralPath (Join-Path $source $rel) -PathType Leaf)) {
        throw "Required project file missing: $rel"
    }
}
$staging = Join-Path $env:LOCALAPPDATA ('SquadDock-staging-' + [Guid]::NewGuid().ToString('N'))
$createdInstall = $false
$createdShortcut = $false
try {
    New-Item -ItemType Directory -Path $staging | Out-Null
    foreach ($rel in $files) {
        $dest = Join-Path $staging $rel
        New-Item -ItemType Directory -Path (Split-Path -Parent $dest) -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $source $rel) -Destination $dest
    }
    Set-Content -LiteralPath (Join-Path $staging '.pcpsparty-install') -Value $marker -Encoding UTF8
    # Verify the staged source model with the real host interpreter.
    Push-Location $staging
    try {
        & $PythonExe -B -m pcpsparty --self-test
        if ($LASTEXITCODE -ne 0) { throw 'Staged local smoke test failed.' }
    } finally { Pop-Location }
    if ((Test-Path -LiteralPath $install) -or (Test-Path -LiteralPath $shortcut) -or (Test-Path -LiteralPath $legacyShortcut)) {
        throw 'Installation destination appeared during staging. No overwrite attempted.'
    }
    # Atomic rename on the same volume; fails if the destination now exists.
    [System.IO.Directory]::Move($staging, $install)
    $createdInstall = $true
    $shell = New-Object -ComObject WScript.Shell
    $lnk = $shell.CreateShortcut($shortcut)
    $lnk.TargetPath = $launcher
    $lnk.Arguments = '-B -m pcpsparty'
    $lnk.WorkingDirectory = $install
    $lnk.IconLocation = (Join-Path $install 'assets/icons/squaddock.ico')
    $lnk.Description = 'SquadDock research build - PSN party chat (not Sony-sanctioned)'
    $lnk.Save()
    $createdShortcut = $true
    Write-Output "Installed locally: $install"
    Write-Output 'Start menu: SquadDock'
    Write-Output "Uninstall: & '$install\scripts\uninstall.ps1'"
} catch {
    if ($createdShortcut -and (Test-Path -LiteralPath $shortcut)) {
        Remove-Item -LiteralPath $shortcut
    }
    if ($createdInstall -and (Test-Path -LiteralPath (Join-Path $install '.pcpsparty-install'))) {
        # Only the exact installation this invocation created.
        Remove-Item -LiteralPath $install -Recurse -Force
    }
    throw
} finally {
    if (Test-Path -LiteralPath $staging) {
        Remove-Item -LiteralPath $staging -Recurse -Force
    }
}
