; Mastercraft Sync installer (Inno Setup 6.7.3, not version 7). Built by build.ps1 after the app.
; The app itself has no install or uninstall code: this installer copies it, adds the Start menu entry and,
; only if the player ticks it, the "Start with Windows" shortcut. Its own uninstaller removes everything again.
; Per user, no admin rights.

#ifndef AppVer
  #error Build the installer with build.ps1: it takes the version from src\Core.cs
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
AppContact=support@getmastercraft.com
AppComments=Sends your Mastercraft addon data to getmastercraft.com after you log out of WoW Forever. Free and open source.
AppCopyright=© 2026 Mastercraft Sync authors. GPL-3.0-or-later
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=
; Per user and without admin rights there is nothing higher to protect. Left on, the app started from the last page would
; inherit it, and it could not see a WoW folder that is reached through a junction (a game moved to another drive).
RedirectionGuard=no
DefaultDirName={userpf}\Mastercraft Sync
; The install folder is always shown and can be changed (an update suggests the folder it is in now).
DisableDirPage=no
; Asked in NextButtonClick instead: not for our own folder of 1.3.3 and older, which Inno does not know.
DirExistsWarning=no
DisableProgramGroupPage=yes
DisableReadyPage=no
UsePreviousAppDir=yes
UsePreviousTasks=no
LicenseFile=terms.txt
OutputDir=..\out
OutputBaseFilename=MastercraftSync-Setup
SetupIconFile=..\app.ico
UninstallDisplayIcon={app}\MastercraftSync.exe
UninstallDisplayName=Mastercraft Sync
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
; Two setups at the same time would get in each other's way: the second one says so and waits.
SetupMutex=Local\MastercraftSync.Setup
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
VersionInfoOriginalFileName=MastercraftSync-Setup.exe
VersionInfoCopyright=© 2026 Mastercraft Sync authors. GPL-3.0-or-later
#ifdef SIGN
; Only when build.ps1 is given a signing command (code-signing certificate or signing service).
SignTool=mcsign
SignedUninstaller=yes
#endif

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"

[Messages]
ConfirmUninstall=Remove Mastercraft Sync?%n%nThis closes the app, unlinks this PC from your getmastercraft.com account and deletes the app's settings and log (AppData\Roaming\Mastercraft Sync).%n%nYour WoW folder and your data on getmastercraft.com stay as they are.

[Tasks]
; Always shown. An update ticks it for players who already had it on, so they see it and can untick it.
Name: "startup"; Description: "Start with Windows, so your data is sent after every log out"; Flags: unchecked

; notimestamp: the dates of the source files do not go into the setup, so the same files always give the same setup.
[Files]
Source: "..\out\MastercraftSync.exe"; DestDir: "{app}"; Flags: ignoreversion notimestamp
Source: "..\fonts\*.ttf"; DestDir: "{app}\fonts"; Flags: ignoreversion notimestamp
Source: "..\fonts\OFL.txt"; DestDir: "{app}\fonts"; Flags: ignoreversion notimestamp
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion notimestamp

[Icons]
Name: "{userprograms}\Mastercraft Sync"; Filename: "{app}\MastercraftSync.exe"; WorkingDir: "{app}"; Comment: "Sends your Mastercraft data to getmastercraft.com"
Name: "{userstartup}\Mastercraft Sync"; Filename: "{app}\MastercraftSync.exe"; Parameters: "--tray"; WorkingDir: "{app}"; Comment: "Sends your Mastercraft data to getmastercraft.com"; Tasks: startup

[Registry]
; Leftovers of versions 1.3.3 and older, which installed themselves: their Apps entry, and the old registry
; autostart value of 1.3.1. Only deleted (and only when they exist), never written.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Uninstall\MastercraftSync"; ValueType: none; Flags: deletekey; Check: HasOldAppsEntry
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "Mastercraft Sync"; ValueType: none; Flags: deletevalue; Check: HasOldRunValue

[Run]
; Not after "Run as administrator": the app would get these rights too. The player starts it then.
Filename: "{app}\MastercraftSync.exe"; Description: "Open Mastercraft Sync now"; Flags: nowait postinstall skipifsilent; Check: not Elevated
; A silent update has no last page: the app is started again if it was running before.
Filename: "{app}\MastercraftSync.exe"; Parameters: "--tray"; Flags: nowait skipifnotsilent; Check: SyncWasRunning

[InstallDelete]
; Leftovers of uninstalls of versions 1.3.2 and 1.3.3 (a copy of their own exe in the temp folder).
Type: files; Name: "{localappdata}\Temp\MastercraftSync-removed-*.exe"
Type: files; Name: "{%TEMP|{localappdata}\Temp}\MastercraftSync-removed-*.exe"
; "Start with Windows" unticked: an existing shortcut goes.
Type: files; Name: "{userstartup}\Mastercraft Sync.lnk"; Check: not WizardIsTaskSelected('startup')

[UninstallRun]
; 1.3.4 wrote a hidden start of the app into its uninstall log, and an update keeps that log. Of all entries with the same
; RunOnceId only the newest counts: this one. It names no real file, so nothing is started here; the code below unlinks the PC.
; (To be kept in later versions: a player can skip versions.)
Filename: "{app}\replaces-an-entry-of-1.3.4"; Flags: skipifdoesntexist; RunOnceId: "McForget"

[UninstallDelete]
Type: files; Name: "{userstartup}\Mastercraft Sync.lnk"
; The settings go also when the app file is missing (deleted by hand, or by an antivirus) and could not do it itself.
Type: filesandordirs; Name: "{userappdata}\Mastercraft Sync"

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  OldUninstKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\MastercraftSync';
  AppsKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{7CC8FC7E-B8B6-4324-AFBE-213FFAD1AE77}_is1';
  EVENT_MODIFY_STATE = $0002;
  TOKEN_QUERY = $0008;
  TokenElevationType = 18;
  TokenElevationTypeFull = 2;

function OpenEvent(dwDesiredAccess: DWORD; bInheritHandle: BOOL; lpName: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(hEvent: THandle): BOOL;
  external 'SetEvent@kernel32.dll stdcall';

function CloseHandle(hObject: THandle): BOOL;
  external 'CloseHandle@kernel32.dll stdcall';
function GetCurrentProcess: THandle;
  external 'GetCurrentProcess@kernel32.dll stdcall setuponly';
function OpenProcessToken(ProcessHandle: THandle; DesiredAccess: DWORD; var TokenHandle: THandle): BOOL;
  external 'OpenProcessToken@advapi32.dll stdcall setuponly';
function GetTokenInformation(TokenHandle: THandle; InformationClass: Integer; var Information: DWORD; InformationLength: DWORD; var ReturnLength: DWORD): BOOL;
  external 'GetTokenInformation@advapi32.dll stdcall setuponly';

var
  HadStartup, StartupAsked, WasRunning, Installed, SiteNotTold: Boolean;
  OldDir, OldVer, OldUninst: String;

function HasOldRunValue: Boolean;
begin
  Result := RegValueExists(HKCU, RunKey, 'Mastercraft Sync');
end;

function HasOldAppsEntry: Boolean;
begin
  Result := RegKeyExists(HKCU, OldUninstKey);
end;

// Uninstalls of 1.3.2 and 1.3.3 left a copy of their own exe in the temp folder ([InstallDelete] removes it).
function HasOldTempCopies: Boolean;
var
  f: TFindRec;
begin
  Result := FindFirst(ExpandConstant('{localappdata}\Temp\MastercraftSync-removed-*.exe'), f)
    or FindFirst(ExpandConstant('{%TEMP|{localappdata}\Temp}\MastercraftSync-removed-*.exe'), f);
  if Result then FindClose(f);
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
  i := 0;
  while (i < 100) and CheckForMutexes('Local\MastercraftSync.Instance') do
  begin
    Sleep(100);
    i := i + 1;
  end;
  Sleep(300);
end;

// Was the setup started with "Run as administrator"? IsAdmin alone does not tell: on a PC with User Account Control switched off
// every program of an administrator has these rights, and a normal double click would change nothing.
function Elevated: Boolean;
var
  token: THandle;
  kind, len: DWORD;
begin
  Result := False;
  if not IsAdmin then exit;
  if not OpenProcessToken(GetCurrentProcess, TOKEN_QUERY, token) then exit;
  if GetTokenInformation(token, TokenElevationType, kind, 4, len) then Result := kind = TokenElevationTypeFull;
  CloseHandle(token);
end;

function InitializeSetup: Boolean;
begin
  if Elevated and not WizardSilent then
    if MsgBox('Mastercraft Sync installs for one Windows user and needs no administrator rights, but this setup was started as administrator.' + #13#10#13#10 +
      'Better press Cancel and start it again with a normal double click. OK continues anyway.', mbInformation, MB_OKCANCEL) <> IDOK then
    begin
      Result := False;
      exit;
    end;
  // An update keeps the player's "Start with Windows" choice from the older version.
  HadStartup := FileExists(ExpandConstant('{userstartup}\Mastercraft Sync.lnk')) or HasOldRunValue;
  // Where it is installed now (this installer's earlier run, or the fixed folder of 1.3.3 and older)
  if not RegQueryStringValue(HKCU, AppsKey, 'DisplayVersion', OldVer) then OldVer := '';
  if not RegQueryStringValue(HKCU, AppsKey, 'Inno Setup: App Path', OldDir) then
    OldDir := ExpandConstant('{userpf}\Mastercraft Sync');
  // Its uninstaller. Not always unins000.exe: in a folder that another Inno program uses too, that name can be the other one's.
  if not RegQueryStringValue(HKCU, AppsKey, 'UninstallString', OldUninst) then OldUninst := '';
  OldUninst := RemoveQuotes(OldUninst);
  if CompareText(ExtractFileDir(OldUninst), RemoveBackslashUnlessRoot(OldDir)) <> 0 then OldUninst := '';
  if not FileExists(AddBackslash(OldDir) + 'MastercraftSync.exe') and not FileExists(OldUninst) then OldDir := '';
  Result := True;
end;

// Is this an update of 1.3.4?
function WasVersion134: Boolean;
begin
  Result := OldVer = '1.3.4';
end;

// Do the two names mean the same folder? Asked with a file, not by comparing the texts: a short name (PROGRA~1), a mapped
// drive or another letter case (also Greek, Russian...) can write the same folder in another way.
function SameFolder(const A, B: String): Boolean;
var
  mark: String;
begin
  Result := True; // in doubt the same: then nothing is removed
  mark := 'mcsync-' + GetDateTimeString('yyyymmddhhnnss', #0, #0) + '.tmp';
  if SaveStringToFile(AddBackslash(A) + mark, '', False) then
  begin
    Result := FileExists(AddBackslash(B) + mark);
    DeleteFile(AddBackslash(A) + mark);
  end;
end;

// The player moved the app to another folder: the copy in the old folder goes, so there are never two.
// Only our own files by name; the folder itself only if it is then empty.
procedure RemoveOldCopy;
var
  d: String;
begin
  if OldDir = '' then exit;
  if SameFolder(ExpandConstant('{app}'), OldDir) then exit;
  d := AddBackslash(OldDir);
  DeleteFile(d + 'MastercraftSync.exe');
  DeleteFile(d + 'LICENSE.txt');
  if OldUninst <> '' then
  begin
    DeleteFile(OldUninst);
    DeleteFile(ChangeFileExt(OldUninst, '.dat'));
    DeleteFile(ChangeFileExt(OldUninst, '.msg'));
  end;
  DeleteFile(d + 'fonts\Cinzel-Bold.ttf');
  DeleteFile(d + 'fonts\AlegreyaSans-Regular.ttf');
  DeleteFile(d + 'fonts\AlegreyaSans-Bold.ttf');
  DeleteFile(d + 'fonts\OFL.txt');
  RemoveDir(d + 'fonts');
  RemoveDir(OldDir);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    Installed := True;
    RemoveOldCopy;
  end;
end;

function SyncWasRunning: Boolean;
begin
  Result := WasRunning and not Elevated;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  WasRunning := WasRunning or CheckForMutexes('Local\MastercraftSync.Instance');
  CloseRunningSync;
  Result := '';
end;

// Windows' own way to close programs that are in use, for the case that the quit signal did not work: it has to know the
// old folder too.
procedure RegisterExtraCloseApplicationsResources;
begin
  if OldDir <> '' then RegisterExtraCloseApplicationsResource(False, AddBackslash(OldDir) + 'MastercraftSync.exe');
end;

// The setup closed the app and was then cancelled or failed: the app that is still there is started again.
procedure DeinitializeSetup;
var
  rc: Integer;
begin
  if SyncWasRunning and not Installed and (OldDir <> '') then
    Exec(AddBackslash(OldDir) + 'MastercraftSync.exe', '--tray', OldDir, SW_SHOWNORMAL, ewNoWait, rc);
end;

// Is this PC linked? (The settings hold a link key; it is sealed, only that there is one can be seen. When they are damaged the app
// takes the copy from before the last save.)
function HasLink: Boolean;
var
  d: String;
  s, b: AnsiString;
begin
  d := ExpandConstant('{userappdata}\Mastercraft Sync\');
  Result := (LoadStringFromFile(d + 'settings.json', s) and (Pos('"Token":"', String(s)) > 0))
    or (LoadStringFromFile(d + 'settings.backup.json', b) and (Pos('"Token":"', String(b)) > 0));
end;

// Uninstall: the app is closed after the player has said yes, not while the question is still open. A linked PC is then
// unlinked on the site by the app itself (it shows no window for that), and when that did not work the player is told.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  rc: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    CloseRunningSync;
    if HasLink then
    begin
      SiteNotTold := True;
      if Exec(ExpandConstant('{app}\MastercraftSync.exe'), '--forget', ExpandConstant('{app}'), SW_SHOWNORMAL, ewWaitUntilTerminated, rc) then SiteNotTold := rc <> 0;
    end;
  end;
  if (CurUninstallStep = usPostUninstall) and SiteNotTold and not UninstallSilent then
    MsgBox('Mastercraft Sync is removed and sends nothing any more.' + #13#10#13#10 +
      'getmastercraft.com could not be told, so this PC may still be in your list of linked PCs. You can remove it there: getmastercraft.com/ledger/', mbInformation, MB_OK);
end;

// "The folder exists already. Install there anyway?" - but not for the folder the app is in now.
function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = wpSelectDir) and not WizardSilent and DirExists(WizardDirValue) and (CompareText(RemoveBackslashUnlessRoot(OldDir), WizardDirValue) <> 0) then
    Result := MsgBox(FmtMessage(SetupMessage(msgDirExists), [WizardDirValue]), mbConfirmation, MB_YESNO) = IDYES;
end;

// An update ticks "Start with Windows" for players who have it on (visible on the page, they can untick it).
// Inno fills the task list just before it shows the page; in InitializeWizard it is still empty (1.3.4 did it there,
// so its updates turned "Start with Windows" off). Only once: an untick stays when the player goes back and forward.
// A /TASKS or /MERGETASKS on the command line decides instead.
procedure TickStartup;
begin
  if StartupAsked then exit;
  StartupAsked := True;
  if HadStartup and (ExpandConstant('{param:TASKS|-}') = '-') and (ExpandConstant('{param:MERGETASKS|-}') = '-') then
    WizardSelectTasks('startup');
  if WasVersion134 and not HadStartup then
  begin
    WizardForm.SelectTasksLabel.Caption := WizardForm.SelectTasksLabel.Caption + #13#10#13#10 +
      'The update to 1.3.4 could switch "Start with Windows" off. If you had it on, please tick it again here.';
    WizardForm.IncTopDecHeight(WizardForm.TasksList, WizardForm.AdjustLabelHeight(WizardForm.SelectTasksLabel));
  end;
end;

// The last page also says where the app is, so nothing is installed without the player seeing where. (A path that is wider
// than the page gets "..." in the middle; the page before shows it in full.)
procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpSelectTasks then TickStartup;
  if CurPageID = wpFinished then
  begin
    WizardForm.FinishedLabel.Caption := WizardForm.FinishedLabel.Caption + #13#10#13#10 +
      'Installed in:' + #13#10 + MinimizePathName(ExpandConstant('{app}'), WizardForm.FinishedLabel.Font, WizardForm.FinishedLabel.Width) + #13#10 +
      'Remove it any time in Settings > Apps > Mastercraft Sync.';
    // make room for the added lines, or they are cut off (1.3.4)
    WizardForm.IncTopDecHeight(WizardForm.RunList, WizardForm.AdjustLabelHeight(WizardForm.FinishedLabel) + ScaleY(8));
  end;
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
  s := s + Space + 'adds an entry in Settings > Apps, so you can remove the app there' + NewLine;
  s := s + Space + 'closes Mastercraft Sync first if it is running' + NewLine;
  if (OldDir <> '') and (CompareText(AddBackslash(OldDir), AddBackslash(WizardDirValue)) <> 0) then
    s := s + Space + 'moves the app: removes its copy in ' + OldDir + NewLine;
  if HasOldAppsEntry or HasOldRunValue or HasOldTempCopies then
    s := s + Space + 'removes what version 1.3.3 or older left: its old entries in the registry' + NewLine +
      Space + 'and old copies of the app in your temp folder' + NewLine;
  s := s + NewLine + 'The app keeps its settings and a small log in AppData\Roaming\Mastercraft Sync.';
  if HasLink then
    s := s + NewLine + 'Your link to getmastercraft.com and your settings are kept.';
  Result := s;
end;
