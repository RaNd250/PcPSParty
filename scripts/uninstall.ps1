# Remove only this source installation's known files and owned shortcut.
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'Windows only.' }
$install = Join-Path $env:LOCALAPPDATA 'PcPSParty'
$programs = [Environment]::GetFolderPath('Programs')
$shortcuts = @((Join-Path $programs 'SquadDock.lnk'), (Join-Path $programs 'PcPSParty.lnk'))
$markerPath = Join-Path $install '.pcpsparty-install'
if (-not (Test-Path -LiteralPath $markerPath -PathType Leaf)) { throw 'No verified SquadDock (legacy PcPSParty) source installation found.' }
if ((Get-Content -LiteralPath $markerPath -Raw).Trim() -ne 'PcPSParty offline source install v1') {
    throw 'Installation marker does not match; no files removed.'
}
if ((Get-Item -LiteralPath $install).Attributes -band [IO.FileAttributes]::ReparsePoint) {
    throw 'Installation directory is a link; no files removed.'
}
$files = @(
    'pcpsparty/presentation.py', 'pcpsparty/ui_widgets.py',
    'pcpsparty/__init__.py', 'pcpsparty/__main__.py', 'pcpsparty/model.py',
    'pcpsparty/gui.py', 'pcpsparty/controller.py', 'pcpsparty/overlay.py', 'pcpsparty/auth.py', 'pcpsparty/oauth.py', 'pcpsparty/tray.py',
    'assets/icons/squaddock.svg', 'assets/icons/squaddock-512.png', 'assets/icons/squaddock.ico',
    'assets/icons/pcpsparty.svg', 'assets/icons/pcpsparty-512.png', 'assets/icons/pcpsparty.ico', 'README.md', 'LICENSE', 'LICENSES/MIT.txt',
    'THIRD_PARTY_NOTICES.md', 'scripts/uninstall.ps1'
)
# Refuse to traverse nested linked directories: inspect the expected tree only.
foreach ($rel in @('pcpsparty','assets','assets/icons','scripts','LICENSES')) {
    $dir = Join-Path $install $rel
    if ((Test-Path -LiteralPath $dir) -and ((Get-Item -LiteralPath $dir).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Installation directory is a link: $rel. No project files removed."
    }
}
foreach ($shortcut in $shortcuts) {
    if (Test-Path -LiteralPath $shortcut -PathType Leaf) {
        $shell = New-Object -ComObject WScript.Shell
        $lnk = $shell.CreateShortcut($shortcut)
        if ($lnk.WorkingDirectory -eq $install -and $lnk.Arguments -eq '-B -m pcpsparty') {
            Remove-Item -LiteralPath $shortcut
        } else { Write-Warning "Start menu shortcut changed; left untouched: $shortcut" }
    }
}
foreach ($rel in $files) {
    $file = Join-Path $install $rel
    if (Test-Path -LiteralPath $file -PathType Leaf) { Remove-Item -LiteralPath $file }
}
Remove-Item -LiteralPath $markerPath
foreach ($rel in @('pcpsparty','assets/icons','assets','scripts','LICENSES')) {
    $dir = Join-Path $install $rel
    if ((Test-Path -LiteralPath $dir -PathType Container) -and -not (Get-ChildItem -LiteralPath $dir -Force | Select-Object -First 1)) {
        Remove-Item -LiteralPath $dir
    }
}
if (-not (Get-ChildItem -LiteralPath $install -Force | Select-Object -First 1)) {
    Remove-Item -LiteralPath $install
} else { Write-Warning 'Unknown files were left untouched in the installation folder.' }
Write-Output 'SquadDock source files uninstalled. Python and SDL2 were not modified.'
