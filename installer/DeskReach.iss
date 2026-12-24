; Inno Setup for DeskReach.
; At the start it asks: install only for me (no administrator, in %LOCALAPPDATA%\Programs, the default)
; or for all users (administrator, in Program Files). Command line: /CURRENTUSER or /ALLUSERS.
; The app updates itself by replacing its files in this folder (it downloads the portable release file
; by its exact name, never the Setup), so in an all-users install the folder is made writable for users.
#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\dist\app"
#endif

[Setup]
AppId={{8C41D7B2-3E5F-4A96-B1C8-5D20E7F9A364}
AppName=DeskReach
AppVersion={#AppVersion}
AppVerName=DeskReach {#AppVersion}
AppPublisher=polemarxos
AppPublisherURL=https://polemarxos.github.io/app/deskreach/
AppSupportURL=https://github.com/polemarxos/DeskReach/issues
DefaultDirName={autopf}\DeskReach
DefaultGroupName=DeskReach
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog commandline
UsePreviousPrivileges=yes
OutputDir=..\dist
OutputBaseFilename=DeskReach-Setup-{#AppVersion}
SetupIconFile=..\DeskReach\app.ico
UninstallDisplayIcon={app}\DeskReach.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes
RestartApplications=no

[Languages]
#if FileExists(CompilerPath + "Languages\Unofficial\Greek.isl")
Name: "greek"; MessagesFile: "compiler:Languages\Unofficial\Greek.isl"
#elif FileExists(CompilerPath + "Languages\Greek.isl")
Name: "greek"; MessagesFile: "compiler:Languages\Greek.isl"
#endif
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Dirs]
; Self-update writes here, also in an all-users install.
Name: "{app}"; Permissions: users-modify

[Files]
Source: "{#SourceDir}\DeskReach.exe"; DestDir: "{app}"; Flags: ignoreversion

[UninstallDelete]
; Files the app made itself (update leftovers, downloaded tools, settings, logs)
Type: files; Name: "{app}\DeskReach*.old*"
Type: files; Name: "{app}\*.old.exe"
Type: filesandordirs; Name: "{app}\tools"

[UninstallRun]
; Admin support (the optional service) goes away with the app; Windows asks for permission only if it is installed.
Filename: "{app}\DeskReach.exe"; Parameters: "--uninstall-service"; RunOnceId: "AdminSupport"; Flags: runhidden waituntilterminated

[Registry]
; "Start with Windows" is set by the app
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "DeskReach"; Flags: uninsdeletevalue dontcreatekey

[Icons]
Name: "{group}\DeskReach"; Filename: "{app}\DeskReach.exe"
Name: "{group}\{cm:UninstallProgram,DeskReach}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\DeskReach"; Filename: "{app}\DeskReach.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\DeskReach.exe"; Description: "{cm:LaunchProgram,DeskReach}"; Flags: nowait postinstall skipifsilent shellexec
