const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#MyAppId}_is1';

var
  CheckingTarget: Boolean;
  RestoreOnAbort: Boolean;
  Backups: TStringList;

function FileAttributes(Path: String): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall';
function OpenForReplace(Path: String; Access, Share, Security, Creation, Flags, Template: Cardinal): THandle;
  external 'CreateFileW@kernel32.dll stdcall';

procedure CheckRegistration;
var
  Location, Version, Uninstaller: String;
begin
  if (Length(RequestedDir) <= 3) or (Copy(RequestedDir, 2, 2) <> ':\') then
    RaiseException('A local PrismWave installation directory is required.');
  if not DirExists(RequestedDir) or
    not RegQueryStringValue(HKA, UninstallKey, 'InstallLocation', Location) or
    (CompareText(RemoveBackslashUnlessRoot(Location), RequestedDir) <> 0) or
    not RegQueryStringValue(HKA, UninstallKey, 'UninstallString', Uninstaller) then
    RaiseException('No matching PrismWave installation in this scope at ' + RequestedDir + '. Use the full installer.');
  Uninstaller := RemoveQuotes(Uninstaller);
  if (CompareText(ExtractFileDir(Uninstaller), RequestedDir) <> 0) or
    not FileExists(Uninstaller) or not FileExists(ChangeFileExt(Uninstaller, '.dat')) then
    RaiseException('Incomplete PrismWave uninstall information. Use the full installer.');
  if not RegQueryStringValue(HKA, UninstallKey, 'DisplayVersion', Version) or
    (Version <> '{#PatchFrom}') then
    RaiseException('This patch requires PrismWave {#PatchFrom}. Registered version: ' + Version);
end;

procedure CheckPatchFile(Name, OldHash, NewHash: String);
var
  Path, Parent, Expected, Backup: String;
  Handle: THandle;
  Attr, ErrorCode: Cardinal;
begin
  Path := AddBackslash(RequestedDir) + Name;
  Parent := Path;
  while Length(Parent) > 3 do
  begin
    Attr := FileAttributes(Parent);
    if Attr = $FFFFFFFF then
    begin
      ErrorCode := DLLGetLastError;
      if (ErrorCode <> 2) and (ErrorCode <> 3) then
        RaiseException('Cannot check ' + Parent);
    end else begin
      if (Attr and $400) <> 0 then RaiseException('Linked path rejected: ' + Parent);
      if (Parent <> Path) and ((Attr and $10) = 0) then
        RaiseException('Expected a directory: ' + Parent);
    end;
    Parent := ExtractFileDir(Parent);
  end;
  if CheckingTarget then Expected := NewHash else Expected := OldHash;
  if Expected = '' then
  begin
    if FileExists(Path) or DirExists(Path) then RaiseException('New file already exists: ' + Path);
    Exit;
  end;
  if not FileExists(Path) or (CompareText(GetSHA256OfFile(Path), Expected) <> 0) then
    RaiseException('Missing file or SHA256 mismatch: ' + Path + '. Use the full installer.');
  if not CheckingTarget and (OldHash <> NewHash) then
  begin
    { GENERIC_WRITE | DELETE, no sharing, OPEN_EXISTING. Never truncate. }
    Handle := OpenForReplace(Path, $40010000, 0, 0, 3, 0, 0);
    if Handle = THandle(-1) then RaiseException('File in use or not writable: ' + Path);
    CloseHandle(Handle);
    Backup := ExpandConstant('{tmp}\previous\') + Name;
    if not ForceDirectories(ExtractFileDir(Backup)) or not CopyFile(Path, Backup, False) or
      (CompareText(GetSHA256OfFile(Backup), OldHash) <> 0) then
      RaiseException('Cannot back up ' + Path);
    Backups.Add(Name);
  end;
end;

procedure VerifyPatch(Target: Boolean);
begin
  CheckingTarget := Target;
  if not Target then Backups := TStringList.Create;
  Log('Checking PrismWave payload SHA256 at ' + RequestedDir);
  #include PayloadDir + "\checks.iss"
end;

{ Inno removes newly created files on abort. Keep independent copies of overwritten files. }
procedure DeinitializeSetup;
var
  I: Integer;
  Path, Backup: String;
begin
  if Backups = nil then Exit;
  if RestoreOnAbort then
    for I := 0 to Backups.Count - 1 do
    begin
      Path := AddBackslash(RequestedDir) + Backups[I];
      Backup := ExpandConstant('{tmp}\previous\') + Backups[I];
      try
        if FileExists(Path) and (GetSHA256OfFile(Path) = GetSHA256OfFile(Backup)) then Continue;
        Log('Restoring ' + Path);
        if not CopyFile(Backup, Path, False) then RaiseException('Cannot restore ' + Path);
      except
        UpdateError(GetExceptionMessage + '. Repair PrismWave with the full installer.');
      end;
    end;
  Backups.Free;
end;
