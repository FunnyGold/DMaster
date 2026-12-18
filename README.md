# DMaster

[![build](https://github.com/FunnyGold/DMaster/actions/workflows/build.yml/badge.svg)](https://github.com/FunnyGold/DMaster/actions/workflows/build.yml)
[![release](https://img.shields.io/github/v/release/FunnyGold/DMaster)](https://github.com/FunnyGold/DMaster/releases)
[![license](https://img.shields.io/badge/license-MIT-1e3eff)](LICENSE)

> **把链接，变成你的文件。**
>
> DMaster 是一款面向 Windows 的本地下载管理器：HTTP / HLS / DASH / BitTorrent / ED2K 接力统一管理。
> .NET 10 + WPF 原生应用，界面全自绘，**「瑞士纸张」暖纸浅色与夜间版**双主题，无账号、无遥测、本地优先。

![DMaster 主窗口 · 瑞士纸张浅色](docs/screenshot.png?v=5)

<p align="center"><sub>瑞士纸张 · 暖纸 / 墨黑 / IKB 克莱因蓝 · 原创图标「蓝盘落点 / Blue Landing」</sub></p>

## 目录

- [功能](#功能)
- [截图](#截图)
- [下载与安装](#下载与安装)
- [快速上手](#快速上手)
- [浏览器扩展](#浏览器扩展)
- [自动更新](#自动更新)
- [快捷键与设置](#快捷键与设置)
- [构建与测试](#构建与测试)
- [目录结构](#目录结构)
- [eMule 与 ED2K](#emule-与-ed2k)
- [隐私与安全](#隐私与安全)
- [发布流程](#发布流程)
- [许可与声明](#许可与声明)

## 功能

| 模块 | 能力 |
|---|---|
| **HTTP / HTTPS** | 多线程分段、断点续传、智能分段、单任务/全局限速、代理（系统/PAC/手动 HTTP/SOCKS5）、同名文件自动重命名/覆盖/跳过、磁盘空间预检 |
| **流媒体** | HLS（AES-128 解密、主播放列表清晰度选择、完成后可转 MP4）、DASH（多清晰度、双轨下载、自动或手动合并音视频） |
| **BitTorrent** | 磁力链 / `.torrent`、多文件选择、下载后做种（按分享率/时间）、单任务上传限速、Tracker 健康度、PeX / DHT / LPD、仅加密连接、自动附加 Tracker；BT 可使用独立代理，不跟随普通下载代理 |
| **ED2K 接力** | 识别 ed2k 链接并交给外部客户端，或内置 eMule（可自行放置，公开包不携带） |
| **任务管理** | 多任务队列与并发上限、开始/暂停/继续、重试、按名称/状态/分组筛选搜索、按大小/健康/线程排序、连接面板查看 BT 对等体、任务来源与副标题元数据 |
| **智能整理** | 自动分类（按站点、文件类型或组合）、独立保存目录、临时目录（下载完再搬移）、剪贴板链接监听、拖入链接 / `.txt` / `.torrent` |
| **自动化** | 定时下载、完成后打开文件/目录/关机/休眠（等待全部任务结束）、启动时自动续传、可自定义全局热键、系统托盘常驻 |
| **浏览器接管** | Chrome / Edge MV3 扩展：下载接管、右键链接/选中文字批量下载、网页音频视频嗅探与媒体窗口、下载前确认窗 |
| **界面** | 「瑞士纸张」浅色与夜间版、直角粗线、任务状态色、无边框自绘窗口、设置页 10 个分页面板；关于页含版本/构建信息、更新检查、GitHub 链接、诊断摘要、MIT 与第三方致谢 |
| **更新与数据** | 每日自动检查更新 + 手动检查、安装版/便携版分流更新、SHA-256 校验、下载可取消；任务列表自动保存，Cookie / 密码等敏感字段使用 Windows DPAPI 加密落盘 |

### 原创图标「蓝盘落点 / Blue Landing」

暖纸圆角方牌 + IKB 蓝盘 + 居中的墨色下载箭头，以暖纸色 keyline 留出呼吸。16px 到 256px 多级手工光学校正，覆盖 exe、任务栏、托盘、设置页关于页和浏览器扩展。

预览与生成脚本：[docs/branding](docs/branding/README.md)

## 截图

| 瑞士纸张 · 浅色 | 瑞士纸张夜间版 |
|---|---|
| ![主窗口浅色](docs/frontend/evidence/swiss-main-light-tasks.png) | ![主窗口夜间版](docs/frontend/evidence/swiss-main-dark-live.png) |

## 下载与安装

前往 **[Releases](https://github.com/FunnyGold/DMaster/releases/latest)** 下载：

| 包 | 适合 |
|---|---|
| `DMaster-Setup-<版本>.exe` | 常规安装版（推荐）。per-user 安装到 `%LOCALAPPDATA%\Programs\DMaster`，不需要管理员权限 |
| `DMaster-<版本>-portable.zip` | 便携版。解压到任意可写目录运行 `DMaster.exe`，保留 `data`、`downloads` 即可迁移 |

- 系统要求：**Windows 10 / 11 x64**。
- Release 发布包是自包含单文件，**不需要预装 .NET 运行时**。
- 数据目录默认在程序旁的 `data\`（便携）；程序目录不可写时回退到 `%LOCALAPPDATA%\DMaster`。设置、任务与日志都在其中。
- 同一个 Windows 用户下只允许运行一个实例；托盘常驻时请从托盘菜单「退出」彻底退出。

> **更新提示（1.50.0 / 1.50.1 用户）**
> 旧版内置的更新助手会占用自身安装目录，导致 Inno Setup 返回退出码 5。**请手动下载并运行一次 `DMaster-Setup-1.50.2.exe` 完成升级**。从 **1.50.2** 起自动更新恢复正常。

### 浏览器扩展

1. 打开 Chrome / Edge 的扩展管理页，开启「开发者模式」→「加载已解压的扩展程序」。
2. 选择 DMaster 旁的 `extension` 目录（开发/便携包在 `browser-extension` 或 `dist\extension`，安装版在 `%LOCALAPPDATA%\Programs\DMaster\extension`）。
3. 安装后在扩展弹窗里可开关下载接管、下载前确认、媒体嗅探及端口。

> 扩展 **1.9.0** 起固定扩展 ID 为 `ppjglieahibafclegcolcmmdmhhpffop`，DMaster 本地接口只接受该 Origin。旧版扩展请先移除/重载新版目录，否则浏览器接管提示「未连接」。

## 快速上手

- **新建下载**：点击主窗「新建任务」或按全局热键 `Ctrl+Alt+N`，每行一个 HTTP/HTTPS 链接；支持从 `.txt` 批量导入；磁力链请走「BT 下载」。
- **流媒体**：新建任务粘贴 HLS/DASH 地址，DMaster 会自动识别。DASH 分轨合并/HLS 转 MP4 需要系统 PATH 或程序目录能找到 `ffmpeg.exe`（设置 → 文件处理可查看检测状态）。
- **剪贴板**：默认复制链接后弹出新建确认；可在设置 → 下载/外观与通知调整剪贴板模式。
- **BT**：粘贴磁力链或选择 `.torrent`，支持预览文件列表再选择要下的文件；连接面板可右键复制对等体信息或排序。
- **浏览器接管**：安装扩展后正常浏览；右键链接/选中文字/浮动按钮均可交给 DMaster，媒体嗅探结果在主窗「媒体嗅探」查看。
- **任务失败**：右键可重试、单线程重试（适合对并发敏感的站点）或查看错误；详细诊断见设置 → 关于 → 打开诊断日志。

## 自动更新

- 默认启动后自动检查（每天最多一次），也可在设置 → 关于手动「检查更新」。
- 更新源：<https://github.com/FunnyGold/DMaster/releases/latest/download/dmaster-update.json>
- 清单/安装包/每跳重定向强制 HTTPS；`sha256` 必须为 64 位十六进制，并核对清单大小、实际长度和哈希，失败即拒绝。
- **安装版**：下载 Setup 到临时目录并校验 → 启动临时目录中的更新助手副本 → 等旧进程退出 → `/VERYSILENT` 静默安装到当前安装目录 → 重启新版本。失败会写 `%TEMP%\DMaster-update\apply-update.log`、弹窗提示原因并恢复启动原程序。
- **便携版**：下载清单的便携 zip 并校验 → 在临时目录解出 → 校验路径不越界/无符号链接 → 等旧进程退出后原地覆盖程序文件，**保留 `data`、`downloads`**；清单缺少便携包字段时明确中止，不会误装到 LocalAppData。
- 下载阶段可点「取消下载」或关闭更新窗取消；只有校验通过进入安装阶段后才锁定关闭。

## 快捷键与设置

设置页（主窗左下「设置」）共 10 个分页：**下载、外观与通知、启动与后台、浏览器集成、网络代理、文件处理、BitTorrent、定时下载、快捷键、关于**。

| 动作 | 默认快捷键 | 说明 |
|---|---|---|
| 显示主窗口 | `Ctrl+Alt+D` | 任意程序前台可触发，从托盘/最小化唤回 |
| 暂停全部任务 | `Ctrl+Alt+S` | 暂停全部正在运行的任务 |
| 新建下载任务 | `Ctrl+Alt+N` | 唤回主窗并打开新建下载对话框 |
| 搜索任务 | `Ctrl+F` | 主窗口内聚焦搜索框；`Esc` 清空并回到任务表 |

前三个全局热键可在「设置 → 快捷键」自定义：点击输入框后直接按新组合键（至少一个 Ctrl/Alt/Shift 修饰键 + 主键），`Esc` 取消录入、`Backspace/Delete` 或「清除」禁用，支持恢复默认；非法或重复组合会阻止保存。保存后立即重新注册，注册失败会通知。

## 构建与测试

环境：**Windows 10/11 x64**、**.NET SDK 10**。制作安装包还需要 Inno Setup 6（本地 `.tools\toolsinno\tools\ISCC.exe` 或系统安装）。

```powershell
# 快速编译（框架依赖单文件，产物 dist\DMaster.exe；请先退出正在运行的 DMaster）
.\build.cmd

# 全量构建 + 自包含单文件发布（CI 也走这条路径）
dotnet build DMaster.slnx -c Release --no-incremental
dotnet publish src\DMaster.App\DMaster.App.csproj -c Release -r win-x64 `
  --self-contained true -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=false -p:DebugType=none -o publish_sc
```

> `build.cmd` 只覆盖 `dist\` 里的程序文件与 extension，不会清空 `dist\downloads` / `dist\data`；测试时请使用隔离副本，不要动用户真实下载目录。

### 自动化测试

```powershell
# 核心冒烟：HTTP 多线程/断点续传/单流、HLS(AES)、DASH 双轨/时间线/合并/清晰度，以及 416/Content-Range/转码保护/AES 失败等 17 项
dotnet build tools\DMaster.SmokeTest\DMaster.SmokeTest.csproj -c Release
.\tools\DMaster.SmokeTest\bin\Release\net10.0\DMaster.SmokeTest.exe

# UI 冒烟：149 项断言（隔离副本，无真实下载/用户数据写入；需先退出已运行的 DMaster）
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\DMaster.UiSmoke.ps1
```

`DMaster.UiSmoke.ps1` 覆盖主窗控件/任务行/搜索筛选/BT 抽屉/响应式四档宽度、设置 10 页、深浅主题 round-trip、快捷键页默认值、模态窗开关、关于页诊断与折叠面板、图标资源与关于版本等。`-Keep` 可保留隔离副本供调试。

图标生成器（Pillow + NumPy，无外部素材）：

```powershell
python docs\branding\generate_icon.py --check   # 校验生产 ICO/PNG 与母版一致
python docs\branding\generate_icon.py           # 从几何参数重建图标与规格页
```

详情见 [docs/branding](docs/branding/README.md) 与 [前端验证记录](docs/frontend/2026-12-17-瑞士纸张-验证与变更记录.md)。

## 目录结构

```text
src/DMaster.Core/     下载引擎、调度与任务模型、BT(MonoTorrent)、ED2K、代理、更新校验
src/DMaster.App/      WPF 界面：Swiss Paper 主题、主窗、设置、所有对话框、更新助手、浏览器桥
  Assets/             应用 ICO 与关于页 512px 图标
  Styles/             SwissPaper.xaml 组件样式
browser-extension/    Chrome/Edge MV3 扩展（manifest 1.9.0，固定 ID）
setup_pkg/            Inno Setup 工程与安装说明
tools/                SmokeTest、FakeFfmpeg、UiSmoke、生成/发布辅助脚本
docs/                 界面设计规范、前后端盘点、验证记录、图标候选/品牌资源
.github/workflows/    build.yml（push 编译）与 release.yml（tag 发布）
```

## eMule 与 ED2K

源码仓库和**公开安装包都不包含 eMule 二进制**。要使用「内置 eMule」，请自行下载官方 eMule，把程序文件放到 DMaster 旁的 `ed2k\` 目录即可（安装包会创建该目录与说明）；设置里也可选择外部 ED2K 客户端或系统关联。

eMule 采用 **GPL v2**，与 DMaster 的 MIT 代码是相互独立的程序；若重新分发包含 eMule 的安装包，需自行遵守 GPL v2。详见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

## 隐私与安全

- **本地优先**：无账号系统、无遥测、无广告；所有任务/设置保存在本机数据目录。默认不向任何自建服务器上报。
- **敏感凭据**：浏览器 Cookie、HTTP Basic 密码、代理密码使用 Windows DPAPI（CurrentUser）加密为 `dpapi:` 后写入 JSON；旧明文首次保存时自动迁移。
- **本地桥**：浏览器桥只监听 `127.0.0.1`（默认端口 51800），严格校验 DMaster 配套扩展的固定 Origin；`/add` 只能写入默认下载目录，不能由扩展指定任意路径。普通下载接管/嗅探所需的目录与文件名仍可由用户在确认窗调整。
- **更新完整性**：清单/下载/重定向强制 HTTPS，SHA-256 必须为 64 位十六进制，校验文件大小/长度/哈希失败即拒绝；临时文件失败自动清理。
- **权限**：per-user 安装，默认不需要管理员权限；开机自启通过当前用户启动项实现。
- 浏览器扩展获得 `downloads / webRequest / storage / cookies / tabs / contextMenus / scripting` 与 `<all_urls>` 权限以完成接管与嗅探；请只安装来自本仓库的扩展，并定期检查浏览器扩展权限。

## 发布流程

推送形如 `v1.50.2` 的 tag 后，[release.yml](.github/workflows/release.yml) 会：

1. 校验 tag 版本与 `src\DMaster.App\DMaster.App.csproj` 中 `<Version>` 一致；
2. `dotnet publish` 自包含单文件并校验 exe 的 ProductVersion/FileVersion；
3. 生成 `DMaster-Setup-<版本>.exe`、`DMaster-<版本>-portable.zip`；
4. 计算安装包与便携包 SHA-256，写入 `dmaster-update.json`（含 `version/url/sha256/size/notes/portableUrl/portableSha256/portableSize`）；
5. 自动创建 GitHub Release 并上传三个资产。

也可在 Actions 手动触发 `release` 工作流（`version` 可留空或指定）：只构建并把产物放到该次运行 Artifacts，不会发 Release。发布版本号需同步 `src\DMaster.App\DMaster.App.csproj` 与 `setup_pkg\DMaster.iss` 两处。

## 许可与声明

- 代码：[MIT License](LICENSE) © 2026 FunnyGold
- 第三方组件：见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)（MonoTorrent、ReusableTasks、Microsoft.Web.WebView2、Inno Setup、可选 eMule）
- 本项目仅供下载你有权访问的内容。使用者需自行遵守当地法律与网站条款；请尊重站点服务条款与版权。

---

<p align="center"><sub>DMaster · Swiss Paper · Blue Landing — built locally, downloaded freely.</sub></p>
