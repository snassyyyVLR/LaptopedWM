; Inno Setup script for LaptopedWM - builds LaptopedWMSetup.exe
[Setup]
AppId={{A7E3C1D2-5B64-4F0E-9C2A-1F0E6D9A4B21}
AppName=LaptopedWM
AppVersion=1.4.0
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
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
WizardStyle=modern

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional icons:"

[Files]
Source: "bin\Release\net9.0-windows10.0.26100.0\win-x64\publish\LaptopedWM.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\LaptopedWM"; Filename: "{app}\LaptopedWM.exe"
Name: "{autodesktop}\LaptopedWM"; Filename: "{app}\LaptopedWM.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\LaptopedWM.exe"; Description: "Launch LaptopedWM now"; Flags: nowait postinstall skipifsilent shellexec
