; Mountain — 单文件安装器（Inno Setup 6）
;
; 使用的输入是“未打包 + 自包含”的 dotnet publish 输出：
;   dotnet publish src\Mountain\Mountain.csproj -c Release -r win-x64 --self-contained true ^
;     -p:Platform=x64 -p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=true ^
;     -p:EnableMsixTooling=true -p:PublishTrimmed=false -p:PublishReadyToRun=false ^
;     -o dist\publish-unpackaged\win-x64-clean
; 然后用 Inno Setup 6 的 ISCC.exe 编译本脚本 → dist\Mountain-Setup-2.0.0-x64.exe
;
; 该安装器是 per-user 的（装到 %LOCALAPPDATA%\Programs\Mountain），不需要管理员；
; exe 未签名，首次下载运行时 Windows 会提示“未知发布者”，点“更多信息 → 仍要运行”即可。

#define MyAppName "Mountain"
#define MyAppVersion "2.0.0"
#define MyAppPublisher "River Side"
#define MyAppExeName "Mountain.exe"
#define PublishDir "..\dist\publish-unpackaged\win-x64-clean"

[Setup]
AppId={{6D8C06EB-5A59-4D63-9F49-6BCFA31D2C15}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppCopyright=Copyright (C) 2026 {#MyAppPublisher}
DefaultDirName={localappdata}\Programs\Mountain
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\dist
OutputBaseFilename=Mountain-Setup-2.0.0-x64
SetupIconFile=..\src\Mountain\Assets\AppIcon.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
DisableWelcomePage=no
AllowNoIcons=yes
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription={#MyAppName} Setup
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyAppVersion}
VersionInfoVersion=2.0.0.0

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb"

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent
; 应用内更新时用 /VERYSILENT ... /RELAUNCH=1 调用本安装器：静默覆盖完成后自动启动新版本。
Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Flags: nowait; Check: RelaunchAfterUpdate

[Code]
function RelaunchAfterUpdate(): Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:RELAUNCH|0}') = '1');
end;
