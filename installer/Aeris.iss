; Aeris 2.0 Unified Installer (Inno Setup 6)
; Bundles Aeris.App (WPF Liquid Glass UI), Aeris.Service (WinUSB + usbip-win2 HCI/L2CAP proxy),
; Aeris.Recovery (standalone Bluetooth recovery utility), and verified USBip-0.9.8.1-x64.exe.
; Licensed under GNU GPL-3.0. Service architecture & installer flow adapted from WPods v0.4.5.

#define MyAppName "Aeris"
#define MyAppVersion "2.2.0"
#define MyAppPublisher "Aeris"
#define MyAppExeName "Aeris.exe"
#define UsbIpInstaller "USBip-0.9.8.1-x64.exe"
#define UsbIpSha256 "38cad6d4432b52d5bb9409d9ad03b72fdffc4ada4cd3a48fbeca1a2752a8518a"

[Setup]
AppId={{8D7E4A21-6C9F-4B5A-9A2E-5F8A7B3C2D10}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
PrivilegesRequired=admin
OutputDir=..\dist
OutputBaseFilename=Aeris-Setup
SetupIconFile=..\src\Aeris.App\Assets\AppIcon\Aeris.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
LicenseFile=..\LICENSE
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartIfNeededByRun=no

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
russian.RecoveryShortcut=Восстановление Bluetooth (Aeris)
english.RecoveryShortcut=Restore Bluetooth Driver (Aeris)
russian.LaunchAfterSetup=Запустить Aeris после установки
english.LaunchAfterSetup=Launch Aeris after setup
russian.DesktopIcon=Создать ярлык на рабочем столе
english.DesktopIcon=Create a desktop shortcut
russian.BtPageTitle=Настройка Bluetooth-адаптера
english.BtPageTitle=Bluetooth Adapter Configuration
russian.BtPageSubTitle=Безопасное подключение управления AirPods без отключения Secure Boot
english.BtPageSubTitle=Secure AirPods control without disabling Secure Boot
russian.BtPageBody=Для полноценного управления AirPods (шумоподавление, прозрачность, адаптивный режим, точный заряд и синхронизация с нажатиями на наушниках) Aeris использует встроенный драйвер Microsoft WinUSB и подписанный компонент usbip-win2 0.9.8.1.%n%n• Secure Boot остаётся включённым, Test Signing Mode не требуется.%n• Все ваши Bluetooth-устройства (мыши, клавиатуры, колонки, наушники) продолжат работать через штатный драйвер Windows.%n• Сведения об исходном драйвере адаптера автоматически сохраняются в резервную копию.%n• При ошибке запуска (3 сбоя) или при удалении программы исходный драйвер возвращается автоматически.%n• В меню «Пуск» будет добавлена утилита «Восстановление Bluetooth (Aeris)».
english.BtPageBody=To enable native AirPods control (Noise Cancellation, Transparency, Adaptive Audio, exact battery, and stem press sync), Aeris uses Microsoft's built-in WinUSB driver together with signed usbip-win2 0.9.8.1.%n%n• Secure Boot stays ON; Test Signing Mode is never enabled.%n• All Bluetooth devices (mice, keyboards, speakers, headsets) continue working through Windows' native Bluetooth driver.%n• Your original Bluetooth adapter configuration is backed up automatically.%n• A 3-failure Guard and uninstaller automatically restore the original driver.%n• A standalone "Restore Bluetooth Driver (Aeris)" utility is installed in the Start Menu.
russian.BtConsentCheck=Я понимаю и согласен настроить Bluetooth-адаптер для работы Aeris
english.BtConsentCheck=I understand and consent to configuring the Bluetooth adapter for Aeris
russian.ErrSha256=Ошибка проверки целостности (SHA-256) пакета usbip-win2 0.9.8.1. Установка прервана.
english.ErrSha256=Integrity check (SHA-256) failed for usbip-win2 0.9.8.1. Installation aborted.
russian.ErrUsbIp=Не удалось установить подписанный компонент usbip-win2 (код %1). Установка службы пропущена; адаптер Bluetooth не изменён.
english.ErrUsbIp=Failed to install signed usbip-win2 component (exit code %1). Service setup skipped; Bluetooth adapter unchanged.
russian.ErrService=Не удалось настроить службу AerisService (код %1). Выполнен автоматический откат на исходный драйвер Bluetooth.
english.ErrService=Failed to configure AerisService (exit code %1). Automatic rollback to the native Bluetooth driver was performed.
russian.StatusUsbIp=Установка подписанного компонента usbip-win2 0.9.8.1...
english.StatusUsbIp=Installing signed usbip-win2 0.9.8.1 component...
russian.StatusService=Регистрация фоновой службы AerisService...
english.StatusService=Registering AerisService background service...

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; Main WPF application (self-contained .NET 8 x64)
Source: "..\.build\stage\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; Background LocalSystem service + standalone Bluetooth Recovery utility (shared .NET 10 x64 runtime folder)
Source: "..\.build\stage\service\*"; DestDir: "{app}\service"; Flags: ignoreversion recursesubdirs createallsubdirs
; License & third-party notices
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD_PARTY_NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
; Verified signed usbip-win2 0.9.8.1 installer (extracted to temp only if needed)
Source: "..\.build\deps\{#UsbIpInstaller}"; DestDir: "{tmp}"; Flags: deleteafterinstall

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\{cm:RecoveryShortcut}"; Filename: "{app}\service\Aeris.Recovery.exe"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchAfterSetup}"; Flags: nowait postinstall skipifsilent; Check: not NeedsRebootAfterInstall

[Code]
var
  ConsentPage: TWizardPage;
  ConsentCheck: TNewCheckBox;
  UsbIpInstalledThisRun: Boolean;
  SetupRestartRequired: Boolean;

function NeedsRebootAfterInstall: Boolean;
begin
  Result := SetupRestartRequired;
end;

function NeedRestart(): Boolean;
begin
  Result := SetupRestartRequired;
end;

procedure UpdateConsentNextButton(Sender: TObject);
begin
  if WizardForm.CurPageID = ConsentPage.ID then
    WizardForm.NextButton.Enabled := ConsentCheck.Checked;
end;

procedure InitializeWizard;
var
  InfoText: TNewStaticText;
begin
  UsbIpInstalledThisRun := False;
  SetupRestartRequired := False;

  ConsentPage := CreateCustomPage(
    wpSelectDir,
    ExpandConstant('{cm:BtPageTitle}'),
    ExpandConstant('{cm:BtPageSubTitle}')
  );

  InfoText := TNewStaticText.Create(ConsentPage);
  InfoText.Parent := ConsentPage.Surface;
  InfoText.Left := 0;
  InfoText.Top := 0;
  InfoText.Width := ConsentPage.SurfaceWidth;
  InfoText.WordWrap := True;
  InfoText.AutoSize := True;
  InfoText.Caption := ExpandConstant('{cm:BtPageBody}');

  ConsentCheck := TNewCheckBox.Create(ConsentPage);
  ConsentCheck.Parent := ConsentPage.Surface;
  ConsentCheck.Left := 0;
  ConsentCheck.Top := InfoText.Top + InfoText.Height + ScaleY(16);
  ConsentCheck.Width := ConsentPage.SurfaceWidth;
  ConsentCheck.Height := ScaleY(24);
  ConsentCheck.Caption := ExpandConstant('{cm:BtConsentCheck}');
  ConsentCheck.Checked := False;
  ConsentCheck.OnClick := @UpdateConsentNextButton;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = ConsentPage.ID then
    WizardForm.NextButton.Enabled := ConsentCheck.Checked;
end;

function IsUsbIpCurrent: Boolean;
var
  UsbIpExe: String;
  MS, LS: Cardinal;
  Major, Minor, Rev, Build: Word;
begin
  Result := False;
  UsbIpExe := ExpandConstant('{commonpf}\USBip\usbip.exe');
  if not FileExists(UsbIpExe) then
    Exit;

  if GetVersionNumbers(UsbIpExe, MS, LS) then
  begin
    Major := MS shr 16;
    Minor := MS and $FFFF;
    Rev := LS shr 16;
    Build := LS and $FFFF;
    // Require usbip-win2 >= 0.9.8.0 (contains PFN_LIST_CORRUPT low-latency receive-mode fix)
    if (Major > 0) or ((Major = 0) and (Minor > 9)) or ((Major = 0) and (Minor = 9) and (Rev >= 8)) then
      Result := True;
  end;
end;

function FindUsbIpUninstallString(var UninstallCmd: String): Boolean;
var
  SubKeys: TArrayOfString;
  I: Integer;
  KeyPath, DisplayName: String;
begin
  Result := False;
  UninstallCmd := '';
  if RegGetSubkeyNames(HKLM, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall', SubKeys) then
  begin
    for I := 0 to GetArrayLength(SubKeys) - 1 do
    begin
      KeyPath := 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\' + SubKeys[I];
      if RegQueryStringValue(HKLM, KeyPath, 'DisplayName', DisplayName) then
      begin
        if Pos('USBip', DisplayName) > 0 then
        begin
          if RegQueryStringValue(HKLM, KeyPath, 'UninstallString', UninstallCmd) then
          begin
            Result := True;
            Exit;
          end;
        end;
      end;
    end;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
  ExistingService: String;
begin
  Result := '';
  // Close running Aeris GUI cleanly before overwriting files
  Exec('taskkill.exe', '/F /IM {#MyAppExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);

  // Stop existing AerisService keeping adapter intact during upgrade
  ExistingService := ExpandConstant('{app}\service\Aeris.Service.exe');
  if FileExists(ExistingService) then
    Exec(ExistingService, '--stop', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  UsbIpPath, ActualHash, ServiceExe, InstallArgs: String;
  ResultCode, RollbackCode: Integer;
begin
  if CurStep <> ssPostInstall then
    Exit;

  ServiceExe := ExpandConstant('{app}\service\Aeris.Service.exe');

  // 1. Install signed usbip-win2 0.9.8.1 if missing or older than 0.9.8.0
  if not IsUsbIpCurrent then
  begin
    UsbIpPath := ExpandConstant('{tmp}\{#UsbIpInstaller}');
    ActualHash := Lowercase(GetSHA256OfFile(UsbIpPath));
    if ActualHash <> '{#UsbIpSha256}' then
    begin
      MsgBox(ExpandConstant('{cm:ErrSha256}'), mbCriticalError, MB_OK);
      Exit;
    end;

    WizardForm.StatusLabel.Caption := ExpandConstant('{cm:StatusUsbIp}');
    if (not Exec(UsbIpPath, '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /MERGETASKS="!desktopicon"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode)) or (ResultCode <> 0) then
    begin
      MsgBox(FmtMessage(ExpandConstant('{cm:ErrUsbIp}'), [IntToStr(ResultCode)]), mbError, MB_OK);
      Exit;
    end;

    UsbIpInstalledThisRun := True;
    SetupRestartRequired := True;
    RegWriteDWordValue(HKLM, 'SOFTWARE\Aeris\Setup', 'UsbipInstalledByAeris', 1);
  end;

  // 2. Register AerisService (--no-start when reboot is required for newly installed usbip2_ude driver)
  WizardForm.StatusLabel.Caption := ExpandConstant('{cm:StatusService}');
  if SetupRestartRequired then
    InstallArgs := '--install --no-start'
  else
    InstallArgs := '--install';

  if (not Exec(ServiceExe, InstallArgs, '', SW_HIDE, ewWaitUntilTerminated, ResultCode)) or (ResultCode <> 0) then
  begin
    // Automatic safety rollback: remove service and restore native Bluetooth driver immediately
    Exec(ServiceExe, '--uninstall', '', SW_HIDE, ewWaitUntilTerminated, RollbackCode);
    Exec(ServiceExe, '--restore-native', '', SW_HIDE, ewWaitUntilTerminated, RollbackCode);
    MsgBox(FmtMessage(ExpandConstant('{cm:ErrService}'), [IntToStr(ResultCode)]), mbError, MB_OK);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ServiceExe, UsbIpUninst: String;
  ResultCode: Integer;
  InstalledByAeris: Cardinal;
begin
  if CurUninstallStep <> usUninstall then
    Exit;

  Exec('taskkill.exe', '/F /IM {#MyAppExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);

  ServiceExe := ExpandConstant('{app}\service\Aeris.Service.exe');
  if FileExists(ServiceExe) then
  begin
    if (not Exec(ServiceExe, '--uninstall', '', SW_HIDE, ewWaitUntilTerminated, ResultCode)) or (ResultCode <> 0) then
      Exec(ServiceExe, '--restore-native', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;

  // Remove usbip-win2 only if Aeris installed it
  if RegQueryDWordValue(HKLM, 'SOFTWARE\Aeris\Setup', 'UsbipInstalledByAeris', InstalledByAeris) and (InstalledByAeris = 1) then
  begin
    if FindUsbIpUninstallString(UsbIpUninst) then
    begin
      UsbIpUninst := RemoveQuotes(UsbIpUninst);
      Exec(UsbIpUninst, '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    end;
  end;

  if FileExists(ServiceExe) then
    Exec(ServiceExe, '--replug', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);

  RegDeleteKeyIncludingSubkeys(HKLM, 'SOFTWARE\Aeris\Setup');
end;
