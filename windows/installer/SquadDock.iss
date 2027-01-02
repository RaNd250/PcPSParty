; SPDX-License-Identifier: AGPL-3.0-or-later
; The compiler version and download digest are pinned in build-installer.ps1.
#ifndef AppVersion
  #error AppVersion is required
#endif
#ifndef PublishDir
  #error PublishDir is required
#endif
#ifndef OutputDir
  #error OutputDir is required
#endif

[Setup]
AppId={{8F9DAEA0-04C5-4A3F-9D1A-EE07D87A5A9A}
AppName=Squadock (Unsigned Beta)
AppVersion={#AppVersion}
AppPublisher=Squadock contributors
AppPublisherURL=https://squadock.cc/
AppSupportURL=https://github.com/RaNd250/squadock/issues
DefaultDirName={autopf}\Squadock
DefaultGroupName=Squadock
DisableDirPage=yes
DisableProgramGroupPage=yes
UsePreviousAppDir=no
PrivilegesRequired=admin
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.17763
OutputDir={#OutputDir}
OutputBaseFilename=Squadock-{#AppVersion}-Windows-x64-UNSIGNED-BETA-Setup
VersionInfoVersion={#AppVersion}
VersionInfoProductVersion={#AppVersion}
VersionInfoTextVersion={#AppVersion}
VersionInfoProductTextVersion={#AppVersion}
VersionInfoProductName=Squadock
VersionInfoDescription=Squadock unsigned beta installer
UninstallDisplayName=Squadock (Unsigned Beta)
UninstallDisplayIcon={app}\Squadock.Windows.exe
SetupIconFile={#PublishDir}\Assets\squaddock.ico
LicenseFile={#PublishDir}\LICENSE
InfoBeforeFile=unsigned-beta.txt
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=no
RestartApplications=no
AlwaysRestart=no
SetupMutex=Local\SquadDock.Windows.Setup
Uninstallable=yes

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{commonprograms}\Squadock\Squadock (Windows)"; Filename: "{app}\Squadock.Windows.exe"; WorkingDir: "{app}"

[Run]

; Separate explicit opt-in. The helper verifies original-user token, exact installed path
; and entry ownership; no app/network initialization. Never runs for silent setup.
Filename: "{app}\Squadock.Windows.exe"; Parameters: "--enable-windows-startup"; WorkingDir: "{app}"; Description: "Launch Squadock with Windows"; Flags: postinstall unchecked skipifsilent runasoriginaluser waituntilterminated
Filename: "{app}\Squadock.Windows.exe"; Parameters: "--post-install-launch"; WorkingDir: "{app}"; Description: "Launch Squadock"; Flags: postinstall nowait skipifsilent runasoriginaluser; BeforeInstall: ReleaseMaintenanceForLaunch

[Code]
const
  RunningMutex = 'Local\SquadDock.Windows.Running';
  MaintenanceMutex = 'Local\SquadDock.Windows.Maintenance';
  { Session 0 aliases Local and Global namespaces: distinct base names
    are required even when their prefixes differ. }
  GlobalMaintenanceMutex = 'Global\SquadDock.Windows.MachineMaintenance';
  ErrorAlreadyExists = 183;
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{8F9DAEA0-04C5-4A3F-9D1A-EE07D87A5A9A}_is1';
  AttributeReparsePoint = $400;
  InvalidAttributes = $FFFFFFFF;

{ Inno 6.7.4 emits Setup.e32 (32-bit), including x64 install mode. }
var
  MaintenanceHandle: LongWord;
  GlobalMaintenanceHandle: LongWord;

function CreateMaintenanceHandle(MutexAttributes: LongWord; InitialOwner: Integer; Name: String): LongWord;
  external 'CreateMutexW@kernel32.dll stdcall';
function CloseMaintenanceHandle(Handle: LongWord): Integer;
  external 'CloseHandle@kernel32.dll stdcall';
function WinFileAttributes(Name: String): LongWord;
  external 'GetFileAttributesW@kernel32.dll stdcall';

procedure ReleaseMaintenance;
begin
  if MaintenanceHandle <> 0 then
  begin
    if CloseMaintenanceHandle(MaintenanceHandle) = 0 then
      RaiseException('Could not release Squadock maintenance marker.');
    MaintenanceHandle := 0;
  end;
  if GlobalMaintenanceHandle <> 0 then
  begin
    if CloseMaintenanceHandle(GlobalMaintenanceHandle) = 0 then
      RaiseException('Could not release Squadock machine maintenance marker.');
    GlobalMaintenanceHandle := 0;
  end;
end;

procedure ReleaseMaintenanceForLaunch;
begin
  { [Run] postinstall executes only after successful installation and
    only if the finished-page checkbox is selected. The original process
    must not find the maintenance marker and reject startup. }
  ReleaseMaintenance;
  Log('Maintenance completed; selected post-install launch permitted.');
end;

function CreateMarker(Name: String; var Handle: LongWord): Boolean;
var
  CreateError: LongInt;
begin
  Handle := CreateMaintenanceHandle(0, 0, Name);
  CreateError := DLLGetLastError;
  Log('Maintenance marker ' + Name + ': handle valid=' + IntToStr(Ord(Handle <> 0)) + ', Win32 error=' + IntToStr(CreateError));
  Result := (Handle <> 0) and (CreateError <> ErrorAlreadyExists);
end;

function ClientRunningInAnySession(): Boolean;
var
  Locator, Services, Processes: Variant;
begin
  { The machine-wide install must also respect clients started in another
    Windows session. Read local process names only; failure is fail-closed. }
  Result := True;
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Services := Locator.ConnectServer('.', 'root\cimv2');
    Processes := Services.ExecQuery('SELECT ProcessId FROM Win32_Process WHERE Name = ''SquadDock.Windows.exe'' OR Name = ''Squadock.Windows.exe''');
    Result := Processes.Count > 0;
  except
    Log('Could not verify local SquadDock processes; maintenance refused.');
  end;
end;

function PermitMaintenance(IsSilent: Boolean): Boolean;
begin
  { Acquire the cross-session marker first, then the legacy local marker.
    The app checks both after creating the running marker. }
  Result := False;
  if not CreateMarker(GlobalMaintenanceMutex, GlobalMaintenanceHandle) then
  begin
    ReleaseMaintenance;
    Log('Another Squadock machine maintenance operation is active or marker unavailable.');
    if not IsSilent then MsgBox('Another Squadock setup or uninstall is running, or its maintenance marker is unavailable.', mbInformation, MB_OK);
    Exit;
  end;
  if not CreateMarker(MaintenanceMutex, MaintenanceHandle) then
  begin
    ReleaseMaintenance;
    Log('Another Squadock local maintenance operation is active or marker unavailable.');
    if not IsSilent then MsgBox('Another Squadock setup or uninstall is running, or its maintenance marker is unavailable.', mbInformation, MB_OK);
    Exit;
  end;
  Result := not CheckForMutexes(RunningMutex);
  if Result then Result := not ClientRunningInAnySession();
  if not Result then
  begin
    ReleaseMaintenance;
    Log('A Squadock client is running; maintenance refused.');
    if not IsSilent then
      MsgBox('Exit Squadock from its tray menu before installing or uninstalling. Setup will not disconnect your party or close the client.', mbInformation, MB_OK);
  end;
end;

function IsOrdinaryPath(const Path: String): Boolean;
var Attributes: LongWord;
begin
  Attributes := WinFileAttributes(Path);
  Result := (Attributes <> InvalidAttributes) and ((Attributes and AttributeReparsePoint) = 0);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  OldDir, NewDir, PreviousDir, UninstallValue, OldUninstaller, OldData: String;
  ExitCode: Integer;
  Attempt: Integer;
  Executed, Reacquired: Boolean;
begin
  Result := '';
  OldDir := ExpandConstant('{autopf}\SquadDock');
  NewDir := ExpandConstant('{autopf}\Squadock');
  if (CompareText(RemoveBackslashUnlessRoot(WizardDirValue), NewDir) <> 0) or
     (DirExists(NewDir) and (not IsOrdinaryPath(NewDir))) then
  begin
    Result := 'Squadock must be installed in the native Program Files\Squadock folder.';
    Exit;
  end;
  { The same AppId has an HKLM64 registration. Do not execute arbitrary
    registry command lines or delete files based on an untrusted path. }
  if not RegKeyExists(HKLM64, UninstallKey) then Exit;
  if not RegQueryStringValue(HKLM64, UninstallKey, 'InstallLocation', PreviousDir) then
  begin
    Result := 'Existing machine-wide Squadock installation has no verified location. Uninstall it from Apps & Features, then retry.';
    Exit;
  end;
  PreviousDir := RemoveBackslashUnlessRoot(PreviousDir);
  if CompareText(PreviousDir, NewDir) = 0 then Exit;
  if CompareText(PreviousDir, OldDir) <> 0 then
  begin
    Result := 'Existing machine-wide Squadock is registered in an unexpected folder. Uninstall it from Apps & Features, then retry.';
    Exit;
  end;
  OldUninstaller := OldDir + '\unins000.exe';
  OldData := OldDir + '\unins000.dat';
  if not RegQueryStringValue(HKLM64, UninstallKey, 'UninstallString', UninstallValue) then UninstallValue := '';
  if (CompareText(UninstallValue, '"' + OldUninstaller + '"') <> 0) or
     (not DirExists(OldDir)) or (not IsOrdinaryPath(OldDir)) or (not IsOrdinaryPath(OldUninstaller)) or (not IsOrdinaryPath(OldData)) or
     (not FileExists(OldUninstaller)) or (not FileExists(OldData)) or
     (not FileExists(OldDir + '\SquadDock.Windows.exe')) or (not IsOrdinaryPath(OldDir + '\SquadDock.Windows.exe')) then
  begin
    Result := 'The prior Program Files installation cannot be safely verified. Uninstall it from Apps & Features, then retry.';
    Exit;
  end;
  { The previous official uninstaller independently applies its own
    maintenance gate. It cannot run while this setup holds those markers.
    Let it remove only its logged installed files, then re-establish our
    global/local protection before any new file is written. }
  Log('Migrating verified prior Program Files installation using its own registered uninstaller.');
  ReleaseMaintenance;
  Executed := Exec(OldUninstaller, '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART', OldDir, SW_HIDE, ewWaitUntilTerminated, ExitCode);
  Reacquired := False;
  for Attempt := 1 to 30 do
  begin
    if PermitMaintenance(True) then
    begin
      Reacquired := True;
      Break;
    end;
    Sleep(1000);
  end;
  if not Reacquired then
  begin
    Result := 'Squadock maintenance could not be re-established after migration. Exit any running instance, then retry setup.';
    Exit;
  end;
  if (not Executed) or (ExitCode <> 0) or RegKeyExists(HKLM64, UninstallKey) or FileExists(OldDir + '\SquadDock.Windows.exe') then
  begin
    Result := 'Previous Squadock uninstall did not complete successfully. Check Apps & Features, then retry setup. Your user data was not removed.';
    Exit;
  end;
  Log('Verified old registered installation removed; proceeding with new Program Files\Squadock location.');
end;

function InitializeSetup(): Boolean;
begin
  Result := PermitMaintenance(WizardSilent);
end;

function InitializeUninstall(): Boolean;
begin
  Result := PermitMaintenance(UninstallSilent);
end;

procedure DeinitializeSetup();
begin
  ReleaseMaintenance;
end;

procedure DeinitializeUninstall();
begin
  ReleaseMaintenance;
end;
