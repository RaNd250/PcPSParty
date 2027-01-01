# SPDX-License-Identifier: AGPL-3.0-or-later
param([Parameter(Mandatory=$true)][string]$Executable)
$ErrorActionPreference = 'Stop'
$summary = [ordered]@{ interactiveUi = 'not-run'; account = 'not-run'; navigation = 'not-run'; tray = 'not-run' }
# Windows service session cannot exercise WinUI window controls. Do not claim a
# UI pass from the headless --self-test. Interactive hosted sessions can run it.
$session = (Get-Process -Id $PID).SessionId
if ($session -eq 0 -or -not [Environment]::UserInteractive) {
    $summary.interactiveUi = 'skipped-no-interactive-session'
    $summary | ConvertTo-Json -Compress
    exit 0
}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class SquadDockSmokeWindow {
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
  [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hwnd, uint msg, UIntPtr wparam, IntPtr lparam);
}
'@
function Wait-Until([scriptblock]$Predicate, [string]$Description, [int]$Seconds = 25) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    do {
        $answer = & $Predicate
        if ($answer) { return $answer }
        Start-Sleep -Milliseconds 250
    } while ((Get-Date) -lt $deadline)
    throw "Timed out: $Description"
}
function By-Name($Root, [string]$Name) {
    $condition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty, $Name)
    return $Root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)
}
function Visible-Name($Root, [string]$Name) {
    foreach ($element in (By-Name $Root $Name)) {
        try { if (-not $element.Current.IsOffscreen) { return $element } } catch { }
    }
    return $null
}
function Select-Nav($Root, [string]$Name) {
    foreach ($element in (By-Name $Root $Name)) {
        try {
            $selection = $null
            if ($element.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$selection)) {
                $selection.Select(); return
            }
            $invoke = $null
            if ($element.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$invoke)) {
                $invoke.Invoke(); return
            }
        } catch { }
    }
    throw "No accessible navigation action: $Name"
}
$process = Start-Process -FilePath $Executable -PassThru
try {
    $hwnd = Wait-Until {
        $process.Refresh()
        if ($process.HasExited) { throw "Normal WinUI executable exited during startup: $($process.ExitCode)" }
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) { return $process.MainWindowHandle }
        return $null
    } 'normal WinUI main window appeared' 40
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)
    $start = Wait-Until { Visible-Name $root 'Sign in (code)' } 'default Account & Login approval control'
    if (-not $start.Current.IsEnabled) { throw 'Existing native bridge approval control is disabled on normal startup' }
    $null = Wait-Until { Visible-Name $root 'Signed out.' } 'native bridge signed-out state'
    $summary.account = 'default-account-page-signed-out'
    Write-Host 'PASS: normal app default Account & Login, native bridge signed out, approval button enabled'
    Select-Nav $root 'Party & Friends'
    $null = Wait-Until { Visible-Name $root 'Create party' } 'party and friends page'
    Select-Nav $root 'Settings'
    $null = Wait-Until { Visible-Name $root 'Test microphone' } 'settings and local audio page'
    Select-Nav $root 'Account & Login'
    $null = Wait-Until { Visible-Name $root 'Sign in (code)' } 'return to Account & Login'
    $summary.navigation = 'three-pages-visible'
    Write-Host 'PASS: Party & Friends, Settings, return to Account & Login'
    $explorer = Get-Process -Name explorer -ErrorAction SilentlyContinue | Where-Object SessionId -eq $session
    if ($explorer) {
        $pattern = $root.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)
        $pattern.Close()
        $null = Wait-Until {
            $process.Refresh()
            if ($process.HasExited) { throw 'Close exited instead of hiding with notification icon available' }
            return -not [SquadDockSmokeWindow]::IsWindowVisible($hwnd)
        } 'X-to-tray hides main window'
        Write-Host "PASS: X hides main window and process stays running"
        # Send only the app-owned tray callback; equivalent to notification icon
        # left-click routing and does not inject arbitrary input into other apps.
        if (-not [SquadDockSmokeWindow]::PostMessage($hwnd, 0x8089, [UIntPtr]::new([uint32]1), [IntPtr]::new([int]0x0202))) { throw 'Tray callback could not be posted' }
        $null = Wait-Until { [SquadDockSmokeWindow]::IsWindowVisible($hwnd) } 'tray callback restores window'
        $summary.tray = 'hide-and-app-owned-restore-callback'
        Write-Host 'PASS: tray restore callback reopens main window'
    } else { $summary.tray = 'skipped-no-explorer-shell' }
    $summary.interactiveUi = 'passed'
    $summary | ConvertTo-Json -Compress
} finally {
    $process.Refresh()
    if (-not $process.HasExited) { Stop-Process -Id $process.Id -Force }
}
