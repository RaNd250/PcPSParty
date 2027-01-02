# SPDX-License-Identifier: AGPL-3.0-or-later
param(
    [Parameter(Mandatory=$true)][string]$Installer,
    [Parameter(Mandatory=$true)][string]$PublishDirectory,
    [Parameter(Mandatory=$true)][string]$Version,
    [Parameter(Mandatory=$true)][string]$PreviousInstaller,
    [string]$ScreenshotDirectory
)
$ErrorActionPreference = 'Stop'
$root = Join-Path $env:ProgramFiles 'Squadock'
$oldRoot = Join-Path $env:ProgramFiles 'SquadDock'
if ((Test-Path -LiteralPath $root) -or (Test-Path -LiteralPath $oldRoot)) { throw 'Test requires a disposable runner without an existing install.' }
$oldShortcut = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'SquadDock\SquadDock (Windows).lnk'
$shortcut = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'Squadock\Squadock (Windows).lnk'
$uninstallKey = 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{8F9DAEA0-04C5-4A3F-9D1A-EE07D87A5A9A}_is1'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$script:expectedLoginCommand='"' + (Join-Path $root 'Squadock.Windows.exe') + '" --windows-startup'
$script:loginTestConsent=$false
$setupSource=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'SquadDock.iss')
$loginEntries=@($setupSource | Where-Object { $_ -match '^Filename:.*Parameters: "--enable-windows-startup";' })
if ($loginEntries.Count -ne 1 -or $loginEntries[0] -notmatch 'Description: "Launch Squadock with Windows"; Flags: postinstall unchecked skipifsilent runasoriginaluser waituntilterminated$') { throw 'Installer login registration entry not exactly unchecked/original-user/non-silent.' }
$launchEntries=@($setupSource | Where-Object { $_ -match '^Filename:.*Parameters: "--post-install-launch";' })
if ($launchEntries.Count -ne 1 -or $launchEntries[0] -notmatch 'Description: "Launch Squadock"; Flags: postinstall nowait skipifsilent runasoriginaluser; BeforeInstall: ReleaseMaintenanceForLaunch$') { throw 'Original Finish launch entry changed unexpectedly.' }
function Invoke-Checked([string]$File, [string[]]$Arguments, [bool]$ExpectSuccess = $true) {
    $proc = Start-Process -FilePath $File -ArgumentList $Arguments -PassThru
    if (!$proc.WaitForExit(120000)) { Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue; throw "QA process timed out: $([IO.Path]::GetFileName($File))" }
    if ($ExpectSuccess -and $proc.ExitCode -ne 0) { throw "QA process failed with $($proc.ExitCode)" }
    if (!$ExpectSuccess -and $proc.ExitCode -eq 0) { throw 'Running-client guard did not refuse maintenance.' }
}
$opts = @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-')
$exe = Join-Path $root 'Squadock.Windows.exe'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing
Add-Type -AssemblyName Accessibility
Add-Type -ReferencedAssemblies ([Accessibility.IAccessible].Assembly.Location) -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Collections.Generic;
using Accessibility;
public static class InnoCheckboxAccess {
  delegate bool EnumProc(IntPtr hwnd,IntPtr lparam);
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb,IntPtr lparam);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
  [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd,StringBuilder name,int max);
  [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd,StringBuilder text,int max);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
  public static IntPtr Wizard() {
    IntPtr result=IntPtr.Zero;
    EnumWindows(delegate(IntPtr hwnd,IntPtr unused) {
      var type=new StringBuilder(256); var title=new StringBuilder(512);
      GetClassName(hwnd,type,type.Capacity); GetWindowText(hwnd,title,title.Capacity);
      if(IsWindowVisible(hwnd) && type.ToString().IndexOf("WizardForm",StringComparison.OrdinalIgnoreCase)>=0 && title.ToString().IndexOf("Squadock",StringComparison.OrdinalIgnoreCase)>=0) { result=hwnd; return false; }
      return true;
    },IntPtr.Zero); return result;
  }
  public static string[] Windows() {
    var result=new List<string>();
    EnumWindows(delegate(IntPtr hwnd,IntPtr unused) {
      if(IsWindowVisible(hwnd)) {
        var type=new StringBuilder(256); var title=new StringBuilder(512); uint pid;
        GetClassName(hwnd,type,type.Capacity); GetWindowText(hwnd,title,title.Capacity); GetWindowThreadProcessId(hwnd,out pid);
        if(type.ToString().IndexOf("Wizard",StringComparison.OrdinalIgnoreCase)>=0 || title.ToString().IndexOf("Squadock",StringComparison.OrdinalIgnoreCase)>=0 || title.ToString().IndexOf("Setup",StringComparison.OrdinalIgnoreCase)>=0) result.Add("PID="+pid+" HWND="+hwnd+" CLASS="+type+" TITLE="+title);
      }
      return true;
    },IntPtr.Zero); return result.ToArray();
  }
  [DllImport("oleacc.dll")]
  static extern int AccessibleObjectFromWindow(IntPtr hwnd, uint objectId, ref Guid iid,
    [MarshalAs(UnmanagedType.Interface)] out IAccessible accessible);
  static IAccessible Get(IntPtr hwnd) {
    var iid=typeof(IAccessible).GUID; IAccessible a;
    return AccessibleObjectFromWindow(hwnd,0xfffffffc,ref iid,out a)==0 ? a : null;
  }
  [DllImport("kernel32.dll", SetLastError=true)]
  static extern IntPtr OpenProcess(uint access,bool inherit,int pid);
  [DllImport("advapi32.dll",SetLastError=true)]
  static extern bool OpenProcessToken(IntPtr process,uint access,out IntPtr token);
  [DllImport("advapi32.dll",SetLastError=true)]
  static extern bool GetTokenInformation(IntPtr token,int info,out int elevated,int size,out int returned);
  [DllImport("kernel32.dll")]
  static extern bool CloseHandle(IntPtr handle);
  public static int Elevated(int pid) {
    var p=OpenProcess(0x1000,false,pid);
    if(p==IntPtr.Zero)return -1;
    IntPtr token=IntPtr.Zero;
    try {
      if(!OpenProcessToken(p,0x8,out token))return -1;
      int elevated,returned;
      if(!GetTokenInformation(token,20,out elevated,4,out returned)||returned!=4)return -1;
      using(var identity=new System.Security.Principal.WindowsIdentity(token)) {
        return elevated!=0 || new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator) ? 1:0;
      }
    } catch { return -1; }
    finally { if(token!=IntPtr.Zero)CloseHandle(token); CloseHandle(p); }
  }
  static int Find(IAccessible a,string name) {
    try { if(String.Equals(a.get_accName(0),name,StringComparison.Ordinal)) return 0; } catch {}
    for(int id=1; id<=a.accChildCount; id++) {
      try { if(String.Equals(a.get_accName(id),name,StringComparison.Ordinal)) return id; } catch {}
    }
    return -1;
  }
  public static int State(IntPtr hwnd,string name) {
    try { var a=Get(hwnd); if(a==null)return -1; int id=Find(a,name);
      return id<0 ? -1 : ((Convert.ToInt32(a.get_accState(id)) & 0x10)!=0 ? 1:0);
    } catch { return -1; }
  }
  [DllImport("user32.dll")] static extern bool SetCursorPos(int x,int y);
  [DllImport("user32.dll")] static extern void mouse_event(uint flags,uint x,uint y,uint data,UIntPtr extra);
  public static bool Toggle(IntPtr hwnd,string name) {
    try { var a=Get(hwnd); if(a==null)return false; int id=Find(a,name);
      if(id<0)return false;
      try { a.accDoDefaultAction(id); return true; } catch {}
      // Owner-drawn Inno rows expose checked state and precise item screen bounds
      // but sometimes no accessible default action. Click the checkbox glyph inside
      // the actual named MSAA item's rectangle and re-read checked state in caller.
      int x,y,w,h; a.accLocation(out x,out y,out w,out h,id);
      if(w<12 || h<8 || !SetCursorPos(x+Math.Min(8,w/2),y+h/2))return false;
      mouse_event(2,0,0,0,UIntPtr.Zero); mouse_event(4,0,0,0,UIntPtr.Zero); return true;
    } catch { return false; }
  }
}
'@
function Wait-Ui([scriptblock]$Predicate,[string]$Description,[int]$Seconds=45) {
    $deadline=(Get-Date).AddSeconds($Seconds)
    do {
        $result=& $Predicate
        if ($result) { return $result }
        Start-Sleep -Milliseconds 250
    } while ((Get-Date) -lt $deadline)
    throw "Timeout: $Description"
}
function Get-Wizard {
    $native=[InnoCheckboxAccess]::Wizard()
    if($native -ne [IntPtr]::Zero) { return [System.Windows.Automation.AutomationElement]::FromHandle($native) }
    $desktop=[System.Windows.Automation.AutomationElement]::RootElement
    foreach($w in $desktop.FindAll([System.Windows.Automation.TreeScope]::Children,[System.Windows.Automation.Condition]::TrueCondition)) {
        try {
            if (!$w.Current.IsOffscreen -and $w.Current.Name -match 'Setup.*Squadock|Squadock.*Setup') { return $w }
        } catch { }
    }
    return $null
}
function Find-WizardControl($Wizard,[string]$Pattern) {
    foreach($c in $Wizard.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.Condition]::TrueCondition)) {
        try {
            if (!$c.Current.IsOffscreen -and $c.Current.IsEnabled -and ($c.Current.Name.Replace('&','') -match $Pattern)) { return $c }
        } catch { }
    }
    return $null
}
function Invoke-WizardControl($Control) {
    $pattern=$null
    if ($Control.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern,[ref]$pattern)) { $pattern.Invoke(); return }
    if ($Control.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern,[ref]$pattern)) { $pattern.Select(); return }
    if ($Control.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern,[ref]$pattern)) { $pattern.Toggle(); return }
    throw "No accessible control action: $($Control.Current.Name)"
}
function Get-CheckboxState($Control,[string]$Name='Launch Squadock') {
    $pattern=$null
    if ($Control.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern,[ref]$pattern)) {
        return $pattern.Current.ToggleState -eq [System.Windows.Automation.ToggleState]::On
    }
    # Inno's owner-drawn TNewCheckListBox exposes MSAA checked state;
    # if managed UIA doesn't proxy TogglePattern, read that same real control.
    for($cursor=$Control;$null -ne $cursor;$cursor=[System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($cursor)) {
        $hwnd=[IntPtr]$cursor.Current.NativeWindowHandle
        if($hwnd -eq [IntPtr]::Zero) { continue }
        $state=[InnoCheckboxAccess]::State($hwnd,$Name)
        if($state -ge 0) { return $state -eq 1 }
    }
    throw "Checkbox did not expose a verifiable state: $Name"
}
function Toggle-LaunchCheckbox($Control,[string]$Name='Launch Squadock') {
    $pattern=$null
    if($Control.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern,[ref]$pattern)) { $pattern.Toggle(); return }
    for($cursor=$Control;$null -ne $cursor;$cursor=[System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($cursor)) {
        $hwnd=[IntPtr]$cursor.Current.NativeWindowHandle
        if($hwnd -ne [IntPtr]::Zero -and [InnoCheckboxAccess]::Toggle($hwnd,$Name)) { return }
    }
    throw "Checkbox did not expose a toggle action: $Name"
}
function Save-WizardScreenshot($Wizard,[string]$Name) {
    if (!$ScreenshotDirectory) { return }
    New-Item -ItemType Directory -Force -Path $ScreenshotDirectory | Out-Null
    $rect=$Wizard.Current.BoundingRectangle
    if ($rect.Width -le 0 -or $rect.Height -le 0) { throw 'Invalid installer window bounds' }
    $bmp=[System.Drawing.Bitmap]::new([int]$rect.Width,[int]$rect.Height)
    $graphics=[System.Drawing.Graphics]::FromImage($bmp)
    try {
        $graphics.CopyFromScreen([int]$rect.X,[int]$rect.Y,0,0,$bmp.Size)
        $bmp.Save((Join-Path $ScreenshotDirectory ($Name+'.png')),[System.Drawing.Imaging.ImageFormat]::Png)
    } finally { $graphics.Dispose(); $bmp.Dispose() }
}
function Find-LaunchCheckbox($Wizard,[string]$Name='Launch Squadock') {
    $control=Find-WizardControl $Wizard ('^'+[regex]::Escape($Name)+'$')
    if($control) { return $control }
    foreach($c in $Wizard.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.Condition]::TrueCondition)) {
        try {
            if(!$c.Current.IsOffscreen -and $c.Current.IsEnabled -and $c.Current.ClassName -match 'CheckListBox|ListBox') {
                $hwnd=[IntPtr]$c.Current.NativeWindowHandle
                if($hwnd -ne [IntPtr]::Zero -and [InnoCheckboxAccess]::State($hwnd,$Name) -ge 0) { return $c }
            }
        } catch { }
    }
    return $null
}
function Wait-MaintenanceReleased {
    $null=Wait-Ui {
        foreach($name in @('Local\SquadDock.Windows.Maintenance','Global\SquadDock.Windows.MachineMaintenance')) {
            $m=$null
            if([System.Threading.Mutex]::TryOpenExisting($name,[ref]$m)) { $m.Dispose(); return $false }
        }
        return $true
    } 'actual setup/uninstaller maintenance markers fully released' 60
}
function Test-InteractiveFinish([bool]$Launch,[bool]$EnableLogin=$false) {
    if ((Get-Process -Id $PID).SessionId -eq 0 -or ![Environment]::UserInteractive) {
        throw 'Interactive installer checkbox test requires an interactive desktop.'
    }
    if (Get-Process -Name 'Squadock.Windows' -ErrorAction SilentlyContinue) { throw 'Unexpected app already running.' }
    Wait-MaintenanceReleased
    $log=Join-Path $env:RUNNER_TEMP ("squaddock-interactive-"+[guid]::NewGuid().ToString('N')+'.log')
    $setupProcess=Start-Process -FilePath $Installer -ArgumentList @('/SP-','/NORESTART',('/LOG="'+$log+'"')) -PassThru
    try { $wizard=Wait-Ui { Get-Wizard } 'interactive elevated setup wizard' 60 }
    catch {
        Write-Host "Setup bootstrap PID=$($setupProcess.Id) exited=$($setupProcess.HasExited) session=$((Get-Process -Id $PID).SessionId)"
        if($setupProcess.HasExited){Write-Host "Setup bootstrap exit=$($setupProcess.ExitCode)"}
        [InnoCheckboxAccess]::Windows() | ForEach-Object { Write-Host $_ }
        Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -like '*SquadDock*' } | Select-Object Id,ProcessName,SessionId,MainWindowTitle | Format-Table | Out-String | Write-Host
        if(Test-Path -LiteralPath $log){Get-Content -LiteralPath $log -Tail 40 | Write-Host}
        throw
    }
    $accept=$null
    for($i=0;$i -lt 4;$i++) {
        $control=Wait-Ui { $radio=Find-WizardControl $wizard '^I accept the agreement$'; if($radio){return $radio}; Find-WizardControl $wizard '^Next( >)?$' } 'license page or Next'
        if($control.Current.Name.Replace('&','') -eq 'I accept the agreement') { $accept=$control; break }
        Invoke-WizardControl $control; Start-Sleep -Milliseconds 500
    }
    if(!$accept) { throw 'Installer license acceptance page not found.' }
    Invoke-WizardControl $accept
    $install=$null
    for ($i=0;$i -lt 6;$i++) {
        $action=Wait-Ui { $btn=Find-WizardControl $wizard '^Install$'; if ($btn) { return $btn }; Find-WizardControl $wizard '^Next( >)?$' } 'next/install button'
        if ($action.Current.Name.Replace('&','') -eq 'Install') { $install=$action; break }
        Invoke-WizardControl $action
        Start-Sleep -Milliseconds 500
    }
    if (!$install) { throw 'Installer did not reach ready-to-install page.' }
    Invoke-WizardControl $install
    $launchBox=Wait-Ui { Find-LaunchCheckbox $wizard } 'completion page Launch Squadock checkbox' 150
    if (!(Get-CheckboxState $launchBox)) { throw 'Expected Launch Squadock checked by default.' }
    $loginName='Launch Squadock with Windows'
    $loginBox=Wait-Ui { Find-LaunchCheckbox $wizard $loginName } 'independent completion page login checkbox'
    if (Get-CheckboxState $loginBox $loginName) { throw 'Expected Launch Squadock with Windows unchecked by default.' }
    if ((Get-ItemProperty -LiteralPath $runKey -ErrorAction SilentlyContinue).PSObject.Properties.Name -contains 'Squadock') { throw 'Disposable smoke requires no existing Squadock startup entry.' }
    if ($EnableLogin) {
        if ($env:GITHUB_ACTIONS -ne 'true') { throw 'Positive installer login registration requires disposable GitHub runner.' }
        $script:loginTestConsent=$true
        Toggle-LaunchCheckbox $loginBox $loginName
        $null=Wait-Ui { if (Get-CheckboxState $loginBox $loginName) { return $true } } 'explicit login checkbox checked'
    }
    if ((Get-ItemProperty -LiteralPath $runKey -ErrorAction SilentlyContinue).PSObject.Properties.Name -contains 'Squadock') { throw 'Installer login option changed registry before Finish.' }
    if (!$Launch) {
        Toggle-LaunchCheckbox $launchBox
        $null=Wait-Ui { if (!(Get-CheckboxState $launchBox)) { return $true } } 'checkbox unchecked'
    }
    Save-WizardScreenshot $wizard $(if($Launch){'installer-launch-checked'}else{'installer-launch-unchecked'})
    $finish=Wait-Ui { Find-WizardControl $wizard '^Finish$' } 'completion Finish button'
    Invoke-WizardControl $finish
    $loginRefused=$false
    if ($EnableLogin) {
        # The checked registration helper waits before Setup closes. If original
        # user is unavailable the real helper displays an honest refusal instead
        # of mutating HKCU under elevation. Dismiss only its exact process/dialog.
        $outcome=Wait-Ui {
            foreach($p in @(Get-Process -Name 'Squadock.Windows' -ErrorAction SilentlyContinue)) {
                if ($p.Path -ieq $exe -and $p.MainWindowTitle -eq 'Squadock startup preference not enabled') { return [pscustomobject]@{ Refused=$true; Process=$p } }
            }
            if (!(Get-Wizard)) { return [pscustomobject]@{ Refused=$false; Process=$null } }
        } 'checked original-user registration result' 60
        if ($outcome.Refused) {
            $helper=$outcome.Process
            $loginRefused=$true
            $null=$helper.Handle
            $elevated=[InnoCheckboxAccess]::Elevated($helper.Id)
            if ($elevated -eq 0) { throw 'Registration unexpectedly refused in verified normal-user disposable install.' }
            $dialog=[System.Windows.Automation.AutomationElement]::FromHandle($helper.MainWindowHandle)
            Save-WizardScreenshot $dialog 'installer-login-elevated-refused'
            Invoke-WizardControl (Wait-Ui { Find-WizardControl $dialog '^OK$' } 'registration refusal dialog')
            if (!$helper.WaitForExit(10000) -or $helper.ExitCode -ne 5) { throw 'Expected honest original-user registration refusal exit 5.' }
            Write-Host 'PASS: checked login option invoked exact installed helper; elevated/unverified original context safely refused before application initialization. Successful original-user opt-in needs normal-user QA.'
        }
    }
    $null=Wait-Ui { if (!(Get-Wizard)) { return $true } } 'setup wizard closed' 60
    $runValue=(Get-ItemProperty -LiteralPath $runKey -Name 'Squadock' -ErrorAction SilentlyContinue).Squadock
    if ($EnableLogin) {
        if (!(Test-Path -LiteralPath $log) -or (Get-Content -LiteralPath $log -Raw) -notmatch '--enable-windows-startup') { throw 'Checked login option did not invoke exact helper argument in setup log.' }
        if ($loginRefused) {
            if ($null -ne $runValue) { throw 'Refused original-user helper modified startup registry.' }
        } else {
            if ($runValue -cne $script:expectedLoginCommand) { throw 'Checked original-user registration did not create exact current-user startup command.' }
            Write-Host 'PASS: checked login option registered only exact current-user startup command without starting app.'
            Remove-ItemProperty -LiteralPath $runKey -Name 'Squadock'
        }
    } elseif ($null -ne $runValue) {
        throw 'Unchecked installer login option executed registration.'
    } else { Write-Host 'PASS: unchecked independent login option left startup registry unchanged.' }
    if ($Launch) {
        $started=Wait-Ui {
            foreach($p in @(Get-Process -Name 'Squadock.Windows' -ErrorAction SilentlyContinue)) {
                if ($p.Path -ieq $exe -and $p.MainWindowHandle -ne [IntPtr]::Zero) { return $p }
            }
        } 'post-install exact Program Files WinUI startup' 40
        try {
            $app=[System.Windows.Automation.AutomationElement]::FromHandle($started.MainWindowHandle)
            $elevated=[InnoCheckboxAccess]::Elevated($started.Id)
            if($elevated -lt 0) { throw 'Could not verify actual post-install process token.' }
            if($elevated -eq 1) {
                if($app.Current.Name -ne 'Squadock setup completed') { throw 'Elevated post-install process opened the app instead of safely refusing.' }
                Save-WizardScreenshot $app 'installer-elevated-launch-refused'
                # Retain the actual process kernel handle before dismissal so Get-Process can retrieve its exit code after it terminates.
                $null=$started.Handle
                Invoke-WizardControl (Wait-Ui { Find-WizardControl $app '^OK$' } 'elevated launch informational dialog')
                if(!$started.WaitForExit(10000)) { throw 'Elevated post-install launch did not terminate after dismissal.' }
                Write-Host "Post-install token refusal exit code: $($started.ExitCode)"
                if($started.ExitCode -ne 3) { throw 'Expected elevated post-install launch refusal exit code 3.' }
                Write-Host 'PASS: checked finish on elevated hosted runner invoked exact installed executable, actual token elevated, safe refusal before WinUI/native init; normal unelevated launch remains a user test.'
            } else {
                if (!$app.Current.Name.Contains($Version)) { throw 'Post-install launched wrong app version.' }
                $null=Wait-Ui { Find-WizardControl $app '^Sign in \(code\)$' } 'signed-out app approval control'
                Write-Host "PASS: checked finish launched exact Program Files $Version with verified unelevated token and visible sign-in; PID $($started.Id)."
            }
        } finally {
            # Dedicated test process only; no PSN or capture was initiated.
            Stop-Process -Id $started.Id -Force -ErrorAction SilentlyContinue
            $started.WaitForExit(10000) | Out-Null
        }
    } else {
        Start-Sleep -Seconds 4
        if (Get-Process -Name 'Squadock.Windows' -ErrorAction SilentlyContinue) { throw 'Unchecked installer unexpectedly launched app.' }
        Write-Host 'PASS: unchecked finish did not launch app.'
    }
    if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Interactive install did not write expected Program Files executable.' }
    $u=@(Get-ChildItem -LiteralPath $root -File -Filter 'unins*.exe')
    if ($u.Count -ne 1) { throw 'Expected one interactive-install uninstaller.' }
    Invoke-Checked $u[0].FullName $opts
    $null=Wait-Ui { if (!(Test-Path -LiteralPath $exe)) { return $true } } 'interactive uninstall completed' 30
    Wait-MaintenanceReleased
}

# Preserve separate config, diagnostics and recording data through setup/uninstall.
$mark = [guid]::NewGuid().ToString('N')
$paths = @(
    (Join-Path $env:LOCALAPPDATA "Programs\SquadDock\qa-legacy-$mark"),
    (Join-Path $env:LOCALAPPDATA "SquadDock\qa-config-$mark"),
    (Join-Path $env:LOCALAPPDATA "SquadDock\Diagnostics\qa-log-$mark"),
    (Join-Path $env:LOCALAPPDATA "Squadock\Diagnostics\qa-log-$mark"),
    (Join-Path ([Environment]::GetFolderPath('MyDocuments')) "Sound recordings\qa-recording-$mark.wav")
)
try {
    foreach ($path in $paths) { New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path) | Out-Null; Set-Content -LiteralPath $path -Value $mark }
    $mutex = [System.Threading.Mutex]::new($false,'Local\SquadDock.Windows.Running')
    try { Invoke-Checked $Installer $opts $false } finally { $mutex.Dispose() }
    if (Test-Path -LiteralPath $root) { throw 'Blocked install unexpectedly created application directory.' }
    # Session 0 can resolve both Global and Local to the same namespace.
    # Check the two distinct basenames coexist even in one shared namespace.
    $machineNew=$false; $localNew=$false
    $machineProbe=[System.Threading.Mutex]::new($false,'Global\SquadDock.Windows.MachineMaintenance',[ref]$machineNew)
    $localProbe=$null
    try {
        $localProbe=[System.Threading.Mutex]::new($false,'Global\SquadDock.Windows.Maintenance',[ref]$localNew)
        if (!$machineNew -or !$localNew) { throw 'Machine and local marker basenames alias or already exist.' }
        Write-Host 'PASS: machine/local marker basenames are independent in one shared namespace (Session 0 alias regression).'
    } finally { if($localProbe){$localProbe.Dispose()}; $machineProbe.Dispose() }
    $localMaintenance=[System.Threading.Mutex]::new($false,'Local\SquadDock.Windows.Maintenance')
    try { Invoke-Checked $Installer $opts $false } finally { $localMaintenance.Dispose() }
    if (Test-Path -LiteralPath $root) { throw 'Local maintenance blocker unexpectedly installed files.' }
    $globalMutex=[System.Threading.Mutex]::new($false,'Global\SquadDock.Windows.MachineMaintenance')
    try { Invoke-Checked $Installer $opts $false } finally { $globalMutex.Dispose() }
    if (Test-Path -LiteralPath $root) { throw 'Global maintenance blocker unexpectedly installed files.' }
    Invoke-Checked $Installer $opts
    if (!(Test-Path -LiteralPath $shortcut -PathType Leaf)) { throw 'Common Start Menu shortcut missing.' }
    $link = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut)
    if ($link.TargetPath -ine (Join-Path $root 'Squadock.Windows.exe') -or $link.WorkingDirectory -ine $root) { throw 'Common Start Menu target does not point to exact installed WinUI executable.' }
    if (!(Test-Path $uninstallKey)) { throw 'Machine-wide uninstall entry missing.' }
    if (Test-Path ('HKCU:' + $uninstallKey.Substring(5))) { throw 'Per-user uninstall entry unexpectedly created.' }
    if ((Get-ItemProperty -Path $runKey -ErrorAction SilentlyContinue).PSObject.Properties.Name -contains 'Squadock') { throw 'Unexpected startup registration.' }
    if ((Get-ItemProperty -Path ('HKLM:'+$runKey.Substring(5)) -ErrorAction SilentlyContinue).PSObject.Properties.Name -contains 'SquadDock') { throw 'Unexpected machine startup registration.' }
    if (Get-Process -Name 'Squadock.Windows' -ErrorAction SilentlyContinue) { throw 'Silent installer unexpectedly launched application.' }
    $publish = (Resolve-Path -LiteralPath $PublishDirectory).Path.TrimEnd('\')
    foreach ($file in Get-ChildItem -LiteralPath $publish -File -Recurse) {
        $relative = $file.FullName.Substring($publish.Length + 1)
        $installed = Join-Path $root $relative
        if (!(Test-Path -LiteralPath $installed -PathType Leaf)) { throw "Installed closure missing: $relative" }
        if ((Get-FileHash -LiteralPath $file.FullName).Hash -cne (Get-FileHash -LiteralPath $installed).Hash) { throw "Installed content mismatch: $relative" }
    }
    $exe = Join-Path $root 'Squadock.Windows.exe'
    if ((Get-Item -LiteralPath $exe).VersionInfo.FileVersion -cne $Version) { throw 'Installed version mismatch.' }
    Invoke-Checked $exe @('--self-test')
    Invoke-Checked $exe @('--self-test-native')
    # The disposable runner's fresh installed app has never opted in. A stale
    # or manually invoked login-launch request must fail quietly before WinUI.
    $loginProcess = Start-Process -FilePath $exe -ArgumentList '--windows-startup' -PassThru
    if (!$loginProcess.WaitForExit(15000)) { Stop-Process -Id $loginProcess.Id -Force -ErrorAction SilentlyContinue; throw 'Unexpected login-launch window on unapproved startup' }
    if ($loginProcess.ExitCode -ne 4) { throw "Unapproved login launch did not refuse: $($loginProcess.ExitCode)" }
    if ((Get-ItemProperty -Path $runKey -ErrorAction SilentlyContinue).PSObject.Properties.Name -contains 'Squadock') { throw 'Unapproved login launch changed startup registry' }
    Write-Host 'PASS: installed unapproved login launch quietly refused; no autorun entry'

    # Reuse actual installed WinUI startup/navigation smoke; never sign in.
    Invoke-Checked 'powershell.exe' @('-NoProfile','-ExecutionPolicy','Bypass','-File',('"' + (Join-Path $PSScriptRoot '..\tests\smoke-desktop.ps1') + '"'),'-Executable',('"' + $exe + '"'),'-ExpectedVersion',$Version,'-TestInstalledLoginLaunch')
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
    Wait-MaintenanceReleased
    Write-Host 'PASS: silent machine-wide install, exact closure/startup, blocked maintenance, uninstall, markers released.'
    # Regression: install the exact prior published 1.9 Beta3, not a mock.
    $previousExe=Join-Path $oldRoot 'SquadDock.Windows.exe'
    Invoke-Checked $PreviousInstaller $opts
    Wait-MaintenanceReleased
    if (!(Test-Path -LiteralPath $previousExe -PathType Leaf) -or !(Test-Path $uninstallKey)) { throw 'Previous published installer did not create its expected old path/registration.' }
    $oldReg=Get-ItemProperty -LiteralPath $uninstallKey
    if ($oldReg.InstallLocation.TrimEnd('\') -ine $oldRoot) { throw 'Previous registry install path incorrect.' }
    $unrelated=Join-Path $oldRoot "qa-unrelated-$mark.txt"
    Set-Content -LiteralPath $unrelated -Value $mark
    # Invalid old uninstall arguments and location must refuse before any mutation.
    try {
        Set-ItemProperty -LiteralPath $uninstallKey -Name UninstallString -Value ($oldReg.UninstallString+' /UNEXPECTED')
        Invoke-Checked $Installer $opts $false
        Wait-MaintenanceReleased
        if (!(Test-Path $previousExe) -or (Test-Path $root) -or (Get-Content $unrelated -Raw).Trim() -ne $mark) { throw 'Invalid old uninstaller command changed actual files.' }
    } finally { Set-ItemProperty -LiteralPath $uninstallKey -Name UninstallString -Value $oldReg.UninstallString }
    try {
        Set-ItemProperty -LiteralPath $uninstallKey -Name InstallLocation -Value (Join-Path $env:ProgramFiles 'qa-unexpected')
        Invoke-Checked $Installer $opts $false
        Wait-MaintenanceReleased
        if (!(Test-Path $previousExe) -or (Test-Path $root) -or (Get-Content $unrelated -Raw).Trim() -ne $mark) { throw 'Invalid old install location changed actual files.' }
    } finally { Set-ItemProperty -LiteralPath $uninstallKey -Name InstallLocation -Value $oldReg.InstallLocation }
    $running=[System.Threading.Mutex]::new($false,'Local\SquadDock.Windows.Running')
    try { Invoke-Checked $Installer $opts $false } finally { $running.Dispose() }
    Wait-MaintenanceReleased
    if (!(Test-Path $previousExe) -or (Test-Path $root)) { throw 'Migration bypassed running-client guard.' }
    Invoke-Checked $Installer $opts
    Wait-MaintenanceReleased
    if ((Test-Path $previousExe) -or !(Test-Path $exe) -or (Get-Content $unrelated -Raw).Trim() -ne $mark) { throw 'Actual prior-version migration produced incorrect old/new folder contents.' }
    $newReg=Get-ItemProperty -LiteralPath $uninstallKey
    if (Test-Path $oldShortcut) { throw 'Migration retained previous common Start Menu shortcut.' }
    if ($newReg.InstallLocation.TrimEnd('\') -ine $root) { throw 'Migrated registry location incorrect.' }
    $newLink=(New-Object -ComObject WScript.Shell).CreateShortcut($shortcut)
    if ($newLink.TargetPath -ine $exe -or $newLink.WorkingDirectory -ine $root) { throw 'Migrated common shortcut points to old executable.' }
    if (Get-Process -Name 'Squadock.Windows' -ErrorAction SilentlyContinue) { throw 'Silent migration unexpectedly launched app.' }
    Invoke-Checked $exe @('--self-test'); Invoke-Checked $exe @('--self-test-native')
    $migratedUninstaller=@(Get-ChildItem -LiteralPath $root -File -Filter 'unins*.exe')
    if($migratedUninstaller.Count -ne 1){throw 'Expected one migrated uninstaller.'}
    Invoke-Checked $migratedUninstaller[0].FullName $opts
    $null=Wait-Ui { if (!(Test-Path $exe)) { return $true } } 'migrated uninstall completed' 30
    Wait-MaintenanceReleased
    if ((Test-Path $uninstallKey) -or (Test-Path $shortcut) -or (Get-Content $unrelated -Raw).Trim() -ne $mark) { throw 'Migrated uninstall left registration or modified unrelated old folder data.' }
    Remove-Item -LiteralPath $unrelated
    if ((Test-Path $oldRoot) -and @(Get-ChildItem -LiteralPath $oldRoot -Force).Count -eq 0) { Remove-Item -LiteralPath $oldRoot }
    Write-Host 'PASS: actual 1.9 Beta3 old-path upgrade, wrong registry path/command and running guard refusal, one-d path and shortcut, exact app self-tests, preserved unrelated old folder marker and user data.'
    Test-InteractiveFinish $true $false
    if ($env:GITHUB_ACTIONS -eq 'true') { Test-InteractiveFinish $false $true }
    else { Test-InteractiveFinish $false $false; Write-Host 'SKIP: positive installer login registration restricted to disposable GitHub runner.' }
    if (Test-Path -LiteralPath $shortcut) { throw 'Interactive uninstall left shortcut.' }
    if (Test-Path $uninstallKey) { throw 'Interactive uninstall left registration.' }
    foreach ($path in $paths) { if (!(Test-Path -LiteralPath $path) -or (Get-Content -LiteralPath $path -Raw).Trim() -ne $mark) { throw 'Uninstall modified user data.' } }
    Write-Host 'PASS: machine-wide x64 Program Files setup, common shortcut, full exact installed closure, silent/checked/unchecked launch, startup/self-tests, maintenance guards, uninstall and preserved user data.'
} finally {
    # Cleanup only the exact disposable-runner entry created by explicit test consent.
    if ($script:loginTestConsent -and (Get-ItemProperty -LiteralPath $runKey -Name 'Squadock' -ErrorAction SilentlyContinue).Squadock -ceq $script:expectedLoginCommand) { Remove-ItemProperty -LiteralPath $runKey -Name 'Squadock' }
    # Never remove real config/logs/recordings, only test-owned unique markers.
    foreach ($path in $paths) { Remove-Item -LiteralPath $path -ErrorAction SilentlyContinue }
}
