; Build with scripts/build-installer.ps1. The source directory is a clean win-x64 publish.
#ifndef Stage
  #error Stage is required
#endif
#ifndef AppVersion
  #error AppVersion is required
#endif
#ifndef FileList
  #error FileList is required
#endif

[Setup]
AppId=coven31.CovenPad
AppName=CovenPad
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}.0
VersionInfoProductName=CovenPad
VersionInfoProductVersion={#AppVersion}.0
VersionInfoCompany=coven31
VersionInfoDescription=CovenPad Setup
AppPublisher=coven31
AppPublisherURL=https://github.com/coven31/CovenPad
AppSupportURL=https://github.com/coven31/CovenPad/issues
AppUpdatesURL=https://github.com/coven31/CovenPad/releases
DefaultDirName={localappdata}\Programs\CovenPad
DefaultGroupName=CovenPad
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
SetupIconFile=..\src\CovenPad.Desktop\Resources\CovenPad.ico
UninstallDisplayIcon={app}\CovenPad.exe
OutputBaseFilename=CovenPad-{#AppVersion}-Setup
WizardStyle=modern
Compression=lzma2/fast
SolidCompression=yes
SetupMutex=coven31.CovenPad.Setup
CloseApplications=no
RestartApplications=no
AllowNoIcons=yes
CreateUninstallRegKey=WithShell

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[CustomMessages]
english.ExitBeforeUpdate=Exit CovenPad from the system tray before updating.
russian.ExitBeforeUpdate=Перед обновлением закройте CovenPad через пункт «Выход» в трее.
english.ExitBeforeRemoval=Exit CovenPad from the system tray before uninstalling.
russian.ExitBeforeRemoval=Перед удалением закройте CovenPad через пункт «Выход» в трее.
english.ManifestError=Cannot read the CovenPad package manifest.
russian.ManifestError=Не удалось прочитать список файлов CovenPad.
english.OtherSoftware=This directory contains other software. Choose a separate folder for CovenPad.
russian.OtherSoftware=В этой папке есть файлы другой программы. Выберите отдельную папку для CovenPad.
english.BackupError=Could not back up the existing installation. Check disk space and close CovenPad.
russian.BackupError=Не удалось сохранить копию установленной версии. Проверьте свободное место на диске и закройте CovenPad.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Check: WithShell

[Files]
Source: "{#FileList}"; DestName: "payload.lst"; Flags: dontcopy
Source: "{#Stage}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs
#ifdef TestRollback
; The fixture supplies a regular file called 'blocked', so creating this directory
; must fail after the previous payload has already been replaced.
Source: "{#FileList}"; DestDir: "{app}\blocked"; BeforeInstall: MarkFailurePoint
#endif

[Icons]
Name: "{userprograms}\CovenPad"; Filename: "{app}\CovenPad.exe"; WorkingDir: "{app}"; Check: WithShell
Name: "{userdesktop}\CovenPad"; Filename: "{app}\CovenPad.exe"; WorkingDir: "{app}"; Tasks: desktopicon; Check: WithShell

[Code]
const
  StartupKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  InstanceMutex = 'Local\coven31.CovenPad';
var
  Names: TArrayOfString;
  Original, Backup: String;
  Started, Committed: Boolean;

#ifdef TestRollback
procedure MarkFailurePoint;
begin
  Log('Simulated update failure');
end;
#endif

function WithShell: Boolean;
var
  I: Integer;
begin
  Result := True;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/NO_SHORTCUTS') = 0 then Result := False;
end;

function InitializeSetup: Boolean;
begin
  Result := not WithShell or not CheckForMutexes(InstanceMutex);
  if not Result then
    SuppressibleMsgBox(CustomMessage('ExitBeforeUpdate'), mbError, MB_OK, IDOK);
end;

{ A first install requires its own empty directory. Recognize an existing
  app by the complete set of project assemblies, even in a custom path. }
function HasEntries(const Directory: String): Boolean;
var
  Entry: TFindRec;
begin
  Result := False;
  if FindFirst(Directory + '*', Entry) then
  try
    repeat
      if (Entry.Name <> '.') and (Entry.Name <> '..') then
      begin
        Result := True;
        Exit;
      end;
    until not FindNext(Entry);
  finally
    FindClose(Entry);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  I: Integer;
  Source, Saved: String;
  Updating: Boolean;
begin
  Result := '';
  Original := AddBackslash(ExpandConstant('{app}'));
  Updating := FileExists(Original + 'CovenPad.exe') and FileExists(Original + 'CovenPad.dll')
    and FileExists(Original + 'CovenPad.Server.dll') and FileExists(Original + 'CovenPad.Core.dll')
    and FileExists(Original + 'CovenPad.Infrastructure.dll');
  if not Updating and HasEntries(Original) then
  begin
    Result := CustomMessage('OtherSoftware');
    Exit;
  end;
  Backup := ExpandConstant('{tmp}\previous\');
  ExtractTemporaryFile('payload.lst');
  if not LoadStringsFromFile(ExpandConstant('{tmp}\payload.lst'), Names) then
  begin
    Result := CustomMessage('ManifestError');
    Exit;
  end;
  for I := 0 to GetArrayLength(Names) - 1 do
  begin
    Source := Original + Names[I];
    if FileExists(Source) then
    begin
      if not Updating then
      begin
        Result := CustomMessage('OtherSoftware');
        Exit;
      end;
      Saved := Backup + Names[I];
      if not ForceDirectories(ExtractFileDir(Saved)) or not FileCopy(Source, Saved, False) then
      begin
        Result := CustomMessage('BackupError');
        Exit;
      end;
    end;
  end;
end;

{ Vite changes the bundle name on upgrade. Remove only an exact, unmodified
  file from a published package, and only after the new install succeeded. }
procedure RetireWebAsset(const Name, Digest: String);
var
  I: Integer;
  Relative, Path: String;
begin
  Relative := 'wwwroot\assets\' + Name;
  Path := Original + Relative;
  if not FileExists(Path) then Exit;
  for I := 0 to GetArrayLength(Names) - 1 do
    if CompareText(Names[I], Relative) = 0 then Exit;
  try
    if CompareText(GetSHA256OfFile(Path), Digest) = 0 then
      if not DeleteFile(Path) then Log('Could not remove previous web asset: ' + Name);
  except
    Log('Could not check previous web asset: ' + Name);
  end;
end;

procedure CurStepChanged(Step: TSetupStep);
begin
  if Step = ssInstall then Started := True;
  if Step = ssPostInstall then
  begin
    Committed := True;
    { CovenPad 1.0.0 }
    RetireWebAsset('index-BrgOCGU_.js', '77169b57ca3e3b0d65262245f70d5ab0a546ff37e469d79fd7b8b38644552034');
    RetireWebAsset('index-DU04Csrm.css', 'a6b0dd463d7bcb7f589fa9280fa1c56577bb204ef7e8062128c4e0ada29ab553');
  end;
end;

procedure DeinitializeSetup;
var
  I: Integer;
  Saved: String;
begin
  if not Started or Committed then Exit;
  for I := 0 to GetArrayLength(Names) - 1 do
  begin
    Saved := Backup + Names[I];
    if FileExists(Saved) then
    begin
      ForceDirectories(ExtractFileDir(Original + Names[I]));
      if not FileCopy(Saved, Original + Names[I], False) then
        Log('Could not restore ' + Names[I]);
    end;
  end;
end;

function InitializeUninstall: Boolean;
begin
  Result := not WithShell or not CheckForMutexes(InstanceMutex);
  if not Result then
    SuppressibleMsgBox(CustomMessage('ExitBeforeRemoval'), mbError, MB_OK, IDOK);
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Entry: String;
begin
  if (Step = usPostUninstall) and WithShell and RegQueryStringValue(HKCU, StartupKey, 'CovenPad', Entry)
     and (CompareText(Entry, ExpandConstant('"{app}\CovenPad.exe"')) = 0) then
    RegDeleteValue(HKCU, StartupKey, 'CovenPad');
end;
