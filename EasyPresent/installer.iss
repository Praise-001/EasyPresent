; Inno Setup script for EasyPresent (built by GitHub Actions, or by make-installer.bat)
#define AppName "EasyPresent"
#define AppUrl "https://github.com/Praise-001/EasyPresent"
#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

[Setup]
; Never change AppId: it is how Windows knows that a new version replaces the old one.
AppId={{1CE574DD-D9D2-4ED8-94AF-49FC57AB0D83}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=EasyPresent
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
VersionInfoVersion={#AppVersion}
VersionInfoDescription={#AppName} Setup
; Program Files, for everybody who uses this computer. Songs and settings stay in each person's own AppData folder.
PrivilegesRequired=admin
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
MinVersion=10.0.17763
CloseApplications=yes
RestartApplications=no
UninstallDisplayIcon={app}\EasyPresent.exe
UninstallDisplayName={#AppName}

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
; Lets a second laptop on the same network reach this one (the Link button). Only the local network, never the internet.
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""EasyPresent"""; Flags: runhidden
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""EasyPresent"" dir=in action=allow program=""{app}\EasyPresent.exe"" enable=yes profile=any remoteip=localsubnet"; Flags: runhidden
; After a normal install: the tick box on the last page.
Filename: "{app}\EasyPresent.exe"; Description: "Start EasyPresent"; Flags: nowait postinstall skipifsilent runasoriginaluser
; After an update from inside the app: open it again by itself.
Filename: "{app}\EasyPresent.exe"; Flags: nowait skipifnotsilent runasoriginaluser

[UninstallRun]
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""EasyPresent"""; Flags: runhidden; RunOnceId: "RemoveFirewallRule"

[Code]
// An update is started by EasyPresent itself, which then closes. Give it a moment to save and go.
function InitializeSetup(): Boolean;
var
  I: Integer;
begin
  I := 0;
  while WizardSilent() and CheckForMutexes('EasyPresent.OnlyCopy') and (I < 75) do
  begin
    Sleep(200);
    I := I + 1;
  end;
  Result := True;
end;

// Up to version 1.0.7 EasyPresent was installed for one person, outside Program Files.
// Take that copy away so there are not two. Songs and settings are kept: they were never in that folder.
procedure CurStepChanged(CurStep: TSetupStep);
var
  Old: String;
  Code: Integer;
begin
  if CurStep = ssInstall then
    if RegQueryStringValue(HKEY_CURRENT_USER,
      'Software\Microsoft\Windows\CurrentVersion\Uninstall\{1CE574DD-D9D2-4ED8-94AF-49FC57AB0D83}_is1',
      'UninstallString', Old) then
      Exec(RemoveQuotes(Old), '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;
