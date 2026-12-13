#define AppName "Universal Converter"
#define AppVersion "0.1.0"
[Setup]
AppId={{CCF99A18-A246-44CF-AC98-552B2D70B55D}
AppName={#AppName}
AppVersion={#AppVersion}
DefaultDirName={autopf}\Universal Converter
DefaultGroupName={#AppName}
OutputDir=..\artifacts\installer
OutputBaseFilename=UniversalConverter-Setup
ArchitecturesInstallIn64BitMode=x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\UniversalConverter.App.exe
[Files]
Source: "..\artifacts\publish\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion
[Icons]
Name: "{group}\Universal Converter"; Filename: "{app}\UniversalConverter.App.exe"
Name: "{autodesktop}\Universal Converter"; Filename: "{app}\UniversalConverter.App.exe"; Tasks: desktopicon
[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional icons:"
