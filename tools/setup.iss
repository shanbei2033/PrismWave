; Build with tools\build_installer.ps1. The AppId is shared with 1.x.
#ifndef MyAppVersion
#define MyAppVersion "2.7.0"
#endif
#ifndef PayloadDir
#define PayloadDir SourcePath + "..\artifacts\release-v" + MyAppVersion + "\payload-win-x64"
#endif
#ifndef InstallerOutputDir
#define InstallerOutputDir SourcePath + "..\artifacts\release-v" + MyAppVersion
#endif
#define MyAppName "PrismWave"
#define MyAppExeName "PrismWave.Avalonia.exe"
#ifndef MyAppId
#define MyAppId "{8F1D9A42-3C5B-4E7A-9D2F-6A8B0C1D2E3F}"
#endif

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
AllowNoIcons=yes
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

[CustomMessages]
chinese.PatchNotInstalled=未检测到已安装的 PrismWave，请先下载并运行完整安装包（PrismWave-Setup-%1.exe）。
english.PatchNotInstalled=No existing PrismWave installation was detected. Please download and run the full installer (PrismWave-Setup-%1.exe) first.
chinese.PatchAlreadyLatest=当前已安装的 PrismWave（%1）已是最新版本或高于此补丁目标版本（%2），无需重复升级。
english.PatchAlreadyLatest=Installed PrismWave (%1) is already up to date or newer than this patch target (%2).
chinese.PatchVersionTooOld=当前已安装的 PrismWave 版本（%1）低于此增量补丁支持的最低基线版本（%2），请先下载并运行完整安装包升级。
english.PatchVersionTooOld=Installed PrismWave (%1) is older than the minimum baseline version (%2) supported by this patch. Please use the full installer.
chinese.PatchExactVersionRequired=此过渡增量补丁仅适用于 PrismWave %1，当前已安装版本为 %2。请使用匹配的补丁或完整安装包。
english.PatchExactVersionRequired=This patch requires PrismWave %1, but %2 is installed. Please use a matching patch or the full installer.
chinese.PatchIncompleteInstall=检测到已安装的 PrismWave 卸载记录不完整或安装目录无效（%1），请使用完整安装包修复或升级。
english.PatchIncompleteInstall=The detected PrismWave installation at %1 is incomplete or invalid. Please use the full installer.
chinese.PatchWrongScope=检测到 PrismWave 安装在另一权限作用域（%1），请以对应权限运行此补丁程序，或使用完整安装包。
english.PatchWrongScope=PrismWave is installed in another privilege scope (%1). Please run this patch with matching privileges or use the full installer.
chinese.PatchAppRunning=检测到 PrismWave 正在运行，请先完全关闭 PrismWave 后再重试。
english.PatchAppRunning=PrismWave is currently running. Please close PrismWave completely and try again.
chinese.PatchAppRunningPrompt=检测到 PrismWave 正在运行，需要先关闭程序才能应用增量补丁。是否立即关闭 PrismWave 并继续升级？
english.PatchAppRunningPrompt=PrismWave is currently running and must be closed before applying this patch. Close PrismWave now and continue?
chinese.PatchDirMismatch=指定的目标目录与本机已安装的 PrismWave 目录（%1）不一致。增量补丁只能就地升级已有安装。
english.PatchDirMismatch=The requested directory does not match the installed PrismWave location (%1). Incremental patches can only update an existing installation in place.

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
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Check: ShouldCreateIcons
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"; Check: ShouldCreateIcons
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon; Check: ShouldCreateIcons
#endif

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent runasoriginaluser; Check: ShouldLaunchAfterInstall

[Code]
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

function DefaultInstallDir(Param: String): String;
begin
#ifdef IsPatchBuild
  if RequestedDir <> '' then
  begin
    Result := RequestedDir;
    Exit;
  end;
#endif
  if DirExists('D:\') then
    Result := 'D:\PrismWave'
  else
    Result := 'C:\PrismWave';
end;
