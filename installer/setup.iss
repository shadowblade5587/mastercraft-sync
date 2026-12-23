; Mastercraft Sync installer (Inno Setup 6.3 or newer). Built by build.ps1 after the app.
; The app itself has no install or uninstall code: this installer copies it, adds the Start menu entry and,
; only if the player ticks it, the "Start with Windows" shortcut. Its own uninstaller removes everything again.
; Per user, no admin rights.

#ifndef AppVer
  #define AppVer "1.3.4"
#endif
#define AppVerFull AppVer + ".0"

[Setup]
AppId={{7CC8FC7E-B8B6-4324-AFBE-213FFAD1AE77}
AppName=Mastercraft Sync
AppVersion={#AppVer}
AppVerName=Mastercraft Sync {#AppVer}
AppPublisher=Mastercraft Sync authors
AppPublisherURL=https://getmastercraft.com/sync/
AppSupportURL=https://getmastercraft.com/sync/
AppUpdatesURL=https://getmastercraft.com/sync/
AppCopyright=© 2026 Mastercraft Sync authors. GPL-3.0-or-later
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=
DefaultDirName={userpf}\Mastercraft Sync
; The install folder is always shown and can be changed (an update suggests the folder it is in now).
DisableDirPage=no
DisableProgramGroupPage=yes
DisableReadyPage=no
UsePreviousAppDir=yes
UsePreviousTasks=no
LicenseFile=terms.txt
OutputDir=..\out
OutputBaseFilename=MastercraftSync-Setup
SetupIconFile=..\out\app.ico
UninstallDisplayIcon={app}\MastercraftSync.exe
UninstallDisplayName=Mastercraft Sync
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
; A running Sync is asked to close by the code below (its own quit signal). This is only the fallback.
CloseApplications=yes
RestartApplications=no
MinVersion=10.0
VersionInfoVersion={#AppVerFull}
VersionInfoProductVersion={#AppVerFull}
VersionInfoTextVersion={#AppVer}
VersionInfoProductTextVersion={#AppVer}
VersionInfoCompany=Mastercraft Sync authors
VersionInfoDescription=Mastercraft Sync Setup
VersionInfoProductName=Mastercraft Sync
VersionInfoCopyright=© 2026 Mastercraft Sync authors. GPL-3.0-or-later
#ifdef SIGN
; Only when build.ps1 is given a signing command (code-signing certificate or signing service).
SignTool=mcsign
SignedUninstaller=yes
#endif

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"

[Messages]
ConfirmUninstall=Remove Mastercraft Sync?%n%nThis also unlinks this PC from your getmastercraft.com account (when the PC is online) and deletes the app's settings in %APPDATA%\Mastercraft Sync. Your addon files in the WoW folder are not touched.

[Tasks]
; Always shown. An update ticks it for players who already had it on, so they see it and can untick it.
Name: "startup"; Description: "Start with Windows (you can change this later in the app's settings)"; Flags: unchecked

[Files]
Source: "..\out\MastercraftSync.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\fonts\*.ttf"; DestDir: "{app}\fonts"; Flags: ignoreversion
Source: "..\fonts\OFL.txt"; DestDir: "{app}\fonts"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\Mastercraft Sync"; Filename: "{app}\MastercraftSync.exe"; WorkingDir: "{app}"; Comment: "Sends your Mastercraft data to getmastercraft.com"
Name: "{userstartup}\Mastercraft Sync"; Filename: "{app}\MastercraftSync.exe"; Parameters: "--tray"; WorkingDir: "{app}"; Comment: "Sends your Mastercraft data to getmastercraft.com"; Tasks: startup

[Registry]
; Leftovers of versions 1.3.3 and older, which installed themselves: their Apps entry, and the old registry
; autostart value of 1.3.1. Only deleted (and only when they exist), never written.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Uninstall\MastercraftSync"; ValueType: none; Flags: deletekey; Check: HasOldAppsEntry
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "Mastercraft Sync"; ValueType: none; Flags: deletevalue; Check: HasOldRunValue

[Run]
Filename: "{app}\MastercraftSync.exe"; Description: "Open Mastercraft Sync now"; Flags: nowait postinstall skipifsilent

[InstallDelete]
; Leftovers of uninstalls of versions 1.3.2 and 1.3.3 (a copy of their own exe in the temp folder).
Type: files; Name: "{localappdata}\Temp\MastercraftSync-removed-*.exe"
; "Start with Windows" unticked: an existing shortcut goes.
Type: files; Name: "{userstartup}\Mastercraft Sync.lnk"; Check: not WizardIsTaskSelected('startup')

[UninstallRun]
; Unlinks this PC on getmastercraft.com and deletes the app's own settings (%APPDATA%\Mastercraft Sync).
Filename: "{app}\MastercraftSync.exe"; Parameters: "--forget"; Flags: runhidden waituntilterminated; RunOnceId: "McForget"

[UninstallDelete]
Type: files; Name: "{userstartup}\Mastercraft Sync.lnk"

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  OldUninstKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\MastercraftSync';
  EVENT_MODIFY_STATE = $0002;
  SYNCHRONIZE = $00100000;

function OpenEvent(dwDesiredAccess: DWORD; bInheritHandle: BOOL; lpName: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(hEvent: THandle): BOOL;
  external 'SetEvent@kernel32.dll stdcall';
function OpenMutex(dwDesiredAccess: DWORD; bInheritHandle: BOOL; lpName: String): THandle;
  external 'OpenMutexW@kernel32.dll stdcall';
function CloseHandle(hObject: THandle): BOOL;
  external 'CloseHandle@kernel32.dll stdcall';

var
  HadStartup: Boolean;
  OldDir: String;

function HasOldRunValue: Boolean;
begin
  Result := RegValueExists(HKCU, RunKey, 'Mastercraft Sync');
end;

function HasOldAppsEntry: Boolean;
begin
  Result := RegKeyExists(HKCU, OldUninstKey);
end;

// Asks a running Mastercraft Sync (any version since 1.3.0) to close through its own quit signal, and waits
// up to 10 seconds until it has closed.
procedure CloseRunningSync;
var
  h: THandle;
  i: Integer;
begin
  h := OpenEvent(EVENT_MODIFY_STATE, False, 'Local\MastercraftSync.Quit');
  if h = 0 then exit;
  SetEvent(h);
  CloseHandle(h);
  for i := 1 to 100 do
  begin
    h := OpenMutex(SYNCHRONIZE, False, 'Local\MastercraftSync.Instance');
    if h = 0 then break;
    CloseHandle(h);
    Sleep(100);
  end;
  Sleep(300);
end;

function InitializeSetup: Boolean;
begin
  // An update keeps the player's "Start with Windows" choice from the older version.
  HadStartup := FileExists(ExpandConstant('{userstartup}\Mastercraft Sync.lnk')) or HasOldRunValue;
  // Where it is installed now (this installer's earlier run, or the fixed folder of 1.3.3 and older)
  if not RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{7CC8FC7E-B8B6-4324-AFBE-213FFAD1AE77}_is1', 'Inno Setup: App Path', OldDir) then
    OldDir := ExpandConstant('{userpf}\Mastercraft Sync');
  if not FileExists(AddBackslash(OldDir) + 'MastercraftSync.exe') then OldDir := '';
  Result := True;
end;

// The player moved the app to another folder: the copy in the old folder goes, so there are never two.
// Only our own files by name; the folder itself only if it is then empty.
procedure RemoveOldCopy;
var
  d: String;
begin
  if OldDir = '' then exit;
  d := AddBackslash(OldDir);
  if CompareText(d, AddBackslash(ExpandConstant('{app}'))) = 0 then exit;
  DeleteFile(d + 'MastercraftSync.exe');
  DeleteFile(d + 'LICENSE.txt');
  DeleteFile(d + 'unins000.exe');
  DeleteFile(d + 'unins000.dat');
  DeleteFile(d + 'fonts\Cinzel-Bold.ttf');
  DeleteFile(d + 'fonts\AlegreyaSans-Regular.ttf');
  DeleteFile(d + 'fonts\AlegreyaSans-Bold.ttf');
  DeleteFile(d + 'fonts\OFL.txt');
  RemoveDir(d + 'fonts');
  RemoveDir(OldDir);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then RemoveOldCopy;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  CloseRunningSync;
  Result := '';
end;

function InitializeUninstall: Boolean;
begin
  CloseRunningSync;
  Result := True;
end;

// The last page also says where the app is, so nothing is installed without the player seeing where.
procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpFinished then
    WizardForm.FinishedLabel.Caption := WizardForm.FinishedLabel.Caption + #13#10#13#10 +
      'Installed in: ' + ExpandConstant('{app}') + #13#10 +
      'Remove it any time in Settings > Apps > Mastercraft Sync.';
end;

// An update ticks "Start with Windows" for players who had it on (visible on the page, they can untick it).
procedure InitializeWizard;
begin
  if HadStartup then WizardSelectTasks('startup');
end;

// The "Ready to install" page lists everything the setup will do, the small clean-ups too.
function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo, MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
var
  s: String;
begin
  s := MemoDirInfo + NewLine + NewLine;
  s := s + 'Start menu entry:' + NewLine + Space + 'Mastercraft Sync' + NewLine + NewLine;
  s := s + 'Start with Windows:' + NewLine + Space;
  if WizardIsTaskSelected('startup') then s := s + 'yes (a shortcut in your Startup folder)' else s := s + 'no';
  s := s + NewLine + NewLine + 'The setup also:' + NewLine;
  s := s + Space + 'closes Mastercraft Sync first if it is running' + NewLine;
  if (OldDir <> '') and (CompareText(AddBackslash(OldDir), AddBackslash(WizardDirValue)) <> 0) then
    s := s + Space + 'moves the app: removes its copy in ' + OldDir + NewLine;
  s := s + Space + 'removes what versions 1.3.3 and older left, if anything: their old Apps entry,' + NewLine;
  s := s + Space + 'their old autostart entry and old copies of the app in your temp folder' + NewLine + NewLine;
  s := s + 'Your link to getmastercraft.com and your settings are kept.';
  Result := s;
end;
