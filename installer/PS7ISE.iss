; Inno Setup script for PowerShell 7 ISE.
; Built by build.ps1, which passes /DAppVersion=x.y.z (read from PS7ISE.csproj).

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif

#define AppName "PowerShell 7 ISE"
#define AppExe "PS7ISE.exe"

[Setup]
AppId={{5C8E2B9A-7F41-4D3E-9A6C-2E1B8D4F7A90}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=mcollins1290
AppPublisherURL=https://github.com/mcollins1290/PS7-ISE
AppSupportURL=https://github.com/mcollins1290/PS7-ISE/issues
AppUpdatesURL=https://github.com/mcollins1290/PS7-ISE/releases
; Per-user install: no admin prompt, and the app can update itself.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\PS7 ISE
DisableDirPage=yes
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
UninstallDisplayName={#AppName}
UninstallDisplayIcon={app}\{#AppExe}
SetupIconFile=..\src\PS7ISE\app.ico
OutputDir=..\dist
OutputBaseFilename=PS7ISE-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes
RestartApplications=no
ChangesAssociations=yes

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked
Name: "contextmenu"; Description: "Add ""Edit with PowerShell 7 ISE"" to the right-click menu of .ps1 files"; GroupDescription: "Explorer integration:"

[Files]
Source: "..\publish\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
; The Start Menu shortcut is what makes the app show up in Windows Search.
Name: "{userprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; Comment: "Script editor for PowerShell 7"
Name: "{userdesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.ps1\shell\EditWithPS7ISE"; ValueType: string; ValueName: ""; ValueData: "Edit with PowerShell 7 ISE"; Flags: uninsdeletekey; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.ps1\shell\EditWithPS7ISE"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\{#AppExe}"""; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.ps1\shell\EditWithPS7ISE\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""%1"""; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.psm1\shell\EditWithPS7ISE"; ValueType: string; ValueName: ""; ValueData: "Edit with PowerShell 7 ISE"; Flags: uninsdeletekey; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.psm1\shell\EditWithPS7ISE"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\{#AppExe}"""; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.psm1\shell\EditWithPS7ISE\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""%1"""; Tasks: contextmenu

[Run]
; Runs after both normal and silent (in-app update) installs, so the app reopens.
Filename: "{app}\{#AppExe}"; Description: "Launch {#AppName}"; Flags: nowait postinstall
