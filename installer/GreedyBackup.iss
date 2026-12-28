; GreedyBackup — установщик Inno Setup 6
; Сборка: installer\build.ps1 (публикует службу и клиент в staging, затем вызывает ISCC)
; Результат: dist\GreedyBackup-Setup-<версия>.exe
; Установщик только раскладывает файлы клиента и службы. Служба регистрируется,
; запускается, останавливается и удаляется из клиента (раздел «Настройки → Служба»).

#ifndef MyAppVersion
  #define MyAppVersion "1.1.7"
#endif

#define MyAppName "GreedyBackup"
#define MyAppPublisher "GreedyBackup"
#define MyAppURL "https://github.com/sadcat1979/GreedyBackup"
#define MyAppExeName "GreedyBackup.Client.exe"
#define MyServiceExeName "GreedyBackup.Service.exe"

[Setup]
AppId={{8E7B4C52-3F2A-4C5E-9B6D-1A2F3C4D5E6F}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}/releases
VersionInfoVersion={#MyAppVersion}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=..\dist
OutputBaseFilename=GreedyBackup-Setup-{#MyAppVersion}
SetupIconFile=..\src\GreedyBackup.Client\Assets\app.ico
UninstallDisplayIcon={app}\Client\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
CloseApplications=yes
RestartApplications=no
AllowNoIcons=yes
; Автозапуск клиента пишется в HKCU пользователя, запустившего установку (тот же SID после UAC).
UsedUserAreasWarning=no

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
russian.TaskAutoStart=Запускать GreedyBackup при входе в систему (значок в области уведомлений)
russian.TaskDesktopIcon=Создать ярлык на рабочем столе
russian.LaunchProgram=Запустить GreedyBackup
russian.AdditionalIcons=Дополнительно:
russian.DataKeptNote=Данные службы (%ProgramData%\GreedyBackup) при удалении программы сохраняются.
english.TaskAutoStart=Start GreedyBackup at sign-in (notification area icon)
english.TaskDesktopIcon=Create a desktop shortcut
english.LaunchProgram=Launch GreedyBackup
english.AdditionalIcons=Additional:
english.DataKeptNote=Service data (%ProgramData%\GreedyBackup) is kept when the program is uninstalled.

[Tasks]
Name: "autostart"; Description: "{cm:TaskAutoStart}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "desktopicon"; Description: "{cm:TaskDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "staging\service\*"; DestDir: "{app}\Service"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "staging\client\*"; DestDir: "{app}\Client"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\third_party\7zip\7za.exe"; DestDir: "{app}\Service"; Flags: ignoreversion
Source: "..\third_party\7zip\License.txt"; DestDir: "{app}\Service"; Flags: ignoreversion
Source: "scripts\*.ps1"; DestDir: "{app}\scripts"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion isreadme
Source: "..\docs\THIRD_PARTY_LICENSES.md"; DestDir: "{app}\docs"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\Client\{#MyAppExeName}"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\Client\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "GreedyBackup"; ValueData: """{app}\Client\{#MyAppExeName}"""; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\Client\{#MyAppExeName}"; Description: "{cm:LaunchProgram}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\scripts\uninstall-service.ps1"""; RunOnceId: "GreedyBackupRemoveService"; Flags: runhidden waituntilterminated

[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    // Клиент может быть свёрнут в трей и не закрываться обычным WM_CLOSE.
    Exec('taskkill.exe', '/F /IM GreedyBackup.Client.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;
end;
