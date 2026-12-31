; Inno Setup script for LaptopedWM - builds LaptopedWMSetup.exe
[Setup]
AppId={{A7E3C1D2-5B64-4F0E-9C2A-1F0E6D9A4B21}
AppName=LaptopedWM
AppVersion=1.12.2
AppPublisher=Snassyyy
DefaultDirName={autopf}\LaptopedWM
DefaultGroupName=LaptopedWM
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\LaptopedWM.exe
OutputBaseFilename=LaptopedWMSetup
OutputDir=dist
SetupIconFile=icon.ico
Compression=lzma2/max
SolidCompression=yes
CloseApplications=force
RestartApplications=no
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
WizardStyle=modern

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional icons:"

[Files]
Source: "dist\publish\LaptopedWM.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\LaptopedWM"; Filename: "{app}\LaptopedWM.exe"
Name: "{autodesktop}\LaptopedWM"; Filename: "{app}\LaptopedWM.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\LaptopedWM.exe"; Description: "Launch LaptopedWM now"; Flags: nowait postinstall skipifsilent shellexec

[UninstallRun]
; Restore Windows touchpad gesture values if a crash left the takeover backup behind.
Filename: "{app}\LaptopedWM.exe"; Parameters: "--restore-touchpad"; Flags: runhidden skipifdoesntexist; RunOnceId: "RestoreTouchpad"
; Remove the logon scheduled task created by Core/AutoStart.cs (TaskName "LaptopedWMSwitcher").
; schtasks exits non-zero when the task does not exist; UninstallRun ignores the exit code.
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""LaptopedWMSwitcher"" /F"; Flags: runhidden; RunOnceId: "DeleteSwitcherTask"

[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
    if SuppressibleMsgBox('Remove LaptopedWM settings and data?', mbConfirmation, MB_YESNO, IDNO) = IDYES then
      DelTree(ExpandConstant('{userappdata}\LaptopedWM'), True, True, True);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  // Stop both the installed copy and any portable/workspace copy the user may be running.
  // Ask politely first (so newer builds restore touchpad settings and save state), then force.
  Exec('taskkill.exe', '/IM LaptopedWM.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(1500);
  Exec('taskkill.exe', '/F /IM LaptopedWM.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Result := '';
end;
