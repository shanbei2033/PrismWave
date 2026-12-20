; Build with tools\build_installer.ps1. The AppId is shared with 1.x.
#ifndef MyAppVersion
#define MyAppVersion "2.5.4"
#endif
#ifndef PayloadDir
#define PayloadDir SourcePath + "..\artifacts\release-v" + MyAppVersion + "\payload-win-x64"
#endif
#ifndef InstallerOutputDir
#define InstallerOutputDir SourcePath + "..\artifacts\release-v" + MyAppVersion
#endif
#define MyAppName "PrismWave"
#define MyAppExeName "PrismWave.Avalonia.exe"
#define MyAppId "{8F1D9A42-3C5B-4E7A-9D2F-6A8B0C1D2E3F}"

[Setup]
AppId={{#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher=PrismWave
AppPublisherURL=https://github.com/shanbei2033/PrismWave
AppSupportURL=https://github.com/shanbei2033/PrismWave/issues
AppUpdatesURL=https://github.com/shanbei2033/PrismWave/releases
DefaultDirName={code:DefaultInstallDir}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
OutputDir={#InstallerOutputDir}
#if defined(UniversalPatch) || defined(PatchFrom)
#define IsPatchBuild
#endif
#ifdef UniversalPatch
#ifndef PatchMinVersion
#define PatchMinVersion "2.5.0"
#endif
OutputBaseFilename=PrismWave-Patch-{#MyAppVersion}
DisableDirPage=yes
CloseApplications=no
UninstallLogMode=append
#elif defined(PatchFrom)
OutputBaseFilename=PrismWave-Patch-{#PatchFrom}-{#MyAppVersion}
DisableDirPage=yes
CloseApplications=no
UninstallLogMode=append
#else
OutputBaseFilename=PrismWave-Setup-{#MyAppVersion}
CloseApplications=yes
CloseApplicationsFilter=PrismWave.WinUI.exe,PrismWave.Avalonia.exe
#endif
SetupIconFile=..\assets\logo.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesInstallIn64BitMode=x64compatible
ArchitecturesAllowed=x64compatible
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=commandline
MinVersion=10.0
RestartApplications=no
SetupLogging=yes
VersionInfoVersion={#MyAppVersion}.0
VersionInfoProductVersion={#MyAppVersion}

[Languages]
Name: "chinese"; MessagesFile: "ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

#ifdef IsPatchBuild
[Files]
#include PayloadDir + "\files.iss"
#else
[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PayloadDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: recursesubdirs createallsubdirs ignoreversion

[InstallDelete]
Type: files; Name: "{app}\PrismWave.WinUI.exe"
Type: files; Name: "{app}\PrismWave.WinUI.dll"
Type: files; Name: "{app}\PrismWave.WinUI.deps.json"
Type: files; Name: "{app}\PrismWave.WinUI.runtimeconfig.json"

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent runasoriginaluser; Check: not IsUpdateMode
#endif

[Code]
function DefaultInstallDir(Param: String): String;
begin
  if DirExists('D:\') then
    Result := 'D:\PrismWave'
  else
    Result := 'C:\PrismWave';
end;

function IsUpdateMode: Boolean;
var
  Index: Integer;
begin
  Result := False;
  for Index := 1 to ParamCount do
    if CompareText(ParamStr(Index), '/UPDATE') = 0 then
    begin
      Result := True;
      Exit;
    end;
end;

#include "update.iss"
