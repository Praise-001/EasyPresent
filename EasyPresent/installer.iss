; Inno Setup script for EasyPresent (built by make-installer.bat)
#define AppName "EasyPresent"
#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

[Setup]
AppId={{1CE574DD-D9D2-4ED8-94AF-49FC57AB0D83}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=EasyPresent
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
OutputDir=installer
OutputBaseFilename=EasyPresent-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
SetupIconFile=Assets\EasyPresent.ico
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Installs just for the current user by default (no administrator password needed); the person can choose all users.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
UninstallDisplayIcon={app}\EasyPresent.exe

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"

[Files]
Source: "publish\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion
Source: "README.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\EasyPresent.exe"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\EasyPresent.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\EasyPresent.exe"; Description: "Start EasyPresent"; Flags: nowait postinstall skipifsilent
