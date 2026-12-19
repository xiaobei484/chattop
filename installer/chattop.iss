; chattop Windows 安装包（Inno Setup 6）
; 编译： ISCC.exe installer\chattop.iss
; 输出： publish\chattop-1.1.1-setup.exe
;
; 安装位置默认 %LOCALAPPDATA%\Programs\chattop（不需要管理员权限，跟 VS Code 一致）；
; 聊天记录与配置写在 %LOCALAPPDATA%\ChatTop，卸载时保留，不删用户数据。

#define AppName "chattop"
#define AppVersion "1.1.1"
#define AppPublisher "chattop"
#define AppExeName "ChatTop.exe"
#define SourceExe "..\publish\self-contained\ChatTop.exe"

[Setup]
AppId={{8C1F2E64-9B3A-4D71-9E52-1C7A0B4D3F18}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={autopf}\chattop
DefaultGroupName=chattop
DisableProgramGroupPage=yes
OutputDir=..\publish
OutputBaseFilename=chattop-{#AppVersion}-setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
SetupIconFile=..\src\ChatTop.Client\assets\app.ico
UninstallDisplayIcon={app}\{#AppExeName}
UninstallDisplayName={#AppName} {#AppVersion}
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog

[Languages]
#if FileExists(AddBackslash(SourcePath) + "ChineseSimplified.isl")
Name: "zh"; MessagesFile: "ChineseSimplified.isl"
#endif
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceExe}"; DestDir: "{app}"; DestName: "{#AppExeName}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{group}\{cm:UninstallProgram,{#AppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
