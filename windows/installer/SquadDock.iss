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
DefaultDirName={localappdata}\Programs\SquadDock
DefaultGroupName=SquadDock
DisableDirPage=yes
DisableProgramGroupPage=yes
UsePreviousAppDir=no
PrivilegesRequired=lowest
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
Name: "{userprograms}\SquadDock\SquadDock"; Filename: "{app}\SquadDock.Windows.exe"; WorkingDir: "{app}"

[Code]
const
  RunningMutex = 'Local\SquadDock.Windows.Running';
  MaintenanceMutex = 'Local\SquadDock.Windows.Maintenance';

function PermitMaintenance(IsSilent: Boolean): Boolean;
begin
  { Create the maintenance marker first, then test running clients. The
    app checks the same marker after creating its running mutex. }
  if CheckForMutexes(MaintenanceMutex) then
  begin
    Result := False;
    Log('Another SquadDock maintenance operation is active.');
    if not IsSilent then MsgBox('Another SquadDock setup or uninstall is running.', mbInformation, MB_OK);
    Exit;
  end;
  CreateMutex(MaintenanceMutex);
  Result := not CheckForMutexes(RunningMutex);
  if not Result then
  begin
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
