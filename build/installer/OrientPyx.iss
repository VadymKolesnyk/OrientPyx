; OrientPyx-win-Installer.exe: asks for the folder, then lets Velopack's own Setup.exe (embedded) install into it.
; Velopack's Setup.exe has no folder page. Shortcuts, the «Apps» entry, updates and the uninstall stay Velopack's; this
; wizard registers nothing of its own. Built by build/installer.ps1:
;   ISCC /DAppVersion=1.2.3 /DSetupExe=<...\OrientPyx-win-Setup.exe> /DOutDir=<dir> OrientPyx.iss
; Keep this file UTF-8 with BOM (Inno Setup reads a file without one as ANSI).

#ifndef AppVersion
  #error Pass /DAppVersion=<version>
#endif
#ifndef SetupExe
  #error Pass /DSetupExe=<path to OrientPyx-win-Setup.exe>
#endif
#ifndef OutDir
  #error Pass /DOutDir=<output folder>
#endif

[Setup]
AppId=OrientPyxInstaller
AppName=OrientPyx
AppVersion={#AppVersion}
AppVerName=OrientPyx {#AppVersion}
AppPublisher=OrientPyx
VersionInfoVersion={#AppVersion}
VersionInfoProductName=OrientPyx
VersionInfoProductVersion={#AppVersion}
VersionInfoProductTextVersion={#AppVersion}
VersionInfoDescription=OrientPyx Installer
OutputDir={#OutDir}
OutputBaseFilename=OrientPyx-win-Installer
SetupIconFile=..\..\src\OrientPyx.Presentation\Assets\orientpyx.ico
WizardStyle=modern
; Per user, like Velopack's Setup.exe: updates write into the same folder without administrator rights.
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
MinVersion=10.0
DefaultDirName={code:DefaultDir}
AppendDefaultDirName=yes
DisableDirPage=no
DirExistsWarning=no
UsePreviousAppDir=no
DisableProgramGroupPage=yes
DisableWelcomePage=yes
Uninstallable=no
CreateUninstallRegKey=no
; The payload is a compressed package already.
Compression=none
SolidCompression=no
ShowLanguageDialog=auto

[Languages]
Name: "uk"; MessagesFile: "compiler:Languages\Ukrainian.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
uk.BadRoot=Оберіть папку, а не корінь диска.
en.BadRoot=Choose a folder, not the root of a drive.
uk.NotEmpty=Ця папка не порожня. Оберіть порожню або нову папку: видалення програми стирає її повністю.
en.NotEmpty=This folder is not empty. Choose an empty or a new folder: uninstalling the program deletes it completely.
uk.NotWritable=У цю папку не можна записувати без прав адміністратора, тож оновлення не працюватимуть. Оберіть іншу папку.
en.NotWritable=This folder cannot be written to without administrator rights, so updates would not work. Choose another folder.
uk.OldData=У цій папці є дані змагань від старої версії OrientPyx (data-root). Запустіть встановлену програму й оновіть її з налаштувань, щоб не втратити змагання.
en.OldData=This folder holds competition data of an old OrientPyx version (data-root). Start the installed program and update it from its settings, so that no competitions are lost.
uk.InstalledElsewhere=OrientPyx уже встановлено в папці:%n%1%n%nЩоб змінити папку, спершу видаліть програму у «Параметри → Програми». Змагання в папці даних при цьому залишаться.
en.InstalledElsewhere=OrientPyx is already installed in:%n%1%n%nTo change the folder, first uninstall the program in «Settings → Apps». The competitions in the data folder are kept.
uk.Installing=Встановлення OrientPyx…
en.Installing=Installing OrientPyx…
uk.Failed=Не вдалося встановити OrientPyx (код %1).
en.Failed=OrientPyx could not be installed (code %1).

[Files]
Source: "{#SetupExe}"; DestName: "OrientPyx-Setup.exe"; Flags: dontcopy

[Run]
Filename: "{app}\OrientPyx.exe"; Description: "{cm:LaunchProgram,OrientPyx}"; Flags: nowait postinstall skipifsilent

[Code]
{ The folder of an existing installation (Velopack's uninstall entry), or blank. }
function InstalledDir: String;
begin
  Result := '';
  if RegQueryStringValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\OrientPyx',
       'InstallLocation', Result) then
  begin
    Result := RemoveBackslashUnlessRoot(RemoveQuotes(Result));
    if (Result <> '') and not FileExists(AddBackslash(Result) + 'Update.exe') then
      Result := '';
  end;
end;

function DefaultDir(Param: String): String;
begin
  Result := InstalledDir;
  if Result = '' then
    Result := ExpandConstant('{localappdata}\OrientPyx');
end;

function IsEmptyDir(const Dir: String): Boolean;
var
  Found: TFindRec;
begin
  Result := True;
  if FindFirst(AddBackslash(Dir) + '*', Found) then
  try
    repeat
      if (Found.Name <> '.') and (Found.Name <> '..') then
        Result := False;
    until (not Result) or (not FindNext(Found));
  finally
    FindClose(Found);
  end;
end;

{ Creates and removes a throwaway folder in the nearest existing parent. }
function CanWrite(const Dir: String): Boolean;
var
  Existing, Parent, Probe: String;
begin
  Result := False;
  Existing := Dir;
  while not DirExists(Existing) do
  begin
    Parent := ExtractFileDir(Existing);
    if (Parent = '') or (Parent = Existing) then
      Exit;
    Existing := Parent;
  end;
  Probe := AddBackslash(Existing) + '.orientpyx-probe';
  Result := CreateDir(Probe);
  if Result then
    RemoveDir(Probe);
end;

{ Blank = the folder can be used. }
function DirProblem(const Dir: String): String;
var
  Installed: String;
begin
  Result := '';
  Installed := InstalledDir;
  if Length(RemoveBackslash(ExtractFileDrive(Dir))) >= Length(RemoveBackslash(Dir)) then
    Result := CustomMessage('BadRoot')
  else if (Installed <> '') and (CompareText(Installed, Dir) <> 0) then
    Result := FmtMessage(CustomMessage('InstalledElsewhere'), [Installed])
  else if DirExists(AddBackslash(Dir) + 'data-root') then
    Result := CustomMessage('OldData')
  else if DirExists(Dir) and not FileExists(AddBackslash(Dir) + 'Update.exe') and not IsEmptyDir(Dir) then
    Result := CustomMessage('NotEmpty')
  else if not CanWrite(Dir) then
    Result := CustomMessage('NotWritable');
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Problem: String;
begin
  Result := True;
  if CurPageID = wpSelectDir then
  begin
    Problem := DirProblem(RemoveBackslashUnlessRoot(WizardDirValue));
    if Problem <> '' then
    begin
      SuppressibleMsgBox(Problem, mbError, MB_OK, IDOK);
      Result := False;
    end;
  end;
end;

{ Installs here, before the wizard's own (empty) installation step: a failure stops with its message. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
  Dir: String;
begin
  Dir := RemoveBackslashUnlessRoot(WizardDirValue);
  Result := DirProblem(Dir);
  if Result <> '' then
    Exit;
  WizardForm.PreparingLabel.Visible := True;
  WizardForm.PreparingLabel.Caption := CustomMessage('Installing');
  WizardForm.Refresh;
  ExtractTemporaryFile('OrientPyx-Setup.exe');
  { --silent: no splash and no start of the program; the last page offers it. }
  if not Exec(ExpandConstant('{tmp}\OrientPyx-Setup.exe'), '--silent --installto "' + Dir + '"', '',
       SW_SHOWNORMAL, ewWaitUntilTerminated, Code) then
    Result := FmtMessage(CustomMessage('Failed'), [SysErrorMessage(Code)])
  else if (Code <> 0) or not FileExists(AddBackslash(Dir) + 'Update.exe') then
    Result := FmtMessage(CustomMessage('Failed'), [IntToStr(Code)]);
end;
