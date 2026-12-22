// Included in [Code] for both full and incremental installers.
var
  RequestedDir: String;
  UpdateFailed: Boolean;

function OpenProcess(Access: Cardinal; Inherit: Boolean; PID: Cardinal): THandle;
  external 'OpenProcess@kernel32.dll stdcall';
function WaitForSingleObject(Handle: THandle; Milliseconds: Cardinal): Cardinal;
  external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

procedure UpdateError(MessageText: String);
begin
  UpdateFailed := True;
  Log('PrismWave update: ' + MessageText);
  SuppressibleMsgBox('PrismWave' + #13#10 + MessageText, mbError, MB_OK, IDOK);
end;

function HasSwitch(SwitchName: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), SwitchName) = 0 then
    begin
      Result := True;
      Exit;
    end;
end;

function ArgumentValue(Prefix: String): String;
var
  I: Integer;
  Found: Boolean;
begin
  Result := '';
  Found := False;
  for I := 1 to ParamCount do
    if CompareText(Copy(ParamStr(I), 1, Length(Prefix)), Prefix) = 0 then
    begin
      Result := Copy(ParamStr(I), Length(Prefix) + 1, MaxInt);
      if Found or (Result = '') then RaiseException('Invalid or duplicate ' + Prefix);
      Found := True;
    end;
end;

procedure WaitForClient(Value: String);
var
  I, PID, ErrorCode: Integer;
  ProcessHandle: THandle;
begin
  PID := StrToIntDef(Value, 0);
  if (PID <= 0) or (IntToStr(PID) <> Value) then RaiseException('Invalid /WAITPID=' + Value);
  ProcessHandle := OpenProcess($00100000, False, PID);  { SYNCHRONIZE only }
  if ProcessHandle = 0 then
  begin
    ErrorCode := DLLGetLastError;
    if ErrorCode = 87 then Exit;  { Client already exited, e.g. during UAC. }
    RaiseException('Cannot wait for PID ' + Value + ': ' + SysErrorMessage(ErrorCode));
  end;
  try
    Log('Waiting for PrismWave PID ' + Value);
    for I := 1 to 120 do
      case WaitForSingleObject(ProcessHandle, 500) of
        0: Exit;
        258: WizardForm.Update;
      else
        RaiseException('Wait failed for PID ' + Value + ': ' + SysErrorMessage(DLLGetLastError));
      end;
    RaiseException('Timed out after 60s. Close PrismWave (PID ' + Value + ') and retry.');
  finally
    CloseHandle(ProcessHandle);
  end;
end;

#ifdef IsPatchBuild
#include "patch.iss"
#endif

function ShouldCreateIcons: Boolean;
begin
  Result := not HasSwitch('/NOICONS');
end;

function ShouldLaunchAfterInstall: Boolean;
begin
  Result := (not IsUpdateMode) and (not UpdateFailed);
end;

function InitializeSetup: Boolean;
var
  ResultCode: Integer;
begin
  Result := True;
#ifdef IsPatchBuild
  if IsUpdateMode then
  begin
    if not WizardSilent then
    begin
      UpdateError('Start this patch through PrismWave with /UPDATE /SILENT /DIR=... /WAITPID=...');
      Result := False;
    end;
  end else
  begin
    Result := InitializeManualPatch;
  end;
#else
  if IsUpdateMode and not WizardSilent then
  begin
    if not Exec(ExpandConstant('{srcexe}'), '/VERYSILENT /NORESTART /SP- ' + GetCmdTail,
      '', SW_HIDE, ewNoWait, ResultCode) then
      UpdateError('Cannot start the update installer: ' + SysErrorMessage(ResultCode));
    Result := False;
  end;
#endif
end;

#ifdef IsPatchBuild
procedure InitializeWizard;
begin
  if (not IsUpdateMode) and (RequestedDir <> '') then
    WizardForm.DirEdit.Text := RequestedDir;
end;
#endif

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  WaitPID: String;
begin
  Result := '';
#ifndef IsPatchBuild
  if not IsUpdateMode then Exit;
#endif
  try
    if IsUpdateMode then
    begin
      RequestedDir := RemoveBackslashUnlessRoot(ArgumentValue('/DIR='));
      WaitPID := ArgumentValue('/WAITPID=');
#ifdef IsPatchBuild
      if WaitPID = '' then RaiseException('Missing /WAITPID. Start the update from PrismWave.');
#endif
      if (WaitPID <> '') and (RequestedDir = '') then RaiseException('Missing /DIR for PrismWave update.');
      if (RequestedDir <> '') and (CompareText(RequestedDir, ExpandConstant('{app}')) <> 0) then
        RaiseException('Installation directory differs from /DIR: ' + RequestedDir);
#ifdef IsPatchBuild
      CheckRegistration;
#endif
      if WaitPID <> '' then WaitForClient(WaitPID);
#ifdef IsPatchBuild
      CheckRegistration;
      VerifyPatch(False);
#endif
    end else
    begin
#ifdef IsPatchBuild
      if RequestedDir = '' then
        RaiseException(FmtMessage(CustomMessage('PatchNotInstalled'), ['{#MyAppVersion}']));
      if CompareText(RequestedDir, ExpandConstant('{app}')) <> 0 then
        RaiseException(FmtMessage(CustomMessage('PatchDirMismatch'), [RequestedDir]));
      CheckRegistration;
      EnsureAppClosedForManualPatch;
      CheckRegistration;
      VerifyPatch(False);
#endif
    end;
  except
    Result := GetExceptionMessage;
    Log('PrismWave update rejected: ' + Result);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ExePath: String;
  ResultCode: Integer;
begin
#ifdef IsPatchBuild
  if CurStep = ssInstall then
  begin
    RestoreOnAbort := True;
    DeleteObsoleteFiles;
    Exit;
  end;
  if CurStep = ssPostInstall then
  begin
    try
      if ObsoleteDeleteError <> '' then
        RaiseException(ObsoleteDeleteError);
      VerifyPatch(True);
      RestoreOnAbort := False;
      if IsUpdateMode then
      begin
        ExePath := ExpandConstant('{app}\{#MyAppExeName}');
        if not ExecAsOriginalUser(ExePath, '', ExpandConstant('{app}'), SW_SHOWNORMAL, ewNoWait, ResultCode) then
          UpdateError('Update installed. Could not restart ' + ExePath + ': ' + SysErrorMessage(ResultCode));
      end;
    except
      UpdateError(GetExceptionMessage);
    end;
    Exit;
  end;
#else
  if (CurStep <> ssPostInstall) or not IsUpdateMode then Exit;
  try
    ExePath := ExpandConstant('{app}\{#MyAppExeName}');
    if not ExecAsOriginalUser(ExePath, '', ExpandConstant('{app}'), SW_SHOWNORMAL, ewNoWait, ResultCode) then
      UpdateError('Update installed. Could not restart ' + ExePath + ': ' + SysErrorMessage(ResultCode));
  except
    UpdateError(GetExceptionMessage);
  end;
#endif
end;

function GetCustomSetupExitCode: Integer;
begin
  if UpdateFailed then Result := 10 else Result := 0;
end;
