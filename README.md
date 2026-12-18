# DMaster

[![build](https://github.com/FunnyGold/DMaster/actions/workflows/build.yml/badge.svg)](https://github.com/FunnyGold/DMaster/actions/workflows/build.yml)

Windows 下载管理器：HTTP / HLS / DASH / BitTorrent / ED2K 接力，.NET 10 + WPF，界面全部自绘。

![DMaster](docs/screenshot.png?v=4)

## 功能

- **HTTP 下载**：多线程分段、断点续传、限速、按站点/类型分目录
- **流媒体**：HLS / DASH（分片滑动窗口、密钥缓存、自动合并音视频）
- **BitTorrent**：磁力链 / `.torrent`、多文件选择、做种策略、健康度（tracker scrape）、
  单任务上传限速、可选的「仅加密连接」、PeX / DHT / LPD、自动附加 tracker 列表
- **BT 代理**：与「网络代理」隔离，可选不使用 / 系统代理 / PAC
- **ED2K 接力**：可交给外部客户端或内置 eMule（需自行放置，见下）
- **浏览器扩展**（MV3）：接管下载、页面链接/选中文字/媒体嗅探
- **快捷键**：设置页「快捷键」可自定义 3 个全局热键（显示主窗口 / 暂停全部任务 / 新建下载任务），默认 `Ctrl+Alt+D` / `Ctrl+Alt+S` / `Ctrl+Alt+N`
- **自动更新**：从 GitHub Release 的清单检查、SHA-256 校验、静默安装
- **界面**：全自绘控件、「瑞士纸张」暖纸与夜间版主题、直角粗线与 IKB 强调色、托盘、连接面板、任务来源标签；设置含「关于」页（版本/构建信息、检查更新、开源链接、诊断信息、MIT 与第三方致谢）；原创「蓝盘落点 / Blue Landing」应用图标（暖纸 + IKB 蓝盘 + 居中墨色下载箭头）

> 扩展从 1.9.0 起固定扩展 ID 为 `ppjglieahibafclegcolcmmdmhhpffop`，旧版未固定 key 的扩展需要在本机浏览器扩展管理页**重新加载/重新安装**新的 `browser-extension` 目录，DMaster 才会接受它的接管请求。

## 环境

- Windows 10 / 11 x64
- 构建：.NET SDK 10
- 安装包（可选）：Inno Setup 6/7
- 运行：发布版是自包含单文件，不需要安装 .NET 运行时

## 构建

```powershell
# 1. 编译（产物 dist\DMaster.exe，需要先关掉正在运行的 DMaster）
.\build.cmd

# 2. 自包含单文件发布
dotnet publish src\DMaster.App\DMaster.App.csproj -c Release -r win-x64 `
  --self-contained true -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=false -p:DebugType=none -o publish_sc

# 3. 安装包（可选）
#    把 publish_sc 的内容拷到 setup_pkg\app 与 setup_pkg\portable，
#    再用 Inno Setup 编译 setup_pkg\DMaster.iss
```

详细步骤（含便携包、发布到 GitHub Release、校验）见 `tools\publish-release.ps1` 和仓库的发布流程。

## 目录

```
src/DMaster.Core/     下载引擎、任务调度、BT（MonoTorrent）、代理、更新检查
src/DMaster.App/      WPF 界面：自绘主题、主窗、设置、各对话框、浏览器桥
browser-extension/    Chrome/Edge MV3 扩展
setup_pkg/            Inno Setup 工程
tools/                发版脚本、冒烟测试
```

## 发布

打 tag 并推送（例如 `v1.47.3`），GitHub Actions 会自动：

- 构建自包含单文件、生成安装包与便携包
- 计算 SHA-256 并生成 `dmaster-update.json`
- 创建 Release 并上传三个资产

也可以在 Actions 里手动触发 `release` 工作流：只构建、产物放在该次运行的 Artifacts 里，不会发 Release。

## 自动更新

程序读取：

```
https://github.com/FunnyGold/DMaster/releases/latest/download/dmaster-update.json
```

格式：

```json
{
  "version": "1.50.0",
  "url": "https://github.com/.../DMaster-Setup-1.50.0.exe",
  "sha256": "<安装包 SHA-256>",
  "size": 55316403,
  "notes": "更新说明",
  "portableUrl": "https://github.com/.../DMaster-1.50.0-portable.zip",
  "portableSha256": "<便携包 SHA-256>",
  "portableSize": 72870097
}
```

下载后必须校验 SHA-256 一致（缺失或非 64 位十六进制直接拒绝）才会运行更新包；清单/更新包/每跳重定向均要求 HTTPS。

- 安装版下载 Setup exe，交给自带更新助手等待旧进程退出后静默安装到当前安装目录；安装失败会写 `%TEMP%\DMaster-update\apply-update.log`、提示原因并重新打开原程序。
- 便携版下载 `portableUrl` 指向的 zip，校验后在当前目录原地覆盖程序文件（保留 `data`、`downloads` 等用户数据）；清单缺少便携包字段时会明确中止，不会误装到 LocalAppData。
- 下载阶段可以点「取消下载」或关闭窗口取消；进入安装阶段后才会锁定关闭。

设置里可以关闭自动检查或改清单地址。

## eMule 与 ED2K

源码仓库和**公开安装包都不包含** eMule 二进制。要用「内置 eMule」，请自行下载官方 eMule，把程序文件放到 `ed2k\` 目录（与 `DMaster.exe` 同级，安装包会建好这个目录并放一份说明）。

eMule 使用 **GPL v2**，与 DMaster 的 MIT 代码是相互独立的程序；若重新分发包含 eMule 的安装包，请自行遵守 GPL v2。详见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

## 许可

[MIT](LICENSE) © 2026 FunnyGold

第三方组件许可见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

## 声明

本项目仅供下载你有权访问的内容。使用者需自行遵守当地法律与网站条款。
