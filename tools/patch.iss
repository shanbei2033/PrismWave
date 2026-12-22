const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#MyAppId}_is1';

var
  CheckingTarget: Boolean;
  RestoreOnAbort: Boolean;
  Backups: TStringList;
  ObsoleteFiles: TStringList;
  NewFiles: TStringList;
  OriginalVersion: String;
  OriginalDisplayName: String;
  ObsoleteDeleteError: String;

function FileAttributes(Path: String): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall';
function OpenForReplace(Path: String; Access, Share, Security, Creation, Flags, Template: Cardinal): THandle;
  external 'CreateFileW@kernel32.dll stdcall';

function NormalizeVersionString(Value: String): String;
var
  PlusPos: Integer;
begin
  Result := Trim(Value);
  while (Length(Result) > 0) and ((Result[1] = 'v') or (Result[1] = 'V')) do
    Delete(Result, 1, 1);
  PlusPos := Pos('+', Result);
  if PlusPos > 0 then
    Result := Trim(Copy(Result, 1, PlusPos - 1));
end;

procedure ValidateRegisteredVersion(Version: String);
var
  Normalized: String;
#ifdef UniversalPatch
  InstalledVer, MinVer, TargetVer: Int64;
#endif
begin
  Normalized := NormalizeVersionString(Version);
#ifdef UniversalPatch
  if (Normalized = '') or
    not StrToVersion(Normalized, InstalledVer) or
    not StrToVersion('{#PatchMinVersion}', MinVer) or
    not StrToVersion('{#MyAppVersion}', TargetVer) then
    RaiseException(FmtMessage(CustomMessage('PatchVersionTooOld'), [Version, '{#PatchMinVersion}']));
  if ComparePackedVersion(InstalledVer, TargetVer) >= 0 then
    RaiseException(FmtMessage(CustomMessage('PatchAlreadyLatest'), [Version, '{#MyAppVersion}']));
  if ComparePackedVersion(InstalledVer, MinVer) < 0 then
    RaiseException(FmtMessage(CustomMessage('PatchVersionTooOld'), [Version, '{#PatchMinVersion}']));
#else
  if Normalized <> '{#PatchFrom}' then
    RaiseException(FmtMessage(CustomMessage('PatchExactVersionRequired'), ['{#PatchFrom}', Version]));
#endif
end;

procedure CheckRegistration;
var
  Location, Version, DisplayName, Uninstaller: String;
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
    RaiseException(FmtMessage(CustomMessage('PatchIncompleteInstall'), [RequestedDir]));
  if not RegQueryStringValue(HKA, UninstallKey, 'DisplayVersion', Version) then
    Version := '';
  ValidateRegisteredVersion(Version);
  OriginalVersion := Version;
  if RegQueryStringValue(HKA, UninstallKey, 'DisplayName', DisplayName) then
    OriginalDisplayName := DisplayName
  else
    OriginalDisplayName := '';
end;

function InitializeManualPatch: Boolean;
var
  Location, Version, Uninstaller, CliDir: String;
  AltHive, ResultCode: Integer;
  AltScopeName: String;
begin
  Result := False;
  try
    if not RegQueryStringValue(HKA, UninstallKey, 'InstallLocation', Location) then
    begin
      if IsAdminInstallMode then
      begin
        AltHive := HKCU;
        AltScopeName := 'HKCU (/CURRENTUSER)';
      end else
      begin
        AltHive := HKLM;
        AltScopeName := 'HKLM (/ALLUSERS)';
      end;

      if RegQueryStringValue(AltHive, UninstallKey, 'InstallLocation', Location) then
      begin
        if IsAdminInstallMode and not WizardSilent and not HasSwitch('/ALLUSERS') and
          not HasSwitch('/CURRENTUSER') and not HasSwitch('/PRISMWAVE_RELAUNCH') then
        begin
          if ExecAsOriginalUser(ExpandConstant('{srcexe}'),
            '/CURRENTUSER /PRISMWAVE_RELAUNCH ' + GetCmdTail,
            '', SW_SHOWNORMAL, ewNoWait, ResultCode) then
          begin
            Exit;
          end;
        end;
        UpdateError(FmtMessage(CustomMessage('PatchWrongScope'), [AltScopeName]));
        Exit;
      end;

      UpdateError(FmtMessage(CustomMessage('PatchNotInstalled'), ['{#MyAppVersion}']));
      Exit;
    end;

    Location := RemoveBackslashUnlessRoot(RemoveQuotes(Trim(Location)));
    if (Length(Location) <= 3) or (Copy(Location, 2, 2) <> ':\') or not DirExists(Location) or
      not RegQueryStringValue(HKA, UninstallKey, 'UninstallString', Uninstaller) then
    begin
      UpdateError(FmtMessage(CustomMessage('PatchIncompleteInstall'), [Location]));
      Exit;
    end;
    Uninstaller := RemoveQuotes(Uninstaller);
    if (CompareText(ExtractFileDir(Uninstaller), Location) <> 0) or
      not FileExists(Uninstaller) or not FileExists(ChangeFileExt(Uninstaller, '.dat')) then
    begin
      UpdateError(FmtMessage(CustomMessage('PatchIncompleteInstall'), [Location]));
      Exit;
    end;

    if not RegQueryStringValue(HKA, UninstallKey, 'DisplayVersion', Version) then
      Version := '';
    ValidateRegisteredVersion(Version);

    CliDir := ArgumentValue('/DIR=');
    if (CliDir <> '') and (CompareText(RemoveBackslashUnlessRoot(CliDir), Location) <> 0) then
    begin
      UpdateError(FmtMessage(CustomMessage('PatchDirMismatch'), [Location]));
      Exit;
    end;

    RequestedDir := Location;
    Result := True;
  except
    UpdateError(GetExceptionMessage);
    Result := False;
  end;
end;

function IsExecutableLocked(Path: String): Boolean;
var
  Handle: THandle;
begin
  Result := False;
  if not FileExists(Path) then Exit;
  { GENERIC_WRITE | DELETE, no sharing, OPEN_EXISTING. Never truncate. }
  Handle := OpenForReplace(Path, $40010000, 0, 0, 3, 0, 0);
  if Handle = THandle(-1) then
  begin
    Result := True;
    Exit;
  end;
  CloseHandle(Handle);
end;

function AnyPrismWaveRunningInTarget: Boolean;
begin
  Result := IsExecutableLocked(AddBackslash(RequestedDir) + '{#MyAppExeName}') or
    IsExecutableLocked(AddBackslash(RequestedDir) + 'PrismWave.WinUI.exe');
end;

procedure EnsureAppClosedForManualPatch;
var
  I, ResultCode: Integer;
begin
  if not AnyPrismWaveRunningInTarget then Exit;
  if WizardSilent then
    RaiseException(CustomMessage('PatchAppRunning'));

  if SuppressibleMsgBox(CustomMessage('PatchAppRunningPrompt'), mbConfirmation, MB_YESNO, IDNO) <> IDYES then
    RaiseException(CustomMessage('PatchAppRunning'));

  if IsExecutableLocked(AddBackslash(RequestedDir) + '{#MyAppExeName}') then
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM {#MyAppExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  if IsExecutableLocked(AddBackslash(RequestedDir) + 'PrismWave.WinUI.exe') then
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM PrismWave.WinUI.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);

  for I := 1 to 20 do
  begin
    if not AnyPrismWaveRunningInTarget then Exit;
    Sleep(250);
    WizardForm.Update;
  end;

  if IsExecutableLocked(AddBackslash(RequestedDir) + '{#MyAppExeName}') then
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#MyAppExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  if IsExecutableLocked(AddBackslash(RequestedDir) + 'PrismWave.WinUI.exe') then
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM PrismWave.WinUI.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);

  for I := 1 to 20 do
  begin
    if not AnyPrismWaveRunningInTarget then Exit;
    Sleep(250);
    WizardForm.Update;
  end;

  if AnyPrismWaveRunningInTarget then
    RaiseException(CustomMessage('PatchAppRunning'));
end;

procedure ValidatePatchPath(Path: String);
var
  Parent: String;
  Attr, ErrorCode: Cardinal;
begin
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
end;

procedure BackupForReplace(Name, Path, ExpectedHash: String);
var
  Handle: THandle;
  Backup: String;
begin
  { GENERIC_WRITE | DELETE, no sharing, OPEN_EXISTING. Never truncate. }
  Handle := OpenForReplace(Path, $40010000, 0, 0, 3, 0, 0);
  if Handle = THandle(-1) then RaiseException('File in use or not writable: ' + Path);
  CloseHandle(Handle);
  Backup := ExpandConstant('{tmp}\previous\') + Name;
  if not ForceDirectories(ExtractFileDir(Backup)) or not CopyFile(Path, Backup, False) or
    (CompareText(GetSHA256OfFile(Backup), ExpectedHash) <> 0) then
    RaiseException('Cannot back up ' + Path);
  Backups.Add(Name);
end;

procedure TryRemoveEmptyParents(FilePath: String);
var
  Dir, RootDir: String;
begin
  RootDir := RemoveBackslashUnlessRoot(RequestedDir);
  Dir := RemoveBackslashUnlessRoot(ExtractFileDir(FilePath));
  while (Length(Dir) > Length(RootDir)) and
    (CompareText(Copy(Dir, 1, Length(RootDir) + 1), RootDir + '\') = 0) do
  begin
    if not RemoveDir(Dir) then Break;
    Log('Removed empty directory: ' + Dir);
    Dir := RemoveBackslashUnlessRoot(ExtractFileDir(Dir));
  end;
end;

procedure CheckPatchFile(Name, OldHash, NewHash: String);
var
  Path, Expected: String;
begin
  Path := AddBackslash(RequestedDir) + Name;
  ValidatePatchPath(Path);
  if CheckingTarget then Expected := NewHash else Expected := OldHash;
  if Expected = '' then
  begin
    if FileExists(Path) or DirExists(Path) then RaiseException('Unexpected file or directory exists: ' + Path);
    if not CheckingTarget and (NewHash <> '') then
      NewFiles.Add(Name);
    Exit;
  end;
  if not FileExists(Path) or (CompareText(GetSHA256OfFile(Path), Expected) <> 0) then
    RaiseException('Missing file or SHA256 mismatch: ' + Path + '. Use the full installer.');
  if not CheckingTarget and (OldHash <> NewHash) then
  begin
    BackupForReplace(Name, Path, OldHash);
    if NewHash = '' then
      ObsoleteFiles.Add(Name);
  end;
end;

{ Universal patch: verifies shared runtime files match the baseline hash,
  overlays app/changed files, and removes obsolete files with live backup/rollback. }
procedure CheckRuntimeFile(Name, Hash: String);
begin
  CheckPatchFile(Name, Hash, Hash);
end;

procedure CheckOverlayFile(Name, NewHash: String);
var
  Path, CurrentHash: String;
begin
  Path := AddBackslash(RequestedDir) + Name;
  ValidatePatchPath(Path);
  if CheckingTarget then
  begin
    if not FileExists(Path) or (CompareText(GetSHA256OfFile(Path), NewHash) <> 0) then
      RaiseException('Updated file missing or SHA256 mismatch: ' + Path + '. Use the full installer.');
    Exit;
  end;
  if DirExists(Path) then
    RaiseException('Expected a file, found directory: ' + Path);
  if FileExists(Path) then
  begin
    CurrentHash := GetSHA256OfFile(Path);
    if CompareText(CurrentHash, NewHash) <> 0 then
      BackupForReplace(Name, Path, CurrentHash);
  end else
  begin
    NewFiles.Add(Name);
  end;
end;

procedure CheckObsoleteFile(Name: String);
var
  Path, CurrentHash: String;
begin
  Path := AddBackslash(RequestedDir) + Name;
  ValidatePatchPath(Path);
  if CheckingTarget then
  begin
    if FileExists(Path) or DirExists(Path) then
      RaiseException('Obsolete file still exists after update: ' + Path);
    Exit;
  end;
  if DirExists(Path) then
    RaiseException('Expected a file, found directory: ' + Path);
  if FileExists(Path) then
  begin
    CurrentHash := GetSHA256OfFile(Path);
    BackupForReplace(Name, Path, CurrentHash);
    ObsoleteFiles.Add(Name);
  end;
end;

procedure DeleteObsoleteFiles;
var
  I: Integer;
  Path: String;
begin
  ObsoleteDeleteError := '';
  if ObsoleteFiles = nil then Exit;
  try
    for I := 0 to ObsoleteFiles.Count - 1 do
    begin
      Path := AddBackslash(RequestedDir) + ObsoleteFiles[I];
      ValidatePatchPath(Path);
      if FileExists(Path) then
      begin
        Log('Removing obsolete file: ' + Path);
        if not DeleteFile(Path) then
          RaiseException('Cannot remove obsolete file: ' + Path);
        TryRemoveEmptyParents(Path);
      end;
    end;
  except
    ObsoleteDeleteError := GetExceptionMessage;
    Log('Obsolete cleanup failed: ' + ObsoleteDeleteError);
  end;
end;

procedure VerifyPatch(Target: Boolean);
begin
  CheckingTarget := Target;
  if not Target then
  begin
    if Backups <> nil then Backups.Free;
    if ObsoleteFiles <> nil then ObsoleteFiles.Free;
    if NewFiles <> nil then NewFiles.Free;
    Backups := TStringList.Create;
    ObsoleteFiles := TStringList.Create;
    NewFiles := TStringList.Create;
    ObsoleteDeleteError := '';
  end;
  Log('Checking PrismWave payload SHA256 at ' + RequestedDir);
  #include PayloadDir + "\checks.iss"
end;

{ Restore overwritten and deleted files, remove newly added files, and restore
  version metadata if a patch aborts or fails post-install verification. }
procedure DeinitializeSetup;
var
  I: Integer;
  Path, Backup: String;
begin
  if RestoreOnAbort then
  begin
    if Backups <> nil then
      for I := 0 to Backups.Count - 1 do
      begin
        Path := AddBackslash(RequestedDir) + Backups[I];
        Backup := ExpandConstant('{tmp}\previous\') + Backups[I];
        try
          if FileExists(Path) and (CompareText(GetSHA256OfFile(Path), GetSHA256OfFile(Backup)) = 0) then Continue;
          Log('Restoring ' + Path);
          if not ForceDirectories(ExtractFileDir(Path)) or not CopyFile(Backup, Path, False) then
            RaiseException('Cannot restore ' + Path);
        except
          UpdateError(GetExceptionMessage + '. Repair PrismWave with the full installer.');
        end;
      end;
    if NewFiles <> nil then
      for I := 0 to NewFiles.Count - 1 do
      begin
        Path := AddBackslash(RequestedDir) + NewFiles[I];
        try
          if FileExists(Path) then
          begin
            Log('Removing newly added file on rollback: ' + Path);
            if DeleteFile(Path) then
              TryRemoveEmptyParents(Path);
          end;
        except
          Log('Could not remove newly added file on rollback: ' + Path);
        end;
      end;
    if OriginalVersion <> '' then
      RegWriteStringValue(HKA, UninstallKey, 'DisplayVersion', OriginalVersion);
    if OriginalDisplayName <> '' then
      RegWriteStringValue(HKA, UninstallKey, 'DisplayName', OriginalDisplayName);
  end;
  if Backups <> nil then
  begin
    Backups.Free;
    Backups := nil;
  end;
  if ObsoleteFiles <> nil then
  begin
    ObsoleteFiles.Free;
    ObsoleteFiles := nil;
  end;
  if NewFiles <> nil then
  begin
    NewFiles.Free;
    NewFiles := nil;
  end;
end;
