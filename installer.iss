; Inno Setup script for LaptopedWM - builds LaptopedWMSetup.exe
[Setup]
AppId={{A7E3C1D2-5B64-4F0E-9C2A-1F0E6D9A4B21}
AppName=LaptopedWM
AppVersion=1.7.2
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

[Code]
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
