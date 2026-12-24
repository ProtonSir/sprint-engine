; Sprint Engine - Inno Setup 6 installer script
; Build: ISCC.exe installer\sprintengine.iss   (SprintEngine.exe must be in ..\publish first)
; The user can pick the launcher folder. Shortcuts and the uninstaller are registered here.

#define MyAppName "Sprint Engine"
; The build passes the version from SprintEngine.csproj: ISCC /DMyAppVersion=x.y.z
#ifndef MyAppVersion
  #define MyAppVersion "2.0.1"
#endif
#define MyAppPublisher "Sprint Engine"
#define MyAppExeName "SprintEngine.exe"

[Setup]
; The same AppId as 2.0.0 (then named "PvP Practice"), so setup updates that version in place
AppId={{8F1B4C02-6D0B-4C77-9C36-2E2D1B7A5C11}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\publish\installer
OutputBaseFilename=SprintEngine-Setup-{#MyAppVersion}
; Shown before the installation: what the launcher connects to
InfoBeforeFile=..\PRIVACY.md
SetupIconFile=..\pc-bootstrapper\Assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
VersionInfoVersion={#MyAppVersion}.0
VersionInfoProductVersion={#MyAppVersion}
VersionInfoProductName={#MyAppName}
VersionInfoDescription={#MyAppName} Setup

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a Desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: checkedonce

[InstallDelete]
; Left over from 2.0.0, which was named "PvP Practice"
Type: files; Name: "{app}\PvPPractice.exe"
Type: files; Name: "{autoprograms}\PvP Practice.lnk"
Type: files; Name: "{autodesktop}\PvP Practice.lnk"

[Files]
Source: "..\publish\SprintEngine.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\PRIVACY.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\NOTICE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Start {#MyAppName}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: filesandordirs; Name: "{userappdata}\PvPPractice\web"
Type: filesandordirs; Name: "{userappdata}\PvPPractice\webview"
Type: filesandordirs; Name: "{userappdata}\PvPPractice\tmp"
Type: filesandordirs; Name: "{userappdata}\PvPPractice\logs"

[Code]
// The Settings > Uninstall Launcher button starts the Inno Setup uninstaller
// (unins000.exe in the install folder). Saves and game data in PvPPracticeData are
// kept by default; the launcher deletes saves/ and tiers.txt first when the user
// unchecks "Keep local saves/ & tiers.txt".
