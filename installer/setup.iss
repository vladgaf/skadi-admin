; Установщик ученического клиента Skadi Admin.
; Сборка: iscc installer\setup.iss (из корня репозитория).
; Требует запуска от администратора, предлагает выбор пути (Program Files по
; умолчанию), регистрирует автозапуск, в конце предлагает перезагрузку.

#define AppVersion "0.0.8-beta"

[Setup]
AppId={{7A6C4E21-9F3B-4C5D-8E1A-2B3C4D5E6F70}
AppName=Skadi Admin
AppVersion={#AppVersion}
AppPublisher=Skadi
DefaultDirName={autopf}\SkadiAdmin
PrivilegesRequired=admin
OutputDir=..\release
OutputBaseFilename=SkadiAdmin-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\SkadiAdmin.exe
CloseApplications=yes

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Files]
Source: "..\release\SkadiAdmin\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion
Source: "Set-Firewall.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "Install-Autostart.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "Uninstall-Cleanup.ps1"; DestDir: "{app}"; Flags: ignoreversion

[Run]
; Правила брандмауэра (выключенные; включает агент) + probe-порт 5123.
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\Set-Firewall.ps1"""; Flags: runhidden waituntilterminated
; Автозапуск при входе любого пользователя с правами администратора.
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\Install-Autostart.ps1"""; Flags: runhidden waituntilterminated
; Первый запуск.
Filename: "{app}\SkadiAdmin.exe"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\Uninstall-Cleanup.ps1"""; Flags: runhidden waituntilterminated; RunOnceId: "SkadiCleanup"

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Code]
var
  RestartCode: Integer;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    if MsgBox('Установка Skadi Admin завершена.' #13#10 #13#10 +
              'Для применения всех ограничений рекомендуется перезагрузить компьютер.' #13#10 +
              'Перезагрузить сейчас?', mbConfirmation, MB_YESNO) = IDYES then
      Exec('shutdown.exe', '/r /t 15 /c "Skadi Admin: перезагрузка для завершения установки"',
           '', SW_HIDE, ewNoWait, RestartCode);
  end;
end;
