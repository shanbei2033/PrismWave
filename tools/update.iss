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

function InitializeSetup: Boolean;
var
  ResultCode: Integer;
begin
  Result := True;
#ifdef IsPatchBuild
  if not IsUpdateMode or not WizardSilent then
  begin
    UpdateError('Start this patch through PrismWave with /UPDATE /SILENT /DIR=... /WAITPID=...');
    Result := False;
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

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  WaitPID: String;
begin
  Result := '';
  if not IsUpdateMode then Exit;
  try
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
  if CurStep = ssInstall then RestoreOnAbort := True;
  if CurStep = ssPostInstall then RestoreOnAbort := False;
#endif
  if (CurStep <> ssPostInstall) or not IsUpdateMode then Exit;
  try
#ifdef IsPatchBuild
    VerifyPatch(True);
#endif
    ExePath := ExpandConstant('{app}\{#MyAppExeName}');
    if not ExecAsOriginalUser(ExePath, '', ExpandConstant('{app}'), SW_SHOWNORMAL, ewNoWait, ResultCode) then
      UpdateError('Update installed. Could not restart ' + ExePath + ': ' + SysErrorMessage(ResultCode));
  except
    UpdateError(GetExceptionMessage);
  end;
end;

function GetCustomSetupExitCode: Integer;
begin
  if UpdateFailed then Result := 10 else Result := 0;
end;
