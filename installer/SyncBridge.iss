#define MyAppName "SyncBridge"
#ifndef MyAppVersion
  #define MyAppVersion "1.0.1"
#endif
#define MyAppExeName "SyncBridge.exe"
; Version is passed in by build-installer.ps1 (read from src\SyncBridge\SyncBridge.csproj).
; Requires Inno Setup 6.3+ for PNG wizard images.

[Setup]
AppId={{9B3E6F2A-4C71-4D0B-8E5A-2F6C1D7A9B40}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher=SyncBridge
VersionInfoVersion={#MyAppVersion}
DefaultDirName={autopf}\SyncBridge
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=output
OutputBaseFilename=SyncBridge-Setup-{#MyAppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\src\SyncBridge\assets\AppIcon.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
WizardSmallImageFile=..\src\SyncBridge\assets\WizardSmall.png
WizardImageFile=..\src\SyncBridge\assets\WizardImage.png
; Installs for the current user without an administrator prompt; the user can still choose "all users".
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog commandline
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
CloseApplications=yes
RestartApplications=no

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
; The app adds this itself when "Start with Windows" is on; remove it on uninstall.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "SyncBridge"; Flags: uninsdeletevalue dontcreatekey

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Stop the tray app so its files can be removed.
Filename: "{sys}\taskkill.exe"; Parameters: "/IM {#MyAppExeName} /F"; Flags: runhidden; RunOnceId: "StopSyncBridge"

[UninstallDelete]
Type: filesandordirs; Name: "{localappdata}\SyncBridge\WebView2"

[Code]
// The WebView2 runtime ships with Windows 10 (current updates) and Windows 11. Warn if it's missing.
function WebView2Installed(): Boolean;
var
  V: String;
begin
  Result :=
    RegQueryStringValue(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', V) or
    RegQueryStringValue(HKLM, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', V) or
    RegQueryStringValue(HKCU, 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', V);
  if Result then Result := (V <> '') and (V <> '0.0.0.0');
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
begin
  if (CurStep = ssPostInstall) and not WebView2Installed() then
  begin
    if SuppressibleMsgBox('SyncBridge needs the Microsoft Edge WebView2 Runtime, which isn''t installed on this PC.' + #13#10 + #13#10 +
         'Open the download page now?', mbConfirmation, MB_YESNO, IDYES) = IDYES then
      ShellExec('open', 'https://go.microsoft.com/fwlink/p/?LinkId=2124703', '', '', SW_SHOWNORMAL, ewNoWait, Code);
  end;
end;
