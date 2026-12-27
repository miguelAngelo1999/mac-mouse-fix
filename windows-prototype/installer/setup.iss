; Mac Mouse Fix for Windows - Inno Setup 6 Installer Script
; Modeled on Lux's battle-tested lifecycle (PrivilegesRequired=admin with
; dialog/commandline overrides, ForceUnlockFile, KillMmf, stale per-user
; cleanup, sanctioned driver setup tasks, ExecAsOriginalUser relaunch).

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef BuildChannel
  #define BuildChannel "stable"
#endif
#ifndef StageDir
  #define StageDir "stage"
#endif
#ifndef OutputDir
  #define OutputDir "dist"
#endif
#ifndef DriverWhqlSigned
  #define DriverWhqlSigned 0
#endif

#if FileExists(StageDir + "\drivers\arm64\MmfVhfPtp.inf")
  #define HasArm64Driver 1
#else
  #define HasArm64Driver 0
#endif
#if FileExists(StageDir + "\drivers\x64\MmfVhfPtp.inf")
  #define HasX64Driver 1
#else
  #define HasX64Driver 0
#endif
#if FileExists(StageDir + "\drivers\arm64\usbip\usbip2_ude.inf")
  #define HasArm64Usbip 1
#else
  #define HasArm64Usbip 0
#endif
#if FileExists(StageDir + "\drivers\x64\usbip\usbip2_ude.inf")
  #define HasX64Usbip 1
#else
  #define HasX64Usbip 0
#endif

[Setup]
AppId={{6D4E9F72-3C8A-4B5E-9F12-7A4C8E2B1D50}
AppName=Mac Mouse Fix
AppVersion={#AppVersion}
AppVerName=Mac Mouse Fix {#AppVersion}
AppPublisher=Mac Mouse Fix Contributors
DefaultDirName={autopf}\Mac Mouse Fix
DisableProgramGroupPage=yes
OutputDir={#OutputDir}
OutputBaseFilename=MacMouseFix-{#AppVersion}-Windows-Setup
SetupIconFile={#StageDir}\app.ico
UninstallDisplayIcon={app}\MmfWinBridge.exe,0
#if BuildChannel == "beta"
Compression=lzma2/fast
SolidCompression=no
#else
Compression=lzma
SolidCompression=yes
#endif
WizardStyle=modern
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog commandline
UsePreviousPrivileges=no
MinVersion=10.0
ArchitecturesAllowed=x64os arm64
ArchitecturesInstallIn64BitMode=x64os arm64
DisableFinishedPage=yes
CloseApplications=no
RestartApplications=no
; Do NOT set AppMutex - it makes Inno prompt before [Code] can cleanly stop
; MmfWinBridge.exe. CloseApplications=no and RestartApplications=no avoid
; Windows Restart Manager stalls; [Code] handles process stop & file unlock.

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: checkedonce
Name: "autostart"; Description: "Start Mac Mouse Fix when Windows starts"; GroupDescription: "Startup options:"
Name: "installusbip"; Description: "Optional: Install Signed USB/IP Virtual Trackpad Driver (Secure Boot compatible, for Win10/older Win11 or Admin windows)"; GroupDescription: "Virtual Precision Touchpad Driver (Zero-Driver is default):"; Flags: unchecked; Check: IsAdminInstallMode and UsbipCanInstallNow
Name: "installdriver"; Description: "Optional: Install KMDF Virtual Trackpad Driver (requires Windows Test Mode)"; GroupDescription: "Virtual Precision Touchpad Driver (Zero-Driver is default):"; Flags: unchecked; Check: IsAdminInstallMode and DriverCanInstallNow
Name: "enabletestmode"; Description: "Optional: Enable Windows Test Mode for KMDF Driver (requires reboot)"; GroupDescription: "Virtual Precision Touchpad Driver (Zero-Driver is default):"; Flags: unchecked; Check: IsAdminInstallMode and CanOfferTestModeEnable

[Files]
Source: "{#StageDir}\MmfWinBridge.exe"; DestDir: "{app}"; Flags: ignoreversion restartreplace uninsrestartdelete
Source: "{#StageDir}\MmfSettingsApp.html"; DestDir: "{app}"; Flags: ignoreversion restartreplace uninsrestartdelete
Source: "{#StageDir}\MmfWinBridge.exe.manifest"; DestDir: "{app}"; Flags: ignoreversion restartreplace uninsrestartdelete
Source: "{#StageDir}\Microsoft.Web.WebView2.Core.dll"; DestDir: "{app}"; Flags: ignoreversion restartreplace uninsrestartdelete
Source: "{#StageDir}\Microsoft.Web.WebView2.WinForms.dll"; DestDir: "{app}"; Flags: ignoreversion restartreplace uninsrestartdelete
Source: "{#StageDir}\WebView2Loader.dll"; DestDir: "{app}"; Flags: ignoreversion restartreplace uninsrestartdelete
Source: "{#StageDir}\install_driver.ps1"; DestDir: "{app}"; Flags: ignoreversion restartreplace uninsrestartdelete
Source: "{#StageDir}\uninstall_driver.ps1"; DestDir: "{app}"; Flags: ignoreversion restartreplace uninsrestartdelete
Source: "{#StageDir}\install_usbip_driver.ps1"; DestDir: "{app}"; Flags: ignoreversion restartreplace uninsrestartdelete
Source: "{#StageDir}\drivers\usbip-win2-LICENSE.txt"; DestDir: "{app}\drivers"; Flags: ignoreversion restartreplace uninsrestartdelete
Source: "{#StageDir}\drivers\x64\usbip\*"; DestDir: "{app}\drivers\x64\usbip"; Flags: ignoreversion recursesubdirs createallsubdirs skipifsourcedoesntexist restartreplace uninsrestartdelete
Source: "{#StageDir}\drivers\arm64\usbip\*"; DestDir: "{app}\drivers\arm64\usbip"; Flags: ignoreversion recursesubdirs createallsubdirs skipifsourcedoesntexist restartreplace uninsrestartdelete
Source: "{#StageDir}\drivers\arm64\*"; DestDir: "{app}\drivers\arm64"; Excludes: "usbip\*"; Flags: ignoreversion recursesubdirs createallsubdirs skipifsourcedoesntexist restartreplace uninsrestartdelete; Check: IsArm64Host
Source: "{#StageDir}\drivers\x64\*"; DestDir: "{app}\drivers\x64"; Excludes: "usbip\*"; Flags: ignoreversion recursesubdirs createallsubdirs skipifsourcedoesntexist restartreplace uninsrestartdelete; Check: IsX64Host

[Icons]
Name: "{autoprograms}\Mac Mouse Fix"; Filename: "{app}\MmfWinBridge.exe"; IconFilename: "{app}\MmfWinBridge.exe"; IconIndex: 0; Check: not HasNoIconsSwitch
Name: "{autodesktop}\Mac Mouse Fix"; Filename: "{app}\MmfWinBridge.exe"; IconFilename: "{app}\MmfWinBridge.exe"; IconIndex: 0; Tasks: desktopicon; Check: not HasNoIconsSwitch

[UninstallDelete]
Type: files; Name: "{app}\MmfWinBridge.exe.old"
Type: files; Name: "{app}\MmfWinBridge.exe.old_*"
Type: files; Name: "{app}\WebView2Loader.dll.old"
Type: files; Name: "{app}\WebView2Loader.dll.old_*"
Type: filesandordirs; Name: "{app}\drivers"

[Code]

function IsArm64Host(): Boolean;
begin
  Result := (ProcessorArchitecture = paARM64);
end;

function IsX64Host(): Boolean;
begin
  Result := (ProcessorArchitecture = paX64);
end;

function IsSystemContext(): Boolean;
var
  User: string;
  AppData: string;
begin
  User := Uppercase(GetUserNameString());
  AppData := Lowercase(ExpandConstant('{localappdata}'));
  Result := (User = 'SYSTEM') or (Pos('systemprofile', AppData) > 0);
end;

function HasNoLaunchParam(): Boolean;
var
  I: Integer;
  Arg: string;
begin
  Result := False;
  for I := 1 to ParamCount do
  begin
    Arg := Lowercase(Trim(ParamStr(I)));
    if (Arg = '--no-launch') or (Arg = '/nolaunch') or (Arg = '-nolaunch') then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

function HasNoIconsSwitch(): Boolean;
var
  I: Integer;
  Arg: string;
begin
  Result := False;
  for I := 1 to ParamCount do
  begin
    Arg := Lowercase(Trim(ParamStr(I)));
    if Arg = '/noicons' then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

function IsTestSigningOn(): Boolean;
var
  StartOpts: string;
begin
  Result := False;
  if RegQueryStringValue(HKLM64, 'SYSTEM\CurrentControlSet\Control', 'SystemStartOptions', StartOpts) then
  begin
    if Pos('TESTSIGNING', Uppercase(StartOpts)) > 0 then
      Result := True;
  end;
end;

function IsSecureBootOn(): Boolean;
var
  Val: Cardinal;
begin
  Result := False;
  if RegQueryDWordValue(HKLM64, 'SYSTEM\CurrentControlSet\Control\SecureBoot\State', 'UEFISecureBootEnabled', Val) then
  begin
    Result := (Val = 1);
  end;
end;

function HasBundledDriverForArch(): Boolean;
begin
  Result := False;
  if IsArm64Host() then
    Result := ({#HasArm64Driver} = 1)
  else if IsX64Host() then
    Result := ({#HasX64Driver} = 1);
end;

function DriverCanInstallNow(): Boolean;
begin
  Result := HasBundledDriverForArch() and (IsTestSigningOn() or ({#DriverWhqlSigned} = 1));
end;

function CanOfferTestModeEnable(): Boolean;
begin
  Result := HasBundledDriverForArch() and (not IsTestSigningOn()) and (not IsSecureBootOn()) and ({#DriverWhqlSigned} = 0);
end;

function UsbipCanInstallNow(): Boolean;
begin
  Result := False;
  if IsArm64Host() then
    Result := ({#HasArm64Usbip} = 1)
  else if IsX64Host() then
    Result := ({#HasX64Usbip} = 1);
end;

// Safely unlocks a binary in use by deleting it or renaming it to .old_1..10
// so Inno Setup can immediately write the updated executable without errors.
procedure ForceUnlockFile(const FilePath: string);
var
  OldPath: string;
  I: Integer;
begin
  if not FileExists(FilePath) then
    Exit;

  if DeleteFile(FilePath) then
    Exit;

  for I := 1 to 10 do
  begin
    OldPath := FilePath + '.old_' + IntToStr(I);
    DeleteFile(OldPath);
    if RenameFile(FilePath, OldPath) then
    begin
      DeleteFile(OldPath);
      Exit;
    end;
    Sleep(100);
  end;
end;

procedure UnlockAllMmfBinaries(const BaseDir: string);
begin
  if (BaseDir = '') or (not DirExists(BaseDir)) then
    Exit;
  ForceUnlockFile(BaseDir + '\MmfWinBridge.exe');
  ForceUnlockFile(BaseDir + '\WebView2Loader.dll');
  ForceUnlockFile(BaseDir + '\Microsoft.Web.WebView2.Core.dll');
  ForceUnlockFile(BaseDir + '\Microsoft.Web.WebView2.WinForms.dll');
end;

procedure CleanupOldBinaries(const BaseDir: string);
var
  I: Integer;
begin
  if (BaseDir = '') or (not DirExists(BaseDir)) then
    Exit;
  for I := 1 to 10 do
  begin
    DeleteFile(BaseDir + '\MmfWinBridge.exe.old_' + IntToStr(I));
    DeleteFile(BaseDir + '\WebView2Loader.dll.old_' + IntToStr(I));
    DeleteFile(BaseDir + '\Microsoft.Web.WebView2.Core.dll.old_' + IntToStr(I));
    DeleteFile(BaseDir + '\Microsoft.Web.WebView2.WinForms.dll.old_' + IntToStr(I));
  end;
  DeleteFile(BaseDir + '\MmfWinBridge.exe.old');
  DeleteFile(BaseDir + '\WebView2Loader.dll.old');
  DeleteFile(BaseDir + '\Microsoft.Web.WebView2.Core.dll.old');
  DeleteFile(BaseDir + '\Microsoft.Web.WebView2.WinForms.dll.old');
end;

// Bulletproof termination and unlock of MmfWinBridge.exe with verification loop.
// Signals graceful --quit FIRST (waiting up to ~3s) so usbip2_ude.sys cleanly runs
// IOCTL_PLUGOUT_HARDWARE before falling back to taskkill /F.
// Note: {app} cannot be expanded in InitializeSetup(); pass IsAtInstallStep=True
// only during ssInstall.
procedure KillMmf(IsAtInstallStep: Boolean);
var
  ResultCode: Integer;
  I: Integer;
  StillRunning: Boolean;
  AppExe: string;
begin
  // 1. Ask running MmfWinBridge.exe to exit gracefully via --quit (Local\MacMouseFix_Shutdown).
  if IsAtInstallStep then
  begin
    AppExe := ExpandConstant('{app}\MmfWinBridge.exe');
    if FileExists(AppExe) then
      Exec(AppExe, '--quit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end
  else
  begin
    Exec('powershell.exe',
      '-NoProfile -NonInteractive -Command "$p = Get-Process MmfWinBridge -ErrorAction SilentlyContinue | Select-Object -First 1; if ($p -and $p.Path) { Start-Process -FilePath $p.Path -ArgumentList ''--quit'' -WindowStyle Hidden -Wait }"',
      '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;

  for I := 1 to 10 do
  begin
    Exec(ExpandConstant('{cmd}'),
      '/c tasklist /FI "IMAGENAME eq MmfWinBridge.exe" 2>nul | findstr /i "MmfWinBridge.exe"',
      '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    if ResultCode <> 0 then
      break;
    Sleep(300);
  end;

  // 2. Fallback force-stop only if still running after graceful window.
  Exec(ExpandConstant('{cmd}'),
    '/c tasklist /FI "IMAGENAME eq MmfWinBridge.exe" 2>nul | findstr /i "MmfWinBridge.exe"',
    '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  if ResultCode = 0 then
  begin
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM MmfWinBridge.exe /T', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Exec('powershell.exe',
      '-NoProfile -NonInteractive -Command "Stop-Process -Name MmfWinBridge -Force -ErrorAction SilentlyContinue"',
      '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;

  for I := 1 to 10 do
  begin
    StillRunning := False;
    Exec(ExpandConstant('{cmd}'),
      '/c tasklist /FI "IMAGENAME eq MmfWinBridge.exe" 2>nul | findstr /i "MmfWinBridge.exe"',
      '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    if ResultCode = 0 then
      StillRunning := True;

    if not StillRunning then
      break;

    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM MmfWinBridge.exe /T', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Sleep(300);
  end;

  if IsAtInstallStep then
  begin
    UnlockAllMmfBinaries(ExpandConstant('{app}'));
  end;
end;

function InitializeSetup(): Boolean;
begin
  KillMmf(False);
  Result := True;
end;

// Removes stale per-user installs and duplicate Uninstall/Run entries when
// installing All-Users as Administrator. Never touches %APPDATA%\MacMouseFix.
procedure CleanupStalePerUserInstalls();
var
  UsersRoot: string;
  AppDir: string;
  FindRec: TFindRec;
  ProfileName: string;
  ProfileDir: string;
  PerUserDir: string;
  StartMenuDir: string;
  DesktopLink: string;
  RunVal: string;
begin
  if not IsAdminInstallMode() then
    Exit;

  RegDeleteKeyIncludingSubkeys(
    HKCU,
    'Software\Microsoft\Windows\CurrentVersion\Uninstall\{6D4E9F72-3C8A-4B5E-9F12-7A4C8E2B1D50}_is1'
  );
  if not IsSystemContext() then
  begin
    if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'MacMouseFix', RunVal) then
    begin
      if Pos('\appdata\local\programs\mac mouse fix\', Lowercase(RunVal)) > 0 then
        RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'MacMouseFix');
    end;
  end;

  UsersRoot := ExpandConstant('{sd}\Users');
  if not DirExists(UsersRoot) then
    UsersRoot := 'C:\Users';
  if not DirExists(UsersRoot) then
    Exit;

  AppDir := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));

  if FindFirst(UsersRoot + '\*', FindRec) then
  begin
    repeat
      if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
      begin
        ProfileName := Uppercase(FindRec.Name);
        if (FindRec.Name <> '.') and (FindRec.Name <> '..') and
           (ProfileName <> 'PUBLIC') and (ProfileName <> 'DEFAULT') and
           (ProfileName <> 'DEFAULT USER') and (ProfileName <> 'ALL USERS') then
        begin
          ProfileDir := UsersRoot + '\' + FindRec.Name;
          PerUserDir := ProfileDir + '\AppData\Local\Programs\Mac Mouse Fix';
          if DirExists(PerUserDir) and
             (CompareText(RemoveBackslashUnlessRoot(PerUserDir), AppDir) <> 0) then
          begin
            UnlockAllMmfBinaries(PerUserDir);
            DelTree(PerUserDir, True, True, True);
          end;

          StartMenuDir := ProfileDir + '\AppData\Roaming\Microsoft\Windows\Start Menu\Programs';
          if FileExists(StartMenuDir + '\Mac Mouse Fix.lnk') then
            DeleteFile(StartMenuDir + '\Mac Mouse Fix.lnk');
          if DirExists(StartMenuDir + '\Mac Mouse Fix') then
            DelTree(StartMenuDir + '\Mac Mouse Fix', True, True, True);

          DesktopLink := ProfileDir + '\Desktop\Mac Mouse Fix.lnk';
          if FileExists(DesktopLink) then
            DeleteFile(DesktopLink);
        end;
      end;
    until not FindNext(FindRec);
    FindClose(FindRec);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
  AppDir: string;
  ExePath: string;
  DriverScript: string;
  LaunchArgs: string;
begin
  if CurStep = ssInstall then
  begin
    KillMmf(True);
  end;

  if CurStep = ssPostInstall then
  begin
    AppDir := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
    ExePath := AppDir + '\MmfWinBridge.exe';
    DriverScript := AppDir + '\install_driver.ps1';

    CleanupOldBinaries(AppDir);

    if IsAdminInstallMode() then
    begin
      CleanupOldBinaries(ExpandConstant('{localappdata}') + '\Programs\Mac Mouse Fix');
      CleanupStalePerUserInstalls();
    end;

    // Startup registration (autostart task)
    if WizardIsTaskSelected('autostart') then
    begin
      if IsAdminInstallMode() then
      begin
        RegWriteStringValue(
          HKLM,
          'Software\Microsoft\Windows\CurrentVersion\Run',
          'MacMouseFix',
          '"' + ExePath + '" --run'
        );
        if not IsSystemContext() then
          RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'MacMouseFix');
      end
      else if not IsSystemContext() then
      begin
        RegWriteStringValue(
          HKCU,
          'Software\Microsoft\Windows\CurrentVersion\Run',
          'MacMouseFix',
          '"' + ExePath + '" --run'
        );
      end;
    end;

    // Sanctioned 1:1 Virtual Precision Touchpad driver setup.
    // On Win11 24H2+/25H2+, Zero-Driver SyntheticTouchpad activates automatically
    // with no driver install. Signed usbip2_ude is optional (works with Secure Boot
    // ON and Test Mode OFF). Legacy MmfVhfPtp remains optional and never forces Test Mode.
    if IsAdminInstallMode() then
    begin
      if WizardIsTaskSelected('installusbip') and FileExists(AppDir + '\install_usbip_driver.ps1') then
      begin
        Exec('powershell.exe',
          '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + AppDir + '\install_usbip_driver.ps1" -AppDir "' + AppDir + '" -Silent',
          AppDir, SW_HIDE, ewWaitUntilTerminated, ResultCode);
        if (ResultCode = 0) and (not IsSystemContext()) then
        begin
          ForceDirectories(ExpandConstant('{userappdata}\MacMouseFix'));
          SetIniString('global', 'PtpBackend', 'usbip', ExpandConstant('{userappdata}\MacMouseFix\config.ini'));
        end;
      end;

      if FileExists(DriverScript) then
      begin
        if WizardIsTaskSelected('installdriver') then
        begin
          Exec('powershell.exe',
            '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + DriverScript + '" -AppDir "' + AppDir + '" -Silent',
            AppDir, SW_HIDE, ewWaitUntilTerminated, ResultCode);
          if (ResultCode = 0) and (not IsSystemContext()) then
          begin
            ForceDirectories(ExpandConstant('{userappdata}\MacMouseFix'));
            SetIniString('global', 'PtpBackend', 'vhf', ExpandConstant('{userappdata}\MacMouseFix\config.ini'));
          end;
        end
        else if WizardIsTaskSelected('enabletestmode') then
        begin
          Exec('powershell.exe',
            '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + DriverScript + '" -AppDir "' + AppDir + '" -EnableTestMode -Silent',
            AppDir, SW_HIDE, ewWaitUntilTerminated, ResultCode);
        end;
      end;
    end;

    // Launch app in user session unless running in SYSTEM context or --no-launch
    if (not IsSystemContext()) and (not HasNoLaunchParam()) and FileExists(ExePath) then
    begin
      if WizardSilent() then
        LaunchArgs := '--run'
      else
        LaunchArgs := '--run --open-settings';

      if IsAdminInstallMode() then
      begin
        if not ExecAsOriginalUser(ExePath, LaunchArgs, AppDir, SW_SHOWNORMAL, ewNoWait, ResultCode) then
          Exec(ExePath, LaunchArgs, AppDir, SW_SHOWNORMAL, ewNoWait, ResultCode);
      end
      else
      begin
        Exec(ExePath, LaunchArgs, AppDir, SW_SHOWNORMAL, ewNoWait, ResultCode);
      end;
    end;
  end;
end;

procedure DeleteRunValueIfMatchesAppDir(const RootKey: Integer; const AppDir: string);
var
  RunVal: string;
  AppDirWithSlash: string;
begin
  if RegQueryStringValue(RootKey, 'Software\Microsoft\Windows\CurrentVersion\Run', 'MacMouseFix', RunVal) then
  begin
    if AppDir = '' then Exit;
    AppDirWithSlash := Lowercase(AddBackslash(AppDir));
    if Pos(AppDirWithSlash, Lowercase(RunVal)) > 0 then
    begin
      RegDeleteValue(RootKey, 'Software\Microsoft\Windows\CurrentVersion\Run', 'MacMouseFix');
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
  AppDir: string;
  UninstallScript: string;
begin
  if CurUninstallStep = usUninstall then
  begin
    AppDir := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
    UninstallScript := AppDir + '\uninstall_driver.ps1';

    KillMmf(True);

    if not IsSystemContext() then
      DeleteRunValueIfMatchesAppDir(HKCU, AppDir);

    if IsAdminInstallMode() then
    begin
      DeleteRunValueIfMatchesAppDir(HKLM, AppDir);
      RegDeleteValue(HKLM64, 'Software\Microsoft\Windows\CurrentVersion\RunOnce', 'MacMouseFixDriverSetup');
      if FileExists(UninstallScript) then
      begin
        Exec('powershell.exe',
          '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + UninstallScript + '" -AppDir "' + AppDir + '" -Silent',
          AppDir, SW_HIDE, ewWaitUntilTerminated, ResultCode);
      end;
    end;

    CleanupOldBinaries(AppDir);
  end;
end;
