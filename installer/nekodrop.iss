; nekodrop setup (Inno Setup 6). Built by scripts\build-installer.ps1 from build\stage.
; One exe installs everything: the client and service (self-contained, no .NET
; needed), the user-mode radio, awdld + Wintun, the AirDrop engine with its own
; Python, the register-proxy driver, TAP-Windows, firewall rules and the service.
#define AppVersion "2.7.5-beta-1"
; Module packages built by scripts\build-installer.ps1 (file names and SHA-256):
; optional modules with files are downloaded from this version's release.
#define ModulesIss AddBackslash(SourcePath) + "..\build\modules\modules.iss"
#if FileExists(ModulesIss)
  #include ModulesIss
#endif

[Setup]
AppId={{6C1F2E7A-4B8E-4E57-9C61-5E2B1D0A9F31}
AppName=nekodrop
AppVersion={#AppVersion}
AppPublisher=nekodrop project
DefaultDirName={autopf}\nekodrop
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputBaseFilename=nekodrop-{#AppVersion}-setup
OutputDir=..\build
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
SetupIconFile=../app/assets/nekodrop.ico
UninstallDisplayIcon={app}\nekodrop.exe
CloseApplications=yes
; [Run] starts the new version in the chosen mode; do not let Setup restart
; the old copy separately (it would not know the chosen mode).
RestartApplications=no

[Languages]
Name: "zh"; MessagesFile: "ChineseSimplified.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "zht"; MessagesFile: "ChineseTraditional.isl"
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "ko"; MessagesFile: "compiler:Languages\Korean.isl"
Name: "ja"; MessagesFile: "compiler:Languages\Japanese.isl"

[CustomMessages]
TypeStandard=Standard: AirDrop only
zh.TypeStandard=标准：仅 AirDrop
TypeFull=Everything
zh.TypeFull=全部模块
TypeCustom=Custom
zh.TypeCustom=自定义
CompCore=AirDrop (required: radio, AWDL, Apple ID, Explorer menu, Wi-Fi)
zh.CompCore=AirDrop（必装：网卡驱动、AWDL、Apple ID、右键菜单、Wi-Fi）
CompProtocols=Protocols
zh.CompProtocols=协议
CompQuickShare=Quick Share (Android, Windows Nearby Share)
zh.CompQuickShare=Quick Share（安卓 / Windows 附近共享）
CompHuawei=Huawei Share
zh.CompHuawei=华为分享
CompXiaomi=Xiaomi Share (experimental)
zh.CompXiaomi=小米互传（实验性）
CompLocalSend=LocalSend
zh.CompLocalSend=LocalSend
CompMta=Mutual Transmission Alliance (experimental)
zh.CompMta=互传联盟（实验性）
CompRelay=Relay between protocols
zh.CompRelay=协议间转发
CompLook=Interface
zh.CompLook=界面
CompInteg=Integrations
zh.CompInteg=联动
CompThemes=Theme manager and themes
zh.CompThemes=主题管理器和主题
CompDragFloat=Floating drop window while dragging files
zh.CompDragFloat=拖拽文件时的悬浮窗
CompFinder=Finder-style window
zh.CompFinder=访达风格窗口
CompViews=Device views (one or more)
zh.CompViews=设备视图（可多选）
CompRadar=Radar
zh.CompRadar=雷达
CompList=List
zh.CompList=列表
CompGrid=Grid
zh.CompGrid=网格
CompClash=Clash TUN: follow nekodrop Wi-Fi
zh.CompClash=Clash TUN：自动跟随 nekodrop 的 Wi-Fi
NeedView=Choose at least one device view.
DownloadingModule=Downloading %1…
zh.DownloadingModule=正在下载 %1…
DownloadFailed=These modules could not be downloaded, so they were not added or updated this time: %1%n%nRun the setup again later, or add them in nekodrop's plugin store.
zh.DownloadFailed=以下模块下载失败，这次没有安装或更新：%1%n%n可以稍后重新运行安装程序，或在 nekodrop 的插件商店里加装。
zh.NeedView=请至少选择一种设备视图。
ServiceDisabled=nekodrop was updated. AirDrop is paused because its Windows service is disabled.%n%nTo use it again, set nekodrop AirDrop to Automatic and start it in Windows Services.
zh.ServiceDisabled=nekodrop 已更新。Windows 服务仍处于禁用状态，AirDrop 暂停使用。%n%n如需恢复，请在 Windows「服务」中把 nekodrop AirDrop 的启动类型改为「自动」并启动。
zht.ServiceDisabled=nekodrop 已更新。Windows 服務仍處於停用狀態，AirDrop 暫停使用。%n%n如需恢復，請在 Windows「服務」中把 nekodrop AirDrop 的啟動類型改為「自動」並啟動。
zh.Installing=正在安装驱动、TAP 网卡、防火墙规则和 nekodrop 服务（约需 1 分钟）…
en.Installing=Installing the driver, TAP adapter, firewall rules and the nekodrop service (about a minute)…
zh.Failed=nekodrop 的系统组件没有装好：%n%n%1%n%n完整日志：%2
en.Failed=nekodrop's system parts did not install:%n%n%1%n%nFull log: %2
zh.StartNow=启动 nekodrop
en.StartNow=Start nekodrop
zh.Desktop=创建桌面快捷方式
en.Desktop=Create a desktop shortcut
zh.ClashEgress=TUN 模式下自动选择 Clash 出站网卡（需要时启用）
en.ClashEgress=Follow nekodrop Wi-Fi in Clash clients (optional for TUN)
zht.Installing=正在安裝驅動程式、TAP 網路介面、防火牆規則及 nekodrop 服務（約需 1 分鐘）…
zht.Failed=無法安裝 nekodrop 的系統元件：%n%n%1%n%n完整記錄：%2
zht.StartNow=啟動 nekodrop
zht.Desktop=建立桌面捷徑
zht.ClashEgress=TUN 模式下自動選擇 Clash 出站網路介面（需要時啟用）
fr.Installing=Installation du pilote, de l’adaptateur TAP, des règles du pare-feu et du service nekodrop (environ une minute)…
fr.Failed=Impossible d’installer les composants système de nekodrop :%n%n%1%n%nJournal complet : %2
fr.StartNow=Lancer nekodrop
fr.Desktop=Créer un raccourci sur le bureau
fr.ClashEgress=Suivre le Wi-Fi de nekodrop dans Clash (option pour TUN)
es.Installing=Instalando el controlador, el adaptador TAP, las reglas del firewall y el servicio de nekodrop (aprox. un minuto)…
es.Failed=No se pudieron instalar los componentes del sistema de nekodrop:%n%n%1%n%nRegistro completo: %2
es.StartNow=Iniciar nekodrop
es.Desktop=Crear un acceso directo en el escritorio
es.ClashEgress=Seguir el Wi-Fi de nekodrop en Clash (opcional para TUN)
ko.Installing=드라이버, TAP 어댑터, 방화벽 규칙 및 nekodrop 서비스를 설치하는 중입니다(약 1분 소요)…
ko.Failed=nekodrop 시스템 구성 요소를 설치하지 못했습니다.%n%n%1%n%n전체 로그: %2
ko.StartNow=nekodrop 실행
ko.Desktop=바탕 화면 바로 가기 만들기
ko.ClashEgress=Clash에서 nekodrop Wi-Fi 자동 선택 (TUN 사용 시 선택 사항)
ja.Installing=ドライバー、TAP アダプター、ファイアウォール規則、nekodrop サービスをインストールしています（約 1 分）…
ja.Failed=nekodrop のシステムコンポーネントをインストールできませんでした。%n%n%1%n%n完全なログ：%2
ja.StartNow=nekodrop を起動
ja.Desktop=デスクトップにショートカットを作成
ja.ClashEgress=Clash で nekodrop の Wi-Fi に追従（TUN 利用時のオプション）

[Types]
Name: "standard"; Description: "{cm:TypeStandard}"
Name: "full"; Description: "{cm:TypeFull}"
Name: "custom"; Description: "{cm:TypeCustom}"; Flags: iscustom

; The AirDrop core is always installed. Everything else is optional; running the
; same setup again shows the current choice, so modules can be added or removed
; (install.ps1 -Modules copies the chosen ones and deletes the rest).
[Components]
Name: "core"; Description: "{cm:CompCore}"; Types: standard full custom; Flags: fixed
Name: "proto"; Description: "{cm:CompProtocols}"; Types: full
Name: "proto\quickshare"; Description: "{cm:CompQuickShare}"; Types: full
Name: "proto\huaweishare"; Description: "{cm:CompHuawei}"; Types: full
Name: "proto\xiaomi"; Description: "{cm:CompXiaomi}"; Types: full
Name: "proto\localsend"; Description: "{cm:CompLocalSend}"; Types: full
Name: "proto\mta"; Description: "{cm:CompMta}"; Types: full
Name: "look"; Description: "{cm:CompLook}"; Types: standard full custom
Name: "look\themes"; Description: "{cm:CompThemes}"; Types: full
Name: "look\dragfloat"; Description: "{cm:CompDragFloat}"; Types: full
Name: "look\finder"; Description: "{cm:CompFinder}"; Types: full
Name: "look\views"; Description: "{cm:CompViews}"; Types: standard full custom
Name: "look\views\radar"; Description: "{cm:CompRadar}"; Types: standard full custom
Name: "look\views\list"; Description: "{cm:CompList}"; Types: full
Name: "look\views\grid"; Description: "{cm:CompGrid}"; Types: full
Name: "integ"; Description: "{cm:CompInteg}"
Name: "integ\relay"; Description: "{cm:CompRelay}"; Types: full
Name: "integ\clash"; Description: "{cm:CompClash}"

[Tasks]
Name: "desktop"; Description: "{cm:Desktop}"; Flags: unchecked

[Files]
Source: "..\build\stage\*"; DestDir: "{tmp}\nekodrop-stage"; Flags: recursesubdirs ignoreversion deleteafterinstall

[Icons]
; The AppUserModelID lets Windows show nekodrop's notifications under its own name.
Name: "{autoprograms}\nekodrop"; Filename: "{app}\nekodrop.exe"; AppUserModelID: "nekodrop.app"
Name: "{autodesktop}\nekodrop"; Filename: "{app}\nekodrop.exe"; AppUserModelID: "nekodrop.app"; Tasks: desktop
; One-click rollback: gives the Wi-Fi card back to Intel's driver (restore.ps1).
Name: "{autoprograms}\nekodrop - restore Windows Wi-Fi"; Filename: "{app}\restore.cmd"; IconFilename: "{sys}\netshell.dll"; IconIndex: 0
; Diagnostic report for bug reports: logs and system details, redacted (report.ps1).
Name: "{autoprograms}\nekodrop - diagnostic report"; Filename: "{app}\report.cmd"; IconFilename: "{sys}\imageres.dll"; IconIndex: 76
Name: "{autoprograms}\nekodrop - enable Clash TUN switching"; Filename: "{app}\nekodrop-flclash-link.exe"; Parameters: "--enable"; Components: integ\clash
Name: "{autoprograms}\nekodrop - disable Clash TUN switching"; Filename: "{app}\nekodrop-flclash-link.exe"; Parameters: "--disable"; Components: integ\clash

[Run]
; Started as the signed-in user: the first start registers the Explorer
; "用 nekodrop 发送" menu, Send To and the notification protocol for that user.
Filename: "{app}\nekodrop.exe"; Description: "{cm:StartNow}"; Flags: postinstall nowait skipifsilent runasoriginaluser; Check: ShouldLaunchClient

[UninstallRun]
Filename: "{app}\nekodrop-flclash-link.exe"; Parameters: "--disable"; Flags: waituntilterminated skipifdoesntexist runhidden; RunOnceId: "nekodrop-clashegress"
Filename: "{app}\nekodrop.exe"; Parameters: "--unregister"; Flags: waituntilterminated skipifdoesntexist runhidden; RunOnceId: "nekodrop-unregister"
; -Inno keeps the running uninstaller alive and lets Setup remove the shortcuts,
; the Add/Remove Programs entry and its own files after uninstall.ps1 returns.
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\uninstall.ps1"" -Target ""{app}"" -Inno"; \
  Flags: runhidden waituntilterminated; RunOnceId: "nekodrop-uninstall"

[Code]
var
  InstallFailed: Boolean;
  ServiceDisabled: Boolean;

function CommandLineHas(const Switch: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), Switch) = 0 then
      Result := True;
end;

const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{6C1F2E7A-4B8E-4E57-9C61-5E2B1D0A9F31}_is1';
  OptionalComponents = 'proto,proto\quickshare,proto\huaweishare,proto\xiaomi,proto\localsend,proto\mta,integ\relay,' +
    'look\themes,look\dragfloat,look\finder,look\views\radar,look\views\list,look\views\grid';

// Components as install.ps1 -Modules names (the last part of each name).
function ChosenModules: String;
var
  Names: TArrayOfString;
  I: Integer;
begin
  Names := ['proto\quickshare', 'proto\huaweishare', 'proto\xiaomi', 'proto\localsend', 'proto\mta', 'integ\relay',
            'look\themes', 'look\dragfloat', 'look\finder', 'look\views\radar', 'look\views\list', 'look\views\grid', 'integ\clash'];
  Result := '';
  for I := 0 to GetArrayLength(Names) - 1 do
    if WizardIsComponentSelected(Names[I]) then
    begin
      if Result <> '' then Result := Result + ',';
      Result := Result + ExtractFileName(Names[I]);
    end;
end;

// An update over a version from before modules (it recorded no components):
// keep everything it had, so nobody loses a protocol they were using. Setup
// remembers the choice from then on. /COMPONENTS on the command line still wins.
procedure InitializeWizard;
var
  Previous: String;
  Tasks: String;
begin
  if RegKeyExists(HKLM, UninstallKey) and
     not RegQueryStringValue(HKLM, UninstallKey, 'Inno Setup: Selected Components', Previous) and
     not CommandLineHas('/COMPONENTS') then
  begin
    Log('Earlier install without modules: selecting all of them.');
    WizardSelectComponents(OptionalComponents);
    // Clash TUN switching used to be a task; carry it over when it was on.
    if RegQueryStringValue(HKLM, UninstallKey, 'Inno Setup: Selected Tasks', Tasks) and
       (Pos('clashegress', Lowercase(Tasks)) > 0) then
      WizardSelectComponents('integ\clash');
  end;
end;

// Downloads a module package from this version's release into {tmp}: GitHub,
// then the mirrors the updater uses. The SHA-256 is built into this setup, so
// a mirror can only carry the bytes. False when every source failed.
function DownloadModule(const Component, FileName, Sha: String): Boolean;
var
  Sources: TArrayOfString;
  Url: String;
  I: Integer;
begin
  Result := False;
  Url := 'https://github.com/zheznanohana/nekodrop/releases/download/v{#AppVersion}/' + FileName;
  Sources := [Url, 'https://gh-proxy.com/' + Url, 'https://ghfast.top/' + Url];
  for I := 0 to GetArrayLength(Sources) - 1 do
  begin
    try
      WizardForm.PreparingLabel.Caption := FmtMessage(CustomMessage('DownloadingModule'), [ExtractFileName(Component)]);
      DownloadTemporaryFile(Sources[I], FileName, Sha, nil);
      Result := True;
      Exit;
    except
      Log(Format('Module download from %s failed: %s', [Sources[I], GetExceptionMessage]));
    end;
  end;
end;

// Before anything is installed (also when silent, as the updater runs it).
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Failed: String;
begin
  Result := '';
  Failed := '';
#ifdef Module_quickshare_File
  if WizardIsComponentSelected('proto\quickshare') and
     not DownloadModule('Quick Share', '{#Module_quickshare_File}', '{#Module_quickshare_Sha}') then
    Failed := Failed + ' Quick Share';
#endif
#ifdef Module_huaweishare_File
  if WizardIsComponentSelected('proto\huaweishare') and
     not DownloadModule('Huawei Share', '{#Module_huaweishare_File}', '{#Module_huaweishare_Sha}') then
    Failed := Failed + ' Huawei Share';
#endif
#ifdef Module_clash_File
  if WizardIsComponentSelected('integ\clash') and
     not DownloadModule('Clash TUN', '{#Module_clash_File}', '{#Module_clash_Sha}') then
    Failed := Failed + ' Clash';
#endif
  WizardForm.PreparingLabel.Caption := '';
  if Failed <> '' then
    SuppressibleMsgBox(FmtMessage(CustomMessage('DownloadFailed'), [Trim(Failed)]), mbInformation, MB_OK, IDOK);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = wpSelectComponents) and not WizardIsComponentSelected('look\views\radar') and
     not WizardIsComponentSelected('look\views\list') and not WizardIsComponentSelected('look\views\grid') then
  begin
    SuppressibleMsgBox(CustomMessage('NeedView'), mbError, MB_OK, IDOK);
    Result := False;
  end;
end;

function ShouldLaunchClient: Boolean;
begin
  Result := not InstallFailed and not ServiceDisabled;
end;

function GetCustomSetupExitCode: Integer;
begin
  if InstallFailed then
    Result := 1
  else
    Result := 0;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
  Lines: TArrayOfString;
  Err: String;
  LogPath: String;
  LaunchArgs: String;
  StartType: Cardinal;
  Watcher: String;
  WatcherCode: Integer;
  PowerShell: String;
  I: Integer;
begin
  if CurStep <> ssPostInstall then Exit;
  Watcher := ExpandConstant('{app}\nekodrop-flclash-link.exe');
  if FileExists(Watcher) then
    if (not ExecAsOriginalUser(Watcher, '--stop', ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, WatcherCode)) or
        (WatcherCode <> 0) then
      Log('Could not signal the previous Clash TUN watcher.');
  WizardForm.StatusLabel.Caption := CustomMessage('Installing');
  LogPath := ExpandConstant('{commonappdata}\nekodrop\install.log');
  // The files are copied by now, so the bar stood full and still for the half
  // minute or more the driver, TAP and service take, and looked stuck (#45):
  // let it run while install.ps1 works.
  WizardForm.ProgressGauge.Style := npbstMarquee;
  PowerShell := ExpandConstant('{win}\sysnative\WindowsPowerShell\v1.0\powershell.exe');
  if not FileExists(PowerShell) then
    PowerShell := ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe');
  try
    if not Exec(PowerShell,
        '-NoProfile -ExecutionPolicy Bypass -File "' + ExpandConstant('{tmp}\nekodrop-stage\install.ps1') +
        '" -Target "' + ExpandConstant('{app}') + '" -Modules "' + ChosenModules + '" -Packages "' + ExpandConstant('{tmp}') + '"',
        '', SW_HIDE, ewWaitUntilTerminated, Code) then
      Code := -1;
  finally
    WizardForm.ProgressGauge.Style := npbstNormal;
  end;
  if Code <> 0 then
  begin
    InstallFailed := True;
    // install.ps1 writes UTF-8 (with a BOM); LoadStringFromFile read it as ANSI,
    // which garbled Windows' own Chinese error text and showed the BOM as a stray character.
    Err := '';
    if LoadStringsFromFile(ExpandConstant('{commonappdata}\nekodrop\install-error.txt'), Lines) then
      for I := 0 to GetArrayLength(Lines) - 1 do
        Err := Err + Lines[I] + #13#10;
    Err := Trim(Err);
    if Err = '' then
      Err := 'install.ps1 exit code ' + IntToStr(Code);
    SuppressibleMsgBox(FmtMessage(CustomMessage('Failed'), [Err, LogPath]), mbError, MB_OK, IDOK);
  end
  else
  begin
    // Without the Clash module install.ps1 removed the watcher (stopped above).
    if WizardIsComponentSelected('integ\clash') and FileExists(Watcher) then
      if not ExecAsOriginalUser(Watcher, '--enable', ExpandConstant('{app}'), SW_HIDE, ewNoWait, Code) then
        Log(Format('Could not enable the Clash TUN watcher (error %d).', [Code]));
    // The Wi-Fi recovery script disables the service; keep it that way (#199).
    if RegQueryDWordValue(HKLM, 'SYSTEM\CurrentControlSet\Services\NekoDropService', 'Start', StartType) and
        (StartType = 4) then
    begin
      ServiceDisabled := True;
      Log('NekoDropService is disabled. Skipping client launch.');
      if not WizardSilent then
        SuppressibleMsgBox(CustomMessage('ServiceDisabled'), mbInformation, MB_OK, IDOK);
    end
    else if WizardSilent then
    begin
      // Non-postinstall [Run] entries execute before this hook copies the new client.
      LaunchArgs := '--background';
      if CommandLineHas('/SHOWAPP') then LaunchArgs := '';
      if not ExecAsOriginalUser(ExpandConstant('{app}\nekodrop.exe'), LaunchArgs,
          ExpandConstant('{app}'), SW_SHOWNORMAL, ewNoWait, Code) then
        Log(Format('Could not start the installed client (error %d).', [Code]));
    end;
  end;
end;
