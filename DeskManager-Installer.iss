[Setup]
AppName=DeskManager
AppVersion={#Version}
AppPublisher=SimpliAj
AppPublisherURL=https://github.com/SimpliAj/DeskManager
DefaultDirName={autopf}\DeskManager
DefaultGroupName=DeskManager
DisableProgramGroupPage=yes
OutputDir=.
OutputBaseFilename=DeskManager-Setup
SetupIconFile=DeskManager\app.ico
UninstallDisplayIcon={app}\DeskManager.exe
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
WizardStyle=modern
CloseApplications=force
RestartApplications=no

[Tasks]
; Only the first time. After that the switch in the settings decides, and an update must not change it.
Name: "autostart"; Description: "Start DeskManager with Windows"; Check: FirstInstall

[InstallDelete]
Type: files; Name: "{group}\Einstellungen.lnk"
Type: files; Name: "{app}\*.pdb"

[Files]
Source: "publish\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{group}\DeskManager"; Filename: "{app}\DeskManager.exe"
Name: "{group}\DeskManager settings"; Filename: "{app}\DeskManager.exe"; Parameters: "--settings"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "DeskManager"; ValueType: string; ValueData: """{app}\DeskManager.exe"""; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\DeskManager.exe"; Parameters: "--settings"; Description: "Open DeskManager"; Flags: nowait postinstall skipifsilent runasoriginaluser

Filename: "{app}\DeskManager.exe"; Flags: nowait runasoriginaluser; Check: WizardSilent

[UninstallRun]
; Returns all files to the desktop before the program is removed
Filename: "{app}\DeskManager.exe"; Parameters: "--quit"; Flags: waituntilterminated; RunOnceId: "ReturnFiles"

[Code]
function FirstInstall: Boolean;
begin
  Result := not FileExists(ExpandConstant('{app}\DeskManager.exe'));
end;

// The running app puts all files back on the desktop before it is replaced. Versions before 1.1 don't know --quit.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  App: String;
  Major, Minor, Build, Revision: Word;
  Code: Integer;
begin
  App := ExpandConstant('{app}\DeskManager.exe');
  if GetVersionComponents(App, Major, Minor, Build, Revision) and ((Major > 1) or (Minor >= 1)) then
    Exec(App, '--quit', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Result := '';
end;
