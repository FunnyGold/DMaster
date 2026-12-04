; ===================================================================
;  DMaster 安装包脚本
;
;  编译：
;    ISCC.exe DMaster.iss
;
;  设计取舍：
;  - per-user 安装（PrivilegesRequired=lowest），装到 %LOCALAPPDATA%\Programs\DMaster
;    这样在别人的电脑上双击就能装，不会弹 UAC，也不需要管理员账户。
;  - 自包含发布：目标机不需要预装 .NET 运行时。
;  - 卸载时问一句要不要删下载的文件，默认保留——那里面可能是用户真正下好的东西。
; ===================================================================

#define AppName        "DMaster"
#define AppVersion     "1.47.2"
#define AppPublisher   "DMaster"
#define AppExeName     "DMaster.exe"

[Setup]
; AppId 决定"添加/删除程序"里的身份，升级时不要改
AppId={{8F3A2C71-4D5B-4E9A-9C1D-7B6E5A2F8D34}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=..\dist\setup
OutputBaseFilename=DMaster-Setup-{#AppVersion}
SetupIconFile=..\src\DMaster.App\Assets\DMaster.ico
UninstallDisplayIcon={app}\{#AppExeName}
UninstallDisplayName={#AppName} {#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
; 安装时如果 DMaster 正在跑，先关掉，否则 exe 覆盖不了
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "cn"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加任务："; Flags: unchecked

[Files]
; 主程序与运行时依赖
Source: "ed2k-说明.txt"; DestDir: "{app}\ed2k"; Flags: ignoreversion
Source: "app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"; WorkingDir: "{app}"
Name: "{group}\卸载 {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "立即启动 {#AppName}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; 只删运行时生成的缓存，下载目录和设置留给用户
Type: filesandordirs; Name: "{app}\data\*.tmp"
Type: files;          Name: "{app}\data\*.write-test"
