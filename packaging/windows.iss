#define Version "0.1.0beta"
[Setup]
AppId=iFIC.Launcher
AppName=iFIC Launcher
AppVersion={#Version}
DefaultDirName={localappdata}\Programs\iFIC Launcher
DefaultGroupName=iFIC Launcher
PrivilegesRequired=lowest
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
OutputDir=..\artifacts
OutputBaseFilename=iFIC-Launcher-win-x64-setup
Compression=lzma2
SolidCompression=yes
UninstallDisplayIcon={app}\iFIC-Launcher.exe
SetupIconFile=..\src\iFIC.Launcher.App\Assets\ific-launcher.ico

[Files]
Source: "..\artifacts\publish\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\iFIC Launcher"; Filename: "{app}\iFIC-Launcher.exe"

[Run]
Filename: "{app}\iFIC-Launcher.exe"; Description: "Launch iFIC Launcher"; Flags: nowait postinstall skipifsilent
