#define MyAppName "Anti-Gulag"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "AntiGulag"
#define MyAppExeName "AntiGulag.UI.exe"

[Setup]
AppId={{8E4A9D21-5C3B-4F1A-9E7D-2B6C8A1F4D90}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\AntiGulag
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
SetupIconFile=C:\Release\Staging\UI\Assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
OutputDir=C:\Release\Output
OutputBaseFilename=AntiGulag-Setup-v{#MyAppVersion}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Dirs]
Name: "{commonappdata}\AntiGulag"; Permissions: users-modify
Name: "{commonappdata}\AntiGulag\bin"; Permissions: users-modify

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
; Интерфейс WinUI 3 в C:\Program Files\AntiGulag
Source: "C:\Release\Staging\UI\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; Служба и ядра Xray / sing-box в C:\ProgramData\AntiGulag\bin
Source: "C:\Release\Staging\bin\*"; DestDir: "{commonappdata}\AntiGulag\bin"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\Assets\app.ico"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\Assets\app.ico"; Tasks: desktopicon

[Run]
Filename: "{sys}\icacls.exe"; Parameters: """{commonappdata}\AntiGulag"" /grant *S-1-5-32-545:(OI)(CI)M /T /Q"; Flags: runhidden waituntilterminated
; Регистрация и запуск фоновой службы Windows (работает в нулевой сессии без консольных окон и запросов UAC)
Filename: "{sys}\sc.exe"; Parameters: "create AntiGulagService binPath= ""{commonappdata}\AntiGulag\bin\AntiGulag.Service.exe"" start= auto DisplayName= ""AntiGulag VPN Service"""; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "description AntiGulagService ""Фоновая служба маршрутизации и туннелирования Анти-Гулаг"""; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "start AntiGulagService"; Flags: runhidden waituntilterminated
; Запуск окна приложения от имени текущего пользователя после установки
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
RunOnceId: "StopAntiGulagSvc"; Filename: "{sys}\sc.exe"; Parameters: "stop AntiGulagService"; Flags: runhidden waituntilterminated
RunOnceId: "KillAntiGulagProcs"; Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM AntiGulag.Service.exe /IM AntiGulag.UI.exe /IM xray.exe /IM sing-box.exe"; Flags: runhidden waituntilterminated
RunOnceId: "DeleteAntiGulagSvc"; Filename: "{sys}\sc.exe"; Parameters: "delete AntiGulagService"; Flags: runhidden waituntilterminated

[Code]
// Остановка службы и процессов перед установкой или обновлением поверх предыдущей версии
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\sc.exe'), 'stop AntiGulagService', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM AntiGulag.Service.exe /IM AntiGulag.UI.exe /IM xray.exe /IM sing-box.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(600);
  Exec(ExpandConstant('{sys}\sc.exe'), 'delete AntiGulagService', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Result := '';
end;