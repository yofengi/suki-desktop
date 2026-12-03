[Setup]
AppId={#Identity}
AppName={#Title}
AppVersion={#Version}
AppPublisher=绮梦社
DefaultDirName={userpf}\{#Identity}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputBaseFilename=suki-desktop-setup-x64
SetupIconFile={#Icon}
UninstallFilesDir={app}\app\uninstall
UninstallDisplayIcon={app}\suki-desktop.exe
VersionInfoVersion={#Version}.0
VersionInfoDescription=绮梦社 Windows 客户端安装程序
WizardStyle=modern
Compression=lzma2/normal
SolidCompression=yes
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "zhcn"; MessagesFile: "{#LanguageFile}"

[Tasks]
Name: desktopicon; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "{#Payload}\suki-desktop.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Payload}\app\*"; DestDir: "{app}\app"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{userprograms}\{#Title}"; Filename: "{app}\suki-desktop.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\{#Title}"; Filename: "{app}\suki-desktop.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\suki-desktop.exe"; Description: "启动{#Title}"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent

[Code]
var
  UpdateFiles: TArrayOfString;

function ReadAttributes(Path: String): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function PlainPath(Path: String): Boolean;
var
  Parent: String;
begin
  Result := False;
  while Path <> '' do begin
    if (ReadAttributes(Path) and $400) <> 0 then Exit;
    Parent := ExtractFileDir(Path);
    if Parent = Path then Break;
    Path := Parent;
  end;
  Result := True;
end;

procedure RemoveUpdatedFile(Root, Name: String);
var
  Path: String;
begin
  if (Pos('app/', Lowercase(Name)) <> 1) or (Lowercase(Name) = 'app/update-files.txt') or
     (Pos('app/uninstall/', Lowercase(Name) + '/') = 1) or
     (Pos('\', Name) > 0) or (Pos(':', Name) > 0) or (Pos('~', Name) > 0) or
     (Pos('//', Name + '/') > 0) or (Pos('./', Name + '/') > 0) or (Pos(' /', Name + '/') > 0) then Exit;
  StringChangeEx(Name, '/', '\', True);
  Path := AddBackslash(Root) + Name;
  if not FileExists(Path) or not PlainPath(Path) then Exit;
  if not DeleteFile(Path) then Exit;
  Path := ExtractFileDir(Path);
  while (Length(Path) > Length(Root)) and RemoveDir(Path) do Path := ExtractFileDir(Path);
end;

procedure CurStepChanged(Step: TSetupStep);
var
  Root, Manifest: String;
  CurrentFiles: TArrayOfString;
  Keep: TStringList;
  I: Integer;
begin
  if (Step <> ssInstall) and (Step <> ssPostInstall) then Exit;
  Root := ExpandConstant('{app}');
  Manifest := AddBackslash(Root) + 'app\update-files.txt';
  if not PlainPath(Manifest) then Exit;
  if Step = ssInstall then LoadStringsFromFile(Manifest, UpdateFiles)
  else if (GetArrayLength(UpdateFiles) > 0) and LoadStringsFromFile(Manifest, CurrentFiles) then begin
    Keep := TStringList.Create;
    try
      Keep.Sorted := True;
      for I := 0 to GetArrayLength(CurrentFiles) - 1 do Keep.Add(CurrentFiles[I]);
      for I := 0 to GetArrayLength(UpdateFiles) - 1 do
        if Keep.IndexOf(UpdateFiles[I]) < 0 then RemoveUpdatedFile(Root, UpdateFiles[I]);
    finally
      Keep.Free;
    end;
  end;
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Root, Manifest: String;
  I: Integer;
begin
  Root := ExpandConstant('{app}');
  if Step = usUninstall then begin
    Manifest := AddBackslash(Root) + 'app\update-files.txt';
    if PlainPath(Manifest) then LoadStringsFromFile(Manifest, UpdateFiles);
  end else if Step = usPostUninstall then begin
    for I := 0 to GetArrayLength(UpdateFiles) - 1 do RemoveUpdatedFile(Root, UpdateFiles[I]);
    if PlainPath(Root) then RemoveDir(Root);
  end;
end;

function InitializeUninstall: Boolean;
var
  Path: String;
  Stream: TFileStream;
begin
  Path := ExpandConstant('{app}\app\suki-desktop.exe');
  Result := True;
  if not FileExists(Path) then Exit;
  try
    Stream := TFileStream.Create(Path, fmOpenReadWrite or fmShareDenyNone);
    Stream.Free;
  except
    SuppressibleMsgBox('请先从系统托盘退出绮梦社，再运行卸载程序。', mbError, MB_OK, IDOK);
    Result := False;
  end;
end;
