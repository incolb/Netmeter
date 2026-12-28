; NetMeter 2.0.0 - Inno Setup skripti

#ifndef MyAppVersion
  #define MyAppVersion "2.0.0"
#endif
#define MyAppName "NetMeter"
#define MyAppExe  "NetMeter.exe"
#define MyServiceExe "NetMeter.Service.exe"

[Setup]
AppId={{B3E1A1C4-6F0B-4E57-9B7A-2D8C5F3A9E11}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher=NetMeter
VersionInfoDescription=NetMeter Installer
DefaultDirName={autopf}\{#MyAppName}
DisableWelcomePage=yes
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
DisableFinishedPage=yes
ShowLanguageDialog=no
LanguageDetectionMethod=uilanguage
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir=..\dist
OutputBaseFilename=NetMeter-Installer
SetupIconFile=installer.ico
UninstallDisplayIcon={app}\{#MyAppExe}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
AppMutex=NetMeter.SingleInstance
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "TrafficMonitor"; Flags: dontcreatekey deletevalue
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "NetMeter"; Flags: dontcreatekey deletevalue

[Run]
Filename: "{sys}\icacls.exe"; Parameters: """{commonappdata}\{#MyAppName}"" /grant *S-1-5-11:(OI)(CI)M /T /Q"; Flags: runhidden
Filename: "{sys}\sc.exe"; Parameters: "create NetMeter binPath= ""{app}\{#MyServiceExe}"" start= auto DisplayName= ""NetMeter Service"""; Flags: runhidden
Filename: "{sys}\sc.exe"; Parameters: "config NetMeter binPath= ""{app}\{#MyServiceExe}"" start= auto"; Flags: runhidden
Filename: "{sys}\sc.exe"; Parameters: "description NetMeter ""NetMeter real-time network monitor, limiter and DNS shield service"""; Flags: runhidden
Filename: "{sys}\sc.exe"; Parameters: "failure NetMeter reset= 86400 actions= restart/5000/restart/15000/restart/30000"; Flags: runhidden
Filename: "{sys}\sc.exe"; Parameters: "start NetMeter"; Flags: runhidden
Filename: "{sys}\cmd.exe"; Parameters: "/C timeout /T 2 /NOBREAK > NUL"; Flags: runhidden
Filename: "{app}\{#MyAppExe}"; Parameters: "--enable-autostart"; Flags: nowait runasoriginaluser

[UninstallRun]
Filename: "{sys}\sc.exe"; Parameters: "stop NetMeter"; Flags: runhidden; RunOnceId: "StopNetMeterSvc"
Filename: "{sys}\sc.exe"; Parameters: "delete NetMeter"; Flags: runhidden; RunOnceId: "DelNetMeterSvc"
Filename: "{sys}\sc.exe"; Parameters: "stop WinDivert"; Flags: runhidden; RunOnceId: "StopWinDivert"
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM {#MyAppExe}"; Flags: runhidden; RunOnceId: "KillNetMeter"
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM {#MyServiceExe}"; Flags: runhidden; RunOnceId: "KillNetMeterSvc"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""NetMeter"" /F"; Flags: runhidden; RunOnceId: "DelTask"
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -Command ""Get-NetFirewallRule -DisplayName 'NetMeter-Block-*' -ErrorAction SilentlyContinue | Remove-NetFirewallRule; Get-NetQosPolicy -PolicyStore ActiveStore -ErrorAction SilentlyContinue | Where-Object {{ $_.Name -like 'NetMeter-Cap-*' }} | Remove-NetQosPolicy -PolicyStore ActiveStore -Confirm:$false"""; Flags: runhidden; RunOnceId: "CleanRules"

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\sc.exe'), 'stop NetMeter', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec(ExpandConstant('{sys}\sc.exe'), 'stop WinDivert', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM NetMeter.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM NetMeter.Service.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  ForceDirectories(ExpandConstant('{commonappdata}\NetMeter'));
  Sleep(500);
  Result := '';
end;
