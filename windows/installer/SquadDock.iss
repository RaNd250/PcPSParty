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
AppName=SquadDock (Unsigned Beta)
AppVersion={#AppVersion}
AppPublisher=SquadDock contributors
AppPublisherURL=https://squadock.cc/
AppSupportURL=https://github.com/RaNd250/SquadDock/issues
DefaultDirName={autopf}\SquadDock
DefaultGroupName=SquadDock
DisableDirPage=yes
DisableProgramGroupPage=yes
UsePreviousAppDir=no
PrivilegesRequired=admin
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.17763
OutputDir={#OutputDir}
OutputBaseFilename=SquadDock-{#AppVersion}-Windows-x64-UNSIGNED-BETA-Setup
VersionInfoVersion={#AppVersion}
VersionInfoProductVersion={#AppVersion}
VersionInfoTextVersion={#AppVersion}
VersionInfoProductTextVersion={#AppVersion}
VersionInfoProductName=SquadDock
VersionInfoDescription=SquadDock unsigned beta installer
UninstallDisplayName=SquadDock (Unsigned Beta)
UninstallDisplayIcon={app}\SquadDock.Windows.exe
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
Name: "{commonprograms}\SquadDock\SquadDock (Windows)"; Filename: "{app}\SquadDock.Windows.exe"; WorkingDir: "{app}"

[Run]
Filename: "{app}\SquadDock.Windows.exe"; Parameters: "--post-install-launch"; WorkingDir: "{app}"; Description: "Launch SquadDock"; Flags: postinstall nowait skipifsilent runasoriginaluser; BeforeInstall: ReleaseMaintenanceForLaunch

[Code]
const
  RunningMutex = 'Local\SquadDock.Windows.Running';
  MaintenanceMutex = 'Local\SquadDock.Windows.Maintenance';
  { Session 0 aliases Local and Global namespaces: distinct base names
    are required even when their prefixes differ. }
  GlobalMaintenanceMutex = 'Global\SquadDock.Windows.MachineMaintenance';
  ErrorAlreadyExists = 183;

{ Inno 6.7.4 emits Setup.e32 (32-bit), including x64 install mode. }
var
  MaintenanceHandle: LongWord;
  GlobalMaintenanceHandle: LongWord;

function CreateMaintenanceHandle(MutexAttributes: LongWord; InitialOwner: Integer; Name: String): LongWord;
  external 'CreateMutexW@kernel32.dll stdcall';
function CloseMaintenanceHandle(Handle: LongWord): Integer;
  external 'CloseHandle@kernel32.dll stdcall';

procedure ReleaseMaintenance;
begin
  if MaintenanceHandle <> 0 then
  begin
    if CloseMaintenanceHandle(MaintenanceHandle) = 0 then
      RaiseException('Could not release SquadDock maintenance marker.');
    MaintenanceHandle := 0;
  end;
  if GlobalMaintenanceHandle <> 0 then
  begin
    if CloseMaintenanceHandle(GlobalMaintenanceHandle) = 0 then
      RaiseException('Could not release SquadDock machine maintenance marker.');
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
    Processes := Services.ExecQuery('SELECT ProcessId FROM Win32_Process WHERE Name = ''SquadDock.Windows.exe''');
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
    Log('Another SquadDock machine maintenance operation is active or marker unavailable.');
    if not IsSilent then MsgBox('Another SquadDock setup or uninstall is running, or its maintenance marker is unavailable.', mbInformation, MB_OK);
    Exit;
  end;
  if not CreateMarker(MaintenanceMutex, MaintenanceHandle) then
  begin
    ReleaseMaintenance;
    Log('Another SquadDock local maintenance operation is active or marker unavailable.');
    if not IsSilent then MsgBox('Another SquadDock setup or uninstall is running, or its maintenance marker is unavailable.', mbInformation, MB_OK);
    Exit;
  end;
  Result := not CheckForMutexes(RunningMutex);
  if Result then Result := not ClientRunningInAnySession();
  if not Result then
  begin
    ReleaseMaintenance;
    Log('A SquadDock client is running; maintenance refused.');
    if not IsSilent then
      MsgBox('Exit SquadDock from its tray menu before installing or uninstalling. Setup will not disconnect your party or close the client.', mbInformation, MB_OK);
  end;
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
